using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using XEngine.Ai.Protocol;
using XEngine.Data.Provenance;
using XEngine.Echo;
using XEngine.UnityImporter.Editor;
using ChangeProvenance = XEngine.Data.Provenance.ChangeProvenance;

namespace XEngine.Ai.Host.UnityMigration;

/// <summary>
/// Converts Unity YAML <c>.mat</c> assets into native XEngine Echo <c>.mat</c> assets using
/// built-in shader mapping plus optional project <c>shader-map.json</c> rules. Resolves texture
/// GUIDs through <c>.xengine/migration/unity-guid-map.json</c>, preserves XEngine's standard GUID
/// strategy, updates the GUID map, and writes <c>.xengine/migration/unmapped-shaders.json</c>.
/// </summary>
internal static class UnityMaterialConverter
{
    // Well-known Unity built-in / URP shader GUIDs.
    private static readonly Dictionary<string, string> KnownShaderGuidToXEngine = new(StringComparer.OrdinalIgnoreCase)
    {
        ["933532a4fcc9baf4fa0491de14d08ed7"] = "Default/Standard",        // URP Lit
        ["8d2bb70cbf9db8d4da26e15b26e742ac"] = "Default/Standard",        // URP SimpleLit
        ["69c1f799e772cb6438f56c23efccb782"] = "Default/Standard",        // URP ComplexLit
        ["650dd9526735d5b46b79224bc6e94025"] = "Default/Unlit",           // URP Unlit
        ["174151e34f340c044a38f7351153a8a5"] = "Default/Particle",        // URP Particles/Lit
        ["040497f89242d3e4aa4a4a25e430250a"] = "Default/Particle",        // URP Particles/Unlit
        ["31321ba15b8f8eb4c954353edc038b1d"] = "Default/Standard",        // URP BakedLit
        ["e3b6f1ce65028094c92556c669395d84"] = "Default/SpriteLit",       // URP 2D Sprite-Lit
        ["9e8e3823d8936404296f00399620030c"] = "Default/Sprite",          // URP 2D Sprite-Unlit
        ["f5d6b7c8e1f0a2b3c4d5e6f7a8b9c0d1"] = "Default/Standard",
    };

    // Well-known Unity built-in shader fileIDs (when guid == 0000000000000000f000000000000000).
    private static readonly Dictionary<long, string> BuiltInShaderFileIdToXEngine = new()
    {
        [46] = "Default/Standard",       // Standard
        [45] = "Default/Standard",       // Standard (Specular setup)
        [10750] = "Default/Unlit",       // Unlit/Texture
        [10751] = "Default/Unlit",       // Unlit/Color
        [10752] = "Default/Unlit",       // Unlit/Transparent
        [10753] = "Default/Unlit",       // Unlit/Transparent Cutout
        [10754] = "Default/Sprite",      // Sprites/Default
        [10770] = "Default/DefaultUI",   // UI/Default
        [10771] = "Default/DefaultUI",   // UI/Default Font
        [100] = "Default/Particle",      // Particles/Standard Unlit
        [101] = "Default/Particle",      // Particles/Standard Surface
        [103] = "Default/ProceduralSkybox",
        [104] = "Default/CubemapSkybox",
        [200] = "Default/Particle",      // Legacy Shaders/Particles/*
    };

    private const string UnityBuiltInExtraGuid = "0000000000000000f000000000000000";

    private sealed class ShaderMapRule
    {
        public string? MatchGuid { get; init; }
        public string? MatchShaderName { get; init; }
        public Regex? MatchMaterialName { get; init; }
        public string TargetShader { get; init; } = "Default/Standard";
        public Dictionary<string, string> Textures { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, (string Target, bool SrgbToLinear)> Colors { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> Floats { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> Ints { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> Vectors { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> Defaults { get; } = new(StringComparer.Ordinal);
    }

    public static async Task<UnityMaterialConvertResult> ConvertAsync(
        string unityProjectRoot,
        ProjectDescriptor targetProject,
        ChangeJournal journal,
        string destinationRootRel,
        string? shaderMapPath,
        string? includeGlobs,
        string? excludeGlobs,
        string? pathMapJson,
        bool overwrite,
        bool srgbToLinearDefault,
        ChangeProvenance provenance,
        bool dryRun,
        CancellationToken cancellationToken = default)
    {
        string srcRoot = UnityMigrationLedger.RequireUnityProjectRoot(unityProjectRoot);
        string srcAssetsDir = Path.Combine(srcRoot, "Assets");
        string destRelRoot = NormalizeDestRoot(destinationRootRel);

        Dictionary<string, string>? pathMap = UnityMigrationLedger.ParsePathMapJson(pathMapJson);
        Dictionary<string, UnityGuidMapEntry> guidMap = UnityMigrationLedger.LoadGuidMap(targetProject.ProjectRoot);
        Dictionary<string, string> srcGuidIndex = UnityMigrationLedger.IndexUnitySourceGuids(srcAssetsDir);

        var warnings = new List<string>();
        List<ShaderMapRule> customRules = LoadShaderMapRules(targetProject.ProjectRoot, shaderMapPath, warnings);

        int converted = 0, skipped = 0, mappedBuiltIn = 0, mappedCustom = 0, fallbackStandard = 0;
        var unmapped = new Dictionary<string, (string? Name, string? SourcePath, List<string> Materials)>(StringComparer.OrdinalIgnoreCase);

        foreach (string srcFile in Directory.EnumerateFiles(srcAssetsDir, "*.mat", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string srcRel = Path.GetRelativePath(srcAssetsDir, srcFile).Replace('\\', '/');
            if (!UnityMigrationLedger.MatchesFilters(srcRel, includeGlobs, excludeGlobs))
            {
                skipped++;
                continue;
            }

            if (!UnityAssetSniffer.IsUnityYaml(srcFile))
            {
                warnings.Add($"Skipping non-YAML material '{srcRel}'.");
                skipped++;
                continue;
            }

            string mappedRel = UnityMigrationLedger.ApplyPathMap(srcRel, pathMap);
            string destRel = destRelRoot.Equals("Assets", StringComparison.OrdinalIgnoreCase)
                ? "Assets/" + mappedRel
                : $"{destRelRoot}/{mappedRel}";
            string destAbs = targetProject.ResolveAssetPath(destRel);
            string destMetaAbs = destAbs + ".meta";

            bool destExists = File.Exists(destAbs);
            if (destExists && !overwrite)
            {
                RecordExistingIfMapped(srcFile, srcRel, destRel, destMetaAbs, guidMap);
                skipped++;
                continue;
            }

            List<UnityYamlDocument> docs;
            try
            {
                docs = UnityYaml.ParseFile(srcFile);
            }
            catch (Exception ex)
            {
                warnings.Add($"Failed to parse Unity material '{srcRel}': {ex.Message}");
                skipped++;
                continue;
            }

            UnityYamlDocument? matDoc = docs.FirstOrDefault(d => d.ClassId == 21);
            if (matDoc is null)
            {
                warnings.Add($"No Material (ClassID 21) document in '{srcRel}'.");
                skipped++;
                continue;
            }

            UnityYamlNode root = matDoc.Root;
            string matName = root.ScalarOf("m_Name") is { Length: > 0 } n ? n : Path.GetFileNameWithoutExtension(srcFile);

            UnityYamlNode? shaderRef = root["m_Shader"];
            string? shaderGuid = shaderRef?.ScalarOf("guid")?.ToLowerInvariant();
            long shaderFileId = long.TryParse(shaderRef?.ScalarOf("fileID"), out long fid) ? fid : 0;
            string? srcShaderPath = shaderGuid is not null && srcGuidIndex.TryGetValue(shaderGuid, out string? sp) ? sp : null;
            string? srcShaderName = ResolveShaderDisplayName(srcRoot, srcShaderPath);

            // Read source properties once so both rule matching and property translation use them.
            var srcFloats = ReadFloats(root);
            var srcInts = ReadInts(root);
            var srcColors = ReadColors(root);
            var srcTextures = ReadTextures(root);

            ShaderMapRule? matchedRule = MatchCustomRule(customRules, shaderGuid, srcShaderName, matName);
            string targetShaderSpec;
            if (matchedRule is not null)
            {
                targetShaderSpec = matchedRule.TargetShader;
                mappedCustom++;
            }
            else if (TryResolveBuiltInShader(shaderGuid, shaderFileId, srcShaderPath, srcShaderName, srcFloats, out string builtInSpec))
            {
                targetShaderSpec = builtInSpec;
                mappedBuiltIn++;
            }
            else
            {
                bool transparent = IsTransparentSurface(srcFloats);
                targetShaderSpec = transparent ? "Default/StandardTransparent" : "Default/Standard";
                fallbackStandard++;
                string unmappedKey = !string.IsNullOrEmpty(shaderGuid) ? shaderGuid! : $"fileID:{shaderFileId}";
                if (!unmapped.TryGetValue(unmappedKey, out var entry))
                {
                    entry = (srcShaderName, srcShaderPath, new List<string>());
                    unmapped[unmappedKey] = entry;
                }
                if (entry.Materials.Count < 8)
                    entry.Materials.Add(srcRel);
            }

            if (!BuiltInShaderCatalog.TryResolveShaderGuid(targetShaderSpec, targetProject.ProjectRoot, out Guid xShaderGuid, out _))
            {
                warnings.Add($"Shader '{targetShaderSpec}' for '{srcRel}' could not be resolved; falling back to Default/Standard.");
                xShaderGuid = BuiltInShaderCatalog.GuidForShader("Standard");
            }

            EchoObject echoMat = AssetCreateService.BuildEmptyMaterialEcho(matName, xShaderGuid);
            ApplyProperties(
                echoMat, targetShaderSpec, matchedRule,
                srcTextures, srcColors, srcFloats, srcInts,
                guidMap, srgbToLinearDefault, warnings, srcRel);

            string engineGuid = AssetCreateService.ResolveGuidForWrite(destMetaAbs, preserveExisting: destExists && overwrite);
            if (!dryRun)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(destAbs)!);
                AssetCreateService.WriteTextAtomic(destAbs, echoMat.WriteToString());
                AssetCreateService.WriteMetaAtomic(destMetaAbs, engineGuid, "MaterialImporter", 1);
            }

            string? unityMatGuid = UnityMigrationLedger.ReadUnityMetaGuid(srcFile + ".meta");
            if (unityMatGuid is not null)
            {
                guidMap[unityMatGuid] = new UnityGuidMapEntry(
                    unityMatGuid, srcRel, destRel, engineGuid, "Material", "MaterialImporter");
            }

            converted++;
        }

        List<UnityUnmappedShaderEntry> unmappedEntries = unmapped
            .OrderByDescending(kv => kv.Value.Materials.Count)
            .Select(kv => new UnityUnmappedShaderEntry(
                kv.Key, kv.Value.Name, kv.Value.SourcePath, kv.Value.Materials.Count, kv.Value.Materials))
            .ToList();

        string? unmappedReportPath = null;
        if (!dryRun)
        {
            UnityMigrationLedger.SaveGuidMap(targetProject.ProjectRoot, guidMap);
            unmappedReportPath = UnityMigrationLedger.MigrationFilePath(targetProject.ProjectRoot, UnityMigrationLedger.UnmappedShadersFileName);
            UnityMigrationLedger.WriteJsonAtomic(unmappedReportPath, new
            {
                unityProjectRoot = srcRoot,
                generatedAtUtc = DateTimeOffset.UtcNow,
                unmappedCount = unmappedEntries.Count,
                shaders = unmappedEntries,
            });

            EchoObject delta = EchoObject.NewCompound();
            delta["operation"] = new EchoObject("unity_convert_materials");
            delta["summary"] = new EchoObject($"Converted {converted} Unity material(s) into '{destRelRoot}' ({mappedBuiltIn} built-in, {mappedCustom} custom, {fallbackStandard} fallback).");
            await journal.AppendAsync(destRelRoot, ProvenancedDelta.WithProvenance(delta, provenance), provenance, "", "", cancellationToken);
        }

        return new UnityMaterialConvertResult(
            srcRoot, destRelRoot, dryRun, converted, skipped,
            mappedBuiltIn, mappedCustom, fallbackStandard,
            unmappedEntries, unmappedReportPath, warnings);
    }

    private static void ApplyProperties(
        EchoObject echoMat,
        string targetShaderSpec,
        ShaderMapRule? rule,
        Dictionary<string, (string? TexGuid, float ScaleX, float ScaleY, float OffsetX, float OffsetY)> srcTextures,
        Dictionary<string, (float R, float G, float B, float A)> srcColors,
        Dictionary<string, float> srcFloats,
        Dictionary<string, int> srcInts,
        Dictionary<string, UnityGuidMapEntry> guidMap,
        bool srgbToLinearDefault,
        List<string> warnings,
        string srcRel)
    {
        var writtenTextures = new HashSet<string>(StringComparer.Ordinal);
        var writtenColors = new HashSet<string>(StringComparer.Ordinal);
        var writtenFloats = new HashSet<string>(StringComparer.Ordinal);

        void SetTexture(string dstProp, string? unityTexGuid, float sx, float sy, float ox, float oy, bool writeSt)
        {
            if (string.IsNullOrEmpty(unityTexGuid) || !writtenTextures.Add(dstProp)) return;
            if (guidMap.TryGetValue(unityTexGuid, out UnityGuidMapEntry? mapped))
            {
                MaterialEchoBuckets.Apply(echoMat, $"_textures/{dstProp}", mapped.XEngineGuid);
                if (writeSt)
                {
                    MaterialEchoBuckets.Apply(echoMat, "_vectors2/_Tiling", FormattableString.Invariant($"{sx},{sy}"));
                    MaterialEchoBuckets.Apply(echoMat, "_vectors2/_Offset", FormattableString.Invariant($"{ox},{oy}"));
                }
            }
            else
            {
                warnings.Add($"Material '{srcRel}': texture GUID '{unityTexGuid}' for '{dstProp}' not found in unity-guid-map.json.");
            }
        }

        void SetColor(string dstProp, (float R, float G, float B, float A) col, bool toLinear)
        {
            if (!writtenColors.Add(dstProp)) return;
            float r = toLinear ? SrgbToLinear(col.R) : col.R;
            float g = toLinear ? SrgbToLinear(col.G) : col.G;
            float b = toLinear ? SrgbToLinear(col.B) : col.B;
            MaterialEchoBuckets.Apply(
                echoMat,
                $"_colors/{dstProp}", FormattableString.Invariant($"{r},{g},{b},{col.A}"));
        }

        void SetFloat(string dstProp, float val)
        {
            if (!writtenFloats.Add(dstProp)) return;
            MaterialEchoBuckets.Apply(echoMat, $"_floats/{dstProp}", val.ToString(CultureInfo.InvariantCulture));
        }

        // 1. Custom rule mappings first (highest priority).
        if (rule is not null)
        {
            foreach (KeyValuePair<string, string> kv in rule.Textures)
            {
                if (srcTextures.TryGetValue(kv.Key, out var tex))
                    SetTexture(kv.Value, tex.TexGuid, tex.ScaleX, tex.ScaleY, tex.OffsetX, tex.OffsetY, writeSt: kv.Value == "_MainTex");
            }
            foreach (KeyValuePair<string, (string Target, bool SrgbToLinear)> kv in rule.Colors)
            {
                if (srcColors.TryGetValue(kv.Key, out var col))
                    SetColor(kv.Value.Target, col, kv.Value.SrgbToLinear);
            }
            foreach (KeyValuePair<string, string> kv in rule.Floats)
            {
                if (srcFloats.TryGetValue(kv.Key, out float fv))
                    SetFloat(kv.Value, fv);
            }
            foreach (KeyValuePair<string, string> kv in rule.Ints)
            {
                if (srcInts.TryGetValue(kv.Key, out int iv))
                    MaterialEchoBuckets.Apply(echoMat, $"_ints/{kv.Value}", iv.ToString(CultureInfo.InvariantCulture));
                else if (srcFloats.TryGetValue(kv.Key, out float fv))
                    MaterialEchoBuckets.Apply(echoMat, $"_ints/{kv.Value}", ((int)MathF.Round(fv)).ToString(CultureInfo.InvariantCulture));
            }
            foreach (KeyValuePair<string, string> kv in rule.Vectors)
            {
                if (srcColors.TryGetValue(kv.Key, out var v4))
                    MaterialEchoBuckets.Apply(
                        echoMat, $"_vectors4/{kv.Value}", FormattableString.Invariant($"{v4.R},{v4.G},{v4.B},{v4.A}"));
            }
            foreach (KeyValuePair<string, string> kv in rule.Defaults)
                MaterialEchoBuckets.Apply(echoMat, kv.Key, kv.Value);
        }

        // 2. Built-in / standard fallback property mapping for remaining unmapped slots.
        if (srcTextures.TryGetValue("_BaseMap", out var baseMap))
            SetTexture("_MainTex", baseMap.TexGuid, baseMap.ScaleX, baseMap.ScaleY, baseMap.OffsetX, baseMap.OffsetY, writeSt: true);
        if (srcTextures.TryGetValue("_MainTex", out var mainTex))
            SetTexture("_MainTex", mainTex.TexGuid, mainTex.ScaleX, mainTex.ScaleY, mainTex.OffsetX, mainTex.OffsetY, writeSt: true);
        if (srcTextures.TryGetValue("_BumpMap", out var bumpMap))
            SetTexture("_NormalTex", bumpMap.TexGuid, 1, 1, 0, 0, writeSt: false);
        if (srcTextures.TryGetValue("_NormalMap", out var normalMap))
            SetTexture("_NormalTex", normalMap.TexGuid, 1, 1, 0, 0, writeSt: false);
        if (srcTextures.TryGetValue("_MetallicGlossMap", out var surfMap))
            SetTexture("_SurfaceTex", surfMap.TexGuid, 1, 1, 0, 0, writeSt: false);
        if (srcTextures.TryGetValue("_EmissionMap", out var emMap))
            SetTexture("_EmissionTex", emMap.TexGuid, 1, 1, 0, 0, writeSt: false);
        if (srcTextures.TryGetValue("_ParallaxMap", out var pMap))
            SetTexture("_ParallaxMap", pMap.TexGuid, 1, 1, 0, 0, writeSt: false);

        // Skybox 6-sided faces if mapping to CubemapSkybox.
        if (targetShaderSpec.Contains("CubemapSkybox", StringComparison.OrdinalIgnoreCase))
        {
            MapSkyboxFace("_FrontTex", "_CubeFront");
            MapSkyboxFace("_BackTex", "_CubeBack");
            MapSkyboxFace("_LeftTex", "_CubeLeft");
            MapSkyboxFace("_RightTex", "_CubeRight");
            MapSkyboxFace("_UpTex", "_CubeTop");
            MapSkyboxFace("_DownTex", "_CubeBottom");

            void MapSkyboxFace(string uKey, string xKey)
            {
                if (srcTextures.TryGetValue(uKey, out var f))
                    SetTexture(xKey, f.TexGuid, 1, 1, 0, 0, writeSt: false);
            }
        }

        // Main color (_BaseColor preferred in URP, _Color in BiRP).
        if (srcColors.TryGetValue("_BaseColor", out var baseCol))
            SetColor("_MainColor", baseCol, srgbToLinearDefault);
        else if (srcColors.TryGetValue("_Color", out var legacyCol))
            SetColor("_MainColor", legacyCol, srgbToLinearDefault);
        else if (srcColors.TryGetValue("_TintColor", out var tintCol))
            SetColor("_MainColor", tintCol, srgbToLinearDefault);

        // Surface options (alpha clip, cutoff, cull, surface type, blend, zwrite).
        bool alphaClip = (srcFloats.TryGetValue("_AlphaClip", out float ac) && ac > 0.5f)
            || (srcFloats.TryGetValue("_Mode", out float legacyMode) && MathF.Abs(legacyMode - 1f) < 0.1f);
        SetFloat("_AlphaClip", alphaClip ? 1f : 0f);

        if (srcFloats.TryGetValue("_Cutoff", out float cutoff))
        {
            bool isStandard = targetShaderSpec.Contains("Standard", StringComparison.OrdinalIgnoreCase);
            SetFloat(isStandard ? "_AlphaCutoff" : "_Cutoff", cutoff);
        }

        if (srcFloats.TryGetValue("_Cull", out float cull))
            SetFloat("_Cull", cull);
        if (srcFloats.TryGetValue("_Surface", out float surf))
            SetFloat("_Surface", surf);
        else if (srcFloats.TryGetValue("_Mode", out float mode) && mode >= 2f)
            SetFloat("_Surface", 1f);
        if (srcFloats.TryGetValue("_Blend", out float blend))
            SetFloat("_Blend", blend);
        if (srcFloats.TryGetValue("_ZWrite", out float zw))
            SetFloat("_ZWrite", zw);
        if (srcFloats.TryGetValue("_SrcBlend", out float sb))
            SetFloat("_SrcBlend", sb);
        if (srcFloats.TryGetValue("_DstBlend", out float db))
            SetFloat("_DstBlend", db);

        // Emission intensity heuristic from _EmissionColor when present.
        if (srcColors.TryGetValue("_EmissionColor", out var emCol))
        {
            float intensity = MathF.Max(emCol.R, MathF.Max(emCol.G, emCol.B));
            if (intensity > 0.001f)
                SetFloat("_EmissionIntensity", intensity);
        }
        // Unity's Standard shader stores _Parallax (0.02 by default) whether or not a height map is
        // assigned. XEngine's parallax occlusion mapping keys off _Parallax alone and samples the
        // shader's default height texture when _ParallaxMap is unset, which flattens the shading: carry
        // the scale only together with a bound height map.
        SetFloat("_Parallax", writtenTextures.Contains("_ParallaxMap")
            && srcFloats.TryGetValue("_Parallax", out float parallax) ? parallax : 0f);
    }

    private static bool TryResolveBuiltInShader(
        string? shaderGuid,
        long shaderFileId,
        string? srcShaderPath,
        string? srcShaderName,
        Dictionary<string, float> srcFloats,
        out string targetShaderSpec)
    {
        bool transparent = IsTransparentSurface(srcFloats);

        if (!string.IsNullOrEmpty(shaderGuid) && KnownShaderGuidToXEngine.TryGetValue(shaderGuid, out string? mapped))
        {
            targetShaderSpec = mapped == "Default/Standard" && transparent ? "Default/StandardTransparent" : mapped;
            return true;
        }

        if (string.Equals(shaderGuid, UnityBuiltInExtraGuid, StringComparison.OrdinalIgnoreCase)
            && BuiltInShaderFileIdToXEngine.TryGetValue(shaderFileId, out string? byId))
        {
            targetShaderSpec = byId == "Default/Standard" && transparent ? "Default/StandardTransparent" : byId;
            return true;
        }

        string? hint = srcShaderName ?? srcShaderPath;
        if (!string.IsNullOrWhiteSpace(hint))
        {
            string h = hint.ToLowerInvariant();
            if (h.Contains("particle")) { targetShaderSpec = "Default/Particle"; return true; }
            if (h.Contains("textmeshpro") || h.Contains("tmp/")) { targetShaderSpec = "Default/DefaultText"; return true; }
            if (h.Contains("ui/default")) { targetShaderSpec = "Default/DefaultUI"; return true; }
            if (h.Contains("sprite-lit") || h.Contains("sprites/lit")) { targetShaderSpec = "Default/SpriteLit"; return true; }
            if (h.Contains("sprites/")) { targetShaderSpec = "Default/Sprite"; return true; }
            if (h.Contains("skybox/procedural")) { targetShaderSpec = "Default/ProceduralSkybox"; return true; }
            if (h.Contains("skybox/6 sided") || h.Contains("skybox/cubemap")) { targetShaderSpec = "Default/CubemapSkybox"; return true; }
            if (h.Contains("unlit")) { targetShaderSpec = "Default/Unlit"; return true; }
            if (h == "standard" || h.EndsWith("/lit", StringComparison.Ordinal) || h.EndsWith("/simple lit", StringComparison.Ordinal))
            {
                targetShaderSpec = transparent ? "Default/StandardTransparent" : "Default/Standard";
                return true;
            }
        }

        targetShaderSpec = "Default/Standard";
        return false;
    }

    private static bool IsTransparentSurface(Dictionary<string, float> floats)
    {
        if (floats.TryGetValue("_Surface", out float surf) && surf >= 0.5f)
            return true;
        if (floats.TryGetValue("_Mode", out float mode) && mode >= 1.5f) // 2=Fade, 3=Transparent
            return true;
        return false;
    }

    private static ShaderMapRule? MatchCustomRule(
        List<ShaderMapRule> rules, string? shaderGuid, string? shaderName, string materialName)
    {
        foreach (ShaderMapRule r in rules)
        {
            bool hasCriteria = false;
            bool match = true;

            if (!string.IsNullOrWhiteSpace(r.MatchGuid))
            {
                hasCriteria = true;
                if (!string.Equals(r.MatchGuid, shaderGuid, StringComparison.OrdinalIgnoreCase))
                    match = false;
            }
            if (match && !string.IsNullOrWhiteSpace(r.MatchShaderName))
            {
                hasCriteria = true;
                if (shaderName is null || !string.Equals(r.MatchShaderName, shaderName, StringComparison.OrdinalIgnoreCase))
                    match = false;
            }
            if (match && r.MatchMaterialName is not null)
            {
                hasCriteria = true;
                if (!r.MatchMaterialName.IsMatch(materialName))
                    match = false;
            }

            if (hasCriteria && match)
                return r;
        }
        return null;
    }

    private static List<ShaderMapRule> LoadShaderMapRules(string targetProjectRoot, string? shaderMapPath, List<string> warnings)
    {
        var rules = new List<ShaderMapRule>();
        string? resolved = null;
        if (!string.IsNullOrWhiteSpace(shaderMapPath))
        {
            resolved = Path.IsPathRooted(shaderMapPath)
                ? shaderMapPath
                : Path.Combine(targetProjectRoot, shaderMapPath);
            if (!File.Exists(resolved))
            {
                warnings.Add($"Specified shader map '{shaderMapPath}' does not exist; continuing with built-in mappings.");
                return rules;
            }
        }
        else
        {
            string defaultPath = UnityMigrationLedger.MigrationFilePath(targetProjectRoot, "shader-map.json");
            if (File.Exists(defaultPath)) resolved = defaultPath;
        }

        if (resolved is null) return rules;

        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(resolved));
            if (!doc.RootElement.TryGetProperty("rules", out JsonElement rulesEl) || rulesEl.ValueKind != JsonValueKind.Array)
                return rules;

            foreach (JsonElement item in rulesEl.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                string? matchGuid = null, matchShaderName = null, matRegex = null;
                if (item.TryGetProperty("match", out JsonElement matchEl) && matchEl.ValueKind == JsonValueKind.Object)
                {
                    if (matchEl.TryGetProperty("unityShaderGuid", out var g) && g.ValueKind == JsonValueKind.String)
                        matchGuid = g.GetString();
                    if (matchEl.TryGetProperty("shaderName", out var sn) && sn.ValueKind == JsonValueKind.String)
                        matchShaderName = sn.GetString();
                    if (matchEl.TryGetProperty("materialNameRegex", out var mr) && mr.ValueKind == JsonValueKind.String)
                        matRegex = mr.GetString();
                }

                string targetShader = item.TryGetProperty("targetShader", out var ts) && ts.ValueKind == JsonValueKind.String
                    ? ts.GetString()!
                    : "Default/Standard";

                var rule = new ShaderMapRule
                {
                    MatchGuid = matchGuid,
                    MatchShaderName = matchShaderName,
                    MatchMaterialName = !string.IsNullOrWhiteSpace(matRegex) ? new Regex(matRegex, RegexOptions.IgnoreCase) : null,
                    TargetShader = targetShader,
                };

                ReadStringDict(item, "textures", rule.Textures);
                ReadStringDict(item, "floats", rule.Floats);
                ReadStringDict(item, "ints", rule.Ints);
                ReadStringDict(item, "vectors", rule.Vectors);
                ReadStringDict(item, "defaults", rule.Defaults);

                if (item.TryGetProperty("colors", out JsonElement colorsEl) && colorsEl.ValueKind == JsonValueKind.Object)
                {
                    foreach (JsonProperty p in colorsEl.EnumerateObject())
                    {
                        if (p.Value.ValueKind == JsonValueKind.String)
                        {
                            rule.Colors[p.Name] = (p.Value.GetString()!, false);
                        }
                        else if (p.Value.ValueKind == JsonValueKind.Object
                            && p.Value.TryGetProperty("target", out var t) && t.ValueKind == JsonValueKind.String)
                        {
                            bool srgb = p.Value.TryGetProperty("srgbToLinear", out var s) && s.ValueKind == JsonValueKind.True;
                            rule.Colors[p.Name] = (t.GetString()!, srgb);
                        }
                    }
                }

                rules.Add(rule);
            }
        }
        catch (Exception ex)
        {
            warnings.Add($"Failed to parse shader map '{resolved}': {ex.Message}");
        }

        return rules;
    }

    private static void ReadStringDict(JsonElement parent, string propName, Dictionary<string, string> dst)
    {
        if (!parent.TryGetProperty(propName, out JsonElement obj) || obj.ValueKind != JsonValueKind.Object)
            return;
        foreach (JsonProperty p in obj.EnumerateObject())
        {
            if (p.Value.ValueKind == JsonValueKind.String)
                dst[p.Name] = p.Value.GetString()!;
        }
    }

    private static string? ResolveShaderDisplayName(string unityRoot, string? srcShaderRelPath)
    {
        if (string.IsNullOrWhiteSpace(srcShaderRelPath)) return null;
        string abs = Path.Combine(unityRoot, "Assets", srcShaderRelPath);
        if (!File.Exists(abs)) return Path.GetFileNameWithoutExtension(srcShaderRelPath);
        if (abs.EndsWith(".shader", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                using var reader = new StreamReader(abs);
                for (int i = 0; i < 12; i++)
                {
                    string? line = reader.ReadLine();
                    if (line is null) break;
                    Match m = Regex.Match(line, @"Shader\s+""([^""]+)""");
                    if (m.Success) return m.Groups[1].Value;
                }
            }
            catch { /* fallback */ }
        }
        return Path.GetFileNameWithoutExtension(srcShaderRelPath);
    }

    private static Dictionary<string, float> ReadFloats(UnityYamlNode matRoot)
    {
        var result = new Dictionary<string, float>(StringComparer.Ordinal);
        List<UnityYamlNode>? list = matRoot["m_SavedProperties"]?["m_Floats"]?.List;
        if (list is null) return result;
        foreach (UnityYamlNode entry in list)
        {
            if (entry.Map is null) continue;
            foreach (KeyValuePair<string, UnityYamlNode> kv in entry.Map)
            {
                if (float.TryParse(kv.Value.Scalar, NumberStyles.Float, CultureInfo.InvariantCulture, out float v))
                    result[kv.Key] = v;
            }
        }
        return result;
    }

    private static Dictionary<string, int> ReadInts(UnityYamlNode matRoot)
    {
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        List<UnityYamlNode>? list = matRoot["m_SavedProperties"]?["m_Ints"]?.List;
        if (list is null) return result;
        foreach (UnityYamlNode entry in list)
        {
            if (entry.Map is null) continue;
            foreach (KeyValuePair<string, UnityYamlNode> kv in entry.Map)
            {
                if (int.TryParse(kv.Value.Scalar, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v))
                    result[kv.Key] = v;
            }
        }
        return result;
    }

    private static Dictionary<string, (float R, float G, float B, float A)> ReadColors(UnityYamlNode matRoot)
    {
        var result = new Dictionary<string, (float, float, float, float)>(StringComparer.Ordinal);
        List<UnityYamlNode>? list = matRoot["m_SavedProperties"]?["m_Colors"]?.List;
        if (list is null) return result;
        foreach (UnityYamlNode entry in list)
        {
            if (entry.Map is null) continue;
            foreach (KeyValuePair<string, UnityYamlNode> kv in entry.Map)
            {
                UnityYamlNode c = kv.Value;
                float r = ParseFloat(c.ScalarOf("r"), 1f);
                float g = ParseFloat(c.ScalarOf("g"), 1f);
                float b = ParseFloat(c.ScalarOf("b"), 1f);
                float a = ParseFloat(c.ScalarOf("a"), 1f);
                result[kv.Key] = (r, g, b, a);
            }
        }
        return result;
    }

    private static Dictionary<string, (string? TexGuid, float ScaleX, float ScaleY, float OffsetX, float OffsetY)> ReadTextures(UnityYamlNode matRoot)
    {
        var result = new Dictionary<string, (string?, float, float, float, float)>(StringComparer.Ordinal);
        List<UnityYamlNode>? list = matRoot["m_SavedProperties"]?["m_TexEnvs"]?.List;
        if (list is null) return result;
        foreach (UnityYamlNode entry in list)
        {
            if (entry.Map is null) continue;
            foreach (KeyValuePair<string, UnityYamlNode> kv in entry.Map)
            {
                UnityYamlNode t = kv.Value;
                string? guid = t["m_Texture"]?.ScalarOf("guid")?.ToLowerInvariant();
                float sx = ParseFloat(t["m_Scale"]?.ScalarOf("x"), 1f);
                float sy = ParseFloat(t["m_Scale"]?.ScalarOf("y"), 1f);
                float ox = ParseFloat(t["m_Offset"]?.ScalarOf("x"), 0f);
                float oy = ParseFloat(t["m_Offset"]?.ScalarOf("y"), 0f);
                result[kv.Key] = (guid, sx, sy, ox, oy);
            }
        }
        return result;
    }

    private static void RecordExistingIfMapped(
        string srcFile, string srcRel, string destRel, string destMetaAbs,
        Dictionary<string, UnityGuidMapEntry> guidMap)
    {
        string? uGuid = UnityMigrationLedger.ReadUnityMetaGuid(srcFile + ".meta");
        if (uGuid is not null && File.Exists(destMetaAbs))
        {
            string eGuid = AssetCreateService.ResolveGuidForWrite(destMetaAbs, preserveExisting: true);
            guidMap[uGuid] = new UnityGuidMapEntry(uGuid, srcRel, destRel, eGuid, "Material", "MaterialImporter");
        }
    }

    private static float SrgbToLinear(float c)
    {
        if (c <= 0.04045f) return c / 12.92f;
        return MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
    }

    private static float ParseFloat(string? s, float def) =>
        float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : def;

    private static string NormalizeDestRoot(string dest)
    {
        string d = UnityMigrationLedger.NormalizeRelPath(string.IsNullOrWhiteSpace(dest) ? "Assets/Migrated" : dest).TrimEnd('/');
        if (!d.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) && !d.Equals("Assets", StringComparison.OrdinalIgnoreCase))
            d = "Assets/" + d;
        return d;
    }
}
