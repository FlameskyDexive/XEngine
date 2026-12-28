using System;
using System.Collections.Generic;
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
/// Migrates Unity <c>ProjectSettings/*.asset</c> (Tags &amp; Layers, Physics, Time, Build, Player)
/// into native XEngine <c>ProjectSettings/*.yaml</c> Echo YAML files.
/// </summary>
internal static class UnitySettingsMigrator
{
    public static async Task<UnitySettingsMigrationResult> MigrateAsync(
        string unityProjectRoot,
        ProjectDescriptor targetProject,
        ProjectSettingsService settingsService,
        string? sectionsCsv,
        ChangeProvenance provenance,
        bool dryRun,
        CancellationToken cancellationToken = default)
    {
        string root = UnityMigrationLedger.RequireUnityProjectRoot(unityProjectRoot);
        string srcSettingsDir = Path.Combine(root, "ProjectSettings");
        HashSet<string> sections = string.IsNullOrWhiteSpace(sectionsCsv)
            ? new HashSet<string>(["tags", "physics", "time", "build", "player"], StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(
                sectionsCsv.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                StringComparer.OrdinalIgnoreCase);

        var migrated = new List<string>();
        var updatedFiles = new List<string>();
        var warnings = new List<string>();

        if (sections.Contains("tags"))
        {
            string tagAsset = Path.Combine(srcSettingsDir, "TagManager.asset");
            if (File.Exists(tagAsset))
            {
                await MigrateTagsAndLayersAsync(tagAsset, targetProject.ProjectRoot, settingsService,
                    provenance, dryRun, migrated, updatedFiles, warnings, cancellationToken);
            }
            else warnings.Add("ProjectSettings/TagManager.asset not found — skipped tags/layers.");
        }

        if (sections.Contains("physics"))
        {
            string physAsset = Path.Combine(srcSettingsDir, "DynamicsManager.asset");
            if (File.Exists(physAsset))
            {
                await MigratePhysicsAsync(physAsset, targetProject.ProjectRoot, settingsService,
                    provenance, dryRun, migrated, updatedFiles, warnings, cancellationToken);
            }
            else warnings.Add("ProjectSettings/DynamicsManager.asset not found — skipped physics.");
        }

        if (sections.Contains("time"))
        {
            string timeAsset = Path.Combine(srcSettingsDir, "TimeManager.asset");
            if (File.Exists(timeAsset))
            {
                await MigrateTimeAsync(timeAsset, targetProject.ProjectRoot, settingsService,
                    provenance, dryRun, migrated, updatedFiles, warnings, cancellationToken);
            }
            else warnings.Add("ProjectSettings/TimeManager.asset not found — skipped time.");
        }

        if (sections.Contains("player"))
        {
            string playerAsset = Path.Combine(srcSettingsDir, "ProjectSettings.asset");
            if (File.Exists(playerAsset))
            {
                await MigratePlayerAsync(playerAsset, targetProject.ProjectRoot, settingsService,
                    provenance, dryRun, migrated, updatedFiles, warnings, cancellationToken);
            }
            else warnings.Add("ProjectSettings/ProjectSettings.asset not found — skipped player settings.");
        }

        if (sections.Contains("build"))
        {
            string buildAsset = Path.Combine(srcSettingsDir, "EditorBuildSettings.asset");
            if (File.Exists(buildAsset))
            {
                await MigrateBuildSettingsAsync(buildAsset, targetProject.ProjectRoot, settingsService,
                    provenance, dryRun, migrated, updatedFiles, warnings, cancellationToken);
            }
            else warnings.Add("ProjectSettings/EditorBuildSettings.asset not found — skipped build scenes.");
        }

        return new UnitySettingsMigrationResult(root, dryRun, migrated, updatedFiles, warnings);
    }

    private static async Task MigrateTagsAndLayersAsync(
        string tagAssetPath, string targetRoot, ProjectSettingsService settingsService,
        ChangeProvenance provenance, bool dryRun, List<string> migrated, List<string> updatedFiles,
        List<string> warnings, CancellationToken ct)
    {
        UnityYamlDocument? doc = UnityYaml.ParseFile(tagAssetPath).FirstOrDefault(d => d.ClassId == 78);
        if (doc is null) { warnings.Add("TagManager.asset has no Class 78 document."); return; }

        var unityTags = doc.Root["tags"]?.List?
            .Select(n => n.Scalar ?? "")
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .ToList() ?? new List<string>();
        var unityLayers = doc.Root["layers"]?.List?
            .Select(n => n.Scalar ?? "")
            .ToList() ?? new List<string>();

        SceneWriteResult res = await settingsService.MutateAsync(
            targetRoot, "tags",
            defaultFactory: BuildDefaultTagsAndLayers,
            mutator: root =>
            {
                EchoObject tagsList = GetOrCreateStringList(root, "Tags", "$values", DefaultEngineTags());
                var existingTags = new HashSet<string>(
                    tagsList.List.Where(x => x.TagType == EchoType.String).Select(x => x.StringValue),
                    StringComparer.Ordinal);
                foreach (string t in unityTags)
                    if (existingTags.Add(t)) tagsList.ListAdd(new EchoObject(t));

                EchoObject layersList = GetOrCreateStringList(root, "Layers", "array", DefaultEngineLayers());
                while (layersList.List.Count < 32) layersList.ListAdd(new EchoObject(""));
                for (int i = 0; i < Math.Min(32, unityLayers.Count); i++)
                {
                    // Preserve engine built-in layers 0..4 unless empty, always copy user layers 5..31.
                    if (string.IsNullOrWhiteSpace(unityLayers[i])) continue;
                    if (i < 5 && !string.IsNullOrWhiteSpace(layersList.List[i].StringValue)) continue;
                    layersList.List[i] = new EchoObject(unityLayers[i]);
                }
            },
            summary: $"Migrated {unityTags.Count} custom tags and {unityLayers.Count(l => !string.IsNullOrWhiteSpace(l))} layers.",
            provenance: provenance,
            dryRun: dryRun,
            cancellationToken: ct);

        migrated.Add("tags");
        updatedFiles.Add(res.TargetAsset);
    }

    private static async Task MigratePhysicsAsync(
        string physAssetPath, string targetRoot, ProjectSettingsService settingsService,
        ChangeProvenance provenance, bool dryRun, List<string> migrated, List<string> updatedFiles,
        List<string> warnings, CancellationToken ct)
    {
        UnityYamlDocument? doc = UnityYaml.ParseFile(physAssetPath).FirstOrDefault(d => d.ClassId == 55);
        if (doc is null) { warnings.Add("DynamicsManager.asset has no Class 55 document."); return; }

        UnityYamlNode? grav = doc.Root["m_Gravity"];
        float gx = grav?.FloatOf("x", 0f) ?? 0f;
        float gy = grav?.FloatOf("y", -9.81f) ?? -9.81f;
        float gz = grav?.FloatOf("z", 0f) ?? 0f;
        float bounce = doc.Root.FloatOf("m_BounceThreshold", 1f);
        bool queriesHitTriggers = (doc.Root.ScalarOf("m_QueriesHitTriggers") ?? "1") != "0";
        List<UnityYamlNode>? matrix = doc.Root["m_LayerCollisionMatrix"]?.List;

        SceneWriteResult res = await settingsService.MutateAsync(
            targetRoot, "physics",
            defaultFactory: BuildDefaultPhysics,
            mutator: root =>
            {
                root["GravityX"] = new EchoObject(gx);
                root["GravityY"] = new EchoObject(gy);
                root["GravityZ"] = new EchoObject(gz);
                root["BounceThreshold"] = new EchoObject(bounce);
                root["QueriesHitTriggers"] = new EchoObject(queriesHitTriggers);
                if (matrix is { Count: > 0 })
                {
                    EchoObject rows = GetOrCreateUIntList(root, "CollisionMatrixRows", "array");
                    rows.List.Clear();
                    for (int i = 0; i < 32; i++)
                    {
                        long mask = i < matrix.Count ? (long.TryParse(matrix[i].Scalar, out long v) ? v : 4294967295L) : 4294967295L;
                        rows.ListAdd(new EchoObject(mask));
                    }
                }
            },
            summary: $"Migrated Physics gravity=({gx},{gy},{gz}), bounce={bounce}, matrix={(matrix?.Count ?? 0)} rows.",
            provenance: provenance,
            dryRun: dryRun,
            cancellationToken: ct);

        migrated.Add("physics");
        updatedFiles.Add(res.TargetAsset);
    }

    private static async Task MigrateTimeAsync(
        string timeAssetPath, string targetRoot, ProjectSettingsService settingsService,
        ChangeProvenance provenance, bool dryRun, List<string> migrated, List<string> updatedFiles,
        List<string> warnings, CancellationToken ct)
    {
        UnityYamlDocument? doc = UnityYaml.ParseFile(timeAssetPath).FirstOrDefault(d => d.ClassId == 5);
        if (doc is null) { warnings.Add("TimeManager.asset has no Class 5 document."); return; }

        float fixedStep = doc.Root.FloatOf("Fixed Timestep", 0.02f);
        float maxStep = doc.Root.FloatOf("Maximum Allowed Timestep", 0.3333333f);
        float timeScale = doc.Root.FloatOf("m_TimeScale", 1f);

        SceneWriteResult res = await settingsService.MutateAsync(
            targetRoot, "time",
            defaultFactory: () =>
            {
                EchoObject c = EchoObject.NewCompound();
                c["$id"] = new EchoObject(1);
                c["$type"] = new EchoObject("XEngine.Editor.Projects.Settings.TimeSettings, XEngine.Editor");
                return c;
            },
            mutator: root =>
            {
                root["FixedTimestep"] = new EchoObject(fixedStep);
                root["MaxAllowedTimestep"] = new EchoObject(maxStep);
                root["TimeScale"] = new EchoObject(timeScale);
            },
            summary: $"Migrated Time settings (fixedTimestep={fixedStep}, timeScale={timeScale}).",
            provenance: provenance,
            dryRun: dryRun,
            cancellationToken: ct);

        migrated.Add("time");
        updatedFiles.Add(res.TargetAsset);
    }

    private static async Task MigratePlayerAsync(
        string playerAssetPath, string targetRoot, ProjectSettingsService settingsService,
        ChangeProvenance provenance, bool dryRun, List<string> migrated, List<string> updatedFiles,
        List<string> warnings, CancellationToken ct)
    {
        UnityYamlDocument? doc = UnityYaml.ParseFile(playerAssetPath).FirstOrDefault(d => d.ClassId == 129);
        if (doc is null) { warnings.Add("ProjectSettings.asset has no Class 129 document."); return; }

        string company = doc.Root.ScalarOf("companyName") ?? "";
        string product = doc.Root.ScalarOf("productName") ?? "";
        string version = doc.Root.ScalarOf("bundleVersion") ?? "0.1.0";
        int width = (int)doc.Root.LongOf("defaultScreenWidth", 1280);
        int height = (int)doc.Root.LongOf("defaultScreenHeight", 720);

        SceneWriteResult res = await settingsService.MutateAsync(
            targetRoot, "player",
            defaultFactory: () =>
            {
                EchoObject c = EchoObject.NewCompound();
                c["$id"] = new EchoObject(1);
                c["$type"] = new EchoObject("XEngine.Editor.Projects.Settings.PlayerSettings, XEngine.Editor");
                return c;
            },
            mutator: root =>
            {
                if (!string.IsNullOrWhiteSpace(company)) root["CompanyName"] = new EchoObject(company);
                if (!string.IsNullOrWhiteSpace(product)) root["ProductName"] = new EchoObject(product);
                if (!string.IsNullOrWhiteSpace(version)) root["Version"] = new EchoObject(version);
                if (width > 0) root["DefaultScreenWidth"] = new EchoObject(width);
                if (height > 0) root["DefaultScreenHeight"] = new EchoObject(height);
            },
            summary: $"Migrated Player settings (product='{product}', version='{version}', {width}x{height}).",
            provenance: provenance,
            dryRun: dryRun,
            cancellationToken: ct);

        migrated.Add("player");
        updatedFiles.Add(res.TargetAsset);
    }

    private static async Task MigrateBuildSettingsAsync(
        string buildAssetPath, string targetRoot, ProjectSettingsService settingsService,
        ChangeProvenance provenance, bool dryRun, List<string> migrated, List<string> updatedFiles,
        List<string> warnings, CancellationToken ct)
    {
        UnityYamlDocument? doc = UnityYaml.ParseFile(buildAssetPath).FirstOrDefault(d => d.ClassId == 1045);
        if (doc is null) { warnings.Add("EditorBuildSettings.asset has no Class 1045 document."); return; }

        var scenes = new List<string>();
        foreach (UnityYamlNode entry in doc.Root["m_Scenes"]?.List ?? new List<UnityYamlNode>())
        {
            if (entry.ScalarOf("enabled") == "0") continue;
            string? path = entry.ScalarOf("path");
            if (string.IsNullOrWhiteSpace(path)) continue;
            string converted = path.Replace('\\', '/');
            if (converted.EndsWith(".unity", StringComparison.OrdinalIgnoreCase))
                converted = converted[..^".unity".Length] + ".scene";
            scenes.Add(converted);
        }

        if (scenes.Count == 0)
        {
            warnings.Add("EditorBuildSettings.asset contained no enabled scenes.");
            return;
        }

        // Write planned build-scene order to migration ledger and update Build.yaml if present.
        if (!dryRun)
        {
            UnityMigrationLedger.WriteJsonAtomic(
                UnityMigrationLedger.MigrationFilePath(targetRoot, "build-scenes.json"),
                new { scenes });
        }

        SceneWriteResult res = await settingsService.MutateAsync(
            targetRoot, "build",
            defaultFactory: () =>
            {
                EchoObject c = EchoObject.NewCompound();
                c["$id"] = new EchoObject(1);
                c["$type"] = new EchoObject("XEngine.Editor.Projects.Settings.BuildSettings, XEngine.Editor");
                return c;
            },
            mutator: root =>
            {
                EchoObject list = GetOrCreateStringList(root, "Scenes", "$values", []);
                list.List.Clear();
                foreach (string s in scenes) list.ListAdd(new EchoObject(s));
            },
            summary: $"Migrated {scenes.Count} enabled build scene(s).",
            provenance: provenance,
            dryRun: dryRun,
            cancellationToken: ct);

        migrated.Add("build");
        updatedFiles.Add(res.TargetAsset);
    }

    private static EchoObject BuildDefaultTagsAndLayers()
    {
        EchoObject root = EchoObject.NewCompound();
        root["$id"] = new EchoObject(1);
        root["$type"] = new EchoObject("XEngine.Editor.Projects.Settings.TagsAndLayersSettings, XEngine.Editor");
        GetOrCreateStringList(root, "Tags", "$values", DefaultEngineTags());
        GetOrCreateStringList(root, "Layers", "array", DefaultEngineLayers());
        return root;
    }

    private static EchoObject BuildDefaultPhysics()
    {
        EchoObject root = EchoObject.NewCompound();
        root["$id"] = new EchoObject(1);
        root["$type"] = new EchoObject("XEngine.Editor.Projects.Settings.PhysicsSettings, XEngine.Editor");
        root["GravityX"] = new EchoObject(0f);
        root["GravityY"] = new EchoObject(-9.81f);
        root["GravityZ"] = new EchoObject(0f);
        root["BounceThreshold"] = new EchoObject(1f);
        root["QueriesHitTriggers"] = new EchoObject(true);
        return root;
    }

    private static EchoObject GetOrCreateStringList(EchoObject root, string fieldName, string innerKey, IReadOnlyList<string> defaults)
    {
        if (root.TryGet(fieldName, out EchoObject? existing) && existing is not null)
        {
            if (existing.TagType == EchoType.List) return existing;
            if (existing.TagType == EchoType.Compound && existing.TryGet(innerKey, out EchoObject? inner) && inner!.TagType == EchoType.List)
                return inner;
        }
        EchoObject wrapper = EchoObject.NewCompound();
        EchoObject list = EchoObject.NewList();
        foreach (string item in defaults) list.ListAdd(new EchoObject(item));
        wrapper[innerKey] = list;
        root[fieldName] = wrapper;
        return list;
    }

    private static EchoObject GetOrCreateUIntList(EchoObject root, string fieldName, string innerKey)
    {
        if (root.TryGet(fieldName, out EchoObject? existing) && existing is not null)
        {
            if (existing.TagType == EchoType.List) return existing;
            if (existing.TagType == EchoType.Compound && existing.TryGet(innerKey, out EchoObject? inner) && inner!.TagType == EchoType.List)
                return inner;
        }
        EchoObject wrapper = EchoObject.NewCompound();
        EchoObject list = EchoObject.NewList();
        wrapper[innerKey] = list;
        root[fieldName] = wrapper;
        return list;
    }

    private static string[] DefaultEngineTags() =>
        ["Untagged", "Main Camera", "Player", "Editor Only", "Re-spawn", "Finish", "Game Controller"];

    private static string[] DefaultEngineLayers()
    {
        var arr = new string[32];
        arr[0] = "Default";
        arr[1] = "TransparentFX";
        arr[2] = "Ignore Raycast";
        arr[3] = "Water";
        arr[4] = "UI";
        for (int i = 5; i < 32; i++) arr[i] = "";
        return arr;
    }
}
