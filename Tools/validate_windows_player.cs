#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_windows_player.cs
using XEngine.Async;
using XEngine.Editor;
using XEngine.Editor.Build;
using XEngine.Editor.Importers;
using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Settings;
using XEngine.Runtime;
using XEngine.Runtime.Backends.D3D12;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;
using XEngine.Runtime.RHI.Shaders;

if (!OperatingSystem.IsWindows())
    return;

XTaskLoopHelper.Initialize(Environment.CurrentManagedThreadId);
var root = Directory.CreateTempSubdirectory("xengine-windows-player-");
EditorAssetBackend? db = null;
try
{
    string engine = Path.Combine(root.FullName, "Editor");
    CheckNative("win-x64", "glfw3.dll", false, false, false);
    CheckNative("win-x64", "glfw3.dll", true, false, true);
    CheckNative("win-arm64", "glfw3.dll", true, false, true);
    CheckNative("win-x64", "glfw3.dll", false, true, true);
    CheckNative("linux-x64", "libglfw.so.3", true, false, false);
    CheckNative("osx-arm64", "libglfw.3.dylib", false, true, true);
    Require(DesktopPackageSizeReport.Classify("glfw3.dll", "Demo.exe") == "native", "GLFW size category");

    var project = Project.Create(root.FullName, "Demo");
    project.SetActive(addToRecent: false);
    db = new EditorAssetBackend(project);
    db.Initialize();
    EditorRegistries.OnProjectOpened();

    Guid standard = BuiltInAssets.GuidFor(DefaultShader.Standard);
    var stripped = ShaderVariantStripper.FromFeatures(null);
    var empty = CollectStandard(stripped, false);
    var full = CollectStandard(ShaderVariantStripper.Unfiltered, false);
    var referenced = CollectStandard(stripped, true);
    Require(empty.Count > 0 && empty.IsProperSubsetOf(full), "Unused Standard manifest was not stripped");
    Require(empty.IsSubsetOf(referenced), "Missing primitive fallback in 3D build");
    bool skinned = false, instancedCube = false, directional = false;
    foreach (string key in referenced)
        skinned |= key.Contains("SKINNED;");
    foreach (string key in empty)
    {
        Require(!key.Contains("SKINNED;"), "Empty build includes skinning");
        instancedCube |= key.Contains("HAS_TANGENTS;") && key.Contains("HAS_NORMALS;") &&
            key.Contains("HAS_UV;") && key.Contains("GPU_INSTANCING;");
        directional |= key.Contains("DIRECTIONAL_ONLY;");
    }
    Require(skinned, "Referenced Standard lost skinning");
    Require(instancedCube, "Instanced cube layout");
    Require(directional, "Directional lighting fallback");
    Console.WriteLine($"Standard variants: empty={empty.Count}, referenced={referenced.Count}, unfiltered={full.Count}");

    ShaderCompileRequest[] requests = [D3D12InternalShaders.CubemapMip(), D3D12InternalShaders.FramebufferBlit()];
    var selections = new List<ShaderArtifactBuildSelection>();
    foreach (var request in requests)
    {
        selections.Add(ShaderImporter.CompileInternalShader(project, request));
        long writes = ShaderImporter.GetArtifactStore(project).GetStats().Writes;
        var warm = ShaderImporter.CompileInternalShader(project, request);
        Require(ShaderImporter.GetArtifactStore(project).GetStats().Writes == writes, "Device shader recompiled");
        Require(warm == selections[^1], "Unstable internal shader identity");
    }
    string content = Path.Combine(root.FullName, "Content");
    string shaders = Path.Combine(content, "Shaders");
    var package = ShaderArtifactBuildPackager.Prepare(project, [], shaders, selections: selections);
    Require(package.ArtifactCount == requests.Length, "Incomplete device shader package");
    ShaderArtifactRuntimeLibrary.Configure(AssetPackagingMode.LooseFiles, content);
    foreach (var request in requests)
    {
        var code = D3D12InternalShaders.Load(request);
        Require(code.Format == ShaderBytecodeFormat.Dxil && code.VertexBytecode.Length > 0 &&
            code.FragmentBytecode.Length > 0, request.ShaderName!);
    }
    Require(ShaderArtifactRuntimeLibrary.GetStats().LookupHits == requests.Length, "Expected offline lookups");

    ShaderArtifactRuntimeLibrary.ResetForTests();
    foreach (var shader in new[] { DefaultShader.RayTracedShadows, DefaultShader.RayTracingDenoiser })
    {
        var asset = (Shader)BuiltInAssets.Get(BuiltInAssets.GuidFor(shader))!;
        int passes = 0;
        foreach (var pass in asset.Passes)
        {
            passes++;
            var request = pass.CreateHlslCompileRequest(GraphicsBackend.Direct3D11, null, string.Empty);
            var result = new RuntimeSlangShaderCompiler().Compile(request);
            Require(result.Success && result.ComputeBytecode?.Length > 0, $"{pass.Name}: {result.ErrorMessage}");
        }
        Require(passes >= (shader == DefaultShader.RayTracingDenoiser ? 4 : 1), "Missing compute passes");
    }
    Console.WriteLine("Windows player checks passed.");

    HashSet<string> CollectStandard(ShaderVariantStripper stripper, bool referenced)
    {
        var variants = VulkanShaderVariantCollector.CollectForBuild([], contributors: [],
            traceReplay: referenced ? [new ShaderVariantTraceReplay("Default/Standard", "StandardShadow",
                "HAS_UV;", "test", true)] : null, stripper: stripper, usePrimitiveFallbacks: true);
        var keys = new HashSet<string>();
        foreach (var variant in variants.Descriptors)
            if (variant.ShaderAssetGuid == standard)
                keys.Add(variant.PassName + "/" + variant.CanonicalKeywordSet);
        return keys;
    }

    void CheckNative(string rid, string glfw, bool single, bool aot, bool adjacent)
    {
        string native = Path.Combine("runtimes", rid, "native");
        Directory.CreateDirectory(Path.Combine(engine, native));
        File.WriteAllText(Path.Combine(engine, native, glfw), rid);
        File.WriteAllText(Path.Combine(engine, native, "other.dll"), rid);
        string output = Directory.CreateDirectory(Path.Combine(root.FullName, $"{rid}-{single}-{aot}")).FullName;
        DesktopBuildPipeline.CopyEngineRuntimeNativeLibraries(engine, output, rid, nativeAot: aot, singleFile: single);
        Require(File.Exists(Path.Combine(output, glfw)) == adjacent, rid + " adjacent GLFW");
        Require(File.Exists(Path.Combine(output, native, glfw)) != adjacent, rid + " nested GLFW");
        Require(File.Exists(Path.Combine(output, native, "other.dll")), rid + " unrelated dependency");
    }
}
finally
{
    ShaderArtifactRuntimeLibrary.ResetForTests();
    db?.Dispose();
    Project.CloseCurrent();
    root.Delete(recursive: true);
}

static void Require(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}
