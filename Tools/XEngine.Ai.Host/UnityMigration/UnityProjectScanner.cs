using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using XEngine.Ai.Protocol;
using XEngine.UnityImporter.Editor;

namespace XEngine.Ai.Host.UnityMigration;

/// <summary>
/// Read-only Unity project scanner, package mapper, and YAML inspector.
/// Works both standalone (before an XEngine project exists) and inside a target XEngine project.
/// </summary>
internal static class UnityProjectScanner
{
    private static readonly HashSet<string> ModelExts = new(StringComparer.OrdinalIgnoreCase) { ".fbx", ".glb", ".gltf", ".obj", ".dae", ".blend" };
    private static readonly HashSet<string> TextureExts = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".tga", ".bmp", ".psd", ".psb", ".exr", ".hdr", ".dds", ".tif", ".tiff" };
    private static readonly HashSet<string> AudioExts = new(StringComparer.OrdinalIgnoreCase) { ".wav", ".mp3", ".ogg", ".flac", ".aif", ".aiff" };
    private static readonly HashSet<string> FontExts = new(StringComparer.OrdinalIgnoreCase) { ".ttf", ".otf" };

    public static UnityScanResult Scan(string unityProjectRoot, string? targetProjectRoot, bool writePlan)
    {
        string root = UnityMigrationLedger.RequireUnityProjectRoot(unityProjectRoot);
        string assetsDir = Path.Combine(root, "Assets");

        string? unityVersion = ReadUnityVersion(root);
        var packageMappings = UnityPackageCatalog.Analyze(
            root, targetProjectRoot, "auto", out List<string> middleware, out List<string> pkgWarnings);
        string renderPipeline = DetectRenderPipeline(root, packageMappings);

        int models = 0, textures = 0, audio = 0, fonts = 0, mats = 0, anims = 0, ctrls = 0;
        int prefabs = 0, scenes = 0, scriptableObjects = 0, shaders = 0, shaderGraphs = 0;
        int scripts = 0, asmdefs = 0, inputActions = 0, spineAssets = 0, other = 0;

        var customShadersByGuid = new Dictionary<string, (string Name, string RelPath, string Kind)>(StringComparer.OrdinalIgnoreCase);
        var shaderRefCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var legacyFbx = new List<UnityLegacyFbxEntry>();
        var risks = new List<UnityMigrationRisk>();

        foreach (string warn in pkgWarnings)
            risks.Add(new UnityMigrationRisk("Warning", "PACKAGE_MANIFEST", warn));

        var matFiles = new List<string>();
        foreach (string file in Directory.EnumerateFiles(assetsDir, "*", SearchOption.AllDirectories))
        {
            string ext = Path.GetExtension(file).ToLowerInvariant();
            if (ext == ".meta") continue;
            string rel = Path.GetRelativePath(assetsDir, file).Replace('\\', '/');

            if (ModelExts.Contains(ext))
            {
                models++;
                if (ext == ".fbx" && UnityMigrationLedger.DetectLegacyFbx(file, rel) is { } legacy)
                    legacyFbx.Add(legacy);
            }
            else if (TextureExts.Contains(ext)) textures++;
            else if (AudioExts.Contains(ext)) audio++;
            else if (FontExts.Contains(ext)) fonts++;
            else if (ext == ".mat") { mats++; matFiles.Add(file); }
            else if (ext == ".anim") anims++;
            else if (ext == ".controller" || ext == ".overridecontroller") ctrls++;
            else if (ext == ".prefab") prefabs++;
            else if (ext == ".unity") scenes++;
            else if (ext == ".asset") scriptableObjects++;
            else if (ext == ".shader")
            {
                shaders++;
                string? guid = UnityMigrationLedger.ReadUnityMetaGuid(file + ".meta");
                if (guid is not null)
                    customShadersByGuid[guid] = (ReadShaderName(file) ?? Path.GetFileNameWithoutExtension(file), rel, "shader");
            }
            else if (ext == ".shadergraph")
            {
                shaderGraphs++;
                string? guid = UnityMigrationLedger.ReadUnityMetaGuid(file + ".meta");
                if (guid is not null)
                    customShadersByGuid[guid] = (Path.GetFileNameWithoutExtension(file), rel, "shadergraph");
            }
            else if (ext == ".cs") scripts++;
            else if (ext == ".asmdef") asmdefs++;
            else if (ext == ".inputactions") inputActions++;
            else if (ext == ".atlas" || file.EndsWith(".atlas.txt", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".skel.bytes", StringComparison.OrdinalIgnoreCase))
                spineAssets++;
            else other++;
        }

        // Count how many materials reference each custom shader GUID.
        foreach (string matFile in matFiles)
        {
            string? shaderGuid = ReadMaterialShaderGuidFast(matFile);
            if (shaderGuid is not null)
                shaderRefCounts[shaderGuid] = shaderRefCounts.GetValueOrDefault(shaderGuid) + 1;
        }

        var shaderSummaries = customShadersByGuid
            .Select(kv => new UnityShaderSummary(
                kv.Value.Name,
                kv.Value.RelPath,
                kv.Key,
                kv.Value.Kind,
                shaderRefCounts.GetValueOrDefault(kv.Key)))
            .OrderByDescending(s => s.ReferencingMaterialCount)
            .ThenBy(s => s.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (legacyFbx.Count > 0)
        {
            risks.Add(new UnityMigrationRisk("Warning", "LEGACY_FBX",
                $"{legacyFbx.Count} legacy FBX file(s) (< 7100) detected; re-export as binary FBX 7400 or glTF/GLB.",
                legacyFbx[0].RelativePath));
        }
        if (renderPipeline == "HDRP")
        {
            risks.Add(new UnityMigrationRisk("Warning", "HDRP_PIPELINE",
                "HDRP source project detected; pipeline settings will map to Standard Render Pipeline defaults and custom shaders require review."));
        }
        if (shaderSummaries.Length > 0)
        {
            risks.Add(new UnityMigrationRisk("Info", "CUSTOM_SHADERS",
                $"{shaderSummaries.Length} custom shader/shadergraph asset(s) detected; configure shader-map.json and port with migrate-unity-rendering skill."));
        }
        if (scripts > 0)
        {
            risks.Add(new UnityMigrationRisk("Info", "CSHARP_SCRIPTS",
                $"{scripts} C# script(s) detected; run unity-audit-code to generate the prioritized porting queue."));
        }

        var inventory = new UnityAssetInventory(
            models, textures, audio, fonts, mats, anims, ctrls, prefabs, scenes,
            scriptableObjects, shaders, shaderGraphs, scripts, asmdefs, inputActions, spineAssets, other);

        string? planPath = null;
        string? shaderDraftPath = null;
        if (writePlan && !string.IsNullOrWhiteSpace(targetProjectRoot) && Directory.Exists(targetProjectRoot))
        {
            planPath = UnityMigrationLedger.MigrationFilePath(targetProjectRoot, UnityMigrationLedger.PlanFileName);
            shaderDraftPath = UnityMigrationLedger.MigrationFilePath(targetProjectRoot, UnityMigrationLedger.ShaderMapDraftFileName);

            var plan = new
            {
                unityProjectRoot = root,
                unityVersion,
                renderPipeline,
                scannedAtUtc = DateTimeOffset.UtcNow,
                inventory,
                recommendedPackages = packageMappings,
                legacyFbxFiles = legacyFbx,
                detectedMiddleware = middleware,
                risks,
                stages = new[]
                {
                    new { id = "packages", status = "pending", command = "unity-map-packages --apply" },
                    new { id = "settings", status = "pending", command = "unity-migrate-settings" },
                    new { id = "pipeline", status = "pending", command = "unity-convert-pipeline" },
                    new { id = "raw-assets", status = "pending", command = "unity-import-raw" },
                    new { id = "refresh-raw", status = "pending", command = "asset-refresh" },
                    new { id = "materials", status = "pending", command = "unity-convert-materials" },
                    new { id = "clips", status = "pending", command = "unity-convert-clips" },
                    new { id = "controllers", status = "pending", command = "unity-convert-controllers" },
                    new { id = "prefabs", status = "pending", command = "unity-convert-prefabs" },
                    new { id = "scenes", status = "pending", command = "unity-convert-scenes" },
                    new { id = "code-audit", status = "pending", command = "unity-audit-code" },
                    new { id = "verify", status = "pending", command = "unity-verify" },
                },
            };
            UnityMigrationLedger.WriteJsonAtomic(planPath, plan);

            var draftRules = shaderSummaries.Select(s => new
            {
                match = new { unityShaderGuid = s.UnityGuid, shaderName = s.Name },
                targetShader = "Default/Standard",
                textures = new Dictionary<string, string>
                {
                    ["_BaseMap"] = "_MainTex",
                    ["_MainTex"] = "_MainTex",
                    ["_BumpMap"] = "_NormalTex",
                    ["_EmissionMap"] = "_EmissionTex",
                },
                colors = new Dictionary<string, object>
                {
                    ["_BaseColor"] = new { target = "_MainColor", srgbToLinear = true },
                    ["_Color"] = new { target = "_MainColor", srgbToLinear = true },
                },
                floats = new Dictionary<string, string>
                {
                    ["_Cutoff"] = "_AlphaCutoff",
                },
                notes = $"Auto-generated draft for {s.RelativePath} ({s.ReferencingMaterialCount} material(s)).",
            }).ToArray();
            UnityMigrationLedger.WriteJsonAtomic(shaderDraftPath, new { rules = draftRules });
        }

        return new UnityScanResult(
            root, unityVersion, renderPipeline, inventory, packageMappings,
            shaderSummaries, legacyFbx, middleware, risks, planPath, shaderDraftPath);
    }

    public static UnityPackageMapResult MapPackages(
        string unityProjectRoot,
        IServiceProvider? services,
        string? targetProjectRoot,
        bool apply,
        string sourceMode,
        bool dryRun)
    {
        string root = UnityMigrationLedger.RequireUnityProjectRoot(unityProjectRoot);
        List<UnityPackageMappingEntry> mappings = UnityPackageCatalog.Analyze(
            root, targetProjectRoot, sourceMode, out _, out List<string> warnings);

        var updated = new List<UnityPackageMappingEntry>(mappings.Count);
        foreach (UnityPackageMappingEntry entry in mappings)
        {
            if (apply && entry.Status == "mapped" && !string.IsNullOrWhiteSpace(entry.TargetXEnginePackage)
                && !string.IsNullOrWhiteSpace(entry.RecommendedSpecifier))
            {
                if (services is null || string.IsNullOrWhiteSpace(targetProjectRoot))
                {
                    warnings.Add($"Cannot apply package '{entry.TargetXEnginePackage}' without a target XEngine project.");
                    updated.Add(entry);
                    continue;
                }
                PackageTools.AddPackage(services, entry.TargetXEnginePackage!, entry.RecommendedSpecifier!, dryRun);
                updated.Add(entry with { Applied = !dryRun });
            }
            else
            {
                updated.Add(entry);
            }
        }

        string? outPath = null;
        if (!dryRun && !string.IsNullOrWhiteSpace(targetProjectRoot) && Directory.Exists(targetProjectRoot))
        {
            outPath = UnityMigrationLedger.MigrationFilePath(targetProjectRoot, UnityMigrationLedger.PackageMapFileName);
            UnityMigrationLedger.WriteJsonAtomic(outPath, new
            {
                unityProjectRoot = root,
                generatedAtUtc = DateTimeOffset.UtcNow,
                mappings = updated,
            });
        }

        return new UnityPackageMapResult(root, targetProjectRoot, dryRun, apply && !dryRun, updated, outPath, warnings);
    }

    public static UnityYamlInspectResult InspectYaml(string filePath, int? classIdFilter, int maxDocs)
    {
        string full = Path.GetFullPath(filePath);
        if (!File.Exists(full))
            throw new FileNotFoundException($"File not found: '{full}'.");

        int cap = Math.Clamp(maxDocs, 1, 2000);
        bool isUnityYaml = UnityAssetSniffer.IsUnityYaml(full);
        if (!isUnityYaml)
        {
            // Plain headerless YAML such as Unity .meta files.
            if (full.EndsWith(".meta", StringComparison.OrdinalIgnoreCase))
            {
                UnityYamlNode plain = UnityYaml.ParsePlainFile(full);
                var guids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                UnityMigrationLedger.CollectUnityGuids(plain, guids);
                string[] topKeys = plain.Map?.Keys.Take(32).ToArray() ?? [];
                return new UnityYamlInspectResult(full, false, 1, false,
                    [new UnityYamlDocSummary(0, 0, false, "MetaFile", plain.ScalarOf("guid"), topKeys, guids.OrderBy(x => x).ToArray())]);
            }
            return new UnityYamlInspectResult(full, false, 0, false, []);
        }

        List<UnityYamlDocument> docs = UnityYaml.ParseFile(full);
        var summaries = new List<UnityYamlDocSummary>();
        int matched = 0;
        bool truncated = false;
        foreach (UnityYamlDocument doc in docs)
        {
            if (classIdFilter.HasValue && doc.ClassId != classIdFilter.Value) continue;
            matched++;
            if (summaries.Count >= cap) { truncated = true; continue; }

            var guids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            UnityMigrationLedger.CollectUnityGuids(doc.Root, guids);
            string? name = doc.Root.ScalarOf("m_Name");
            string[] topKeys = doc.Root.Map?.Keys.Take(32).ToArray() ?? [];
            bool isStripped = doc.Root.Map == null || (doc.Root.Map.Count <= 2 && doc.Root["m_CorrespondingSourceObject"] != null);
            summaries.Add(new UnityYamlDocSummary(
                doc.ClassId, doc.FileId, isStripped, doc.ClassName, name, topKeys,
                guids.OrderBy(g => g, StringComparer.Ordinal).ToArray()));
        }

        return new UnityYamlInspectResult(full, true, matched, truncated, summaries);
    }

    private static string? ReadUnityVersion(string unityProjectRoot)
    {
        string path = Path.Combine(unityProjectRoot, "ProjectSettings", "ProjectVersion.txt");
        if (!File.Exists(path)) return null;
        foreach (string line in File.ReadLines(path))
        {
            if (line.StartsWith("m_EditorVersion:", StringComparison.Ordinal))
                return line["m_EditorVersion:".Length..].Trim();
        }
        return null;
    }

    private static string DetectRenderPipeline(string unityProjectRoot, IReadOnlyList<UnityPackageMappingEntry> mappings)
    {
        if (mappings.Any(m => m.SourceId.StartsWith("com.unity.render-pipelines.high-definition", StringComparison.OrdinalIgnoreCase)))
            return "HDRP";
        if (mappings.Any(m => m.SourceId.StartsWith("com.unity.render-pipelines.universal", StringComparison.OrdinalIgnoreCase)))
            return "URP";

        string gfx = Path.Combine(unityProjectRoot, "ProjectSettings", "GraphicsSettings.asset");
        if (File.Exists(gfx))
        {
            string text = File.ReadAllText(gfx);
            if (Regex.IsMatch(text, @"m_CustomRenderPipeline:\s*\{fileID:\s*[1-9]"))
                return "URP";
        }
        return "Built-in";
    }

    private static string? ReadShaderName(string shaderFile)
    {
        try
        {
            foreach (string line in File.ReadLines(shaderFile).Take(10))
            {
                Match m = Regex.Match(line, @"Shader\s+""([^""]+)""");
                if (m.Success) return m.Groups[1].Value;
            }
        }
        catch { }
        return null;
    }

    private static string? ReadMaterialShaderGuidFast(string matFile)
    {
        try
        {
            foreach (string line in File.ReadLines(matFile).Take(40))
            {
                if (!line.Contains("m_Shader:", StringComparison.Ordinal)) continue;
                Match m = Regex.Match(line, @"guid:\s*([0-9a-fA-F]{32})");
                if (m.Success) return m.Groups[1].Value.ToLowerInvariant();
            }
        }
        catch { }
        return null;
    }
}
