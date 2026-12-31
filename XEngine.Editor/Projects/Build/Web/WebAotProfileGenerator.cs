// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;

namespace XEngine.Editor.Build.Web;

internal sealed record WebAotProfileSummary(
    string ProfilePath,
    int AssemblyCount,
    int TypeCount,
    int MethodCount,
    IReadOnlyList<string> ProfiledAssemblyNames);

/// <summary>
/// Generates a deterministic Mono <c>AOTPROFILE</c> v1.0 binary profile for profile-guided
/// selective WASM AOT (<c>AOTMode=LLVMOnlyInterp</c> + <c>WasmAotProfilePath</c>).
/// Compiles only hot per-frame engine, package, and user gameplay methods to native WASM while
/// leaving cold framework/editor/serialization code interpreted so WeChat and Douyin stay
/// comfortably within their 4 MiB <c>dotnet.native.wasm.br</c> main-package limit.
/// </summary>
internal static class WebAotProfileGenerator
{
    internal const string ProfileFileName = "xengine-hot.aotprofile";
    internal const int DefaultMaxMethods = 11500;

    private const byte RecordNone = 0;
    private const byte RecordImage = 1;
    private const byte RecordType = 2;
    private const byte RecordMethod = 4;
    private const byte MonoTypeClass = 0x12;

    private static readonly HashSet<string> s_hotVectorTypes = new(StringComparer.Ordinal)
    {
        "XEngine.Vector.Float2",
        "XEngine.Vector.Float3",
        "XEngine.Vector.Float4",
        "XEngine.Vector.Float4x4",
        "XEngine.Vector.Quaternion",
        "XEngine.Vector.Color",
        "XEngine.Vector.Color32",
        "XEngine.Vector.Rect",
        "XEngine.Vector.Int2",
        "XEngine.Vector.Int3",
        "XEngine.Vector.Int4",
        "XEngine.Vector.IntRect",
        "XEngine.Vector.AABB",
        "XEngine.Vector.Plane",
        "XEngine.Vector.Frustum",
        "XEngine.Vector.Ray",
        "XEngine.Vector.Maths",
    };

    private static readonly HashSet<string> s_hotRuntimeTypes = new(StringComparer.Ordinal)
    {
        // WebGL2 / OpenGL command execution hot path
        "XEngine.Runtime.Backends.OpenGL.OpenGLCommandExecutor",
        "XEngine.Runtime.Backends.OpenGL.OpenGLPropertyApply",
        "XEngine.Runtime.Backends.OpenGL.OpenGLRasterStateApply",
        "XEngine.Runtime.Backends.OpenGL.OpenGLTextureOperations",
        "XEngine.Runtime.Backends.OpenGL.OpenGLBufferOperations",
        "XEngine.Runtime.Backends.OpenGL.OpenGLProgramOperations",
        "XEngine.Runtime.Backends.WebGL2.WebGL2GraphicsDevice",
        "XEngine.Runtime.Backends.WebGL2.WebGL2CanvasSurface",
        // The browser WebGPU path also runs the managed command translator.
        // Keep draw, layout and binding loops on the compiled side together.
        "XEngine.Runtime.Backends.WebGPU.WebGPUCanvasSurface",
        "XEngine.Runtime.Backends.WebGPU.WebGPUCommandTranslator",
        "XEngine.Runtime.Backends.WebGPU.WebGPUGraphicsDevice",
        "XEngine.Runtime.Backends.WebGPU.WebGPUFormats",
        "XEngine.Runtime.Backends.WebGPU.WebGPUTextureResource",
        "XEngine.Runtime.Backends.WebGPU.WebGPUBufferResource",
        "XEngine.Runtime.Backends.WebGPU.WebGPUGraphicsPipelineKey",
        "XEngine.Runtime.Backends.WebGPU.WebGPURenderTargetFormats",
        "XEngine.Runtime.Backends.WebGPU.WebGPUShaderLayoutResource",
        "XEngine.Runtime.Backends.WebGPU.WebGPUBindGroupLayouts",
        "XEngine.Runtime.Backends.WebGPU.WebGPUBindGroupCache",
        "XEngine.Runtime.Backends.WebGPU.WebGPUTextureSnapshotCache",
        // Referenced by every packed material and texture binding. Keep
        // descriptor accessors with the translator using those descriptors.
        "XEngine.Runtime.RHI.ShaderBindingLayout",
        "XEngine.Runtime.RHI.ShaderBindingSlot",
        "XEngine.Runtime.RHI.ShaderDescriptorLayoutPlan",
        "XEngine.Runtime.RHI.ShaderDescriptorBinding",
        "XEngine.Runtime.RHI.ShaderBindGroupPlan",
        "XEngine.Runtime.GraphicsBuffer",
        "XEngine.Runtime.GraphicsTexture",
        "XEngine.Runtime.Resources.Texture",
        "XEngine.Runtime.CommandBuffer",
        "XEngine.Runtime.TransientStore",
        "XEngine.Runtime.Graphics",
        "XEngine.Runtime.RasterizerState",
        "XEngine.Runtime.Rendering.PropertyState",
        "XEngine.Runtime.Rendering.GlobalUniforms",
        "XEngine.Runtime.Rendering.MaterialUniformPacking",
        "XEngine.Runtime.Rendering.GenericMaterialUniformPacking",
        "XEngine.Runtime.Rendering.MaterialUniformSnapshotCache",
        "XEngine.Runtime.Rendering.ObjectUniformSnapshotCache",
        "XEngine.Runtime.Rendering.TextureSamplingMetadata",

        // Render pipeline, culling, sorting, batching, sprites, meshes
        "XEngine.Runtime.Rendering.StandardRenderPipeline",
        "XEngine.Runtime.Rendering.VirtualGeometry.VirtualGeometryBatch",
        "XEngine.Runtime.Rendering.VirtualGeometry.VirtualGeometryBatchStream",
        "XEngine.Runtime.Rendering.VirtualGeometry.VirtualGeometryBatchData",
        // A projected cut enumerates many more ranges than there are meshes.
        // Keep its nested span enumerator on the same side of the WASM AOT
        // boundary as the caller, including the common per-instance projection.
        "XEngine.Runtime.Rendering.VirtualGeometry.VirtualGeometryProjection",
        "XEngine.Runtime.Rendering.VirtualGeometry.VirtualGeometryClusterFilter",
        "XEngine.Runtime.Rendering.VirtualGeometry.VirtualGeometryViewEnvelope",
        // The same swept bounds are queried for every instance and for
        // every surviving boundary cluster in each view. Include the
        // defining types, even when they also occur in method signatures.
        "XEngine.Runtime.Rendering.VirtualGeometry.VirtualGeometryViewBounds",
        "XEngine.Runtime.Rendering.VirtualGeometry.VirtualGeometryViewPath",
        "XEngine.Runtime.Rendering.VirtualGeometry.VirtualGeometryUpdateClock",
        "XEngine.Runtime.Rendering.VirtualGeometry.VerticalOccluder",
        "XEngine.Runtime.Rendering.VirtualGeometry.PlanarReflectionVolume",
        "XEngine.Runtime.Rendering.VirtualGeometry.PlanarReflectionWindow",
        "XEngine.Runtime.Rendering.VirtualGeometry.VirtualGeometryClusterCut",
        "XEngine.Runtime.VirtualGeometry.VirtualGeometryStream",
        "XEngine.Runtime.Rendering.WorldRenderGovernor",
        "XEngine.Runtime.Rendering.WorldTextureAtlas",
        "XEngine.Runtime.Rendering.WorldTextureTransfer",
        "XEngine.Runtime.Rendering.WorldTextureCache",
        "XEngine.Runtime.AssetStreaming.WorldPageArchive",
        "XEngine.Runtime.AssetStreaming.WorldPageCache",
        "XEngine.Runtime.AssetBundles.Crc32Algorithm",
        "XEngine.Runtime.Rendering.VirtualGeometry.VirtualGeometryOcclusion",
        // Keep patch generation, key construction and grid packing compiled
        // alongside the cache. They run together when a view reveals new surfaces.
        "XEngine.Runtime.Rendering.SurfaceCacheGlobalIlluminationEffect",
        "XEngine.Runtime.Rendering.SurfaceCachePatchKey",
        "XEngine.Runtime.Rendering.SurfaceCacheGiContext",
        "XEngine.Runtime.Rendering.SurfaceCacheGiRuntime",
        "XEngine.Runtime.Rendering.SurfaceCacheGpu",
        "XEngine.Runtime.Rendering.SurfaceCacheGpuBvh",
        "XEngine.Runtime.Rendering.SurfaceCacheGeometrySynchronizer",
        "XEngine.Runtime.Rendering.SurfaceCacheSeedSelector",
        "XEngine.Runtime.Rendering.SurfaceCachePatchCache",
        "XEngine.Runtime.Rendering.SurfaceCacheRayScene",
        "XEngine.Runtime.Rendering.SurfaceCacheLightingIntegrator",
        "XEngine.Runtime.Rendering.RenderGraph",
        "XEngine.Runtime.Rendering.RenderContext",
        "XEngine.Runtime.Rendering.RenderPipeline",
        "XEngine.Runtime.Rendering.ScriptableRenderer",
        "XEngine.Runtime.Rendering.SceneLightSystem",
        "XEngine.Runtime.Rendering.RenderStats",
        "XEngine.Runtime.Rendering.StaticBatchRegistry",
        "XEngine.Runtime.Rendering.LightmapBinding",
        "XEngine.Runtime.Rendering.SkinnedPaletteAtlas",
        "XEngine.Runtime.MeshRenderable",
        "XEngine.Runtime.InstancedMeshRenderable",
        "XEngine.Runtime.SkinnedMeshRenderable",
        "XEngine.Runtime.Rendering.SpriteBatchCollector",
        "XEngine.Runtime.Rendering.SpriteBatchRange",
        "XEngine.Runtime.Rendering.SpriteBatchRenderable",
        "XEngine.Runtime.Rendering.SpriteRendererRegistry",
        "XEngine.Runtime.SpriteSorting",
        "XEngine.Runtime.Rendering.Renderer2D",
        "XEngine.Runtime.Rendering.Light2DSystem",
        "XEngine.Runtime.Camera",
        "XEngine.Runtime.MeshRenderer",
        "XEngine.Runtime.SkinnedMeshRenderer",
        "XEngine.Runtime.SpriteRenderer",
        "XEngine.Runtime.LODGroup",
        "XEngine.Runtime.LodGroupRegistry",
        "XEngine.Runtime.Resources.Mesh",
        "XEngine.Runtime.Resources.Material",
        "XEngine.Runtime.Resources.Shader",
        "XEngine.Runtime.Rendering.Shaders.ShaderPass",
        "XEngine.Runtime.ParticleSystem.ParticleSystemComponent",
        "XEngine.Runtime.ParticleSystem.ParticleSystemModule",

        // Core scene, transform, game loop, browser host, input, physics2D
        "XEngine.Runtime.Game",
        "XEngine.Runtime.Time",
        "XEngine.Runtime.TimeData",
        "XEngine.Runtime.Input",
        "XEngine.Runtime.EngineObject",
        "XEngine.Runtime.MonoBehaviour",
        "XEngine.Runtime.GameObject",
        "XEngine.Vector.Transform",
        "XEngine.Vector.RectTransform",
        "XEngine.Runtime.Resources.Scene",
        "XEngine.Runtime.SceneComponentRegistry",
        "XEngine.Runtime.Platforms.Browser.BrowserPlatformHost",
        "XEngine.Runtime.Platforms.Browser.BrowserPlatformServices",
        "XEngine.Runtime.Platforms.Browser.BrowserInputHandler",
        "XEngine.Runtime.Platforms.Browser.BrowserInputCoordinateTransform",
        "XEngine.Runtime.Platforms.Browser.MiniGameHostBridge",
        "XEngine.Async.XTaskLoopHelper",
        // Physics2D / Collider2D / Rigidbody2D stay interpreted alongside Box2D.NET so B2FixedArray8<T>
        // ([InlineArray] in B2Polygon/B2Shape) never crosses the interp<->AOT boundary (dotnet/runtime#137577).

        // Runtime UI canvas, Paper bridge & raycaster
        "XEngine.Runtime.GameCanvas",
        "XEngine.Runtime.GUI.PaperRenderer",
        "XEngine.Runtime.UI.UIRenderTree",
        "XEngine.Runtime.UI.CanvasRenderer",
        "XEngine.Runtime.UI.CanvasRenderNode",
        "XEngine.Runtime.UI.CanvasRegistry",
        "XEngine.Runtime.UI.CanvasUpdateDispatcher",
        "XEngine.Runtime.UI.UIImage",
        "XEngine.Runtime.TextComponent",
        "XEngine.Runtime.UI.UIRaycaster",
        "XEngine.Runtime.UI.EventSystem",
        "XEngine.Runtime.UI.Selectable",
        "XEngine.Runtime.UI.UIButton",
        "XEngine.Runtime.UI.CanvasGroup",
        "XEngine.Runtime.UI.RectMask",
        "XEngine.Runtime.UI.LayoutRebuilder",
    };

    private static readonly HashSet<string> s_hotCoreLibTypes = new(StringComparer.Ordinal)
    {
        "System.MathF",
        "System.Math",
        "System.BitConverter",
        "System.Buffer",
        "System.String",
        "System.SpanHelpers",
        "System.Marvin",
        "System.OrdinalComparer",
        "System.OrdinalCaseSensitiveComparer",
        "System.Collections.Generic.NonRandomizedStringEqualityComparer",
        "System.Collections.Generic.NonRandomizedStringEqualityComparer/OrdinalComparer",
    };

    private static readonly string[] s_hotPackageAssemblyPrefixes =
    [
        "XEngine.Spine",
        "XEngine.XGUI",
        "XEngine.2D.",
        "XEngine.PostProcessing",
        "XEngine.InputSystem",
    ];

    internal static WebAotProfileSummary Generate(
        string outputProfilePath,
        IReadOnlyList<string> candidateAssemblyPaths,
        int maxMethods = DefaultMaxMethods)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputProfilePath);
        ArgumentNullException.ThrowIfNull(candidateAssemblyPaths);
        int budget = Math.Max(0, maxMethods);

        // Deduplicate by assembly simple name (deterministic order by priority tier then ordinal name).
        var byName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < candidateAssemblyPaths.Count; i++)
        {
            string path = candidateAssemblyPaths[i];
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                continue;
            string name = Path.GetFileNameWithoutExtension(path);
            if (!byName.ContainsKey(name))
                byName[name] = Path.GetFullPath(path);
        }

        var ordered = new List<(int Tier, string Name, string Path)>(byName.Count);
        foreach (KeyValuePair<string, string> kv in byName)
        {
            int tier = ClassifyAssemblyTier(kv.Key);
            if (tier >= 0)
                ordered.Add((tier, kv.Key, kv.Value));
        }
        ordered.Sort(static (a, b) =>
        {
            int t = a.Tier.CompareTo(b.Tier);
            return t != 0 ? t : StringComparer.Ordinal.Compare(a.Name, b.Name);
        });

        var images = new List<ImageEntry>();
        var types = new List<TypeEntry>();
        var methods = new List<MethodEntry>();
        var profiledAssemblyNames = new List<string>();
        int nextId = 0;

        // Group by tier and distribute the method budget proportionally so no single tier
        // (e.g. Vector or XEngine.Runtime) can starve image decoding, Spine/UI packages, CoreLib,
        // or user gameplay assemblies. Any unused methods from a tier roll forward.
        var tierGroups = new List<(int Tier, List<(string Name, string Path)> Assemblies)>();
        for (int i = 0; i < ordered.Count; i++)
        {
            var entry = ordered[i];
            if (tierGroups.Count == 0 || tierGroups[^1].Tier != entry.Tier)
                tierGroups.Add((entry.Tier, new List<(string Name, string Path)>()));
            tierGroups[^1].Assemblies.Add((entry.Name, entry.Path));
        }

        int totalWeight = 0;
        for (int g = 0; g < tierGroups.Count; g++)
            totalWeight += GetTierWeight(tierGroups[g].Tier);

        int remainingWeight = totalWeight;
        for (int g = 0; g < tierGroups.Count && methods.Count < budget; g++)
        {
            int tier = tierGroups[g].Tier;
            List<(string Name, string Path)> group = tierGroups[g].Assemblies;
            int tierWeight = GetTierWeight(tier);
            int remainingBudget = budget - methods.Count;
            int tierQuota = remainingWeight <= tierWeight
                ? remainingBudget
                : Math.Max(1, (int)Math.Round(remainingBudget * (double)tierWeight / remainingWeight));
            remainingWeight -= tierWeight;

            int tierTargetEnd = Math.Min(budget, methods.Count + tierQuota);
            for (int a = 0; a < group.Count && methods.Count < tierTargetEnd; a++)
            {
                var (asmName, dllPath) = group[a];
                int remainingInGroup = group.Count - a;
                int asmQuota = Math.Max(1, (tierTargetEnd - methods.Count) / remainingInGroup);
                int asmTargetEnd = Math.Min(tierTargetEnd, methods.Count + asmQuota);
                int beforeMethods = methods.Count;
                ExtractFromAssembly(dllPath, asmName, tier, asmTargetEnd, images, types, methods, ref nextId);
                if (methods.Count > beforeMethods || string.Equals(asmName, "System.Private.CoreLib", StringComparison.OrdinalIgnoreCase))
                    profiledAssemblyNames.Add(asmName);
            }
        }

        if (!profiledAssemblyNames.Contains("System.Private.CoreLib"))
            profiledAssemblyNames.Add("System.Private.CoreLib");

        WriteProfileBinary(outputProfilePath, images, types, methods);
        return new WebAotProfileSummary(
            outputProfilePath,
            images.Count,
            types.Count,
            methods.Count,
            profiledAssemblyNames);
    }

    /// <summary>Discovers default engine hot assemblies next to <paramref name="runtimeAssemblyDir"/> plus user assemblies.</summary>
    internal static List<string> CollectCandidateAssemblies(
        string? runtimeAssemblyDir,
        IReadOnlyList<WebManagedAssemblyInput> userAssemblies)
    {
        var paths = new List<string>(16);
        string coreLibPath = typeof(object).Assembly.Location;
        if (!string.IsNullOrWhiteSpace(coreLibPath) && File.Exists(coreLibPath))
            paths.Add(coreLibPath);

        if (!string.IsNullOrWhiteSpace(runtimeAssemblyDir) && Directory.Exists(runtimeAssemblyDir))
        {
            // Note: Box2D.NET is intentionally excluded from profile-guided AOT on .NET 11 browser-wasm
            // because B2FixedArray8<T> ([InlineArray] embedded inside B2Polygon/B2Shape) triggers upstream
            // Mono assertion interp.c:2737 (dotnet/runtime#137577) across interp<->AOT boundaries.
            string[] coreNames = ["Vector.dll", "XEngine.Runtime.dll", "Paper.dll", "Quill.dll", "StbImageSharp.dll"];
            for (int i = 0; i < coreNames.Length; i++)
            {
                string candidate = Path.Combine(runtimeAssemblyDir, coreNames[i]);
                if (File.Exists(candidate))
                    paths.Add(candidate);
            }
        }

        for (int i = 0; i < userAssemblies.Count; i++)
        {
            // Script dependencies must be present when compiling a gameplay method's
            // signature. They are not gameplay code and should not consume the AOT budget.
            if (userAssemblies[i].Role == "script-dependency")
                continue;
            string sourcePath = userAssemblies[i].SourcePath;
            if (!string.IsNullOrWhiteSpace(sourcePath) && File.Exists(sourcePath))
                paths.Add(sourcePath);
        }

        return paths;
    }

    private static int ClassifyAssemblyTier(string assemblyName)
    {
        if (string.Equals(assemblyName, "Vector", StringComparison.OrdinalIgnoreCase))
            return 0;
        if (string.Equals(assemblyName, "XEngine.Runtime", StringComparison.OrdinalIgnoreCase))
            return 1;
        // CPU decoding becomes significant with full-resolution material pages.
        if (string.Equals(assemblyName, "StbImageSharp", StringComparison.OrdinalIgnoreCase))
            return 2;
        if (string.Equals(assemblyName, "Box2D.NET", StringComparison.OrdinalIgnoreCase))
            return -1; // Excluded: B2FixedArray8<T> [InlineArray] structs trigger Mono interp.c:2737 in PGO AOT (dotnet/runtime#137577).
        if (string.Equals(assemblyName, "Paper", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(assemblyName, "Quill", StringComparison.OrdinalIgnoreCase))
            return 3;
        for (int i = 0; i < s_hotPackageAssemblyPrefixes.Length; i++)
        {
            if (assemblyName.StartsWith(s_hotPackageAssemblyPrefixes[i], StringComparison.OrdinalIgnoreCase))
            {
                if (assemblyName.EndsWith(".Editor", StringComparison.OrdinalIgnoreCase) ||
                    assemblyName.EndsWith(".Tests", StringComparison.OrdinalIgnoreCase))
                {
                    return -1;
                }
                return 3;
            }
        }
        if (string.Equals(assemblyName, "System.Private.CoreLib", StringComparison.OrdinalIgnoreCase))
            return 4;
        // Skip known cold third-party / editor / framework assemblies; include user game assemblies at tier 5.
        if (assemblyName.StartsWith("System.", StringComparison.OrdinalIgnoreCase) ||
            assemblyName.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase) ||
            assemblyName.StartsWith("Silk.NET.", StringComparison.OrdinalIgnoreCase) ||
            assemblyName.EndsWith(".Editor", StringComparison.OrdinalIgnoreCase) ||
            assemblyName.EndsWith(".Tests", StringComparison.OrdinalIgnoreCase) ||
            assemblyName.Contains("UnityImporter", StringComparison.OrdinalIgnoreCase) ||
            assemblyName.Equals("mscorlib", StringComparison.OrdinalIgnoreCase) ||
            assemblyName.Equals("netstandard", StringComparison.OrdinalIgnoreCase))
        {
            return -1;
        }
        return 5;
    }

    private static bool ShouldIncludeType(string assemblyName, int tier, string fullTypeName)
    {
        if (string.IsNullOrEmpty(fullTypeName) || fullTypeName.StartsWith('<') || fullTypeName.Contains("/<", StringComparison.Ordinal))
            return false;

        if (tier == 0) // Vector
            return s_hotVectorTypes.Contains(fullTypeName) || IsNestedUnderSet(fullTypeName, s_hotVectorTypes);

        if (tier == 1) // XEngine.Runtime
            return s_hotRuntimeTypes.Contains(fullTypeName) || IsNestedUnderSet(fullTypeName, s_hotRuntimeTypes);

        if (tier == 2) // Image decoding
            return !fullTypeName.Contains("Debug", StringComparison.Ordinal) && !fullTypeName.Contains("Test", StringComparison.Ordinal);

        if (tier == 3) // Hot runtime packages & UI engines (Paper, Quill, Spine38, XGUI, 2D, PostProcessing, InputSystem)
            return !fullTypeName.Contains("Editor", StringComparison.Ordinal) &&
                !fullTypeName.Contains("Test", StringComparison.Ordinal) &&
                !fullTypeName.Contains("DevTools", StringComparison.Ordinal);

        if (tier == 4) // System.Private.CoreLib
            return s_hotCoreLibTypes.Contains(fullTypeName);

        // Tier 5: User game assemblies — skip obvious cold editor/importer/migration/builder/static-data helpers.
        if (fullTypeName.Contains("Importer", StringComparison.Ordinal) ||
            fullTypeName.Contains("Converter", StringComparison.Ordinal) ||
            fullTypeName.Contains("Migration", StringComparison.Ordinal) ||
            fullTypeName.Contains("Editor", StringComparison.Ordinal) ||
            fullTypeName.Contains("Capture", StringComparison.Ordinal))
        {
            return false;
        }

        return true;
    }

    private static int GetTierWeight(int tier) => tier switch
    {
        0 => 10, // Vector math (swizzles filtered out -> ~770 methods)
        1 => 42, // XEngine.Runtime core rendering, WebGL2, transforms, scene, UI (~3,600 methods)
        2 => 3,  // Image decoding, when present
        3 => 28, // Paper, Quill, Spine, XGUI, 2D, PostProcessing, InputSystem
        4 => 3,  // System.Private.CoreLib (math, buffers and ordinal comparisons)
        _ => 17, // User gameplay assemblies
    };

    private static bool IsColdOrRedundantMethod(int tier, string fullTypeName, string methodName)
    {
        // Rendering resolves shader names through ordinal dictionaries and
        // string switches. Limit CoreLib additions to comparisons and hashing.
        // Formatting and culture-aware helpers would crowd out game code.
        if (tier == 4)
        {
            if (fullTypeName == "System.String")
                return methodName is not ("op_Equality" or "op_Inequality" or "Equals" or "EqualsHelper"
                    or "GetHashCode" or "GetNonRandomizedHashCode" or "EndsWith" or "get_Length" or "get_Chars");
            if (fullTypeName == "System.SpanHelpers") return methodName != "SequenceEqual";
            if (fullTypeName == "System.Marvin") return methodName is not ("ComputeHash32" or "Block" or "get_DefaultSeed");
            if (fullTypeName.Contains("Comparer", StringComparison.Ordinal))
                return methodName is not ("Equals" or "GetHashCode");
        }

        // Skip static constructors (.cctor) and diagnostic string formatting.
        if (methodName == ".cctor" ||
            methodName == "ToString" ||
            methodName == "GetHashCode" ||
            methodName.StartsWith("Debug", StringComparison.Ordinal) ||
            methodName.StartsWith("Dump", StringComparison.Ordinal))
        {
            return true;
        }

        // Vector types (Float4/Int4/Float3/Int3/Float2/Int2) generate ~2,400 HLSL swizzle
        // property accessors (get_WZYX, set_ZYX, etc.). Keep only .XY and .XYZ getters.
        if (tier == 0 &&
            (methodName.StartsWith("get_", StringComparison.Ordinal) ||
             methodName.StartsWith("set_", StringComparison.Ordinal)) &&
            (fullTypeName.EndsWith(".Float2", StringComparison.Ordinal) ||
             fullTypeName.EndsWith(".Float3", StringComparison.Ordinal) ||
             fullTypeName.EndsWith(".Float4", StringComparison.Ordinal) ||
             fullTypeName.EndsWith(".Int2", StringComparison.Ordinal) ||
             fullTypeName.EndsWith(".Int3", StringComparison.Ordinal) ||
             fullTypeName.EndsWith(".Int4", StringComparison.Ordinal)))
        {
            ReadOnlySpan<char> suffix = methodName.AsSpan(4);
            if (suffix.Length >= 2 && suffix.Length <= 4 && IsSwizzleAxisSpan(suffix))
            {
                bool keepCommon = methodName.StartsWith("get_", StringComparison.Ordinal) &&
                    (suffix.Equals("XY", StringComparison.OrdinalIgnoreCase) ||
                     suffix.Equals("XYZ", StringComparison.OrdinalIgnoreCase));
                if (!keepCommon)
                    return true;
            }
        }

        return false;
    }

    private static bool IsSwizzleAxisSpan(ReadOnlySpan<char> span)
    {
        for (int i = 0; i < span.Length; i++)
        {
            char c = char.ToLowerInvariant(span[i]);
            if (c is not ('x' or 'y' or 'z' or 'w' or 'r' or 'g' or 'b' or 'a'))
                return false;
        }
        return true;
    }

    private static bool IsNestedUnderSet(string fullTypeName, HashSet<string> roots)
    {
        int slash = fullTypeName.IndexOf('/');
        return slash > 0 && roots.Contains(fullTypeName[..slash]);
    }

    private static void ExtractFromAssembly(
        string dllPath,
        string fallbackName,
        int tier,
        int budget,
        List<ImageEntry> images,
        List<TypeEntry> types,
        List<MethodEntry> methods,
        ref int nextId)
    {
        try
        {
            using FileStream fs = File.OpenRead(dllPath);
            using var pe = new PEReader(fs);
            if (!pe.HasMetadata)
                return;

            MetadataReader reader = pe.GetMetadataReader();
            string asmName = reader.IsAssembly
                ? reader.GetString(reader.GetAssemblyDefinition().Name)
                : fallbackName;
            if (string.IsNullOrEmpty(asmName))
                asmName = fallbackName;

            var sigProvider = new MonoSignatureTypeProvider();
            var matchedTypes = new List<(string FullName, List<(string Name, int ParamCount, string Sig)> Methods)>();

            foreach (TypeDefinitionHandle typeHandle in reader.TypeDefinitions)
            {
                TypeDefinition td = reader.GetTypeDefinition(typeHandle);
                if (td.GetGenericParameters().Count > 0)
                    continue;
                if ((td.Attributes & TypeAttributes.Interface) != 0)
                    continue;

                string fullName = FormatTypeDefinitionName(reader, td);
                if (!ShouldIncludeType(asmName, tier, fullName))
                    continue;

                var typeMethods = new List<(string Name, int ParamCount, string Sig)>();
                foreach (MethodDefinitionHandle mh in td.GetMethods())
                {
                    MethodDefinition md = reader.GetMethodDefinition(mh);
                    if (md.GetGenericParameters().Count > 0)
                        continue;
                    if ((md.Attributes & (MethodAttributes.Abstract | MethodAttributes.PinvokeImpl)) != 0)
                        continue;
                    if (md.RelativeVirtualAddress == 0)
                        continue;

                    string methodName = reader.GetString(md.Name);
                    if (string.IsNullOrEmpty(methodName) || methodName[0] == '<')
                        continue;
                    if (IsColdOrRedundantMethod(tier, fullName, methodName))
                        continue;

                    try
                    {
                        MethodSignature<string> decoded = md.DecodeSignature(sigProvider, genericContext: null);
                        if (ContainsUnsupportedSignatureToken(decoded.ReturnType))
                            continue;
                        bool ok = true;
                        for (int p = 0; p < decoded.ParameterTypes.Length; p++)
                        {
                            if (ContainsUnsupportedSignatureToken(decoded.ParameterTypes[p]))
                            {
                                ok = false;
                                break;
                            }
                        }
                        if (!ok)
                            continue;

                        string sig = decoded.ReturnType + "(" + string.Join(",", decoded.ParameterTypes) + ")";
                        typeMethods.Add((methodName, decoded.ParameterTypes.Length, sig));
                    }
                    catch
                    {
                        // Skip methods with exotic/unresolvable signatures safely.
                    }
                }

                if (typeMethods.Count > 0)
                {
                    typeMethods.Sort(static (a, b) =>
                    {
                        int c = StringComparer.Ordinal.Compare(a.Name, b.Name);
                        return c != 0 ? c : StringComparer.Ordinal.Compare(a.Sig, b.Sig);
                    });
                    matchedTypes.Add((fullName, typeMethods));
                }
            }

            if (matchedTypes.Count == 0)
                return;

            // Sort core per-frame engine types ahead of secondary types so tight budgets never
            // starve Transform / SceneComponentRegistry / OpenGLCommandExecutor alphabetically.
            matchedTypes.Sort(static (a, b) =>
            {
                int pa = GetTypePriority(a.FullName);
                int pb = GetTypePriority(b.FullName);
                return pa != pb ? pa.CompareTo(pb) : StringComparer.Ordinal.Compare(a.FullName, b.FullName);
            });

            int imageId = nextId++;
            // MVID is ignored by mono-aot-cross during profile matching (zero GUID keeps output deterministic across rebuilds).
            images.Add(new ImageEntry(imageId, asmName, "00000000-0000-0000-0000-000000000000"));

            for (int ti = 0; ti < matchedTypes.Count && methods.Count < budget; ti++)
            {
                var (fullName, typeMethods) = matchedTypes[ti];
                int typeId = nextId++;
                types.Add(new TypeEntry(typeId, imageId, fullName));

                for (int mi = 0; mi < typeMethods.Count && methods.Count < budget; mi++)
                {
                    var (mName, paramCount, sig) = typeMethods[mi];
                    int methodId = nextId++;
                    methods.Add(new MethodEntry(methodId, typeId, paramCount, mName, sig));
                }
            }
        }
        catch
        {
            // Never fail a build if a candidate assembly cannot be inspected.
        }
    }

    private static int GetTypePriority(string fullName)
    {
        // In the Vector assembly, broad utility types (especially Maths)
        // sort ahead of Quaternion by name. Keep projection transforms in
        // the compiled set even under a capped per-assembly method quota.
        if (fullName is "XEngine.Vector.Quaternion" or "XEngine.Vector.Float3"
            or "XEngine.Vector.Float4" or "XEngine.Vector.Float4x4"
            or "XEngine.Vector.Transform" or "XEngine.Vector.RectTransform"
            or "XEngine.Runtime.Game" or "XEngine.Runtime.Resources.Scene"
            or "XEngine.Runtime.SceneComponentRegistry"
            or "XEngine.Runtime.Backends.OpenGL.OpenGLCommandExecutor"
            or "XEngine.Runtime.Backends.OpenGL.OpenGLPropertyApply"
            or "XEngine.Runtime.Backends.WebGL2.WebGL2GraphicsDevice"
            or "XEngine.Runtime.Rendering.StandardRenderPipeline"
            or "XEngine.Runtime.Rendering.RenderPipeline"
            or "XEngine.Runtime.CommandBuffer"
            or "XEngine.Runtime.MeshRenderer" or "XEngine.Runtime.SpriteRenderer"
            or "XEngine.Runtime.MeshRenderable" or "XEngine.Runtime.InstancedMeshRenderable"
            or "XEngine.Runtime.GameCanvas" or "XEngine.Runtime.GUI.PaperRenderer"
            or "XEngine.Runtime.UI.UIRenderTree"
            or "XEngine.Runtime.Rendering.SpriteBatchCollector"
            or "XEngine.Runtime.Rendering.SpriteRendererRegistry")
        {
            return 0;
        }
        return 1;
    }

    private static bool ContainsUnsupportedSignatureToken(string typeName) =>
        string.IsNullOrEmpty(typeName) || typeName.IndexOf('!') >= 0 || typeName.IndexOf('?') >= 0;

    private static string FormatTypeDefinitionName(MetadataReader reader, TypeDefinition td)
    {
        string name = reader.GetString(td.Name);
        if (td.IsNested)
        {
            TypeDefinitionHandle declaringHandle = td.GetDeclaringType();
            if (!declaringHandle.IsNil)
                return FormatTypeDefinitionName(reader, reader.GetTypeDefinition(declaringHandle)) + "/" + name;
        }
        string ns = reader.GetString(td.Namespace);
        return string.IsNullOrEmpty(ns) ? name : ns + "." + name;
    }

    private static void WriteProfileBinary(
        string path,
        List<ImageEntry> images,
        List<TypeEntry> types,
        List<MethodEntry> methods)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        using var ms = new MemoryStream(65536);
        using (var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            // Header: "AOTPROFILE" (10 bytes) + uint16 minor (0) + uint16 major (1)
            bw.Write("AOTPROFILE"u8);
            bw.Write((ushort)0);
            bw.Write((ushort)1);

            for (int i = 0; i < images.Count; i++)
            {
                ImageEntry img = images[i];
                bw.Write(RecordImage);
                bw.Write(img.Id);
                WriteUtf8String(bw, img.Name);
                WriteUtf8String(bw, img.Mvid);
            }

            for (int i = 0; i < types.Count; i++)
            {
                TypeEntry t = types[i];
                bw.Write(RecordType);
                bw.Write(t.Id);
                bw.Write(MonoTypeClass);
                bw.Write(t.ImageId);
                bw.Write(-1); // ginst_id
                // Mono's aot-compiler.c parses AOTPROFILE type names with strrchr(name, '.') and
                // asserts the dot is non-null. Global-namespace types (empty namespace) must be
                // prefixed with '.' (e.g. ".UISprite") so namespace="" and name="UISprite".
                string monoTypeName = t.FullName.IndexOf('.') >= 0 ? t.FullName : "." + t.FullName;
                WriteUtf8String(bw, monoTypeName);
            }

            for (int i = 0; i < methods.Count; i++)
            {
                MethodEntry m = methods[i];
                bw.Write(RecordMethod);
                bw.Write(m.Id);
                bw.Write(m.TypeId);
                bw.Write(-1); // ginst_id
                bw.Write(m.ParamCount);
                WriteUtf8String(bw, m.Name);
                WriteUtf8String(bw, m.Signature);
            }

            // EOF record
            bw.Write(RecordNone);
            bw.Write(0);
        }

        File.WriteAllBytes(path, ms.ToArray());
    }

    private static void WriteUtf8String(BinaryWriter bw, string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        bw.Write(bytes.Length);
        bw.Write(bytes);
    }

    private readonly record struct ImageEntry(int Id, string Name, string Mvid);
    private readonly record struct TypeEntry(int Id, int ImageId, string FullName);
    private readonly record struct MethodEntry(int Id, int TypeId, int ParamCount, string Name, string Signature);

    /// <summary>Decodes ECMA-335 method signatures into Mono's AOT profile signature syntax.</summary>
    private sealed class MonoSignatureTypeProvider : ISignatureTypeProvider<string, object?>
    {
        public string GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode switch
        {
            PrimitiveTypeCode.Void => "void",
            PrimitiveTypeCode.Boolean => "bool",
            PrimitiveTypeCode.Char => "char",
            PrimitiveTypeCode.SByte => "sbyte",
            PrimitiveTypeCode.Byte => "byte",
            PrimitiveTypeCode.Int16 => "int16",
            PrimitiveTypeCode.UInt16 => "uint16",
            PrimitiveTypeCode.Int32 => "int",
            PrimitiveTypeCode.UInt32 => "uint",
            PrimitiveTypeCode.Int64 => "long",
            PrimitiveTypeCode.UInt64 => "ulong",
            PrimitiveTypeCode.IntPtr => "intptr",
            PrimitiveTypeCode.UIntPtr => "uintptr",
            PrimitiveTypeCode.Single => "single",
            PrimitiveTypeCode.Double => "double",
            PrimitiveTypeCode.String => "string",
            PrimitiveTypeCode.Object => "object",
            _ => "?",
        };

        public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) =>
            FormatTypeDefinitionName(reader, reader.GetTypeDefinition(handle));

        public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
        {
            TypeReference tr = reader.GetTypeReference(handle);
            string name = reader.GetString(tr.Name);
            if (tr.ResolutionScope.Kind == HandleKind.TypeReference)
                return GetTypeFromReference(reader, (TypeReferenceHandle)tr.ResolutionScope, rawTypeKind) + "/" + name;
            string ns = reader.GetString(tr.Namespace);
            return string.IsNullOrEmpty(ns) ? name : ns + "." + name;
        }

        public string GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind) =>
            reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);

        public string GetSZArrayType(string elementType) => elementType + "[]";
        public string GetArrayType(string elementType, ArrayShape shape) =>
            shape.Rank <= 1 ? elementType + "[]" : elementType + "[" + new string(',', shape.Rank - 1) + "]";
        public string GetByReferenceType(string elementType) => elementType + "&";
        public string GetPointerType(string elementType) => elementType + "*";
        public string GetPinnedType(string elementType) => elementType;
        public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired)
        {
            // Dropping the modifier silently misses virtual 'in' methods
            // and init-only setters. Mono places it before the byref suffix.
            string annotation = (isRequired ? " modreq(" : " modopt(") + modifier + ")";
            return unmodifiedType.EndsWith('&')
                ? unmodifiedType[..^1] + annotation + "&"
                : unmodifiedType + annotation;
        }
        // Mono matches the profile by exact signature text. Generic type
        // arguments use ", " even though method parameters use ",". A missing
        // space silently leaves e.g. dictionary and tuple methods interpreted.
        public string GetGenericInstantiation(string genericType, ImmutableArray<string> typeArguments) =>
            genericType + "<" + string.Join(", ", typeArguments) + ">";
        public string GetGenericTypeParameter(object? genericContext, int index) => "!" + index;
        public string GetGenericMethodParameter(object? genericContext, int index) => "!!" + index;
        public string GetFunctionPointerType(MethodSignature<string> signature) => "?";
    }
}
