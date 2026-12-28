using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XEngine.Ai.Protocol;
using XEngine.Echo;
using XEngine.UnityImporter.Editor;
using ChangeProvenance = XEngine.Data.Provenance.ChangeProvenance;

namespace XEngine.Ai.Host.UnityMigration;

/// <summary>
/// Converts Unity URP / Built-in render pipeline assets, renderer data, quality shadow/AA knobs,
/// and VolumeProfile assets into native XEngine Standard Render Pipeline assets
/// (<c>.pipeline</c>, <c>.renderer</c>, <c>.volumeprofile</c>) and binds them in
/// <c>ProjectSettings/Graphics.yaml</c>.
/// </summary>
internal static class UnityPipelineConverter
{
    public static async Task<UnityPipelineConversionResult> ConvertAsync(
        string unityProjectRoot,
        ProjectDescriptor targetProject,
        ProjectSettingsService settingsService,
        string destSettingsFolder,
        ChangeProvenance provenance,
        bool dryRun,
        CancellationToken cancellationToken = default)
    {
        string root = UnityMigrationLedger.RequireUnityProjectRoot(unityProjectRoot);
        string assetsDir = Path.Combine(root, "Assets");
        Dictionary<string, string> sourceGuids = UnityMigrationLedger.IndexUnitySourceGuids(assetsDir);

        var adjustments = new List<string>();
        var rendererFeatures = new List<string>();
        var warnings = new List<string>();
        var volumePaths = new List<string>();

        // Defaults (Standard Render Pipeline)
        bool hdr = true;
        float renderScale = 1.0f;
        bool shadowsEnabled = true;
        float shadowDistance = 100f;
        int shadowAtlasSize = 2048;
        int maxCascades = 2;
        long softShadowQuality = 1; // Medium
        long antialiasing = 0; // None
        int msaaSamples = 4;
        long upscalingFilter = 0; // Auto
        long renderingPath = 0; // Forward
        long rendererKind = 0; // Standard 3D
        bool depthPriming = false;
        long lodCrossFade = 0;
        string sourcePipeline = "Built-in";

        // 1. Inspect GraphicsSettings.asset for active render pipeline asset.
        string? urpAssetGuid = ReadCustomRenderPipelineGuid(Path.Combine(root, "ProjectSettings", "GraphicsSettings.asset"));
        if (urpAssetGuid is null)
            urpAssetGuid = ReadQualityRenderPipelineGuid(Path.Combine(root, "ProjectSettings", "QualitySettings.asset"));

        if (urpAssetGuid is not null && sourceGuids.TryGetValue(urpAssetGuid, out string? urpAssetRel))
        {
            sourcePipeline = "URP";
            string urpAssetAbs = Path.Combine(assetsDir, urpAssetRel.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(urpAssetAbs) && UnityAssetSniffer.IsUnityYaml(urpAssetAbs))
            {
                UnityYamlDocument? pipeDoc = UnityYaml.ParseFile(urpAssetAbs).FirstOrDefault(d => d.ClassId == 114);
                if (pipeDoc is not null)
                {
                    UnityYamlNode r = pipeDoc.Root;
                    hdr = (r.ScalarOf("m_SupportsHDR") ?? "1") != "0";
                    renderScale = Math.Clamp(r.FloatOf("m_RenderScale", 1f), 0.1f, 2f);
                    shadowsEnabled = (r.ScalarOf("m_MainLightShadowsSupported") ?? "1") != "0";
                    shadowDistance = Math.Clamp(r.FloatOf("m_ShadowDistance", 100f), 1f, 1000f);
                    shadowAtlasSize = ClampPowerOfTwo((int)r.LongOf("m_MainLightShadowmapResolution", 2048), 512, 8192);
                    maxCascades = Math.Clamp((int)r.LongOf("m_ShadowCascadeCount", 2), 1, 4);
                    softShadowQuality = Math.Clamp(r.LongOf("m_SoftShadowQuality", 1), 0, 2);

                    int msaa = (int)r.LongOf("m_MSAA", 1);
                    if (msaa > 1)
                    {
                        antialiasing = 1; // MSAA
                        msaaSamples = msaa >= 8 ? 8 : (msaa >= 4 ? 4 : 2);
                    }
                    long up = r.LongOf("m_UpscalingFilter", 0);
                    upscalingFilter = up switch { 1 => 1, 2 => 2, 3 => 3, 4 => 4, _ => 0 };

                    adjustments.Add($"URP Asset '{urpAssetRel}': HDR={hdr}, RenderScale={renderScale}, Shadows={shadowsEnabled}, ShadowDistance={shadowDistance}, ShadowAtlasSize={shadowAtlasSize}, Cascades={maxCascades}, SoftShadow={softShadowQuality}, AA={antialiasing}(MSAA={msaaSamples}).");

                    // Resolve referenced RendererData asset.
                    string? rendererGuid = ExtractFirstRendererDataGuid(r);
                    if (rendererGuid is not null && sourceGuids.TryGetValue(rendererGuid, out string? rendererRel))
                    {
                        InspectUrpRendererData(
                            Path.Combine(assetsDir, rendererRel.Replace('/', Path.DirectorySeparatorChar)),
                            rendererRel, sourceGuids,
                            ref renderingPath, ref rendererKind, ref depthPriming, ref lodCrossFade,
                            rendererFeatures, adjustments);
                    }
                }
            }
        }
        else
        {
            // Built-in pipeline: read shadow / AA defaults from QualitySettings.asset.
            ReadBuiltInQualityDefaults(
                Path.Combine(root, "ProjectSettings", "QualitySettings.asset"),
                ref shadowsEnabled, ref shadowDistance, ref shadowAtlasSize, ref maxCascades,
                ref antialiasing, ref msaaSamples, adjustments);
        }

        // 2. Write native .renderer and .pipeline Echo assets (preserving existing .meta GUID on overwrite).
        string folderRel = UnityMigrationLedger.NormalizeRelPath(
            string.IsNullOrWhiteSpace(destSettingsFolder) ? "Assets/Settings/Pipeline" : destSettingsFolder).TrimEnd('/');
        if (!folderRel.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
            folderRel = "Assets/" + folderRel;

        string rendererRelPath = $"{folderRel}/MigratedStandardRenderer.renderer";
        string pipelineRelPath = $"{folderRel}/MigratedStandardPipeline.pipeline";
        string rendererAbs = targetProject.ResolveAssetPath(rendererRelPath);
        string pipelineAbs = targetProject.ResolveAssetPath(pipelineRelPath);

        string rendererGuidOut = AssetCreateService.ResolveGuidForWrite(rendererAbs + ".meta", preserveExisting: true);
        string pipelineGuidOut = AssetCreateService.ResolveGuidForWrite(pipelineAbs + ".meta", preserveExisting: true);

        EchoObject rendererEcho = BuildRendererEcho(
            rendererRelPath["Assets/".Length..], depthPriming, renderingPath, rendererKind, lodCrossFade);
        EchoObject pipelineEcho = BuildPipelineEcho(
            pipelineRelPath["Assets/".Length..], hdr, renderScale, shadowAtlasSize, shadowDistance,
            maxCascades, shadowsEnabled, softShadowQuality, antialiasing, msaaSamples, upscalingFilter, rendererGuidOut);

        if (!dryRun)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(rendererAbs)!);
            AssetCreateService.WriteTextAtomic(rendererAbs, rendererEcho.WriteToString());
            AssetCreateService.WriteMetaAtomic(rendererAbs + ".meta", rendererGuidOut, "ScriptableObjectImporter", 1);

            AssetCreateService.WriteTextAtomic(pipelineAbs, pipelineEcho.WriteToString());
            AssetCreateService.WriteMetaAtomic(pipelineAbs + ".meta", pipelineGuidOut, "ScriptableObjectImporter", 1);
        }

        // 3. Scan & convert Unity VolumeProfile (.asset) files into native .volumeprofile assets.
        Dictionary<string, UnityGuidMapEntry> guidMap = UnityMigrationLedger.LoadGuidMap(targetProject.ProjectRoot);
        string volumesFolderRel = "Assets/Settings/Volumes";
        foreach (string assetFile in Directory.EnumerateFiles(assetsDir, "*.asset", SearchOption.AllDirectories))
        {
            if (!UnityAssetSniffer.IsUnityYaml(assetFile)) continue;
            if (!TryConvertVolumeProfile(assetFile, out EchoObject? volEcho, out List<string> volNotes))
                continue;

            string stem = Path.GetFileNameWithoutExtension(assetFile);
            string volRel = $"{volumesFolderRel}/{stem}.volumeprofile";
            string volAbs = targetProject.ResolveAssetPath(volRel);
            string volGuid = AssetCreateService.ResolveGuidForWrite(volAbs + ".meta", preserveExisting: true);

            volEcho!["AssetPath"] = new EchoObject(volRel["Assets/".Length..]);
            volEcho["Name"] = new EchoObject(stem);

            if (!dryRun)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(volAbs)!);
                AssetCreateService.WriteTextAtomic(volAbs, volEcho.WriteToString());
                AssetCreateService.WriteMetaAtomic(volAbs + ".meta", volGuid, "ScriptableObjectImporter", 1);
            }

            string? unityVolGuid = UnityMigrationLedger.ReadUnityMetaGuid(assetFile + ".meta");
            if (unityVolGuid is not null)
            {
                string srcRel = Path.GetRelativePath(assetsDir, assetFile).Replace('\\', '/');
                guidMap[unityVolGuid] = new UnityGuidMapEntry(unityVolGuid, srcRel, volRel, volGuid, "VolumeProfile", "ScriptableObjectImporter");
            }

            volumePaths.Add(volRel);
            adjustments.Add($"VolumeProfile '{stem}': {string.Join("; ", volNotes)}");
        }

        if (!dryRun && volumePaths.Count > 0)
            UnityMigrationLedger.SaveGuidMap(targetProject.ProjectRoot, guidMap);

        // 4. Bind DefaultPipeline & shadow/AA knobs in ProjectSettings/Graphics.yaml.
        await settingsService.MutateAsync(
            targetProject.ProjectRoot, "graphics",
            defaultFactory: () =>
            {
                EchoObject c = EchoObject.NewCompound();
                c["$id"] = new EchoObject(1);
                c["$type"] = new EchoObject("XEngine.Editor.Projects.Settings.GraphicsSettings, XEngine.Editor");
                return c;
            },
            mutator: gfx =>
            {
                EchoObject dp = EchoObject.NewCompound();
                dp["AssetID"] = new EchoObject(pipelineGuidOut);
                gfx["DefaultPipeline"] = dp;
                gfx["ShadowsEnabled"] = new EchoObject(shadowsEnabled);
                gfx["ShadowDistance"] = new EchoObject(shadowDistance);
                gfx["ShadowAtlasSize"] = new EchoObject(shadowAtlasSize);
                gfx["ImageEffectsEnabled"] = new EchoObject(true);
                gfx["AntiAliasing"] = new EchoObject((int)antialiasing);
            },
            summary: $"Bound Standard Render Pipeline '{pipelineRelPath}' in ProjectSettings/Graphics.yaml.",
            provenance: provenance,
            dryRun: dryRun,
            cancellationToken: cancellationToken);

        string? reportPath = null;
        if (!dryRun)
        {
            reportPath = UnityMigrationLedger.MigrationFilePath(targetProject.ProjectRoot, UnityMigrationLedger.PipelineReportFileName);
            UnityMigrationLedger.WriteJsonAtomic(reportPath, new
            {
                sourcePipeline,
                pipelineAssetPath = pipelineRelPath,
                pipelineGuid = pipelineGuidOut,
                rendererAssetPath = rendererRelPath,
                rendererGuid = rendererGuidOut,
                volumeProfilePaths = volumePaths,
                detectedRendererFeatures = rendererFeatures,
                adjustments,
                warnings,
            });
        }

        return new UnityPipelineConversionResult(
            root, sourcePipeline, dryRun, pipelineRelPath, pipelineGuidOut,
            rendererRelPath, rendererGuidOut, volumePaths, rendererFeatures, adjustments, warnings, reportPath);
    }

    private static void InspectUrpRendererData(
        string rendererAbs, string rendererRel, Dictionary<string, string> sourceGuids,
        ref long renderingPath, ref long rendererKind, ref bool depthPriming, ref long lodCrossFade,
        List<string> rendererFeatures, List<string> adjustments)
    {
        if (!File.Exists(rendererAbs) || !UnityAssetSniffer.IsUnityYaml(rendererAbs)) return;
        List<UnityYamlDocument> docs = UnityYaml.ParseFile(rendererAbs);
        UnityYamlDocument? main = docs.FirstOrDefault(d => d.ClassId == 114);
        if (main is null) return;

        UnityYamlNode r = main.Root;
        string name = r.ScalarOf("m_Name") ?? Path.GetFileNameWithoutExtension(rendererAbs);
        if (name.Contains("2D", StringComparison.OrdinalIgnoreCase) || r["m_LightBlendStyles"] is not null)
        {
            rendererKind = 1; // Renderer2D
            adjustments.Add($"RendererData '{rendererRel}' detected as 2D Renderer -> StandardRenderData.Kind=1 (Renderer2D).");
        }
        else
        {
            long mode = r.LongOf("m_RenderingMode", 0);
            renderingPath = mode switch { 1 => 1, 2 => 2, 3 => 3, _ => 0 };
            depthPriming = r.LongOf("m_DepthPrimingMode", 0) != 0;
            lodCrossFade = r.LongOf("m_EnableLODCrossFade", 0) != 0 ? 1 : 0;
            adjustments.Add($"RendererData '{rendererRel}': RenderingPath={renderingPath}, DepthPriming={depthPriming}, LodCrossFade={lodCrossFade}.");
        }

        // Detect ScriptableRendererFeatures embedded in the same .asset YAML.
        foreach (UnityYamlDocument sub in docs.Skip(1))
        {
            if (sub.ClassId != 114) continue;
            string? featName = sub.Root.ScalarOf("m_Name");
            string? scriptGuid = sub.Root["m_Script"]?.ScalarOf("guid");
            string hint = !string.IsNullOrWhiteSpace(featName)
                ? featName!
                : (scriptGuid is not null && sourceGuids.TryGetValue(scriptGuid, out string? sp) ? Path.GetFileNameWithoutExtension(sp) : $"Feature({sub.FileId})");

            string mapping = hint.Contains("SSAO", StringComparison.OrdinalIgnoreCase) || hint.Contains("AmbientOcclusion", StringComparison.OrdinalIgnoreCase)
                ? $"{hint} -> register GTAORendererFeature on StandardRenderPipeline.Default"
                : hint.Contains("Decal", StringComparison.OrdinalIgnoreCase)
                    ? $"{hint} -> register ScreenSpaceDecalRendererFeature on StandardRenderPipeline.Default"
                    : hint.Contains("Shadow", StringComparison.OrdinalIgnoreCase)
                        ? $"{hint} -> register ScreenSpaceShadowsRendererFeature on StandardRenderPipeline.Default"
                        : $"{hint} -> review custom RendererFeature for StandardRenderPipeline.AddRendererFeature";
            rendererFeatures.Add(mapping);
        }
    }

    private static bool TryConvertVolumeProfile(string assetFile, out EchoObject? echo, out List<string> notes)
    {
        echo = null;
        notes = new List<string>();
        List<UnityYamlDocument> docs = UnityYaml.ParseFile(assetFile);
        UnityYamlDocument? profileDoc = docs.FirstOrDefault(d => d.ClassId == 114 && d.Root["components"]?.List is not null);
        if (profileDoc is null) return false;

        EchoObject componentsValues = EchoObject.NewList();
        foreach (UnityYamlDocument doc in docs)
        {
            if (doc.ClassId != 114 || ReferenceEquals(doc, profileDoc)) continue;
            string compName = doc.Root.ScalarOf("m_Name") ?? "";
            bool active = (doc.Root.ScalarOf("active") ?? "1") != "0";

            if (compName.Contains("Bloom", StringComparison.OrdinalIgnoreCase) || doc.Root["threshold"] is not null && doc.Root["scatter"] is not null)
            {
                EchoObject c = EchoObject.NewCompound();
                c["$type"] = new EchoObject("XEngine.Runtime.Rendering.BloomVolumeComponent, XEngine.Runtime");
                c["OverrideIntensity"] = new EchoObject(ReadOverrideBool(doc.Root["intensity"]));
                c["Intensity"] = new EchoObject(ReadOverrideFloat(doc.Root["intensity"], 0.5f));
                c["OverrideThreshold"] = new EchoObject(ReadOverrideBool(doc.Root["threshold"]));
                c["Threshold"] = new EchoObject(ReadOverrideFloat(doc.Root["threshold"], 0.9f));
                c["OverrideIterations"] = new EchoObject(true);
                float scatter = ReadOverrideFloat(doc.Root["scatter"], 0.7f);
                c["Iterations"] = new EchoObject(Math.Clamp((int)MathF.Round(scatter * 6f), 2, 7));
                c["Active"] = new EchoObject(active);
                componentsValues.ListAdd(c);
                notes.Add($"Bloom(intensity={ReadOverrideFloat(doc.Root["intensity"], 0.5f):0.##}, threshold={ReadOverrideFloat(doc.Root["threshold"], 0.9f):0.##})");
            }
            else if (compName.Contains("Tonemapping", StringComparison.OrdinalIgnoreCase) || doc.Root["mode"] is not null && compName.Contains("Tone", StringComparison.OrdinalIgnoreCase))
            {
                int mode = (int)ReadOverrideLong(doc.Root["mode"], 2);
                EchoObject c = EchoObject.NewCompound();
                c["$type"] = new EchoObject("XEngine.Runtime.Rendering.TonemapVolumeComponent, XEngine.Runtime");
                c["OverrideType"] = new EchoObject(ReadOverrideBool(doc.Root["mode"]));
                c["Type"] = new EchoObject(mode switch { 0 => 0, 1 => 2, _ => 3 }); // Neutral->2, ACES->3
                c["OverrideContrast"] = new EchoObject(false);
                c["Contrast"] = new EchoObject(1f);
                c["OverrideSaturation"] = new EchoObject(false);
                c["Saturation"] = new EchoObject(1f);
                c["Active"] = new EchoObject(active);
                componentsValues.ListAdd(c);
                notes.Add($"Tonemapping(mode={mode})");
            }
            else if (compName.Contains("ColorAdjustments", StringComparison.OrdinalIgnoreCase) || doc.Root["postExposure"] is not null)
            {
                EchoObject c = EchoObject.NewCompound();
                c["$type"] = new EchoObject("XEngine.Runtime.Rendering.ColorAdjustmentsVolumeComponent, XEngine.Runtime");
                c["OverrideExposure"] = new EchoObject(ReadOverrideBool(doc.Root["postExposure"]));
                c["PostExposure"] = new EchoObject(ReadOverrideFloat(doc.Root["postExposure"], 0f));
                c["OverrideContrast"] = new EchoObject(ReadOverrideBool(doc.Root["contrast"]));
                c["Contrast"] = new EchoObject(ReadOverrideFloat(doc.Root["contrast"], 0f) / 100f);
                c["OverrideSaturation"] = new EchoObject(ReadOverrideBool(doc.Root["saturation"]));
                c["Saturation"] = new EchoObject(ReadOverrideFloat(doc.Root["saturation"], 0f) / 100f);
                c["OverrideTemperature"] = new EchoObject(false);
                c["Temperature"] = new EchoObject(0f);
                c["Active"] = new EchoObject(active);
                componentsValues.ListAdd(c);
                notes.Add("ColorAdjustments");
            }
            else if (compName.Contains("Vignette", StringComparison.OrdinalIgnoreCase) || doc.Root["smoothness"] is not null && doc.Root["rounded"] is not null)
            {
                EchoObject c = EchoObject.NewCompound();
                c["$type"] = new EchoObject("XEngine.Runtime.Rendering.VignetteVolumeComponent, XEngine.Runtime");
                c["OverrideIntensity"] = new EchoObject(ReadOverrideBool(doc.Root["intensity"]));
                c["Intensity"] = new EchoObject(ReadOverrideFloat(doc.Root["intensity"], 0.2f));
                c["OverrideSmoothness"] = new EchoObject(ReadOverrideBool(doc.Root["smoothness"]));
                c["Smoothness"] = new EchoObject(ReadOverrideFloat(doc.Root["smoothness"], 0.2f));
                c["OverrideRoundness"] = new EchoObject(ReadOverrideBool(doc.Root["rounded"]));
                c["Roundness"] = new EchoObject(ReadOverrideFloat(doc.Root["rounded"], 1f));
                c["Active"] = new EchoObject(active);
                componentsValues.ListAdd(c);
                notes.Add("Vignette");
            }
        }

        if (componentsValues.List.Count == 0) return false;

        EchoObject root = EchoObject.NewCompound();
        root["$id"] = new EchoObject(1);
        root["$type"] = new EchoObject("XEngine.Runtime.Rendering.VolumeProfile, XEngine.Runtime");
        EchoObject wrapper = EchoObject.NewCompound();
        wrapper["$id"] = new EchoObject(2);
        wrapper["$values"] = componentsValues;
        root["Components"] = wrapper;
        root["AssetID"] = new EchoObject("00000000-0000-0000-0000-000000000000");
        echo = root;
        return true;
    }

    private static EchoObject BuildPipelineEcho(
        string assetPath, bool hdr, float renderScale, int shadowAtlasSize, float shadowDistance,
        int maxCascades, bool shadowsEnabled, long softShadowQuality, long antialiasing,
        int msaaSamples, long upscalingFilter, string rendererGuid)
    {
        EchoObject c = EchoObject.NewCompound();
        c["$id"] = new EchoObject(1);
        c["$type"] = new EchoObject("XEngine.Runtime.Rendering.StandardRenderPipelineAsset, XEngine.Runtime");
        c["Hdr"] = new EchoObject(hdr);
        c["RenderScale"] = new EchoObject(renderScale);
        c["ShadowAtlasSize"] = new EchoObject(shadowAtlasSize);
        c["ShadowDistance"] = new EchoObject(shadowDistance);
        c["MaxShadowCascades"] = new EchoObject(maxCascades);
        c["ShadowsEnabled"] = new EchoObject(shadowsEnabled);
        c["SoftShadowQuality"] = new EchoObject(softShadowQuality);
        c["Antialiasing"] = new EchoObject(antialiasing);
        c["MsaaSamples"] = new EchoObject(msaaSamples);
        c["UpscalingFilter"] = new EchoObject(upscalingFilter);
        c["AllowPostProcessAlphaOutput"] = new EchoObject(false);
        EchoObject rendererRef = EchoObject.NewCompound();
        rendererRef["AssetID"] = new EchoObject(rendererGuid);
        c["Renderer"] = rendererRef;
        c["AssetPath"] = new EchoObject(assetPath);
        c["AssetID"] = new EchoObject("00000000-0000-0000-0000-000000000000");
        c["Name"] = new EchoObject(Path.GetFileNameWithoutExtension(assetPath));
        return c;
    }

    private static EchoObject BuildRendererEcho(
        string assetPath, bool depthPriming, long renderingPath, long kind, long lodCrossFade)
    {
        EchoObject c = EchoObject.NewCompound();
        c["$id"] = new EchoObject(1);
        c["$type"] = new EchoObject("XEngine.Runtime.Rendering.StandardRenderData, XEngine.Runtime");
        c["DepthPriming"] = new EchoObject(depthPriming);
        c["RenderingPath"] = new EchoObject(renderingPath);
        c["Kind"] = new EchoObject(kind);
        c["LodCrossFade"] = new EchoObject(lodCrossFade);
        c["AssetPath"] = new EchoObject(assetPath);
        c["AssetID"] = new EchoObject("00000000-0000-0000-0000-000000000000");
        c["Name"] = new EchoObject(Path.GetFileNameWithoutExtension(assetPath));
        return c;
    }

    private static string? ReadCustomRenderPipelineGuid(string gfxPath)
    {
        if (!File.Exists(gfxPath) || !UnityAssetSniffer.IsUnityYaml(gfxPath)) return null;
        UnityYamlDocument? doc = UnityYaml.ParseFile(gfxPath).FirstOrDefault(d => d.ClassId == 30);
        return doc?.Root["m_CustomRenderPipeline"]?.ScalarOf("guid");
    }

    private static string? ReadQualityRenderPipelineGuid(string qualityPath)
    {
        if (!File.Exists(qualityPath) || !UnityAssetSniffer.IsUnityYaml(qualityPath)) return null;
        UnityYamlDocument? doc = UnityYaml.ParseFile(qualityPath).FirstOrDefault(d => d.ClassId == 47);
        List<UnityYamlNode>? levels = doc?.Root["m_QualitySettings"]?.List;
        if (levels is null) return null;
        foreach (UnityYamlNode level in levels)
        {
            string? guid = level["customRenderPipeline"]?.ScalarOf("guid");
            if (!string.IsNullOrEmpty(guid)) return guid;
        }
        return null;
    }

    private static void ReadBuiltInQualityDefaults(
        string qualityPath, ref bool shadowsEnabled, ref float shadowDistance, ref int shadowAtlasSize,
        ref int maxCascades, ref long antialiasing, ref int msaaSamples, List<string> adjustments)
    {
        if (!File.Exists(qualityPath) || !UnityAssetSniffer.IsUnityYaml(qualityPath)) return;
        UnityYamlDocument? doc = UnityYaml.ParseFile(qualityPath).FirstOrDefault(d => d.ClassId == 47);
        List<UnityYamlNode>? levels = doc?.Root["m_QualitySettings"]?.List;
        if (levels is not { Count: > 0 }) return;
        int current = (int)doc!.Root.LongOf("m_CurrentQuality", 0);
        UnityYamlNode level = levels[Math.Clamp(current, 0, levels.Count - 1)];

        shadowsEnabled = level.LongOf("shadows", 2) != 0;
        shadowDistance = Math.Clamp(level.FloatOf("shadowDistance", 100f), 1f, 1000f);
        int resTier = (int)level.LongOf("shadowResolution", 2);
        shadowAtlasSize = resTier switch { 0 => 512, 1 => 1024, 2 => 2048, _ => 4096 };
        maxCascades = Math.Clamp((int)level.LongOf("shadowCascades", 2), 1, 4);
        int aa = (int)level.LongOf("antiAliasing", 0);
        if (aa > 1) { antialiasing = 1; msaaSamples = aa >= 8 ? 8 : (aa >= 4 ? 4 : 2); }
        adjustments.Add($"Built-in Quality tier '{level.ScalarOf("name")}': Shadows={shadowsEnabled}, ShadowDistance={shadowDistance}, ShadowAtlasSize={shadowAtlasSize}, Cascades={maxCascades}, AA={aa}.");
    }

    private static string? ExtractFirstRendererDataGuid(UnityYamlNode urpRoot)
    {
        int defaultIdx = (int)urpRoot.LongOf("m_DefaultRendererIndex", 0);
        List<UnityYamlNode>? list = urpRoot["m_RendererDataList"]?.List;
        if (list is { Count: > 0 })
        {
            int idx = Math.Clamp(defaultIdx, 0, list.Count - 1);
            string? guid = list[idx].ScalarOf("guid");
            if (!string.IsNullOrEmpty(guid)) return guid;
            foreach (UnityYamlNode entry in list)
                if (!string.IsNullOrEmpty(entry.ScalarOf("guid"))) return entry.ScalarOf("guid");
        }
        return urpRoot["m_RendererData"]?.ScalarOf("guid");
    }

    private static bool ReadOverrideBool(UnityYamlNode? param) =>
        param?.ScalarOf("m_OverrideState") == "1";

    private static float ReadOverrideFloat(UnityYamlNode? param, float fallback) =>
        param?.FloatOf("m_Value", fallback) ?? fallback;

    private static long ReadOverrideLong(UnityYamlNode? param, long fallback) =>
        param?.LongOf("m_Value", fallback) ?? fallback;

    private static int ClampPowerOfTwo(int value, int min, int max)
    {
        int clamped = Math.Clamp(value, min, max);
        int pow = min;
        while (pow < clamped && pow < max) pow <<= 1;
        return Math.Clamp(pow, min, max);
    }
}
