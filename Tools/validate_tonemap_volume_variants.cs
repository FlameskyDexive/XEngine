#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_tonemap_volume_variants.cs
// Exercise the real shader manifest and render texture pool without a graphics device.
using XEngine.Editor.Build;
using XEngine.Editor.Projects;
using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;

static void Check(bool condition, string scenario)
{
    if (!condition) throw new InvalidOperationException(scenario);
}

using var scene = StandardProjectTemplate.CreateEmptyScene(Guid.Empty);
var camera = scene.FindObjectsOfType<Camera>()[0]!;
var volume = scene.FindObjectsOfType<Volume>()[0]!;
using var profile = new VolumeProfile();
volume.Profile = new AssetRef<VolumeProfile>(profile);
var tonemap = profile.GetOrAdd<TonemapVolumeComponent>();
var shader = Shader.LoadDefault(DefaultShader.Tonemapper);

HashSet<string> CollectedKeys()
{
    var usages = new List<VulkanPipelineShaderVariantUsage>();
    VulkanShaderVariantCollector.CollectScenePipelineUsages(scene, StandardProjectTemplate.SampleScenePath, usages);
    var requests = new List<VulkanShaderVariantUsage>();
    foreach (var usage in usages)
        if (usage.Shader == DefaultShader.Tonemapper)
            requests.Add(new(usage.Source, usage.Keywords));

    var root = new VulkanShaderVariantRoot(BuiltInAssets.GuidFor(DefaultShader.Tonemapper), shader, requests);
    var keys = new HashSet<string>(StringComparer.Ordinal);
    foreach (var descriptor in VulkanShaderVariantCollector.Collect([root]).Descriptors)
        keys.Add(descriptor.CanonicalKeywordSet);
    return keys;
}

Check(camera.Effects.Count == 0, "Expected the template camera to have no explicit effects.");
tonemap.OverrideType = true;
Check(CollectedKeys().Contains("TONEMAP_AGX;"), "Missing default volume tonemapper.");
tonemap.Type = (int)TonemapperType.ACES;
Check(CollectedKeys().Contains("TONEMAP_ACES;"), "Missing ACES volume override.");
tonemap.Active = false;
Check(!CollectedKeys().Contains("TONEMAP_ACES;"), "Inactive component contributed a variant.");
tonemap.Active = true;
tonemap.OverrideType = false;
tonemap.OverrideContrast = true;
Check(CollectedKeys().Contains("TONEMAP_AGX;"), "Contrast-only override must use the effect default.");
tonemap.OverrideContrast = false;
Check(!CollectedKeys().Contains("TONEMAP_AGX;"), "Empty profile contributed a variant.");

volume.IsGlobal = false;
tonemap.OverrideType = true;
camera.Effects.Add(new TonemapperEffect { Type = TonemapperType.ReinhardLuma });
var keys = CollectedKeys();
Check(keys.Contains("TONEMAP_ACES;") && keys.Contains("TONEMAP_REINHARD_LUMA;"),
    "Local volume and camera variants must both survive.");
tonemap.Type = (int)TonemapperType.None;
Check(CollectedKeys().Contains("TONEMAP_NONE;"), "Missing volume variant for None.");
tonemap.Active = false;
camera.Effects.Add(new TonemapperEffect { Type = TonemapperType.None });
Check(CollectedKeys().Contains("TONEMAP_NONE;"), "Missing camera variant for None.");

// A wrong render stage forces ReplaceSceneColor to reject the new target after
// allocation. The original target must survive and the failed one must be pooled.
static RenderTexture Rent() => RenderTexture.GetTemporaryRT(64, 64, false, [TextureImageFormat.Color4b]);
var effect = new TonemapperEffect();
try
{
    using var source = new RenderTexture(64, 64, false, [TextureImageFormat.Short4]);
    using var context = new RenderContext
    {
        SceneColor = source, Width = 64, Height = 64, CurrentStage = RenderStage.AfterOpaques
    };
    var before = Rent();
    RenderTexture.ReleaseTemporaryRT(before);
    try
    {
        effect.OnRenderEffect(context);
        throw new InvalidDataException("Accepted tonemapping outside post-processing.");
    }
    catch (InvalidOperationException ex) when (ex.Message.Contains(nameof(RenderContext.ReplaceSceneColor))) { }
    var after = Rent();
    Check(ReferenceEquals(before, after) && ReferenceEquals(source, context.SceneColor),
        "A failed render leaked its target or replaced the source.");
    RenderTexture.ReleaseTemporaryRT(after);

    context.CurrentStage = RenderStage.PostProcess;
    effect.OnRenderEffect(context);
    var next = Rent();
    Check(!ReferenceEquals(context.SceneColor, source) && !ReferenceEquals(context.SceneColor, next),
        "A successful render must transfer ownership to the context.");
    RenderTexture.ReleaseTemporaryRT(next);
    RenderTexture.ReleaseTemporaryRT(context.SceneColor);
}
finally
{
    effect.OnDisable();
    RenderTexture.DisposeTemporaryPool();
}

Console.WriteLine("Volume and camera tonemapping variants and render target ownership passed.");
