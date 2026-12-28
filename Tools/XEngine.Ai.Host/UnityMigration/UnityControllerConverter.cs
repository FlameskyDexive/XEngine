using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using XEngine.Ai.Protocol;
using XEngine.Data.Provenance;
using XEngine.Echo;
using XEngine.UnityImporter.Editor;
using ChangeProvenance = XEngine.Data.Provenance.ChangeProvenance;

namespace XEngine.Ai.Host.UnityMigration;

/// <summary>
/// Converts Unity YAML <c>.controller</c> (ClassID 91/1107/1102/1101/206) and
/// <c>.overrideController</c> (ClassID 221) files into native XEngine Echo controllers. Resolves
/// motions against both standalone converted <c>.anim</c> GUIDs and model FBX/glTF animation
/// subassets (via <see cref="SubAssetResolver"/> and <c>fileIDToRecycleName</c> in Unity
/// <c>.meta</c>), runs <see cref="AnimationAssetOps.ValidateController"/>, preserves XEngine's
/// standard GUID strategy, and updates <c>.xengine/migration/unity-guid-map.json</c>.
/// </summary>
internal static class UnityControllerConverter
{
    private const string ControllerType =
        "XEngine.Animation.AnimatorController, XEngine.Runtime, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null";
    private const string OverrideControllerType =
        "XEngine.Animation.AnimatorOverrideController, XEngine.Runtime, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null";
    private const string LayerType =
        "XEngine.Animation.AnimatorController+Layer, XEngine.Runtime, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null";
    private const string StateMachineType =
        "XEngine.Animation.AnimatorController+StateMachine, XEngine.Runtime, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null";
    private const string StateType =
        "XEngine.Animation.AnimatorController+State, XEngine.Runtime, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null";
    private const string TransitionType =
        "XEngine.Animation.AnimatorController+Transition, XEngine.Runtime, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null";
    private const string ParameterType =
        "XEngine.Animation.AnimatorController+Parameter, XEngine.Runtime, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null";
    private const string ConditionType =
        "XEngine.Animation.AnimatorController+Condition, XEngine.Runtime, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null";

    private sealed class ResolutionContext
    {
        public string UnityAssetsDir { get; }
        public ProjectDescriptor TargetProject { get; }
        public Dictionary<string, UnityGuidMapEntry> GuidMap { get; }
        public Dictionary<string, Dictionary<string, UnityClipMetaEntry>> AnimEvents { get; }
        public Dictionary<string, SubAssetList?> ModelSubAssetCache { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, Dictionary<long, string>> MetaRecycleNameCache { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Warnings { get; }

        public ResolutionContext(
            string unityAssetsDir,
            ProjectDescriptor targetProject,
            Dictionary<string, UnityGuidMapEntry> guidMap,
            Dictionary<string, Dictionary<string, UnityClipMetaEntry>> animEvents,
            List<string> warnings)
        {
            UnityAssetsDir = unityAssetsDir;
            TargetProject = targetProject;
            GuidMap = guidMap;
            AnimEvents = animEvents;
            Warnings = warnings;
        }

        public (string? ClipGuid, bool? IsLooping) ResolveMotionRef(string? unityGuid, long fileId)
        {
            if (string.IsNullOrWhiteSpace(unityGuid)) return (null, null);
            if (!GuidMap.TryGetValue(unityGuid, out UnityGuidMapEntry? mapped))
                return (null, null);

            if (mapped.Kind == "AnimationClip")
            {
                bool? loop = TryReadClipLoopTime(TargetProject.ResolveAssetPath(mapped.DestRelPath));
                return (mapped.XEngineGuid, loop);
            }

            if (mapped.Kind == "Model")
            {
                SubAssetList? subs = GetModelSubAssets(mapped.DestRelPath);
                if (subs is null) return (null, null);

                List<SubAssetInfo> clips = subs.SubAssets.Where(s => s.Kind == "AnimationClip").ToList();
                if (clips.Count == 0) return (null, null);

                string? clipNameHint = TryLookupRecycleName(mapped.SourceRelPath, fileId);
                SubAssetInfo? chosen = null;
                if (!string.IsNullOrEmpty(clipNameHint))
                {
                    chosen = clips.FirstOrDefault(c =>
                        string.Equals(c.DisplayName, clipNameHint, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(c.StableId, clipNameHint, StringComparison.OrdinalIgnoreCase));
                }
                chosen ??= clips[0];

                bool? loop = null;
                if (AnimEvents.TryGetValue(mapped.DestRelPath, out var clipMetaMap))
                {
                    if (!string.IsNullOrEmpty(clipNameHint) && clipMetaMap.TryGetValue(clipNameHint, out var metaByHint))
                        loop = metaByHint.Loop;
                    else if (clipMetaMap.TryGetValue(chosen.DisplayName, out var metaByName))
                        loop = metaByName.Loop;
                }

                return (chosen.Guid, loop);
            }

            return (mapped.XEngineGuid, null);
        }

        private SubAssetList? GetModelSubAssets(string destRelPath)
        {
            if (ModelSubAssetCache.TryGetValue(destRelPath, out SubAssetList? cached))
                return cached;

            string abs = TargetProject.ResolveAssetPath(destRelPath);
            SubAssetList? resolved = null;
            if (File.Exists(abs) && File.Exists(abs + ".meta"))
            {
                try { resolved = SubAssetResolver.Resolve(abs, destRelPath); }
                catch (Exception ex) { Warnings.Add($"SubAssetResolver failed on '{destRelPath}': {ex.Message}"); }
            }
            ModelSubAssetCache[destRelPath] = resolved;
            return resolved;
        }

        private string? TryLookupRecycleName(string srcModelRelPath, long fileId)
        {
            if (fileId == 0) return null;
            if (!MetaRecycleNameCache.TryGetValue(srcModelRelPath, out Dictionary<long, string>? map))
            {
                map = new Dictionary<long, string>();
                string metaPath = Path.Combine(UnityAssetsDir, srcModelRelPath) + ".meta";
                if (File.Exists(metaPath))
                {
                    try
                    {
                        UnityYamlNode root = UnityYaml.ParsePlainFile(metaPath);
                        UnityYamlNode? recycle = root["ModelImporter"]?["fileIDToRecycleName"];
                        if (recycle?.Map is not null)
                        {
                            foreach (KeyValuePair<string, UnityYamlNode> kv in recycle.Map)
                            {
                                if (long.TryParse(kv.Key, out long id) && !string.IsNullOrWhiteSpace(kv.Value.Scalar))
                                    map[id] = kv.Value.Scalar!;
                            }
                        }
                    }
                    catch { /* ignore malformed meta */ }
                }
                MetaRecycleNameCache[srcModelRelPath] = map;
            }
            return map.TryGetValue(fileId, out string? name) ? name : null;
        }

        private static bool? TryReadClipLoopTime(string absPath)
        {
            if (!File.Exists(absPath)) return null;
            try
            {
                EchoObject clip = EchoObject.ReadFromString(File.ReadAllText(absPath));
                if (clip.TryGet("LoopTime", out EchoObject? lt) && lt!.TagType == EchoType.Bool)
                    return lt.BoolValue;
                if (clip.TryGet("Wrap", out EchoObject? w) && w!.TagType == EchoType.Int)
                    return w.IntValue == 1;
            }
            catch { /* ignore */ }
            return null;
        }
    }

    public static async Task<UnityControllerConvertResult> ConvertAsync(
        string unityProjectRoot,
        ProjectDescriptor targetProject,
        ChangeJournal journal,
        string destinationRootRel,
        string? includeGlobs,
        string? excludeGlobs,
        string? pathMapJson,
        bool dropTransitions,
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
        Dictionary<string, Dictionary<string, UnityClipMetaEntry>> animEvents = LoadAnimEvents(targetProject.ProjectRoot);
        var warnings = new List<string>();
        var ctx = new ResolutionContext(srcAssetsDir, targetProject, guidMap, animEvents, warnings);

        int converted = 0, skipped = 0, totalStates = 0, resolvedMotions = 0, totalTransitions = 0, totalBlendTrees = 0, validationIssues = 0;

        // Pass 1: .controller files.
        foreach (string srcFile in Directory.EnumerateFiles(srcAssetsDir, "*.controller", SearchOption.AllDirectories))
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
                warnings.Add($"Skipping non-YAML controller '{srcRel}'.");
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
                RecordExisting(srcFile, srcRel, destRel, destMetaAbs, "AnimatorController", guidMap);
                skipped++;
                continue;
            }

            List<UnityYamlDocument> docs;
            try { docs = UnityYaml.ParseFile(srcFile); }
            catch (Exception ex)
            {
                warnings.Add($"Failed to parse Unity controller '{srcRel}': {ex.Message}");
                skipped++;
                continue;
            }

            UnityYamlDocument? ctrlDoc = docs.FirstOrDefault(d => d.ClassId == 91);
            if (ctrlDoc is null)
            {
                warnings.Add($"No AnimatorController (ClassID 91) document in '{srcRel}'.");
                skipped++;
                continue;
            }

            var docById = docs.ToDictionary(d => d.FileId, d => d);
            EchoObject ctrlEcho = ConvertControllerDocs(
                ctrlDoc.Root, docById, Path.GetFileNameWithoutExtension(srcFile),
                ctx, dropTransitions,
                out int stCount, out int motionCount, out int trCount, out int btCount);

            totalStates += stCount;
            resolvedMotions += motionCount;
            totalTransitions += trCount;
            totalBlendTrees += btCount;

            string serialized = ctrlEcho.WriteToString();
            AnimatorValidateResult validation = AnimationAssetOps.ValidateController(serialized, destRel);
            foreach (AnimatorDiagnostic d in validation.Diagnostics)
            {
                if (d.Severity == "error")
                {
                    validationIssues++;
                    warnings.Add($"Controller '{destRel}' validation error [{d.Code}]: {d.Message}");
                }
            }

            string engineGuid = AssetCreateService.ResolveGuidForWrite(destMetaAbs, preserveExisting: destExists && overwrite);
            if (!dryRun)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(destAbs)!);
                AssetCreateService.WriteTextAtomic(destAbs, serialized);
                AssetCreateService.WriteMetaAtomic(destMetaAbs, engineGuid, "ScriptableObjectImporter", 1);
            }

            string? unityGuid = UnityMigrationLedger.ReadUnityMetaGuid(srcFile + ".meta");
            if (unityGuid is not null)
            {
                guidMap[unityGuid] = new UnityGuidMapEntry(
                    unityGuid, srcRel, destRel, engineGuid, "AnimatorController", "ScriptableObjectImporter");
            }
            converted++;
        }

        // Pass 2: .overrideController files (depends on base .controller GUIDs from Pass 1).
        foreach (string srcFile in Directory.EnumerateFiles(srcAssetsDir, "*.overrideController", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string srcRel = Path.GetRelativePath(srcAssetsDir, srcFile).Replace('\\', '/');
            if (!UnityMigrationLedger.MatchesFilters(srcRel, includeGlobs, excludeGlobs))
            {
                skipped++;
                continue;
            }
            if (!UnityAssetSniffer.IsUnityYaml(srcFile)) { skipped++; continue; }

            string mappedRel = UnityMigrationLedger.ApplyPathMap(srcRel, pathMap);
            string destRel = destRelRoot.Equals("Assets", StringComparison.OrdinalIgnoreCase)
                ? "Assets/" + mappedRel
                : $"{destRelRoot}/{mappedRel}";
            string destAbs = targetProject.ResolveAssetPath(destRel);
            string destMetaAbs = destAbs + ".meta";

            bool destExists = File.Exists(destAbs);
            if (destExists && !overwrite)
            {
                RecordExisting(srcFile, srcRel, destRel, destMetaAbs, "AnimatorOverrideController", guidMap);
                skipped++;
                continue;
            }

            List<UnityYamlDocument> docs;
            try { docs = UnityYaml.ParseFile(srcFile); }
            catch (Exception ex)
            {
                warnings.Add($"Failed to parse Unity overrideController '{srcRel}': {ex.Message}");
                skipped++;
                continue;
            }

            UnityYamlDocument? ovDoc = docs.FirstOrDefault(d => d.ClassId == 221);
            if (ovDoc is null) { skipped++; continue; }

            EchoObject ovEcho = ConvertOverrideController(ovDoc.Root, Path.GetFileNameWithoutExtension(srcFile), ctx);
            string engineGuid = AssetCreateService.ResolveGuidForWrite(destMetaAbs, preserveExisting: destExists && overwrite);
            if (!dryRun)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(destAbs)!);
                AssetCreateService.WriteTextAtomic(destAbs, ovEcho.WriteToString());
                AssetCreateService.WriteMetaAtomic(destMetaAbs, engineGuid, "ScriptableObjectImporter", 1);
            }

            string? unityGuid = UnityMigrationLedger.ReadUnityMetaGuid(srcFile + ".meta");
            if (unityGuid is not null)
            {
                guidMap[unityGuid] = new UnityGuidMapEntry(
                    unityGuid, srcRel, destRel, engineGuid, "AnimatorOverrideController", "ScriptableObjectImporter");
            }
            converted++;
        }

        if (!dryRun)
        {
            UnityMigrationLedger.SaveGuidMap(targetProject.ProjectRoot, guidMap);
            EchoObject delta = EchoObject.NewCompound();
            delta["operation"] = new EchoObject("unity_convert_controllers");
            delta["summary"] = new EchoObject($"Converted {converted} controller(s) into '{destRelRoot}' ({totalStates} states, {resolvedMotions} motions resolved, {totalBlendTrees} blend trees).");
            await journal.AppendAsync(destRelRoot, ProvenancedDelta.WithProvenance(delta, provenance), provenance, "", "", cancellationToken);
        }

        return new UnityControllerConvertResult(
            srcRoot, destRelRoot, dryRun, converted, skipped,
            totalStates, resolvedMotions, totalTransitions, totalBlendTrees, validationIssues, warnings);
    }

    private static EchoObject ConvertControllerDocs(
        UnityYamlNode ctrlRoot,
        Dictionary<long, UnityYamlDocument> docById,
        string fallbackName,
        ResolutionContext ctx,
        bool dropTransitions,
        out int stateCount,
        out int resolvedMotionCount,
        out int transitionCount,
        out int blendTreeCount)
    {
        int sCount = 0, mCount = 0, tCount = 0, btCount = 0;

        string name = ctrlRoot.ScalarOf("m_Name") is { Length: > 0 } n ? n : fallbackName;
        var root = EchoObject.NewCompound();
        root["$type"] = new EchoObject(ControllerType);
        root["Name"] = new EchoObject(name);
        root["DefaultStateName"] = new EchoObject("");

        // Parameters.
        var paramList = EchoObject.NewList();
        foreach (UnityYamlNode p in Enumerate(ctrlRoot["m_AnimatorParameters"]))
        {
            string pName = p.ScalarOf("m_Name") ?? "";
            if (string.IsNullOrEmpty(pName)) continue;
            int uType = ParseInt(p.ScalarOf("m_Type"), 1);
            int xType = uType switch
            {
                3 => 1, // Int
                4 => 2, // Bool
                9 => 3, // Trigger
                _ => 0, // Float (1)
            };
            var pn = EchoObject.NewCompound();
            pn["$type"] = new EchoObject(ParameterType);
            pn["Name"] = new EchoObject(pName);
            pn["Type"] = new EchoObject((long)xType);
            pn["DefaultFloat"] = new EchoObject(ParseFloat(p.ScalarOf("m_DefaultFloat"), 0f));
            pn["DefaultInt"] = new EchoObject(ParseInt(p.ScalarOf("m_DefaultInt"), 0));
            pn["DefaultBool"] = new EchoObject(ParseBool(p.ScalarOf("m_DefaultBool"), false));
            paramList.ListAdd(pn);
        }
        root["Parameters"] = paramList;

        // Pre-index state fileID -> state name and stateMachine fileID -> name across the whole file.
        var stateNamesById = new Dictionary<long, string>();
        var smNamesById = new Dictionary<long, string>();
        foreach (UnityYamlDocument d in docById.Values)
        {
            if (d.ClassId == 1102)
                stateNamesById[d.FileId] = d.Root.ScalarOf("m_Name") ?? $"State_{d.FileId}";
            else if (d.ClassId == 1107)
                smNamesById[d.FileId] = d.Root.ScalarOf("m_Name") ?? $"SubMachine_{d.FileId}";
        }

        List<UnityYamlNode> unityLayers = Enumerate(ctrlRoot["m_AnimatorLayers"]).ToList();
        var xLayers = EchoObject.NewList();
        int transitionCounter = 0;

        for (int li = 0; li < unityLayers.Count; li++)
        {
            UnityYamlNode layerNode = unityLayers[li];
            string layerName = layerNode.ScalarOf("m_Name") is { Length: > 0 } ln ? ln : (li == 0 ? "Base Layer" : $"Layer_{li}");
            float weight = ParseFloat(layerNode.ScalarOf("m_DefaultWeight"), li == 0 ? 1f : 0f);
            if (li == 0 && weight <= 0f) weight = 1f;
            int blending = ParseInt(layerNode.ScalarOf("m_BlendingMode"), 0) == 1 ? 1 : 0;
            int syncedIdx = ParseInt(layerNode.ScalarOf("m_SyncedLayerIndex"), -1);
            bool syncedTiming = ParseBool(layerNode.ScalarOf("m_SyncedLayerAffectsTiming"), false);
            bool ikPass = ParseBool(layerNode.ScalarOf("m_IKPass"), false);
            long smFileId = ParseLong(layerNode["m_StateMachine"]?.ScalarOf("fileID"), 0);

            EchoObject? machine = null;
            if (smFileId != 0 && docById.TryGetValue(smFileId, out UnityYamlDocument? smDoc) && smDoc.ClassId == 1107)
            {
                machine = BuildStateMachine(
                    smDoc.Root, layerName, 0f, 0f, docById, stateNamesById, smNamesById,
                    ctx, dropTransitions, ref transitionCounter, ref sCount, ref mCount, ref tCount, ref btCount);
            }

            if (unityLayers.Count == 1 && machine is not null && machine["StateMachines"].List.Count == 0)
            {
                // Single flat layer without nested sub-state-machines -> populate root directly for
                // crispest compatibility with AnimatorController single-layer layout.
                root["DefaultStateName"] = new EchoObject(machine["DefaultStateName"].StringValue);
                root["States"] = machine["States"].Clone();
                root["Transitions"] = machine["Transitions"].Clone();
                root["AnyStateTransitions"] = machine["AnyStateTransitions"].Clone();
            }
            else
            {
                var xLayer = EchoObject.NewCompound();
                xLayer["$type"] = new EchoObject(LayerType);
                xLayer["Name"] = new EchoObject(layerName);
                xLayer["Weight"] = new EchoObject(weight);
                xLayer["Blending"] = new EchoObject((long)blending);
                xLayer["SyncedLayerIndex"] = new EchoObject(syncedIdx);
                xLayer["SyncedLayerAffectsTiming"] = new EchoObject(syncedTiming);
                xLayer["IKPass"] = new EchoObject(ikPass);
                xLayer["DefaultStateName"] = new EchoObject(machine?["DefaultStateName"].StringValue ?? "");
                xLayer["States"] = EchoObject.NewList();
                xLayer["Transitions"] = EchoObject.NewList();
                xLayer["AnyStateTransitions"] = EchoObject.NewList();
                if (machine is not null)
                {
                    xLayer["Root"] = machine;
                    if (li == 0)
                        root["DefaultStateName"] = new EchoObject(machine["DefaultStateName"].StringValue);
                }
                xLayers.ListAdd(xLayer);
            }
        }

        if (!root.TryGet("States", out _)) root["States"] = EchoObject.NewList();
        if (!root.TryGet("Transitions", out _)) root["Transitions"] = EchoObject.NewList();
        if (!root.TryGet("AnyStateTransitions", out _)) root["AnyStateTransitions"] = EchoObject.NewList();
        if (xLayers.List.Count > 0) root["Layers"] = xLayers;

        stateCount = sCount;
        resolvedMotionCount = mCount;
        transitionCount = tCount;
        blendTreeCount = btCount;
        return root;
    }

    private static EchoObject BuildStateMachine(
        UnityYamlNode smRoot,
        string fallbackName,
        float posX,
        float posY,
        Dictionary<long, UnityYamlDocument> docById,
        Dictionary<long, string> stateNamesById,
        Dictionary<long, string> smNamesById,
        ResolutionContext ctx,
        bool dropTransitions,
        ref int transitionCounter,
        ref int sCount,
        ref int mCount,
        ref int tCount,
        ref int btCount)
    {
        var sm = EchoObject.NewCompound();
        sm["$type"] = new EchoObject(StateMachineType);
        sm["Name"] = new EchoObject(smRoot.ScalarOf("m_Name") is { Length: > 0 } n ? n : fallbackName);
        sm["PosX"] = new EchoObject(posX);
        sm["PosY"] = new EchoObject(posY);

        var statesList = EchoObject.NewList();
        var transList = EchoObject.NewList();
        var anyTransList = EchoObject.NewList();
        var entryTransList = EchoObject.NewList();
        var childMachines = EchoObject.NewList();

        long defaultStateId = ParseLong(smRoot["m_DefaultState"]?.ScalarOf("fileID"), 0);
        string defaultStateName = defaultStateId != 0 && stateNamesById.TryGetValue(defaultStateId, out string? dn) ? dn : "";

        // Child states.
        foreach (UnityYamlNode child in Enumerate(smRoot["m_ChildStates"]))
        {
            long stateId = ParseLong(child["state"]?.ScalarOf("fileID"), 0);
            if (stateId == 0 || !docById.TryGetValue(stateId, out UnityYamlDocument? stDoc) || stDoc.ClassId != 1102)
                continue;

            float sx = ParseFloat(child["position"]?.ScalarOf("x"), 0f);
            float sy = ParseFloat(child["position"]?.ScalarOf("y"), 0f);
            EchoObject xState = BuildState(
                stDoc.Root, sx, sy, docById, stateNamesById, smNamesById,
                ctx, dropTransitions, transList, ref transitionCounter, ref mCount, ref tCount, ref btCount);
            statesList.ListAdd(xState);
            sCount++;

            if (string.IsNullOrEmpty(defaultStateName))
                defaultStateName = xState["Name"].StringValue;
        }

        // AnyState transitions.
        if (!dropTransitions)
        {
            foreach (UnityYamlNode trRef in Enumerate(smRoot["m_AnyStateTransitions"]))
            {
                long trId = ParseLong(trRef.ScalarOf("fileID"), 0);
                if (trId == 0 || !docById.TryGetValue(trId, out UnityYamlDocument? trDoc) || trDoc.ClassId != 1101)
                    continue;
                EchoObject? tr = BuildTransition(trDoc.Root, "AnyState", stateNamesById, smNamesById, ref transitionCounter);
                if (tr is not null)
                {
                    anyTransList.ListAdd(tr);
                    tCount++;
                }
            }

            foreach (UnityYamlNode trRef in Enumerate(smRoot["m_EntryTransitions"]))
            {
                long trId = ParseLong(trRef.ScalarOf("fileID"), 0);
                if (trId == 0 || !docById.TryGetValue(trId, out UnityYamlDocument? trDoc))
                    continue;
                EchoObject? tr = BuildTransition(trDoc.Root, "Entry", stateNamesById, smNamesById, ref transitionCounter);
                if (tr is not null)
                {
                    entryTransList.ListAdd(tr);
                    tCount++;
                }
            }
        }

        // Child sub-state machines (recursive).
        foreach (UnityYamlNode childSm in Enumerate(smRoot["m_ChildStateMachines"]))
        {
            long childId = ParseLong(childSm["stateMachine"]?.ScalarOf("fileID"), 0);
            if (childId == 0 || !docById.TryGetValue(childId, out UnityYamlDocument? childDoc) || childDoc.ClassId != 1107)
                continue;
            float cx = ParseFloat(childSm["position"]?.ScalarOf("x"), 0f);
            float cy = ParseFloat(childSm["position"]?.ScalarOf("y"), 0f);
            childMachines.ListAdd(BuildStateMachine(
                childDoc.Root, $"SubMachine_{childId}", cx, cy, docById, stateNamesById, smNamesById,
                ctx, dropTransitions, ref transitionCounter, ref sCount, ref mCount, ref tCount, ref btCount));
        }

        sm["DefaultStateName"] = new EchoObject(defaultStateName);
        sm["States"] = statesList;
        sm["StateMachines"] = childMachines;
        sm["Transitions"] = transList;
        sm["AnyStateTransitions"] = anyTransList;
        sm["EntryTransitions"] = entryTransList;
        sm["StateMachineTransitions"] = EchoObject.NewList();
        return sm;
    }

    private static EchoObject BuildState(
        UnityYamlNode stRoot,
        float posX,
        float posY,
        Dictionary<long, UnityYamlDocument> docById,
        Dictionary<long, string> stateNamesById,
        Dictionary<long, string> smNamesById,
        ResolutionContext ctx,
        bool dropTransitions,
        EchoObject machineTransitions,
        ref int transitionCounter,
        ref int mCount,
        ref int tCount,
        ref int btCount)
    {
        string stateName = stRoot.ScalarOf("m_Name") ?? "State";
        var state = EchoObject.NewCompound();
        state["$type"] = new EchoObject(StateType);
        state["Name"] = new EchoObject(stateName);
        state["Tag"] = new EchoObject(stRoot.ScalarOf("m_Tag") ?? "");
        state["Speed"] = new EchoObject(ParseFloat(stRoot.ScalarOf("m_Speed"), 1f));
        state["CycleOffset"] = new EchoObject(ParseFloat(stRoot.ScalarOf("m_CycleOffset"), 0f));
        state["WriteDefaults"] = new EchoObject(ParseBool(stRoot.ScalarOf("m_WriteDefaultValues"), true));
        state["Mirror"] = new EchoObject(ParseBool(stRoot.ScalarOf("m_Mirror"), false));
        state["IKOnFeet"] = new EchoObject(ParseBool(stRoot.ScalarOf("m_IKOnFeet"), false));
        state["PosX"] = new EchoObject(posX);
        state["PosY"] = new EchoObject(posY);

        if (ParseBool(stRoot.ScalarOf("m_SpeedParameterActive"), false) && !string.IsNullOrEmpty(stRoot.ScalarOf("m_SpeedParameter")))
            state["SpeedMultiplierParameter"] = new EchoObject(stRoot.ScalarOf("m_SpeedParameter")!);
        if (ParseBool(stRoot.ScalarOf("m_MirrorParameterActive"), false) && !string.IsNullOrEmpty(stRoot.ScalarOf("m_MirrorParameter")))
            state["MirrorParameter"] = new EchoObject(stRoot.ScalarOf("m_MirrorParameter")!);
        if (ParseBool(stRoot.ScalarOf("m_CycleOffsetParameterActive"), false) && !string.IsNullOrEmpty(stRoot.ScalarOf("m_CycleOffsetParameter")))
            state["CycleOffsetParameter"] = new EchoObject(stRoot.ScalarOf("m_CycleOffsetParameter")!);
        if (ParseBool(stRoot.ScalarOf("m_TimeParameterActive"), false) && !string.IsNullOrEmpty(stRoot.ScalarOf("m_TimeParameter")))
            state["TimeParameter"] = new EchoObject(stRoot.ScalarOf("m_TimeParameter")!);

        bool isLooping = true;
        string motionGuid = Guid.Empty.ToString();

        UnityYamlNode? motionNode = stRoot["m_Motion"];
        long motionFileId = ParseLong(motionNode?.ScalarOf("fileID"), 0);
        string? motionUnityGuid = motionNode?.ScalarOf("guid")?.ToLowerInvariant();

        if (string.IsNullOrEmpty(motionUnityGuid) && motionFileId != 0
            && docById.TryGetValue(motionFileId, out UnityYamlDocument? btDoc) && btDoc.ClassId == 206)
        {
            EchoObject btRef = EchoObject.NewCompound();
            btRef["AssetID"] = new EchoObject(Guid.Empty.ToString());
            btRef["Instance"] = BuildBlendTree(btDoc.Root, docById, ctx, ref mCount);
            state["BlendTree"] = btRef;
            btCount++;
        }
        else if (!string.IsNullOrEmpty(motionUnityGuid))
        {
            (string? resolvedGuid, bool? clipLoop) = ctx.ResolveMotionRef(motionUnityGuid, motionFileId);
            if (!string.IsNullOrEmpty(resolvedGuid))
            {
                motionGuid = resolvedGuid!;
                mCount++;
            }
            if (clipLoop.HasValue) isLooping = clipLoop.Value;
        }

        state["IsLooping"] = new EchoObject(isLooping);
        var motionRef = EchoObject.NewCompound();
        motionRef["AssetID"] = new EchoObject(motionGuid);
        state["Motion"] = motionRef;

        var trNames = EchoObject.NewList();
        if (!dropTransitions)
        {
            foreach (UnityYamlNode trRef in Enumerate(stRoot["m_Transitions"]))
            {
                long trId = ParseLong(trRef.ScalarOf("fileID"), 0);
                if (trId == 0 || !docById.TryGetValue(trId, out UnityYamlDocument? trDoc) || trDoc.ClassId != 1101)
                    continue;
                EchoObject? tr = BuildTransition(trDoc.Root, stateName, stateNamesById, smNamesById, ref transitionCounter);
                if (tr is not null)
                {
                    machineTransitions.ListAdd(tr);
                    trNames.ListAdd(new EchoObject(tr["Name"].StringValue));
                    tCount++;
                }
            }
        }
        state["TransitionNames"] = trNames;
        return state;
    }

    private static EchoObject BuildBlendTree(
        UnityYamlNode btRoot,
        Dictionary<long, UnityYamlDocument> docById,
        ResolutionContext ctx,
        ref int mCount)
    {
        int uBlendType = ParseInt(btRoot.ScalarOf("m_BlendType"), 0);
        int xBlendType = uBlendType switch
        {
            1 or 2 => 2, // TwoDDirectional
            3 => 1,      // TwoDCartesian
            4 => 3,      // Direct
            _ => 0,      // OneD
        };

        var bt = EchoObject.NewCompound();
        bt["Type"] = new EchoObject(xBlendType);
        bt["ParameterName"] = new EchoObject(btRoot.ScalarOf("m_BlendParameter") ?? "");
        bt["ParameterNameY"] = new EchoObject(btRoot.ScalarOf("m_BlendParameterY") ?? "");
        bt["UseAutomaticThresholds"] = new EchoObject(ParseBool(btRoot.ScalarOf("m_UseAutomaticThresholds"), false));

        var children = EchoObject.NewList();
        foreach (UnityYamlNode child in Enumerate(btRoot["m_Childs"]))
        {
            var c = EchoObject.NewCompound();
            UnityYamlNode? mNode = child["m_Motion"];
            string? uGuid = mNode?.ScalarOf("guid")?.ToLowerInvariant();
            long fId = ParseLong(mNode?.ScalarOf("fileID"), 0);

            string clipGuid = Guid.Empty.ToString();
            if (!string.IsNullOrEmpty(uGuid))
            {
                (string? resolved, _) = ctx.ResolveMotionRef(uGuid, fId);
                if (!string.IsNullOrEmpty(resolved))
                {
                    clipGuid = resolved!;
                    mCount++;
                }
            }

            var clipRef = EchoObject.NewCompound();
            clipRef["AssetID"] = new EchoObject(clipGuid);
            c["Clip"] = clipRef;
            c["Threshold"] = new EchoObject(ParseFloat(child.ScalarOf("m_Threshold"), 0f));

            var pos = EchoObject.NewCompound();
            pos["X"] = new EchoObject(ParseFloat(child["m_Position"]?.ScalarOf("x"), 0f));
            pos["Y"] = new EchoObject(ParseFloat(child["m_Position"]?.ScalarOf("y"), 0f));
            c["Position"] = pos;

            c["Speed"] = new EchoObject(ParseFloat(child.ScalarOf("m_TimeScale"), 1f));
            string directParam = child.ScalarOf("m_DirectBlendParameter") ?? "";
            if (!string.IsNullOrEmpty(directParam) && directParam != "Blend")
                c["DirectParameterName"] = new EchoObject(directParam);

            children.ListAdd(c);
        }
        bt["Children"] = children;
        return bt;
    }

    private static EchoObject? BuildTransition(
        UnityYamlNode trRoot,
        string srcName,
        Dictionary<long, string> stateNamesById,
        Dictionary<long, string> smNamesById,
        ref int transitionCounter)
    {
        bool isExit = ParseBool(trRoot.ScalarOf("m_IsExit"), false);
        long destStateId = ParseLong(trRoot["m_DestinationState"]?.ScalarOf("fileID"), 0);
        long destSmId = ParseLong(trRoot["m_DestinationStateMachine"]?.ScalarOf("fileID"), 0);

        string destName;
        if (isExit)
            destName = "__exit__";
        else if (destStateId != 0 && stateNamesById.TryGetValue(destStateId, out string? dn))
            destName = dn;
        else if (destSmId != 0 && smNamesById.TryGetValue(destSmId, out string? smn))
            destName = smn;
        else
            return null;

        transitionCounter++;
        string rawName = trRoot.ScalarOf("m_Name") ?? "";
        string trName = !string.IsNullOrWhiteSpace(rawName)
            ? rawName
            : $"{srcName}To{destName}_{transitionCounter}";

        var t = EchoObject.NewCompound();
        t["$type"] = new EchoObject(TransitionType);
        t["Name"] = new EchoObject(trName);
        t["DestinationStateName"] = new EchoObject(destName);
        t["Duration"] = new EchoObject(ParseFloat(trRoot.ScalarOf("m_TransitionDuration"), 0.1f));
        t["Offset"] = new EchoObject(ParseFloat(trRoot.ScalarOf("m_TransitionOffset"), 0f));
        t["HasExitTime"] = new EchoObject(ParseBool(trRoot.ScalarOf("m_HasExitTime"), false));
        t["ExitTime"] = new EchoObject(ParseFloat(trRoot.ScalarOf("m_ExitTime"), 0.9f));
        t["Solo"] = new EchoObject(ParseBool(trRoot.ScalarOf("m_Solo"), false));
        t["Mute"] = new EchoObject(ParseBool(trRoot.ScalarOf("m_Mute"), false));
        t["HasFixedDuration"] = new EchoObject(ParseBool(trRoot.ScalarOf("m_HasFixedDuration"), true));
        t["InterruptionSource"] = new EchoObject((long)ParseInt(trRoot.ScalarOf("m_InterruptionSource"), 0));
        t["OrderedInterruption"] = new EchoObject(ParseBool(trRoot.ScalarOf("m_OrderedInterruption"), true));
        t["CanTransitionToSelf"] = new EchoObject(ParseBool(trRoot.ScalarOf("m_CanTransitionToSelf"), false));

        var conds = EchoObject.NewList();
        foreach (UnityYamlNode c in Enumerate(trRoot["m_Conditions"]))
        {
            string pName = c.ScalarOf("m_ConditionEvent") ?? "";
            if (string.IsNullOrEmpty(pName)) continue;
            int uMode = ParseInt(c.ScalarOf("m_ConditionMode"), 1);
            int xMode = uMode switch
            {
                2 => 1, // IfNot
                3 => 2, // Greater
                4 => 3, // Less
                6 => 4, // Equals
                7 => 5, // NotEqual
                _ => 0, // If (1)
            };
            var cn = EchoObject.NewCompound();
            cn["$type"] = new EchoObject(ConditionType);
            cn["Mode"] = new EchoObject((long)xMode);
            cn["ParamName"] = new EchoObject(pName);
            cn["Threshold"] = new EchoObject(ParseFloat(c.ScalarOf("m_EventTreshold"), 0f));
            conds.ListAdd(cn);
        }
        t["Conditions"] = conds;
        return t;
    }

    private static EchoObject ConvertOverrideController(
        UnityYamlNode ovRoot, string fallbackName, ResolutionContext ctx)
    {
        var root = EchoObject.NewCompound();
        root["$type"] = new EchoObject(OverrideControllerType);
        root["Name"] = new EchoObject(ovRoot.ScalarOf("m_Name") is { Length: > 0 } n ? n : fallbackName);

        string? baseUGuid = ovRoot["m_Controller"]?.ScalarOf("guid")?.ToLowerInvariant();
        string baseGuid = baseUGuid is not null && ctx.GuidMap.TryGetValue(baseUGuid, out UnityGuidMapEntry? mapped)
            ? mapped.XEngineGuid
            : Guid.Empty.ToString();
        var baseRef = EchoObject.NewCompound();
        baseRef["AssetID"] = new EchoObject(baseGuid);
        root["Base"] = baseRef;

        var overrides = EchoObject.NewList();
        foreach (UnityYamlNode pair in Enumerate(ovRoot["m_Clips"]))
        {
            UnityYamlNode? orig = pair["m_OriginalClip"];
            UnityYamlNode? ov = pair["m_OverrideClip"];
            (string? fromGuid, _) = ctx.ResolveMotionRef(orig?.ScalarOf("guid")?.ToLowerInvariant(), ParseLong(orig?.ScalarOf("fileID"), 0));
            (string? toGuid, _) = ctx.ResolveMotionRef(ov?.ScalarOf("guid")?.ToLowerInvariant(), ParseLong(ov?.ScalarOf("fileID"), 0));
            if (string.IsNullOrEmpty(fromGuid) || string.IsNullOrEmpty(toGuid)) continue;

            var entry = EchoObject.NewCompound();
            var fRef = EchoObject.NewCompound(); fRef["AssetID"] = new EchoObject(fromGuid);
            var tRef = EchoObject.NewCompound(); tRef["AssetID"] = new EchoObject(toGuid);
            entry["From"] = fRef;
            entry["To"] = tRef;
            overrides.ListAdd(entry);
        }
        root["Overrides"] = overrides;
        return root;
    }

    private static Dictionary<string, Dictionary<string, UnityClipMetaEntry>> LoadAnimEvents(string projectRoot)
    {
        string path = UnityMigrationLedger.MigrationFilePath(projectRoot, UnityMigrationLedger.AnimEventsFileName);
        if (!File.Exists(path))
            return new Dictionary<string, Dictionary<string, UnityClipMetaEntry>>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var dict = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, UnityClipMetaEntry>>>(
                File.ReadAllText(path), UnityMigrationLedger.JsonOptions);
            return dict is not null
                ? new Dictionary<string, Dictionary<string, UnityClipMetaEntry>>(dict, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, Dictionary<string, UnityClipMetaEntry>>(StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new Dictionary<string, Dictionary<string, UnityClipMetaEntry>>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static void RecordExisting(
        string srcFile, string srcRel, string destRel, string destMetaAbs, string kind,
        Dictionary<string, UnityGuidMapEntry> guidMap)
    {
        string? uGuid = UnityMigrationLedger.ReadUnityMetaGuid(srcFile + ".meta");
        if (uGuid is not null && File.Exists(destMetaAbs))
        {
            string eGuid = AssetCreateService.ResolveGuidForWrite(destMetaAbs, preserveExisting: true);
            guidMap[uGuid] = new UnityGuidMapEntry(uGuid, srcRel, destRel, eGuid, kind, "ScriptableObjectImporter");
        }
    }

    private static IEnumerable<UnityYamlNode> Enumerate(UnityYamlNode? node) =>
        node?.List ?? (IEnumerable<UnityYamlNode>)Array.Empty<UnityYamlNode>();

    private static float ParseFloat(string? s, float def) =>
        float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : def;

    private static int ParseInt(string? s, int def) =>
        int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : def;

    private static long ParseLong(string? s, long def) =>
        long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out long v) ? v : def;

    private static bool ParseBool(string? s, bool def)
    {
        if (string.IsNullOrWhiteSpace(s)) return def;
        if (s == "1" || s.Equals("true", StringComparison.OrdinalIgnoreCase)) return true;
        if (s == "0" || s.Equals("false", StringComparison.OrdinalIgnoreCase)) return false;
        return def;
    }

    private static string NormalizeDestRoot(string dest)
    {
        string d = UnityMigrationLedger.NormalizeRelPath(string.IsNullOrWhiteSpace(dest) ? "Assets/Migrated" : dest).TrimEnd('/');
        if (!d.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) && !d.Equals("Assets", StringComparison.OrdinalIgnoreCase))
            d = "Assets/" + d;
        return d;
    }
}
