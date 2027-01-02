// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;

using ImageMagick;

using XEngine.Editor.Build.Web;
using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Scripting;
using XEngine.Editor.Projects.Settings;
using XEngine.Runtime.Capture;
using XEngine.Runtime.RHI;

namespace XEngine.Editor.Build;

/// <summary>Controls whether native FFmpeg video codecs and bindings are packaged into a Player.</summary>
public enum VideoCodecPackagingMode
{
    /// <summary>Ship video codecs only when the build includes VideoClip assets, VideoPlayer components, or script references.</summary>
    Auto = 0,
    /// <summary>Always package native video codecs (use when playing remotely downloaded videos without static references).</summary>
    Always = 1,
    /// <summary>Never package native video codecs.</summary>
    Never = 2,
}

/// <summary>Target desktop graphics backends compiled and packaged into a Desktop Player.</summary>
[Flags]
public enum DesktopGraphicsBackends
{
    /// <summary>Platform default single primary backend (Windows/Linux: Vulkan; macOS: Metal with Vulkan fallback).</summary>
    Auto = 0,
    Vulkan = 1 << 0,
    Direct3D12 = 1 << 1,
    Metal = 1 << 2,
    OpenGL = 1 << 3,
    WebGPU = 1 << 4,
    Direct3D11 = 1 << 5,
}

/// <summary>
/// Inspects collected build assets and user script assemblies to determine which optional heavy
/// runtime subsystems (FFmpeg video codecs, extra graphics backends) are required by a Player.
/// </summary>
internal static class BuildFeatureDetector
{
    private static readonly string[] s_videoExtensions = [".mp4", ".mov", ".m4v", ".webm", ".mkv"];
    private static readonly string[] s_audioExtensions = [".mp3", ".wav", ".ogg", ".m4a", ".flac", ".aac"];
    private static readonly string[] s_mesh3DExtensions = [".fbx", ".gltf", ".glb", ".obj", ".mesh", ".dae"];
    private static readonly byte[] s_videoPlayerMarker = Encoding.UTF8.GetBytes("VideoPlayer");
    private static readonly byte[] s_videoClipMarker = Encoding.UTF8.GetBytes("VideoClip");
    private static readonly byte[] s_videoImageBindingMarker = Encoding.UTF8.GetBytes("VideoImageBinding");

    private static readonly byte[][] s_markers3D =
    [
        Encoding.UTF8.GetBytes("MeshRenderer"),
        Encoding.UTF8.GetBytes("SkinnedMeshRenderer"),
        Encoding.UTF8.GetBytes("MeshFilter"),
        Encoding.UTF8.GetBytes("DirectionalLight"),
        Encoding.UTF8.GetBytes("PointLight"),
        Encoding.UTF8.GetBytes("SpotLight"),
    ];

    private static readonly byte[][] s_markers2D =
    [
        Encoding.UTF8.GetBytes("SpriteRenderer"),
        Encoding.UTF8.GetBytes("Light2D"),
        Encoding.UTF8.GetBytes("Tilemap"),
    ];

    private static readonly byte[][] s_markersPhysics3D =
    [
        Encoding.UTF8.GetBytes("Rigidbody"),
        Encoding.UTF8.GetBytes("BoxCollider"),
        Encoding.UTF8.GetBytes("SphereCollider"),
        Encoding.UTF8.GetBytes("CapsuleCollider"),
        Encoding.UTF8.GetBytes("MeshCollider"),
        Encoding.UTF8.GetBytes("CharacterController"),
    ];

    private static readonly byte[][] s_markersPhysics2D =
    [
        Encoding.UTF8.GetBytes("Rigidbody2D"),
        Encoding.UTF8.GetBytes("BoxCollider2D"),
        Encoding.UTF8.GetBytes("CircleCollider2D"),
        Encoding.UTF8.GetBytes("PolygonCollider2D"),
        Encoding.UTF8.GetBytes("PhysicsMaterial2D"),
    ];

    private static readonly byte[][] s_markersNavigation =
    [
        Encoding.UTF8.GetBytes("NavMeshAgent"),
        Encoding.UTF8.GetBytes("NavMeshSurface"),
        Encoding.UTF8.GetBytes("NavMeshObstacle"),
    ];

    private static readonly byte[][] s_markersAudio =
    [
        Encoding.UTF8.GetBytes("AudioSource"),
        Encoding.UTF8.GetBytes("AudioListener"),
        Encoding.UTF8.GetBytes("AudioClip"),
    ];

    private static readonly byte[][] s_markersPostProcessing =
    [
        Encoding.UTF8.GetBytes("VolumeProfile"),
        Encoding.UTF8.GetBytes("TonemapVolumeComponent"),
        Encoding.UTF8.GetBytes("BloomVolumeComponent"),
        Encoding.UTF8.GetBytes("PostProcess"),
    ];

    private static readonly byte[][] s_markersTerrain =
    [
        Encoding.UTF8.GetBytes("Terrain"),
        Encoding.UTF8.GetBytes("TerrainData"),
        Encoding.UTF8.GetBytes("TerrainCollider"),
    ];

    private static readonly byte[][] s_markersTimeline =
    [
        Encoding.UTF8.GetBytes("PlayableDirector"),
        Encoding.UTF8.GetBytes("TimelineAsset"),
    ];

    internal static bool ShouldIncludeVideoCodecs(
        VideoCodecPackagingMode mode,
        IReadOnlyCollection<Guid> collectedAssets,
        Project project,
        IReadOnlyList<ScriptCompiler.BuildAssembly>? buildAssemblies = null)
    {
        if (mode == VideoCodecPackagingMode.Always)
            return true;
        if (mode == VideoCodecPackagingMode.Never)
            return false;

        EditorAssetBackend? db = EditorAssetBackend.Instance;
        if (db != null)
        {
            foreach (Guid guid in collectedAssets)
            {
                AssetEntry? entry = db.GetEntry(guid);
                if (entry == null)
                    continue;

                if (IsVideoAssetEntry(entry))
                    return true;

                // Scene / Prefab binary caches embed component type names (e.g. VideoPlayer, VideoClip).
                string ext = Path.GetExtension(entry.Path);
                if (ext.Equals(".scene", StringComparison.OrdinalIgnoreCase) ||
                    ext.Equals(".prefab", StringComparison.OrdinalIgnoreCase))
                {
                    string cachePath = Path.Combine(project.CachePath, $"{guid}.asset");
                    if (FileContainsVideoMarker(cachePath))
                        return true;
                }
            }
        }

        if (buildAssemblies != null)
        {
            for (int i = 0; i < buildAssemblies.Count; i++)
            {
                // Built-in engine packages (such as XEngine.XGUI.Runtime containing VideoImageBinding)
                // reference VideoPlayer as optional UI glue; only treat them as video users when an
                // actual scene/prefab instantiates their component (caught above), not merely because
                // the UI package is installed.
                if (IsBuiltInEnginePackageAssembly(buildAssemblies[i].Name))
                    continue;
                if (AssemblyReferencesVideo(buildAssemblies[i].DllPath))
                    return true;
            }
        }

        return false;
    }

    internal static bool IsBuiltInEnginePackageAssembly(string? assemblyName) =>
        !string.IsNullOrWhiteSpace(assemblyName) &&
        assemblyName.StartsWith("XEngine.", StringComparison.OrdinalIgnoreCase);

    internal static DesktopGraphicsBackends FilterDesktopBackends(DesktopGraphicsBackends backends, BuildTarget platform)
    {
        if (platform != BuildTarget.Windows)
            backends &= ~(DesktopGraphicsBackends.Direct3D12 | DesktopGraphicsBackends.Direct3D11 | DesktopGraphicsBackends.WebGPU);
        if (platform != BuildTarget.MacOS)
            backends &= ~DesktopGraphicsBackends.Metal;
        return backends;
    }

    internal static DesktopGraphicsBackends ResolveDesktopBackends(
        DesktopBuildProfile profile,
        bool hasMetalCompiler)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var explicitSelection = FilterDesktopBackends(profile.GraphicsBackends, profile.Platform);
        if (!hasMetalCompiler)
            explicitSelection &= ~DesktopGraphicsBackends.Metal;
        if (explicitSelection != DesktopGraphicsBackends.Auto)
            return explicitSelection;

        return profile.Platform switch
        {
            BuildTarget.MacOS => hasMetalCompiler ? DesktopGraphicsBackends.Metal : DesktopGraphicsBackends.Vulkan,
            BuildTarget.Linux => DesktopGraphicsBackends.Vulkan,
            _ => DesktopGraphicsBackends.Vulkan,
        };
    }

    internal static GraphicsBackend ResolvePrimaryDesktopBackend(DesktopGraphicsBackends backends, BuildTarget platform)
    {
        GraphicsBackend[] order = ResolveDesktopBackendFallbackOrder(backends, platform);
        return order.Length > 0 ? order[0] : GraphicsBackend.Vulkan;
    }

    internal static GraphicsBackend[] ResolveDesktopBackendFallbackOrder(DesktopGraphicsBackends backends, BuildTarget platform)
    {
        var list = new List<GraphicsBackend>(4);
        if (platform == BuildTarget.MacOS && backends.HasFlag(DesktopGraphicsBackends.Metal))
            list.Add(GraphicsBackend.Metal);
        if (platform == BuildTarget.Windows && backends.HasFlag(DesktopGraphicsBackends.WebGPU))
            list.Add(GraphicsBackend.WebGPU);
        if (backends.HasFlag(DesktopGraphicsBackends.Vulkan))
            list.Add(GraphicsBackend.Vulkan);
        if (platform == BuildTarget.Windows && backends.HasFlag(DesktopGraphicsBackends.Direct3D12))
            list.Add(GraphicsBackend.Direct3D12);
        if (platform == BuildTarget.Windows && backends.HasFlag(DesktopGraphicsBackends.Direct3D11))
            list.Add(GraphicsBackend.Direct3D11);
        if (backends.HasFlag(DesktopGraphicsBackends.OpenGL))
            list.Add(GraphicsBackend.OpenGL);
        if (list.Count == 0)
            list.Add(GraphicsBackend.Vulkan);
        return list.ToArray();
    }

    internal static bool IsVideoNativeLibrary(string fileName)
    {
        if (string.IsNullOrEmpty(fileName))
            return false;
        return fileName.StartsWith("avcodec", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith("avformat", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith("avfilter", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith("avutil", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith("swscale", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith("swresample", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith("libavcodec", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith("libavformat", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith("libavfilter", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith("libavutil", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith("libswscale", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith("libswresample", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith("FFmpeg-", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsWebGpuNativeLibrary(string fileName) =>
        !string.IsNullOrEmpty(fileName) &&
        (fileName.StartsWith("wgpu_native", StringComparison.OrdinalIgnoreCase) ||
         fileName.StartsWith("libwgpu_native", StringComparison.OrdinalIgnoreCase));

    /// <summary>Native libraries that are editor-only or obsolete and must never enter Players.</summary>
    internal static bool IsObsoleteOrEditorOnlyNativeLibrary(string fileName) =>
        !string.IsNullOrEmpty(fileName) &&
        (fileName.StartsWith("Magick.Native-", StringComparison.OrdinalIgnoreCase) ||
         fileName.StartsWith("soft_oal", StringComparison.OrdinalIgnoreCase) ||
         fileName.Equals("OpenAL32.dll", StringComparison.OrdinalIgnoreCase) ||
         fileName.StartsWith("libopenal", StringComparison.OrdinalIgnoreCase));

    private static bool IsVideoAssetEntry(AssetEntry entry)
    {
        if (string.Equals(entry.ImporterType, "VideoImporter", StringComparison.OrdinalIgnoreCase) ||
            (entry.MainAssetTypeName?.Contains("VideoClip", StringComparison.OrdinalIgnoreCase) ?? false))
        {
            return true;
        }

        string ext = Path.GetExtension(entry.Path);
        for (int i = 0; i < s_videoExtensions.Length; i++)
        {
            if (ext.Equals(s_videoExtensions[i], StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool FileContainsVideoMarker(string path)
    {
        if (!File.Exists(path))
            return false;
        try
        {
            ReadOnlySpan<byte> bytes = File.ReadAllBytes(path);
            return bytes.IndexOf(s_videoPlayerMarker) >= 0 ||
                bytes.IndexOf(s_videoClipMarker) >= 0 ||
                bytes.IndexOf(s_videoImageBindingMarker) >= 0;
        }
        catch
        {
            return false;
        }
    }

    private static bool AssemblyReferencesVideo(string dllPath)
    {
        if (string.IsNullOrWhiteSpace(dllPath) || !File.Exists(dllPath))
            return false;
        try
        {
            using FileStream stream = File.OpenRead(dllPath);
            using var pe = new PEReader(stream);
            if (!pe.HasMetadata)
                return false;
            MetadataReader reader = pe.GetMetadataReader();
            foreach (TypeReferenceHandle handle in reader.TypeReferences)
            {
                TypeReference typeRef = reader.GetTypeReference(handle);
                string ns = reader.GetString(typeRef.Namespace);
                if (ns.Equals("XEngine.Runtime.Video", StringComparison.Ordinal) ||
                    ns.StartsWith("FFmpeg.AutoGen", StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    internal static WebResolvedFeatureManifest DetectWebFeatures(
        WebFeatureStripOptions? options,
        IReadOnlyCollection<Guid>? collectedAssets,
        Project? project,
        IReadOnlyList<WebManagedAssemblyInput>? userAssemblies,
        bool platformAllowsWebGpu)
    {
        WebFeatureStripOptions cfg = options ?? new WebFeatureStripOptions();
        if (cfg.Mode == WebFeatureStripMode.Disabled)
            return WebResolvedFeatureManifest.AllEnabled(allowWebGpu: platformAllowsWebGpu, mode: WebFeatureStripMode.Disabled, source: "disabled");

        if (cfg.Mode == WebFeatureStripMode.Manual)
            return WebResolvedFeatureManifest.FromManual(cfg, platformAllowsWebGpu);

        bool hasAssets = collectedAssets is { Count: > 0 } && project != null && EditorAssetBackend.Instance != null;
        bool hasUserAssemblies = userAssemblies is { Count: > 0 };
        if (!hasAssets && !hasUserAssemblies)
        {
            // No project content scanned (e.g. export-only template build): keep all subsystems safely enabled.
            return WebResolvedFeatureManifest.AllEnabled(
                allowWebGpu: platformAllowsWebGpu && cfg.EnableWebGpu,
                mode: WebFeatureStripMode.Auto,
                source: "auto-default-no-scan");
        }

        bool use3D = false;
        bool use2D = false;
        bool usePhysics3D = false;
        bool usePhysics2D = false;
        bool useNavigation = false;
        bool useAudio = false;
        bool usePostProcessing = false;
        bool useTerrain = false;
        bool useVideo = false;
        bool useTimeline = false;

        if (hasAssets)
        {
            EditorAssetBackend db = EditorAssetBackend.Instance!;
            foreach (Guid guid in collectedAssets!)
            {
                AssetEntry? entry = db.GetEntry(guid);
                if (entry == null)
                    continue;

                string ext = Path.GetExtension(entry.Path);
                if (IsVideoAssetEntry(entry))
                    useVideo = true;
                if (HasExtension(ext, s_audioExtensions) ||
                    string.Equals(entry.MainAssetTypeName, "AudioClip", StringComparison.OrdinalIgnoreCase))
                {
                    useAudio = true;
                }
                if (HasExtension(ext, s_mesh3DExtensions) ||
                    string.Equals(entry.MainAssetTypeName, "Mesh", StringComparison.OrdinalIgnoreCase))
                {
                    use3D = true;
                }
                if (ext.Equals(".navmesh", StringComparison.OrdinalIgnoreCase))
                    useNavigation = true;
                if (ext.Equals(".volumeprofile", StringComparison.OrdinalIgnoreCase))
                    usePostProcessing = true;
                if (ext.Equals(".terrain", StringComparison.OrdinalIgnoreCase))
                    useTerrain = true;
                if (ext.Equals(".timeline", StringComparison.OrdinalIgnoreCase) || ext.Equals(".playable", StringComparison.OrdinalIgnoreCase))
                    useTimeline = true;

                if (ext.Equals(".scene", StringComparison.OrdinalIgnoreCase) ||
                    ext.Equals(".prefab", StringComparison.OrdinalIgnoreCase))
                {
                    string cachePath = Path.Combine(project!.CachePath, $"{guid}.asset");
                    if (File.Exists(cachePath))
                    {
                        try
                        {
                            ReadOnlySpan<byte> bytes = File.ReadAllBytes(cachePath);
                            if (!use3D && ContainsAnyMarker(bytes, s_markers3D)) use3D = true;
                            if (!use2D && ContainsAnyMarker(bytes, s_markers2D)) use2D = true;
                            if (!usePhysics3D && ContainsAnyMarker(bytes, s_markersPhysics3D)) usePhysics3D = true;
                            if (!usePhysics2D && ContainsAnyMarker(bytes, s_markersPhysics2D)) usePhysics2D = true;
                            if (!useNavigation && ContainsAnyMarker(bytes, s_markersNavigation)) useNavigation = true;
                            if (!useAudio && ContainsAnyMarker(bytes, s_markersAudio)) useAudio = true;
                            if (!usePostProcessing && ContainsAnyMarker(bytes, s_markersPostProcessing)) usePostProcessing = true;
                            if (!useTerrain && ContainsAnyMarker(bytes, s_markersTerrain)) useTerrain = true;
                            if (!useTimeline && ContainsAnyMarker(bytes, s_markersTimeline)) useTimeline = true;
                            if (!useVideo && (bytes.IndexOf(s_videoPlayerMarker) >= 0 || bytes.IndexOf(s_videoClipMarker) >= 0 || bytes.IndexOf(s_videoImageBindingMarker) >= 0))
                                useVideo = true;
                        }
                        catch { /* unreadable cache entry */ }
                    }
                }
            }
        }

        if (hasUserAssemblies)
        {
            for (int i = 0; i < userAssemblies!.Count; i++)
            {
                WebManagedAssemblyInput asm = userAssemblies[i];
                if (IsBuiltInEnginePackageAssembly(asm.Name))
                    continue;
                ScanAssemblyFeatureReferences(
                    asm.SourcePath,
                    ref use3D,
                    ref use2D,
                    ref usePhysics3D,
                    ref usePhysics2D,
                    ref useNavigation,
                    ref useAudio,
                    ref usePostProcessing,
                    ref useTerrain,
                    ref useVideo,
                    ref useTimeline);
            }
        }

        // Preserve at least 3D or 2D rendering if a scene exists without explicit markers.
        if (!use3D && !use2D)
        {
            use3D = cfg.Enable3D;
            use2D = cfg.Enable2D;
        }

        return new WebResolvedFeatureManifest(
            Mode: WebFeatureStripMode.Auto,
            Source: "auto-detected",
            Enable3D: use3D && cfg.Enable3D,
            Enable2D: use2D && cfg.Enable2D,
            EnablePhysics3D: usePhysics3D && cfg.EnablePhysics3D,
            EnablePhysics2D: usePhysics2D && cfg.EnablePhysics2D,
            EnableNavigation: useNavigation && cfg.EnableNavigation,
            EnableAudio: useAudio && cfg.EnableAudio,
            EnablePostProcessing: usePostProcessing && cfg.EnablePostProcessing,
            EnableTerrain: useTerrain && cfg.EnableTerrain,
            EnableVideo: useVideo && cfg.EnableVideo,
            EnableTimeline: useTimeline && cfg.EnableTimeline,
            EnableWebGpu: platformAllowsWebGpu && cfg.EnableWebGpu);
    }

    private static bool HasExtension(string ext, string[] candidates)
    {
        for (int i = 0; i < candidates.Length; i++)
        {
            if (ext.Equals(candidates[i], StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool ContainsAnyMarker(ReadOnlySpan<byte> bytes, byte[][] markers)
    {
        for (int i = 0; i < markers.Length; i++)
        {
            if (bytes.IndexOf(markers[i]) >= 0)
                return true;
        }
        return false;
    }

    private static void ScanAssemblyFeatureReferences(
        string dllPath,
        ref bool use3D,
        ref bool use2D,
        ref bool usePhysics3D,
        ref bool usePhysics2D,
        ref bool useNavigation,
        ref bool useAudio,
        ref bool usePostProcessing,
        ref bool useTerrain,
        ref bool useVideo,
        ref bool useTimeline)
    {
        if (string.IsNullOrWhiteSpace(dllPath) || !File.Exists(dllPath))
            return;
        try
        {
            using FileStream stream = File.OpenRead(dllPath);
            using var pe = new PEReader(stream);
            if (!pe.HasMetadata)
                return;
            MetadataReader reader = pe.GetMetadataReader();
            foreach (TypeReferenceHandle handle in reader.TypeReferences)
            {
                TypeReference tr = reader.GetTypeReference(handle);
                string ns = reader.GetString(tr.Namespace);
                string name = reader.GetString(tr.Name);

                if (ns.StartsWith("Jitter2", StringComparison.Ordinal) || ns.Equals("XEngine.Runtime.Physics", StringComparison.Ordinal) || name is "Rigidbody" or "BoxCollider" or "SphereCollider" or "CapsuleCollider" or "MeshCollider" or "CharacterController")
                    usePhysics3D = true;
                if (ns.Contains("Physics2D", StringComparison.Ordinal) || ns.StartsWith("Box2D", StringComparison.Ordinal) || name is "Rigidbody2D" or "BoxCollider2D" or "CircleCollider2D")
                    usePhysics2D = true;
                if (ns.StartsWith("DotRecast", StringComparison.Ordinal) || ns.Contains("Navigation", StringComparison.Ordinal) || name is "NavMeshAgent" or "NavMeshSurface")
                    useNavigation = true;
                if (ns.Contains("Audio", StringComparison.Ordinal) || name is "AudioSource" or "AudioListener" or "AudioClip")
                    useAudio = true;
                if (name is "Volume" or "VolumeProfile" or "TonemapVolumeComponent" or "BloomVolumeComponent")
                    usePostProcessing = true;
                if (ns.Contains("Terrain", StringComparison.Ordinal) || name is "Terrain" or "TerrainData")
                    useTerrain = true;
                if (ns.Equals("XEngine.Runtime.Video", StringComparison.Ordinal) || ns.StartsWith("FFmpeg.AutoGen", StringComparison.Ordinal) || name is "VideoPlayer" or "VideoClip")
                    useVideo = true;
                if (ns.Contains("Timeline", StringComparison.Ordinal) || name is "PlayableDirector" or "TimelineAsset")
                    useTimeline = true;
                if (name is "MeshRenderer" or "SkinnedMeshRenderer" or "Mesh")
                    use3D = true;
                if (name is "SpriteRenderer" or "Sprite" or "Light2D")
                    use2D = true;
            }
        }
        catch { /* ignore unreadable PE */ }
    }
}

/// <summary>
/// Produces compact, deterministic PNG launcher icons for mobile exports instead of copying the
/// uncompressed 1.39 MB high-res editor splash PNG verbatim into every APK and HAP.
/// </summary>
internal static class MobileBrandingIcon
{
    internal const int DefaultLauncherEdge = 256;
    private static byte[]? s_cachedDefaultPng;

    internal static byte[] GetDefaultLauncherPng()
    {
        if (s_cachedDefaultPng != null)
            return s_cachedDefaultPng;

        using Stream? source = typeof(MobileBrandingIcon).Assembly
            .GetManifestResourceStream("XEngine.Editor.Resources.xengine.png");
        if (source == null)
            throw new InvalidOperationException("Missing embedded XEngine launcher icon.");

        using var image = new MagickImage(source);
        image.ColorType = ColorType.TrueColorAlpha;
        byte[] rgba = image.GetPixels().ToByteArray(PixelMapping.RGBA)
            ?? throw new InvalidOperationException("Embedded launcher icon exposes no pixels.");
        byte[] resized = DesktopBranding.Resample(rgba, checked((int)image.Width), checked((int)image.Height), DefaultLauncherEdge);
        s_cachedDefaultPng = PngEncoder.Encode(resized, DefaultLauncherEdge, DefaultLauncherEdge);
        return s_cachedDefaultPng;
    }
}
