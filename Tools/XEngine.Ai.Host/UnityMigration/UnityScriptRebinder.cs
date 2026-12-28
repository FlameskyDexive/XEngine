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
using ChangeProvenance = XEngine.Data.Provenance.ChangeProvenance;

namespace XEngine.Ai.Host.UnityMigration;

/// <summary>
/// Post-script-porting rebinder: scans ported <c>.cs</c> files in the target XEngine project to
/// resolve <c>Namespace.ClassName, AssemblyName</c>, rebinds recorded custom MonoBehaviour entries
/// from <c>.xengine/migration/scene-script-bindings.json</c> onto their target <c>.scene</c> and
/// <c>.prefab</c> GameObjects, and generates native Echo ScriptableObject <c>.asset</c> files from
/// <c>.xengine/migration/scriptable-objects.json</c>.
/// </summary>
internal static partial class UnityScriptRebinder
{
    [GeneratedRegex(@"^\s*namespace\s+([A-Za-z_][A-Za-z0-9_.]*)", RegexOptions.Multiline)]
    private static partial Regex NamespaceRegex();

    [GeneratedRegex(@"\b(?:public|internal)\s+(?:sealed\s+|abstract\s+|partial\s+)*class\s+([A-Za-z_][A-Za-z0-9_]*)", RegexOptions.Multiline)]
    private static partial Regex ClassDeclRegex();

    public static async Task<UnityScriptRebindResult> RebindAsync(
        ProjectDescriptor targetProject,
        ChangeJournal journal,
        string? defaultAssemblyName,
        ChangeProvenance provenance,
        bool dryRun,
        CancellationToken cancellationToken = default)
    {
        string fallbackAsm = string.IsNullOrWhiteSpace(defaultAssemblyName)
            ? InferDefaultProjectAssembly(targetProject.ProjectRoot)
            : defaultAssemblyName.Trim();

        Dictionary<string, string> classIndex = IndexPortedScripts(targetProject.ProjectRoot, fallbackAsm);
        Dictionary<string, UnityGuidMapEntry> guidMap = UnityMigrationLedger.LoadGuidMap(targetProject.ProjectRoot);
        var warnings = new List<string>();

        int bindingsProcessed = 0, componentsRebound = 0, soGenerated = 0, unresolved = 0;

        // 1. Rebind MonoBehaviour bindings into .scene and .prefab files.
        string bindingsPath = UnityMigrationLedger.MigrationFilePath(
            targetProject.ProjectRoot, UnityMigrationLedger.SceneScriptBindingsFileName);
        if (File.Exists(bindingsPath))
        {
            List<SceneScriptBindingEntry> bindings = JsonSerializer.Deserialize<List<SceneScriptBindingEntry>>(
                File.ReadAllText(bindingsPath), UnityMigrationLedger.JsonOptions) ?? new();

            foreach (IGrouping<string, SceneScriptBindingEntry> byAsset in bindings.GroupBy(b => b.TargetAssetRelPath, StringComparer.OrdinalIgnoreCase))
            {
                cancellationToken.ThrowIfCancellationRequested();
                string assetAbs = targetProject.ResolveAssetPath(byAsset.Key);
                if (!File.Exists(assetAbs))
                {
                    warnings.Add($"Target asset '{byAsset.Key}' not found; skipping {byAsset.Count()} script binding(s).");
                    unresolved += byAsset.Count();
                    continue;
                }

                EchoObject root;
                try { root = EchoObject.ReadFromString(File.ReadAllText(assetAbs)); }
                catch (Exception ex)
                {
                    warnings.Add($"Could not parse '{byAsset.Key}' for script rebind: {ex.Message}");
                    unresolved += byAsset.Count();
                    continue;
                }

                bool dirty = false;
                foreach (SceneScriptBindingEntry entry in byAsset)
                {
                    bindingsProcessed++;
                    string? className = entry.ScriptClassName;
                    if (string.IsNullOrWhiteSpace(className) || !classIndex.TryGetValue(className, out string? fullType))
                    {
                        unresolved++;
                        warnings.Add($"Unresolved script '{className ?? entry.UnityScriptGuid}' on '{entry.GameObjectName}' in '{byAsset.Key}'.");
                        continue;
                    }

                    EchoObject? go = FindGameObjectInSceneOrPrefab(root, entry.GameObjectIdentifier, entry.GameObjectName);
                    if (go is null)
                    {
                        unresolved++;
                        warnings.Add($"GameObject '{entry.GameObjectName}' ({entry.GameObjectIdentifier}) not found in '{byAsset.Key}'.");
                        continue;
                    }

                    EchoObject comps = go["Components"];
                    EchoObject? existing = comps.List.FirstOrDefault(c =>
                        c.TryGet("$type", out EchoObject? t) && string.Equals(t!.StringValue, fullType, StringComparison.Ordinal));
                    EchoObject compNode = existing ?? ComponentRegistry.MakeMinimalNode(fullType);

                    ApplyFields(compNode, entry.SerializedFields, entry.AssetGuidRefs, guidMap);
                    if (existing is null)
                        comps.ListAdd(compNode);

                    componentsRebound++;
                    dirty = true;
                }

                if (dirty && !dryRun)
                {
                    if (byAsset.Key.EndsWith(".scene", StringComparison.OrdinalIgnoreCase))
                        EchoFacade.RebuildIdentifierArrays(root);
                    AssetCreateService.WriteTextAtomic(assetAbs, root.WriteToString());
                }
            }
        }

        // 2. Generate native Echo ScriptableObject .asset files for resolved entries.
        string soPath = UnityMigrationLedger.MigrationFilePath(
            targetProject.ProjectRoot, UnityMigrationLedger.ScriptableObjectsFileName);
        if (File.Exists(soPath))
        {
            List<UnitySceneConverter.ScriptableObjectLedgerEntry> entries =
                JsonSerializer.Deserialize<List<UnitySceneConverter.ScriptableObjectLedgerEntry>>(
                    File.ReadAllText(soPath), UnityMigrationLedger.JsonOptions) ?? new();

            foreach (UnitySceneConverter.ScriptableObjectLedgerEntry entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                bindingsProcessed++;
                if (string.IsNullOrWhiteSpace(entry.ScriptClassName)
                    || !classIndex.TryGetValue(entry.ScriptClassName, out string? fullType))
                {
                    unresolved++;
                    warnings.Add($"Unresolved ScriptableObject class '{entry.ScriptClassName ?? entry.UnityScriptGuid}' for '{entry.SourceAssetRelPath}'.");
                    continue;
                }

                EchoObject soEcho = EchoObject.NewCompound();
                soEcho["$type"] = new EchoObject(fullType);
                soEcho["Name"] = new EchoObject(Path.GetFileNameWithoutExtension(entry.DestAssetRelPath));
                ApplyFields(soEcho, entry.SerializedFields, entry.AssetGuidRefs, guidMap);

                string destAbs = targetProject.ResolveAssetPath(entry.DestAssetRelPath);
                string destMetaAbs = destAbs + ".meta";
                string engineGuid = AssetCreateService.ResolveGuidForWrite(destMetaAbs, preserveExisting: File.Exists(destAbs));

                if (!dryRun)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(destAbs)!);
                    AssetCreateService.WriteTextAtomic(destAbs, soEcho.WriteToString());
                    AssetCreateService.WriteMetaAtomic(destMetaAbs, engineGuid, "ScriptableObjectImporter", 1);
                }

                if (!string.IsNullOrEmpty(entry.UnityAssetGuid))
                {
                    guidMap[entry.UnityAssetGuid] = new UnityGuidMapEntry(
                        entry.UnityAssetGuid, entry.SourceAssetRelPath, entry.DestAssetRelPath,
                        engineGuid, "ScriptableObject", "ScriptableObjectImporter");
                }
                soGenerated++;
            }
        }

        if (!dryRun)
        {
            UnityMigrationLedger.SaveGuidMap(targetProject.ProjectRoot, guidMap);
            EchoObject delta = EchoObject.NewCompound();
            delta["operation"] = new EchoObject("unity_rebind_scripts");
            delta["summary"] = new EchoObject($"Rebound {componentsRebound} component(s) and generated {soGenerated} ScriptableObject asset(s) ({unresolved} unresolved).");
            await journal.AppendAsync("Assets", ProvenancedDelta.WithProvenance(delta, provenance), provenance, "", "", cancellationToken);
        }

        return new UnityScriptRebindResult(dryRun, bindingsProcessed, componentsRebound, soGenerated, unresolved, warnings);
    }

    private static void ApplyFields(
        EchoObject target,
        IReadOnlyDictionary<string, string> scalars,
        IReadOnlyDictionary<string, string> assetRefs,
        Dictionary<string, UnityGuidMapEntry> guidMap)
    {
        foreach (KeyValuePair<string, string> kv in scalars)
        {
            string val = kv.Value;
            if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int iv))
                target[kv.Key] = new EchoObject(iv);
            else if (float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out float fv))
                target[kv.Key] = new EchoObject(fv);
            else if (bool.TryParse(val, out bool bv))
                target[kv.Key] = new EchoObject(bv);
            else
                target[kv.Key] = new EchoObject(val);
        }

        foreach (KeyValuePair<string, string> kv in assetRefs)
        {
            string resolved = kv.Value;
            if (resolved.StartsWith("unity:", StringComparison.OrdinalIgnoreCase))
            {
                string uGuid = resolved["unity:".Length..];
                if (guidMap.TryGetValue(uGuid, out UnityGuidMapEntry? mapped))
                    resolved = mapped.XEngineGuid;
                else
                    continue;
            }
            target[kv.Key] = UnityComponentMapper.MakeAssetRef(resolved);
        }
    }

    private static EchoObject? FindGameObjectInSceneOrPrefab(EchoObject root, string identifier, string name)
    {
        if (root.TryGet("serializeObj", out _))
        {
            EchoObject? byId = EchoFacade.FindGameObject(root, identifier);
            if (byId is not null) return byId;
            return EchoFacade.EnumerateGameObjects(root).FirstOrDefault(g =>
                g.TryGet("Name", out EchoObject? n) && string.Equals(n!.StringValue, name, StringComparison.Ordinal));
        }
        return FindGameObjectRecursive(root, identifier) ?? FindGameObjectByNameRecursive(root, name);
    }

    private static EchoObject? FindGameObjectRecursive(EchoObject node, string identifier)
    {
        if (node.TagType != EchoType.Compound) return null;
        if (node.TryGet("Identifier", out EchoObject? id) && string.Equals(id!.StringValue, identifier, StringComparison.OrdinalIgnoreCase))
            return node;
        if (node.TryGet("Children", out EchoObject? ch) && ch!.TagType == EchoType.List)
        {
            foreach (EchoObject child in ch.List)
            {
                EchoObject? hit = FindGameObjectRecursive(child, identifier);
                if (hit is not null) return hit;
            }
        }
        return null;
    }

    private static EchoObject? FindGameObjectByNameRecursive(EchoObject node, string name)
    {
        if (node.TagType != EchoType.Compound) return null;
        if (node.TryGet("Name", out EchoObject? n) && string.Equals(n!.StringValue, name, StringComparison.Ordinal))
            return node;
        if (node.TryGet("Children", out EchoObject? ch) && ch!.TagType == EchoType.List)
        {
            foreach (EchoObject child in ch.List)
            {
                EchoObject? hit = FindGameObjectByNameRecursive(child, name);
                if (hit is not null) return hit;
            }
        }
        return null;
    }

    internal static Dictionary<string, string> IndexPortedScripts(string projectRoot, string defaultAssembly)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        string assetsDir = Path.Combine(projectRoot, "Assets");
        if (!Directory.Exists(assetsDir)) return map;

        // Discover nearest .asmdef name per folder.
        var asmdefs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string asmFile in Directory.EnumerateFiles(assetsDir, "*.asmdef", SearchOption.AllDirectories))
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(asmFile));
                if (doc.RootElement.TryGetProperty("name", out JsonElement n) && n.ValueKind == JsonValueKind.String)
                    asmdefs[Path.GetDirectoryName(asmFile)!] = n.GetString()!;
            }
            catch { /* ignore */ }
        }

        foreach (string csFile in Directory.EnumerateFiles(assetsDir, "*.cs", SearchOption.AllDirectories))
        {
            string text;
            try { text = File.ReadAllText(csFile); }
            catch { continue; }

            string asmName = ResolveAssemblyForFile(Path.GetDirectoryName(csFile)!, assetsDir, asmdefs, defaultAssembly);
            Match nsMatch = NamespaceRegex().Match(text);
            string ns = nsMatch.Success ? nsMatch.Groups[1].Value : string.Empty;

            foreach (Match cm in ClassDeclRegex().Matches(text))
            {
                string cls = cm.Groups[1].Value;
                string qualified = string.IsNullOrEmpty(ns) ? $"{cls}, {asmName}" : $"{ns}.{cls}, {asmName}";
                map.TryAdd(cls, qualified);
            }
        }
        return map;
    }

    private static string ResolveAssemblyForFile(
        string dir, string stopRoot, Dictionary<string, string> asmdefs, string fallback)
    {
        string? cur = dir;
        while (!string.IsNullOrEmpty(cur) && cur.Length >= stopRoot.Length)
        {
            if (asmdefs.TryGetValue(cur, out string? name)) return name;
            string? parent = Path.GetDirectoryName(cur);
            if (parent == cur) break;
            cur = parent;
        }
        return fallback;
    }

    private static string InferDefaultProjectAssembly(string projectRoot)
    {
        string? xengineFile = Directory.EnumerateFiles(projectRoot, "*.xengine", SearchOption.TopDirectoryOnly).FirstOrDefault();
        return xengineFile is not null
            ? Path.GetFileNameWithoutExtension(xengineFile)
            : "Assembly-CSharp";
    }
}
