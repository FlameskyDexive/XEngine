using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using XEngine.Ai.Protocol;
using XEngine.Echo;

namespace XEngine.Ai.Host.UnityMigration;

/// <summary>
/// Full offline integrity verifier (<c>unity-verify</c> / <c>unity_verify</c>) for migrated
/// XEngine projects. Checks all Echo source assets under <c>Assets/</c> for dangling
/// <c>AssetID</c> references (against project <c>.meta</c> GUIDs, Clay model subassets, and
/// <see cref="BuiltInShaderCatalog"/>), missing scripts, invalid shaders, animator controller
/// diagnostics, and unmaterialized/unbound migration ledgers.
/// </summary>
internal static class UnityMigrationVerifier
{
    private static readonly HashSet<string> EchoAssetExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".scene", ".prefab", ".mat", ".controller", ".overrideController",
        ".anim", ".pipeline", ".renderer", ".volumeprofile", ".asset",
    };

    private static readonly HashSet<string> ModelExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".fbx", ".glb", ".gltf", ".obj",
    };

    public static UnityVerifyResult Verify(
        ProjectDescriptor project,
        string? scopeFolder = null,
        bool strict = false,
        bool writeReport = true)
    {
        string assetsRoot = Path.Combine(project.ProjectRoot, "Assets");
        string scanRoot = assetsRoot;
        if (!string.IsNullOrWhiteSpace(scopeFolder))
        {
            string clean = UnityMigrationLedger.NormalizeRelPath(scopeFolder);
            scanRoot = clean.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) || clean.Equals("Assets", StringComparison.OrdinalIgnoreCase)
                ? Path.Combine(project.ProjectRoot, clean.Replace('/', Path.DirectorySeparatorChar))
                : Path.Combine(assetsRoot, clean.Replace('/', Path.DirectorySeparatorChar));
        }

        // 1. Collect all valid GUIDs in the project (Assets/**/*.meta + Packages/**/*.meta + Clay model subassets).
        var validGuids = new HashSet<Guid>();
        CollectMetaGuids(assetsRoot, validGuids);
        string packagesDir = Path.Combine(project.ProjectRoot, "Packages");
        if (Directory.Exists(packagesDir))
            CollectMetaGuids(packagesDir, validGuids);
        CollectModelSubAssetGuids(assetsRoot, project.ProjectRoot, validGuids);

        Guid invalidShaderGuid = BuiltInShaderCatalog.GuidForShader("Invalid");
        var issues = new List<UnityVerifyIssue>();
        int assetsScanned = 0, danglingGuids = 0, missingScripts = 0, invalidMaterials = 0, animatorIssues = 0;

        if (Directory.Exists(scanRoot))
        {
            foreach (string file in Directory.EnumerateFiles(scanRoot, "*", SearchOption.AllDirectories))
            {
                string ext = Path.GetExtension(file);
                if (!EchoAssetExtensions.Contains(ext)) continue;

                string rel = Path.GetRelativePath(project.ProjectRoot, file).Replace('\\', '/');
                assetsScanned++;

                string text;
                EchoObject root;
                try
                {
                    text = File.ReadAllText(file);
                    root = EchoObject.ReadFromString(text);
                }
                catch (Exception ex)
                {
                    issues.Add(new UnityVerifyIssue("error", "unparseable-echo", rel, $"Failed to parse Echo asset: {ex.Message}"));
                    continue;
                }

                // 2a. Check AssetID references across the Echo tree.
                CheckAssetRefsRecursive(root, rel, validGuids, issues, ref danglingGuids);

                // 2b. Check materials for Invalid or empty shader.
                if (ext.Equals(".mat", StringComparison.OrdinalIgnoreCase))
                {
                    string? shaderIdStr = ReadAssetId(root, "_shader");
                    if (string.IsNullOrWhiteSpace(shaderIdStr)
                        || !Guid.TryParse(shaderIdStr, out Guid shGuid)
                        || shGuid == Guid.Empty
                        || shGuid == invalidShaderGuid)
                    {
                        invalidMaterials++;
                        issues.Add(new UnityVerifyIssue("error", "invalid-material-shader", rel,
                            $"Material '{rel}' references an empty or Default/Invalid shader ('{shaderIdStr}')."));
                    }
                }

                // 2c. Check scenes and prefabs for MissingMonoBehaviour / MissingMonobehaviour.
                if (ext.Equals(".scene", StringComparison.OrdinalIgnoreCase)
                    || ext.Equals(".prefab", StringComparison.OrdinalIgnoreCase))
                {
                    CheckMissingScriptsRecursive(root, rel, issues, ref missingScripts);
                }

                // 2d. Validate AnimatorControllers.
                if (ext.Equals(".controller", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        AnimatorValidateResult val = AnimationAssetOps.ValidateController(text, rel);
                        foreach (AnimatorDiagnostic d in val.Diagnostics)
                        {
                            if (d.Severity == "error")
                            {
                                animatorIssues++;
                                issues.Add(new UnityVerifyIssue("error", "animator-" + d.Code, rel, d.Message));
                            }
                            else
                            {
                                issues.Add(new UnityVerifyIssue("warning", "animator-" + d.Code, rel, d.Message));
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        animatorIssues++;
                        issues.Add(new UnityVerifyIssue("error", "animator-validate-exception", rel, ex.Message));
                    }
                }
            }
        }

        // 3. Check migration ledgers for pending work (unmapped shaders, pending script bindings, unmaterialized recipes).
        int pendingUnmappedShaders = InspectUnmappedShadersLedger(project.ProjectRoot, issues);
        int pendingScriptBindings = InspectScriptBindingsLedger(project.ProjectRoot, issues);
        InspectRecipesLedger(project.ProjectRoot, issues);

        int errorCount = issues.Count(i => i.Severity == "error");
        int warningCount = issues.Count(i => i.Severity == "warning");
        bool passed = strict ? (errorCount == 0 && warningCount == 0) : (errorCount == 0);

        string? reportPath = null;
        var result = new UnityVerifyResult(
            passed, assetsScanned, errorCount, warningCount,
            danglingGuids, missingScripts, invalidMaterials, animatorIssues,
            pendingScriptBindings, pendingUnmappedShaders, issues, null);

        if (writeReport)
        {
            reportPath = UnityMigrationLedger.MigrationFilePath(project.ProjectRoot, UnityMigrationLedger.VerifyReportFileName);
            result = result with { ReportPath = reportPath };
            UnityMigrationLedger.WriteJsonAtomic(reportPath, result);
        }

        return result;
    }

    private static void CollectMetaGuids(string rootDir, HashSet<Guid> validGuids)
    {
        if (!Directory.Exists(rootDir)) return;
        foreach (string meta in Directory.EnumerateFiles(rootDir, "*.meta", SearchOption.AllDirectories))
        {
            try
            {
                EchoObject m = EchoObject.ReadFromString(File.ReadAllText(meta));
                if (m.TryGet("guid", out EchoObject? g) && g!.TagType == EchoType.String && Guid.TryParse(g.StringValue, out Guid parsed))
                    validGuids.Add(parsed);
            }
            catch { /* ignore malformed meta */ }
        }
    }

    private static void CollectModelSubAssetGuids(string assetsRoot, string projectRoot, HashSet<Guid> validGuids)
    {
        if (!Directory.Exists(assetsRoot)) return;
        foreach (string file in Directory.EnumerateFiles(assetsRoot, "*", SearchOption.AllDirectories))
        {
            if (!ModelExtensions.Contains(Path.GetExtension(file))) continue;
            if (!File.Exists(file + ".meta")) continue;
            string rel = Path.GetRelativePath(projectRoot, file).Replace('\\', '/');
            try
            {
                SubAssetList subs = SubAssetResolver.Resolve(file, rel);
                foreach (SubAssetInfo s in subs.SubAssets)
                {
                    if (Guid.TryParse(s.Guid, out Guid parsed))
                        validGuids.Add(parsed);
                }
            }
            catch { /* ignore non-readable synthetic model fixtures */ }
        }
    }

    private static void CheckAssetRefsRecursive(
        EchoObject node,
        string assetRelPath,
        HashSet<Guid> validGuids,
        List<UnityVerifyIssue> issues,
        ref int danglingGuids)
    {
        if (node.TagType == EchoType.Compound)
        {
            // Skip MonoBehaviour base AssetID tag (component identity slot, always 0000... unless prefab-linked).
            bool isComponentNode = node.TryGet("$type", out EchoObject? t) && t!.TagType == EchoType.String
                && node.TryGet("_identifier", out _);

            if (!isComponentNode && node.TryGet("AssetID", out EchoObject? aid))
            {
                string? raw = ExtractGuidString(aid!);
                if (!string.IsNullOrWhiteSpace(raw) && Guid.TryParse(raw, out Guid g) && g != Guid.Empty)
                {
                    if (!validGuids.Contains(g) && !BuiltInShaderCatalog.IsKnownBuiltIn(g))
                    {
                        danglingGuids++;
                        issues.Add(new UnityVerifyIssue("error", "dangling-guid", assetRelPath,
                            $"Asset '{assetRelPath}' references unknown GUID '{g}'."));
                    }
                }
            }

            foreach (string key in node.GetNames())
            {
                if (key == "AssetID" && !isComponentNode) continue;
                CheckAssetRefsRecursive(node.Get(key)!, assetRelPath, validGuids, issues, ref danglingGuids);
            }
        }
        else if (node.TagType == EchoType.List)
        {
            foreach (EchoObject item in node.List)
                CheckAssetRefsRecursive(item, assetRelPath, validGuids, issues, ref danglingGuids);
        }
    }

    private static void CheckMissingScriptsRecursive(
        EchoObject node,
        string assetRelPath,
        List<UnityVerifyIssue> issues,
        ref int missingScripts)
    {
        if (node.TagType == EchoType.Compound)
        {
            if (node.TryGet("$type", out EchoObject? t) && t!.TagType == EchoType.String
                && t.StringValue.Contains("MissingMono", StringComparison.OrdinalIgnoreCase))
            {
                missingScripts++;
                issues.Add(new UnityVerifyIssue("error", "missing-script", assetRelPath,
                    $"Found '{t.StringValue}' component in '{assetRelPath}'."));
            }
            foreach (string key in node.GetNames())
                CheckMissingScriptsRecursive(node.Get(key)!, assetRelPath, issues, ref missingScripts);
        }
        else if (node.TagType == EchoType.List)
        {
            foreach (EchoObject item in node.List)
                CheckMissingScriptsRecursive(item, assetRelPath, issues, ref missingScripts);
        }
    }

    private static int InspectUnmappedShadersLedger(string projectRoot, List<UnityVerifyIssue> issues)
    {
        string path = UnityMigrationLedger.MigrationFilePath(projectRoot, UnityMigrationLedger.UnmappedShadersFileName);
        if (!File.Exists(path)) return 0;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.TryGetProperty("unmappedCount", out JsonElement cnt) && cnt.TryGetInt32(out int count) && count > 0)
            {
                issues.Add(new UnityVerifyIssue("warning", "unmapped-shaders", ".xengine/migration/unmapped-shaders.json",
                    $"{count} Unity shader(s) fell back to Default/Standard; review shader-map.json and re-run unity-convert-materials."));
                return count;
            }
        }
        catch { /* ignore */ }
        return 0;
    }

    private static int InspectScriptBindingsLedger(string projectRoot, List<UnityVerifyIssue> issues)
    {
        string path = UnityMigrationLedger.MigrationFilePath(projectRoot, UnityMigrationLedger.SceneScriptBindingsFileName);
        if (!File.Exists(path)) return 0;
        try
        {
            List<SceneScriptBindingEntry> bindings = JsonSerializer.Deserialize<List<SceneScriptBindingEntry>>(
                File.ReadAllText(path), UnityMigrationLedger.JsonOptions) ?? new();
            if (bindings.Count == 0) return 0;

            var ported = UnityScriptRebinder.IndexPortedScripts(projectRoot, "Game");
            int unbound = bindings.Count(b => string.IsNullOrWhiteSpace(b.ScriptClassName) || !ported.ContainsKey(b.ScriptClassName));
            if (unbound > 0)
            {
                issues.Add(new UnityVerifyIssue("warning", "pending-script-bindings", ".xengine/migration/scene-script-bindings.json",
                    $"{unbound} of {bindings.Count} custom MonoBehaviour binding(s) await C# script porting + unity-rebind-scripts."));
            }
            return unbound;
        }
        catch { return 0; }
    }

    private static void InspectRecipesLedger(string projectRoot, List<UnityVerifyIssue> issues)
    {
        string path = UnityMigrationLedger.MigrationFilePath(projectRoot, UnityMigrationLedger.ModelPrefabRecipesFileName);
        if (!File.Exists(path)) return;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
            if (!doc.RootElement.TryGetProperty("recipes", out JsonElement arr) || arr.ValueKind != JsonValueKind.Array)
                return;
            int missing = 0;
            foreach (JsonElement r in arr.EnumerateArray())
            {
                string? outRel = r.TryGetProperty("outputPrefabRelPath", out var p) ? p.GetString() : null;
                if (string.IsNullOrWhiteSpace(outRel)) continue;
                string abs = Path.Combine(projectRoot, outRel.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(abs)) missing++;
            }
            if (missing > 0)
            {
                issues.Add(new UnityVerifyIssue("warning", "unmaterialized-model-prefabs", ".xengine/migration/model-prefab-recipes.json",
                    $"{missing} model-backed prefab recipe(s) have not been materialized yet. Run XEngine.Editor --materialize-prefabs or runtime_model_prefab_materialize."));
            }
        }
        catch { /* ignore */ }
    }

    private static string? ReadAssetId(EchoObject root, string field)
    {
        if (!root.TryGet(field, out EchoObject? node) || node is null) return null;
        if (node.TagType == EchoType.String) return node.StringValue;
        if (node.TryGet("AssetID", out EchoObject? id) && id is not null)
            return ExtractGuidString(id);
        return null;
    }

    private static string? ExtractGuidString(EchoObject node)
    {
        if (node.TagType == EchoType.String) return node.StringValue;
        if (node.TryGet("$v", out EchoObject? v) && v is not null && v.TagType == EchoType.String)
            return v.StringValue;
        return null;
    }
}
