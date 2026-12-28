using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XEngine.Ai.Protocol;
using XEngine.Data.Provenance;
using XEngine.Echo;
using XEngine.UnityImporter.Editor;
using ChangeProvenance = XEngine.Data.Provenance.ChangeProvenance;

namespace XEngine.Ai.Host.UnityMigration;

/// <summary>
/// Converts Unity YAML <c>.prefab</c> files into native XEngine Echo <c>.prefab</c> files
/// (direct path for static/component/VFX/UGUI→XGUI/CameraRig prefabs) or emits authoritative
/// <see cref="ModelPrefabRecipe"/> records into <c>.xengine/migration/model-prefab-recipes.json</c>
/// for skinned FBX/glTF-backed character prefabs so <c>ModelPrefabMaterializer</c> preserves Clay's
/// exact skeleton and bind poses.
/// </summary>
internal static class UnityPrefabConverter
{
    public static async Task<UnityPrefabConvertResult> ConvertAsync(
        string unityProjectRoot,
        ProjectDescriptor targetProject,
        ChangeJournal journal,
        string destinationRootRel,
        string? includeGlobs,
        string? excludeGlobs,
        string? pathMapJson,
        bool overwrite,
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
        var mapper = new UnityComponentMapper(srcAssetsDir, targetProject, guidMap, srcGuidIndex);

        var recipes = new List<ModelPrefabRecipe>();
        var scriptBindings = LoadExistingBindings(targetProject.ProjectRoot);
        var warnings = new List<string>();
        int directConverted = 0, recipesEmitted = 0, skipped = 0;

        foreach (string srcFile in Directory.EnumerateFiles(srcAssetsDir, "*.prefab", SearchOption.AllDirectories))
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
                warnings.Add($"Skipping non-YAML prefab '{srcRel}'.");
                skipped++;
                continue;
            }

            string mappedRel = UnityMigrationLedger.ApplyPathMap(srcRel, pathMap);
            string destRel = destRelRoot.Equals("Assets", StringComparison.OrdinalIgnoreCase)
                ? "Assets/" + mappedRel
                : $"{destRelRoot}/{mappedRel}";
            string destAbs = targetProject.ResolveAssetPath(destRel);
            string destMetaAbs = destAbs + ".meta";
            string? srcUnityGuid = UnityMigrationLedger.ReadUnityMetaGuid(srcFile + ".meta");

            List<UnityYamlDocument> docs;
            try { docs = UnityYaml.ParseFile(srcFile); }
            catch (Exception ex)
            {
                warnings.Add($"Failed to parse Unity prefab '{srcRel}': {ex.Message}");
                skipped++;
                continue;
            }

            // Remove stale bindings previously recorded for this destination asset before re-emitting.
            scriptBindings.RemoveAll(b => string.Equals(b.TargetAssetRelPath, destRel, StringComparison.OrdinalIgnoreCase));

            // Check whether this prefab is a skinned FBX/glTF-backed model prefab -> route to FBX-first recipe.
            if (TryBuildSkinnedModelRecipe(docs, srcRel, srcUnityGuid ?? "", destRel, guidMap, mapper, out ModelPrefabRecipe? recipe))
            {
                recipes.Add(recipe!);
                recipesEmitted++;
                continue;
            }

            bool destExists = File.Exists(destAbs);
            if (destExists && !overwrite)
            {
                if (srcUnityGuid is not null && File.Exists(destMetaAbs))
                {
                    string eGuid = AssetCreateService.ResolveGuidForWrite(destMetaAbs, preserveExisting: true);
                    guidMap[srcUnityGuid] = new UnityGuidMapEntry(srcUnityGuid, srcRel, destRel, eGuid, "Prefab", "PrefabImporter");
                }
                skipped++;
                continue;
            }

            int nextId = 1;
            EchoObject? rootGo = BuildHierarchyFromDocs(
                docs, destRel, mapper, scriptBindings, ref nextId,
                tagLookup: null, warnings);
            if (rootGo is null)
            {
                warnings.Add($"Prefab '{srcRel}' had no root GameObject/Transform.");
                skipped++;
                continue;
            }

            string engineGuid = AssetCreateService.ResolveGuidForWrite(destMetaAbs, preserveExisting: destExists && overwrite);
            if (!dryRun)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(destAbs)!);
                AssetCreateService.WriteTextAtomic(destAbs, rootGo.WriteToString());
                AssetCreateService.WriteMetaAtomic(destMetaAbs, engineGuid, "PrefabImporter", 1);
            }

            if (srcUnityGuid is not null)
            {
                guidMap[srcUnityGuid] = new UnityGuidMapEntry(srcUnityGuid, srcRel, destRel, engineGuid, "Prefab", "PrefabImporter");
            }
            directConverted++;
        }

        string? recipesPath = null;
        string? bindingsPath = null;
        if (!dryRun)
        {
            UnityMigrationLedger.SaveGuidMap(targetProject.ProjectRoot, guidMap);
            recipesPath = UnityMigrationLedger.MigrationFilePath(targetProject.ProjectRoot, UnityMigrationLedger.ModelPrefabRecipesFileName);
            UnityMigrationLedger.WriteJsonAtomic(recipesPath, new
            {
                unityProjectRoot = srcRoot,
                generatedAtUtc = DateTimeOffset.UtcNow,
                recipes,
            });
            bindingsPath = UnityMigrationLedger.MigrationFilePath(targetProject.ProjectRoot, UnityMigrationLedger.SceneScriptBindingsFileName);
            UnityMigrationLedger.WriteJsonAtomic(bindingsPath, scriptBindings);

            EchoObject delta = EchoObject.NewCompound();
            delta["operation"] = new EchoObject("unity_convert_prefabs");
            delta["summary"] = new EchoObject($"Converted {directConverted} direct prefab(s) and emitted {recipesEmitted} model-backed prefab recipe(s).");
            await journal.AppendAsync(destRelRoot, ProvenancedDelta.WithProvenance(delta, provenance), provenance, "", "", cancellationToken);
        }

        return new UnityPrefabConvertResult(
            srcRoot, destRelRoot, dryRun, directConverted, recipesEmitted, skipped,
            scriptBindings.Count, recipesPath, bindingsPath, warnings);
    }

    internal static EchoObject? BuildHierarchyFromDocs(
        IReadOnlyList<UnityYamlDocument> docs,
        string targetAssetRelPath,
        UnityComponentMapper mapper,
        List<SceneScriptBindingEntry> scriptBindings,
        ref int nextEchoId,
        IReadOnlyDictionary<string, int>? tagLookup,
        List<string> warnings)
    {
        List<EchoObject> roots = BuildRootGameObjectsFromDocs(
            docs, targetAssetRelPath, mapper, scriptBindings, ref nextEchoId, tagLookup, warnings, out _);
        return roots.Count > 0 ? roots[0] : null;
    }

    internal static List<EchoObject> BuildRootGameObjectsFromDocs(
        IReadOnlyList<UnityYamlDocument> docs,
        string targetAssetRelPath,
        UnityComponentMapper mapper,
        List<SceneScriptBindingEntry> scriptBindings,
        ref int nextEchoId,
        IReadOnlyDictionary<string, int>? tagLookup,
        List<string> warnings,
        out int mappedComponentCount)
    {
        mappedComponentCount = 0;

        // 1. Index GameObjects (Class 1) and group non-transform components by m_GameObject.fileID.
        var goDocs = new Dictionary<long, UnityYamlDocument>();
        var trDocs = new Dictionary<long, UnityYamlDocument>();
        var trByGoId = new Dictionary<long, UnityYamlDocument>();
        var compsByGoId = new Dictionary<long, List<UnityYamlDocument>>();

        static bool IsStripped(UnityYamlDocument d) => d.Root.Map == null || (d.Root.Map.Count <= 2 && d.Root["m_CorrespondingSourceObject"] != null);

        foreach (UnityYamlDocument doc in docs)
        {
            if (IsStripped(doc)) continue;
            if (doc.ClassId == 1)
            {
                goDocs[doc.FileId] = doc;
            }
            else if (doc.ClassId is 4 or 224)
            {
                trDocs[doc.FileId] = doc;
                long goId = doc.Root["m_GameObject"]?.LongOf("fileID") ?? 0;
                if (goId != 0) trByGoId[goId] = doc;
                if (doc.ClassId == 224 && goId != 0)
                {
                    if (!compsByGoId.TryGetValue(goId, out var list))
                        compsByGoId[goId] = list = new List<UnityYamlDocument>();
                    list.Add(doc);
                }
            }
            else
            {
                long goId = doc.Root["m_GameObject"]?.LongOf("fileID") ?? 0;
                if (goId != 0)
                {
                    if (!compsByGoId.TryGetValue(goId, out var list))
                        compsByGoId[goId] = list = new List<UnityYamlDocument>();
                    list.Add(doc);
                }
            }
        }

        // 2. Build Echo GameObject for every Transform document.
        var echoByTrId = new Dictionary<long, EchoObject>();
        var childrenByParentTrId = new Dictionary<long, List<long>>();
        var rootTrIds = new List<long>();

        foreach (KeyValuePair<long, UnityYamlDocument> kv in trDocs)
        {
            long trId = kv.Key;
            UnityYamlDocument trDoc = kv.Value;
            long goId = trDoc.Root["m_GameObject"]?.LongOf("fileID") ?? 0;
            goDocs.TryGetValue(goId, out UnityYamlDocument? goDoc);

            string name = goDoc?.Root.ScalarOf("m_Name") ?? $"GameObject_{trId}";
            bool isActive = goDoc is null || UnityComponentMapper.ParseBool(goDoc.Root.ScalarOf("m_IsActive"), true);
            int layer = goDoc is not null ? UnityComponentMapper.ParseInt(goDoc.Root.ScalarOf("m_Layer"), 0) : 0;
            string tagStr = goDoc?.Root.ScalarOf("m_TagString") ?? "Untagged";
            int tagIndex = tagLookup is not null && tagLookup.TryGetValue(tagStr, out int idx) ? idx : 0;

            UnityYamlNode? p = trDoc.Root["m_LocalPosition"];
            UnityYamlNode? rot = trDoc.Root["m_LocalRotation"];
            UnityYamlNode? s = trDoc.Root["m_LocalScale"];
            var pos = (p?.FloatOf("x") ?? 0f, p?.FloatOf("y") ?? 0f, p?.FloatOf("z") ?? 0f);
            var quat = (rot?.FloatOf("x") ?? 0f, rot?.FloatOf("y") ?? 0f, rot?.FloatOf("z") ?? 0f, rot?.FloatOf("w", 1f) ?? 1f);
            var scale = (s?.FloatOf("x", 1f) ?? 1f, s?.FloatOf("y", 1f) ?? 1f, s?.FloatOf("z", 1f) ?? 1f);

            EchoObject goEcho = AssetCreateService.MakeGameObject(name, ref nextEchoId, pos, quat, scale);
            goEcho["Enabled"] = new EchoObject(isActive ? (byte)1 : (byte)0);
            goEcho["EnabledInHierarchy"] = new EchoObject(isActive ? (byte)1 : (byte)0);
            goEcho["LayerIndex"] = new EchoObject(layer);
            goEcho["TagIndex"] = new EchoObject(tagIndex);

            string goIdentifier = goEcho["Identifier"].StringValue;
            if (compsByGoId.TryGetValue(goId, out List<UnityYamlDocument>? compDocs))
            {
                EchoObject compsList = goEcho["Components"];
                foreach (UnityYamlDocument cd in compDocs)
                {
                    if (mapper.TryMapComponent(cd, compDocs, targetAssetRelPath, goIdentifier, name, scriptBindings, out EchoObject? compNode)
                        && compNode is not null)
                    {
                        compsList.ListAdd(compNode);
                        mappedComponentCount++;
                    }
                }
            }

            echoByTrId[trId] = goEcho;

            long fatherId = trDoc.Root["m_Father"]?.LongOf("fileID") ?? 0;
            if (fatherId != 0 && trDocs.ContainsKey(fatherId))
            {
                if (!childrenByParentTrId.TryGetValue(fatherId, out List<long>? childList))
                    childrenByParentTrId[fatherId] = childList = new List<long>();
                childList.Add(trId);
            }
            else
            {
                rootTrIds.Add(trId);
            }
        }

        // 3. Wire parent-child hierarchy respecting m_Children order when present.
        foreach (KeyValuePair<long, List<long>> kv in childrenByParentTrId)
        {
            if (!echoByTrId.TryGetValue(kv.Key, out EchoObject? parentEcho)) continue;
            EchoObject childListEcho = parentEcho["Children"];

            var ordered = new List<long>();
            var remaining = new HashSet<long>(kv.Value);
            if (trDocs.TryGetValue(kv.Key, out UnityYamlDocument? pTrDoc)
                && pTrDoc.Root["m_Children"]?.List is { Count: > 0 } yamlChildren)
            {
                foreach (UnityYamlNode cRef in yamlChildren)
                {
                    long cid = cRef.LongOf("fileID");
                    if (remaining.Remove(cid)) ordered.Add(cid);
                }
            }
            ordered.AddRange(remaining);

            foreach (long cid in ordered)
            {
                if (echoByTrId.TryGetValue(cid, out EchoObject? childEcho))
                    childListEcho.ListAdd(childEcho);
            }
        }

        var roots = new List<EchoObject>(rootTrIds.Count);
        foreach (long rId in rootTrIds)
        {
            if (echoByTrId.TryGetValue(rId, out EchoObject? rootEcho))
                roots.Add(rootEcho);
        }
        return roots;
    }

    private static bool TryBuildSkinnedModelRecipe(
        IReadOnlyList<UnityYamlDocument> docs,
        string srcRel,
        string srcUnityGuid,
        string destRel,
        Dictionary<string, UnityGuidMapEntry> guidMap,
        UnityComponentMapper mapper,
        out ModelPrefabRecipe? recipe)
    {
        recipe = null;
        static bool IsStripped(UnityYamlDocument d) => d.Root.Map == null || (d.Root.Map.Count <= 2 && d.Root["m_CorrespondingSourceObject"] != null);
        var smrDocs = docs.Where(d => d.ClassId == 137 && !IsStripped(d)).ToList();
        if (smrDocs.Count == 0) return false;

        // Find primary model asset referenced by the SkinnedMeshRenderers.
        UnityGuidMapEntry? modelEntry = null;
        foreach (UnityYamlDocument smr in smrDocs)
        {
            string? meshGuid = smr.Root["m_Mesh"]?.ScalarOf("guid")?.ToLowerInvariant();
            if (meshGuid is not null && guidMap.TryGetValue(meshGuid, out UnityGuidMapEntry? entry) && entry.Kind == "Model")
            {
                modelEntry = entry;
                break;
            }
        }
        if (modelEntry is null) return false;

        var goNames = docs.Where(d => d.ClassId == 1)
            .ToDictionary(d => d.FileId, d => d.Root.ScalarOf("m_Name") ?? "");

        var overrides = new List<ModelPrefabMaterialOverride>();
        foreach (UnityYamlDocument smr in smrDocs)
        {
            long goId = smr.Root["m_GameObject"]?.LongOf("fileID") ?? 0;
            string nodeName = goNames.TryGetValue(goId, out string? n) ? n : "";
            var matGuids = new List<string>();
            foreach (UnityYamlNode mat in smr.Root["m_Materials"]?.List ?? Enumerable.Empty<UnityYamlNode>())
            {
                string? uGuid = mat.ScalarOf("guid")?.ToLowerInvariant();
                if (uGuid is not null && guidMap.TryGetValue(uGuid, out UnityGuidMapEntry? mapped))
                    matGuids.Add(mapped.XEngineGuid);
            }
            if (!string.IsNullOrEmpty(nodeName) && matGuids.Count > 0)
                overrides.Add(new ModelPrefabMaterialOverride(nodeName, matGuids));
        }

        string? controllerGuid = null;
        bool applyRootMotion = false;
        UnityYamlDocument? animDoc = docs.FirstOrDefault(d => d.ClassId == 95 && !IsStripped(d));
        if (animDoc is not null)
        {
            string? uCtrl = animDoc.Root["m_Controller"]?.ScalarOf("guid")?.ToLowerInvariant();
            if (uCtrl is not null && guidMap.TryGetValue(uCtrl, out UnityGuidMapEntry? mappedCtrl))
                controllerGuid = mappedCtrl.XEngineGuid;
            applyRootMotion = UnityComponentMapper.ParseBool(animDoc.Root.ScalarOf("m_ApplyRootMotion"), false);
        }

        var extraComponents = new List<ModelPrefabExtraComponent>();
        foreach (UnityYamlDocument d in docs)
        {
            if (IsStripped(d)) continue;
            if (d.ClassId == 143) // CharacterController
            {
                extraComponents.Add(new ModelPrefabExtraComponent("CharacterController", new Dictionary<string, string>
                {
                    ["Radius"] = d.Root.ScalarOf("m_Radius") ?? "0.5",
                    ["Height"] = d.Root.ScalarOf("m_Height") ?? "1.8",
                }));
            }
            else if (d.ClassId == 136) // CapsuleCollider
            {
                extraComponents.Add(new ModelPrefabExtraComponent("CapsuleCollider", new Dictionary<string, string>
                {
                    ["radius"] = d.Root.ScalarOf("m_Radius") ?? "0.5",
                    ["height"] = d.Root.ScalarOf("m_Height") ?? "2",
                }));
            }
        }

        recipe = new ModelPrefabRecipe(
            srcRel, srcUnityGuid, destRel,
            modelEntry.DestRelPath, modelEntry.XEngineGuid,
            controllerGuid, applyRootMotion,
            overrides, extraComponents, Array.Empty<ModelPrefabChildAnchor>());
        return true;
    }

    internal static List<SceneScriptBindingEntry> LoadExistingBindings(string projectRoot)
    {
        string path = UnityMigrationLedger.MigrationFilePath(projectRoot, UnityMigrationLedger.SceneScriptBindingsFileName);
        if (!File.Exists(path)) return new List<SceneScriptBindingEntry>();
        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<List<SceneScriptBindingEntry>>(
                File.ReadAllText(path), UnityMigrationLedger.JsonOptions) ?? new List<SceneScriptBindingEntry>();
        }
        catch { return new List<SceneScriptBindingEntry>(); }
    }

    private static string NormalizeDestRoot(string dest)
    {
        string d = UnityMigrationLedger.NormalizeRelPath(string.IsNullOrWhiteSpace(dest) ? "Assets/Migrated" : dest).TrimEnd('/');
        if (!d.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) && !d.Equals("Assets", StringComparison.OrdinalIgnoreCase))
            d = "Assets/" + d;
        return d;
    }
}
