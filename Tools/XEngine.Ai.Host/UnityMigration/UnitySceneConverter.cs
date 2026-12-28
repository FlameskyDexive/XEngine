using System;
using System.Collections.Generic;
using System.Globalization;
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
/// Converts Unity YAML <c>.unity</c> scene files into native XEngine Echo <c>.scene</c> files
/// (GameObject hierarchy, components including UGUI→XGUI and Cinemachine→CameraRig,
/// <c>PrefabInstance</c> 1001 resolution with overrides, <c>RenderSettings</c> 104 → Fog/Ambient/Skybox,
/// and custom <c>MonoBehaviour</c> binding ledger) plus catalogs Unity ScriptableObject
/// <c>.asset</c> files into <c>.xengine/migration/scriptable-objects.json</c>.
/// </summary>
internal static class UnitySceneConverter
{
    public sealed record ScriptableObjectLedgerEntry(
        string SourceAssetRelPath,
        string DestAssetRelPath,
        string UnityAssetGuid,
        string UnityScriptGuid,
        string? SourceScriptRelPath,
        string? ScriptClassName,
        IReadOnlyDictionary<string, string> SerializedFields,
        IReadOnlyDictionary<string, string> AssetGuidRefs);

    public static async Task<UnitySceneConvertResult> ConvertAsync(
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
        Dictionary<string, int> tagLookup = LoadTargetTagLookup(targetProject.ProjectRoot);
        var mapper = new UnityComponentMapper(srcAssetsDir, targetProject, guidMap, srcGuidIndex);

        List<SceneScriptBindingEntry> scriptBindings = UnityPrefabConverter.LoadExistingBindings(targetProject.ProjectRoot);
        var scriptableObjects = new List<ScriptableObjectLedgerEntry>();
        var warnings = new List<string>();

        int scenesConverted = 0, totalGos = 0, totalComps = 0;

        // 1. Convert .unity scene files -> .scene.
        foreach (string srcFile in Directory.EnumerateFiles(srcAssetsDir, "*.unity", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string srcRel = Path.GetRelativePath(srcAssetsDir, srcFile).Replace('\\', '/');
            if (!UnityMigrationLedger.MatchesFilters(srcRel, includeGlobs, excludeGlobs))
                continue;
            if (!UnityAssetSniffer.IsUnityYaml(srcFile))
            {
                warnings.Add($"Skipping non-YAML scene '{srcRel}'.");
                continue;
            }

            string mappedRel = UnityMigrationLedger.ApplyPathMap(srcRel, pathMap);
            string destRelNoExt = mappedRel.EndsWith(".unity", StringComparison.OrdinalIgnoreCase)
                ? mappedRel[..^".unity".Length] + ".scene"
                : mappedRel + ".scene";
            string destRel = destRelRoot.Equals("Assets", StringComparison.OrdinalIgnoreCase)
                ? "Assets/" + destRelNoExt
                : $"{destRelRoot}/{destRelNoExt}";
            string destAbs = targetProject.ResolveAssetPath(destRel);
            string destMetaAbs = destAbs + ".meta";

            bool destExists = File.Exists(destAbs);
            if (destExists && !overwrite)
            {
                string? existingUGuid = UnityMigrationLedger.ReadUnityMetaGuid(srcFile + ".meta");
                if (existingUGuid is not null && File.Exists(destMetaAbs))
                {
                    string existingEGuid = AssetCreateService.ResolveGuidForWrite(destMetaAbs, preserveExisting: true);
                    guidMap[existingUGuid] = new UnityGuidMapEntry(
                        existingUGuid, srcRel, destRel, existingEGuid, "Scene", "SceneImporter");
                }
                continue;
            }

            List<UnityYamlDocument> docs;
            try { docs = UnityYaml.ParseFile(srcFile); }
            catch (Exception ex)
            {
                warnings.Add($"Failed to parse Unity scene '{srcRel}': {ex.Message}");
                continue;
            }

            scriptBindings.RemoveAll(b => string.Equals(b.TargetAssetRelPath, destRel, StringComparison.OrdinalIgnoreCase));

            int nextId = 2;
            EchoObject sceneRoot = EchoObject.NewCompound();
            sceneRoot["$id"] = new EchoObject(1);
            sceneRoot["$type"] = new EchoObject("XEngine.Runtime.Resources.Scene, XEngine.Runtime, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null");

            EchoObject ser = EchoObject.NewCompound();
            ser["$id"] = new EchoObject(nextId++);
            EchoObject array = EchoObject.NewList();
            ser["array"] = array;
            sceneRoot["serializeObj"] = ser;

            // Build non-stripped scene GameObjects.
            List<EchoObject> roots = UnityPrefabConverter.BuildRootGameObjectsFromDocs(
                docs, destRel, mapper, scriptBindings, ref nextId, tagLookup, warnings, out int compsInScene);
            totalComps += compsInScene;

            foreach (EchoObject go in roots)
            {
                array.ListAdd(go);
                totalGos += CountGameObjects(go);
            }

            // Instantiate PrefabInstance (Class 1001) documents with m_Modifications overrides.
            foreach (UnityYamlDocument piDoc in docs.Where(d => d.ClassId == 1001))
            {
                EchoObject? instGo = BuildPrefabInstance(
                    piDoc.Root, targetProject, guidMap, ref nextId, warnings);
                if (instGo is not null)
                {
                    array.ListAdd(instGo);
                    totalGos += CountGameObjects(instGo);
                }
            }

            // Convert RenderSettings (Class 104) -> Fog / Ambient / Skybox on scene root.
            UnityYamlDocument? renderDoc = docs.FirstOrDefault(d => d.ClassId == 104);
            if (renderDoc is not null)
                ApplyRenderSettings(sceneRoot, renderDoc.Root, guidMap);

            EchoFacade.RebuildIdentifierArrays(sceneRoot);

            string engineGuid = AssetCreateService.ResolveGuidForWrite(destMetaAbs, preserveExisting: destExists && overwrite);
            if (!dryRun)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(destAbs)!);
                AssetCreateService.WriteTextAtomic(destAbs, sceneRoot.WriteToString());
                AssetCreateService.WriteMetaAtomic(destMetaAbs, engineGuid, "SceneImporter",
                    AssetWriter.InferImporterVersion("SceneImporter"));
            }

            string? unityGuid = UnityMigrationLedger.ReadUnityMetaGuid(srcFile + ".meta");
            if (unityGuid is not null)
            {
                guidMap[unityGuid] = new UnityGuidMapEntry(unityGuid, srcRel, destRel, engineGuid, "Scene", "SceneImporter");
            }
            scenesConverted++;
        }

        // 2. Catalog ScriptableObject .asset files (Class 114, excluding pipeline/volume profiles already converted).
        foreach (string srcFile in Directory.EnumerateFiles(srcAssetsDir, "*.asset", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string srcRel = Path.GetRelativePath(srcAssetsDir, srcFile).Replace('\\', '/');
            if (!UnityMigrationLedger.MatchesFilters(srcRel, includeGlobs, excludeGlobs))
                continue;
            if (!UnityAssetSniffer.IsUnityYaml(srcFile)) continue;

            string? uAssetGuid = UnityMigrationLedger.ReadUnityMetaGuid(srcFile + ".meta");
            if (uAssetGuid is not null && guidMap.TryGetValue(uAssetGuid, out UnityGuidMapEntry? existing)
                && existing.Kind is "VolumeProfile" or "RenderPipeline" or "RenderData")
                continue;

            List<UnityYamlDocument> docs;
            try { docs = UnityYaml.ParseFile(srcFile); }
            catch { continue; }

            UnityYamlDocument? soDoc = docs.FirstOrDefault(d => d.ClassId == 114);
            if (soDoc is null) continue;
            string? scriptGuid = soDoc.Root["m_Script"]?.ScalarOf("guid")?.ToLowerInvariant();
            if (string.IsNullOrEmpty(scriptGuid)) continue;

            string? srcScriptPath = srcGuidIndex.TryGetValue(scriptGuid!, out string? sp) ? sp : null;
            string? className = srcScriptPath is not null ? Path.GetFileNameWithoutExtension(srcScriptPath) : null;
            if (className is "UniversalRenderPipelineAsset" or "UniversalRendererData" or "VolumeProfile" or "ForwardRendererData")
                continue;

            var scalars = new Dictionary<string, string>(StringComparer.Ordinal);
            var assetRefs = new Dictionary<string, string>(StringComparer.Ordinal);
            if (soDoc.Root.Map is not null)
            {
                foreach (KeyValuePair<string, UnityYamlNode> kv in soDoc.Root.Map)
                {
                    if (kv.Key.StartsWith("m_ObjectHideFlags", StringComparison.Ordinal)
                        || kv.Key is "m_CorrespondingSourceObject" or "m_PrefabInstance" or "m_PrefabAsset"
                            or "m_GameObject" or "m_Enabled" or "m_EditorHideFlags" or "m_Script" or "m_EditorClassIdentifier")
                        continue;
                    if (kv.Value.Scalar is not null)
                        scalars[kv.Key] = kv.Value.Scalar;
                    else if (kv.Value.Map is not null && kv.Value.Map.TryGetValue("guid", out UnityYamlNode? g) && !string.IsNullOrEmpty(g.Scalar))
                    {
                        string uGuid = g.Scalar!.ToLowerInvariant();
                        assetRefs[kv.Key] = guidMap.TryGetValue(uGuid, out UnityGuidMapEntry? mapped)
                            ? mapped.XEngineGuid
                            : "unity:" + uGuid;
                    }
                }
            }

            string mappedRel = UnityMigrationLedger.ApplyPathMap(srcRel, pathMap);
            string destRel = destRelRoot.Equals("Assets", StringComparison.OrdinalIgnoreCase)
                ? "Assets/" + mappedRel
                : $"{destRelRoot}/{mappedRel}";
            scriptableObjects.Add(new ScriptableObjectLedgerEntry(
                srcRel, destRel, uAssetGuid ?? "", scriptGuid!, srcScriptPath, className, scalars, assetRefs));
        }

        string? bindingsPath = null;
        string? soPath = null;
        if (!dryRun)
        {
            UnityMigrationLedger.SaveGuidMap(targetProject.ProjectRoot, guidMap);
            bindingsPath = UnityMigrationLedger.MigrationFilePath(targetProject.ProjectRoot, UnityMigrationLedger.SceneScriptBindingsFileName);
            UnityMigrationLedger.WriteJsonAtomic(bindingsPath, scriptBindings);
            soPath = UnityMigrationLedger.MigrationFilePath(targetProject.ProjectRoot, UnityMigrationLedger.ScriptableObjectsFileName);
            UnityMigrationLedger.WriteJsonAtomic(soPath, scriptableObjects);

            EchoObject delta = EchoObject.NewCompound();
            delta["operation"] = new EchoObject("unity_convert_scenes");
            delta["summary"] = new EchoObject($"Converted {scenesConverted} Unity scene(s) ({totalGos} GameObjects, {totalComps} mapped components, {scriptableObjects.Count} ScriptableObject ledger entries).");
            await journal.AppendAsync(destRelRoot, ProvenancedDelta.WithProvenance(delta, provenance), provenance, "", "", cancellationToken);
        }

        return new UnitySceneConvertResult(
            srcRoot, destRelRoot, dryRun, scenesConverted, totalGos, totalComps,
            scriptBindings.Count, scriptableObjects.Count, bindingsPath, soPath, warnings);
    }

    private static EchoObject? BuildPrefabInstance(
        UnityYamlNode piRoot,
        ProjectDescriptor targetProject,
        Dictionary<string, UnityGuidMapEntry> guidMap,
        ref int nextEchoId,
        List<string> warnings)
    {
        string? srcPrefabGuid = piRoot["m_SourcePrefab"]?.ScalarOf("guid")?.ToLowerInvariant();
        if (string.IsNullOrEmpty(srcPrefabGuid)) return null;

        // Collect m_Modification.m_Modifications[] key/value overrides.
        string? nameOverride = null;
        float px = 0f, py = 0f, pz = 0f;
        float rx = 0f, ry = 0f, rz = 0f, rw = 1f;
        float sx = 1f, sy = 1f, sz = 1f;
        bool hasPos = false, hasRot = false, hasScale = false;

        List<UnityYamlNode>? mods = piRoot["m_Modification"]?["m_Modifications"]?.List;
        if (mods is not null)
        {
            foreach (UnityYamlNode mod in mods)
            {
                string prop = mod.ScalarOf("propertyPath") ?? "";
                string val = mod.ScalarOf("value") ?? "";
                switch (prop)
                {
                    case "m_Name": nameOverride = val; break;
                    case "m_LocalPosition.x": px = ParseF(val, 0f); hasPos = true; break;
                    case "m_LocalPosition.y": py = ParseF(val, 0f); hasPos = true; break;
                    case "m_LocalPosition.z": pz = ParseF(val, 0f); hasPos = true; break;
                    case "m_LocalRotation.x": rx = ParseF(val, 0f); hasRot = true; break;
                    case "m_LocalRotation.y": ry = ParseF(val, 0f); hasRot = true; break;
                    case "m_LocalRotation.z": rz = ParseF(val, 0f); hasRot = true; break;
                    case "m_LocalRotation.w": rw = ParseF(val, 1f); hasRot = true; break;
                    case "m_LocalScale.x": sx = ParseF(val, 1f); hasScale = true; break;
                    case "m_LocalScale.y": sy = ParseF(val, 1f); hasScale = true; break;
                    case "m_LocalScale.z": sz = ParseF(val, 1f); hasScale = true; break;
                }
            }
        }

        EchoObject? go = null;
        if (guidMap.TryGetValue(srcPrefabGuid!, out UnityGuidMapEntry? mapped))
        {
            string prefabAbs = targetProject.ResolveAssetPath(mapped.DestRelPath);
            if (File.Exists(prefabAbs) && mapped.Kind == "Prefab")
            {
                try
                {
                    go = EchoObject.ReadFromString(File.ReadAllText(prefabAbs));
                    StripEchoIdsAndRefreshIdentifiers(go, ref nextEchoId);
                    go["PrefabAssetId"] = EchoFacade.MakeGuidTag(mapped.XEngineGuid);
                }
                catch (Exception ex)
                {
                    warnings.Add($"Could not expand PrefabInstance '{mapped.DestRelPath}': {ex.Message}");
                }
            }
        }

        go ??= AssetCreateService.MakeGameObject(
            nameOverride ?? $"PrefabInstance_{srcPrefabGuid![..8]}",
            ref nextEchoId,
            (px, py, pz), (rx, ry, rz, rw), (sx, sy, sz));

        if (!string.IsNullOrEmpty(nameOverride))
            go["Name"] = new EchoObject(nameOverride);
        if (go.TryGet("Transform", out EchoObject? tr) && tr is not null)
        {
            if (hasPos) tr["_localPosition"] = AssetCreateService.MakeFloat3(px, py, pz);
            if (hasRot) tr["_localRotation"] = AssetCreateService.MakeQuaternion(rx, ry, rz, rw);
            if (hasScale) tr["_localScale"] = AssetCreateService.MakeFloat3(sx, sy, sz);
        }
        return go;
    }

    private static void StripEchoIdsAndRefreshIdentifiers(EchoObject node, ref int nextId)
    {
        if (node.TagType == EchoType.Compound)
        {
            if (node.TryGet("$id", out _))
                node["$id"] = new EchoObject(nextId++);
            if (node.TryGet("Identifier", out EchoObject? id) && id!.TagType == EchoType.String)
                node["Identifier"] = new EchoObject(Guid.NewGuid().ToString());
            foreach (string key in node.GetNames().ToList())
                StripEchoIdsAndRefreshIdentifiers(node.Get(key)!, ref nextId);
        }
        else if (node.TagType == EchoType.List)
        {
            foreach (EchoObject item in node.List)
                StripEchoIdsAndRefreshIdentifiers(item, ref nextId);
        }
    }

    private static void ApplyRenderSettings(
        EchoObject sceneRoot, UnityYamlNode rs, Dictionary<string, UnityGuidMapEntry> guidMap)
    {
        // Fog
        bool fogEnabled = UnityComponentMapper.ParseBool(rs.ScalarOf("m_Fog"), false);
        int uFogMode = UnityComponentMapper.ParseInt(rs.ScalarOf("m_FogMode"), 3); // 1=Linear, 2=Exp, 3=Exp2
        EchoObject fog = EchoObject.NewCompound();
        fog["Mode"] = new EchoObject(fogEnabled ? uFogMode : 0);
        if (rs["m_FogColor"] is not null) fog["Color"] = UnityComponentMapper.MakeColor(rs["m_FogColor"]!);
        fog["Density"] = new EchoObject(UnityComponentMapper.ParseFloat(rs.ScalarOf("m_FogDensity"), 0.01f));
        fog["Start"] = new EchoObject(UnityComponentMapper.ParseFloat(rs.ScalarOf("m_LinearFogStart"), 0f));
        fog["End"] = new EchoObject(UnityComponentMapper.ParseFloat(rs.ScalarOf("m_LinearFogEnd"), 300f));
        sceneRoot["Fog"] = fog;

        // Ambient
        int uAmbMode = UnityComponentMapper.ParseInt(rs.ScalarOf("m_AmbientMode"), 0); // 0=Skybox, 1=Trilight, 3=Flat
        EchoObject amb = EchoObject.NewCompound();
        amb["Mode"] = new EchoObject(uAmbMode switch { 3 => 0, 1 => 1, _ => 2 });
        amb["Strength"] = new EchoObject(UnityComponentMapper.ParseFloat(rs.ScalarOf("m_AmbientIntensity"), 1f));
        if (rs["m_AmbientSkyColor"] is not null)
        {
            amb["SkyColor"] = UnityComponentMapper.MakeColor(rs["m_AmbientSkyColor"]!);
            amb["Color"] = UnityComponentMapper.MakeColor(rs["m_AmbientSkyColor"]!);
        }
        if (rs["m_AmbientGroundColor"] is not null)
            amb["GroundColor"] = UnityComponentMapper.MakeColor(rs["m_AmbientGroundColor"]!);
        sceneRoot["Ambient"] = amb;

        // Skybox
        EchoObject sky = EchoObject.NewCompound();
        string? skyMatGuid = rs["m_SkyboxMaterial"]?.ScalarOf("guid")?.ToLowerInvariant();
        if (skyMatGuid is not null && guidMap.TryGetValue(skyMatGuid, out UnityGuidMapEntry? mappedSky))
        {
            sky["Mode"] = new EchoObject(3); // CustomMaterial
            sky["CustomMaterial"] = UnityComponentMapper.MakeAssetRef(mappedSky.XEngineGuid);
        }
        else
        {
            sky["Mode"] = new EchoObject(2); // Procedural default
        }
        sceneRoot["Skybox"] = sky;
    }

    private static Dictionary<string, int> LoadTargetTagLookup(string projectRoot)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["Untagged"] = 0,
            ["MainCamera"] = 1,
            ["Player"] = 2,
        };
        string path = Path.Combine(projectRoot, "ProjectSettings", "Tags & Layers.yaml");
        if (!File.Exists(path)) return map;
        try
        {
            EchoObject root = EchoObject.ReadFromYaml(File.ReadAllText(path));
            if (root.TryGet("Tags", out EchoObject? tags))
            {
                List<EchoObject>? vals = tags!.TagType == EchoType.List
                    ? tags.List
                    : tags.TryGet("$values", out EchoObject? v) ? v!.List : null;
                if (vals is not null)
                {
                    for (int i = 0; i < vals.Count; i++)
                    {
                        if (vals[i].TagType == EchoType.String && !string.IsNullOrEmpty(vals[i].StringValue))
                            map[vals[i].StringValue] = i;
                    }
                }
            }
        }
        catch { /* use defaults */ }
        return map;
    }

    private static int CountGameObjects(EchoObject go)
    {
        int count = 1;
        if (go.TryGet("Children", out EchoObject? ch) && ch!.TagType == EchoType.List)
        {
            foreach (EchoObject child in ch.List)
                count += CountGameObjects(child);
        }
        return count;
    }

    private static float ParseF(string s, float def) =>
        float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : def;

    private static string NormalizeDestRoot(string dest)
    {
        string d = UnityMigrationLedger.NormalizeRelPath(string.IsNullOrWhiteSpace(dest) ? "Assets/Migrated" : dest).TrimEnd('/');
        if (!d.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) && !d.Equals("Assets", StringComparison.OrdinalIgnoreCase))
            d = "Assets/" + d;
        return d;
    }
}
