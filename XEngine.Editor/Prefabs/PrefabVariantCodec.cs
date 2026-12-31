// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;

using XEngine.Echo;
using XEngine.Editor.Importers;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.Prefabs;

/// <summary>
/// Echo codec, base-chain resolver, applicator, and delta computer for Prefab Variants
/// (<c>"$prefabFormat": "variant"</c>).
/// </summary>
public static class PrefabVariantCodec
{
    public static bool IsVariantEcho(EchoObject? root)
        => root != null
           && root.TagType == EchoType.Compound
           && root.TryGet(PrefabVariantData.FormatKey, out EchoObject? fmt)
           && fmt != null
           && fmt.TagType == EchoType.String
           && string.Equals(fmt.StringValue, PrefabVariantData.VariantFormatValue, StringComparison.Ordinal);

    public static PrefabVariantData ReadVariantData(EchoObject root)
    {
        var data = new PrefabVariantData();
        if (root.TagType != EchoType.Compound)
            return data;

        if (root.TryGet("BasePrefabAssetId", out EchoObject? baseTag) && TryReadGuid(baseTag, out Guid baseId))
            data.BasePrefabAssetId = baseId;

        foreach (EchoObject item in EnumerateListTag(root, "PropertyOverrides"))
        {
            if (item.TagType != EchoType.Compound) continue;
            string path = item.TryGet("Path", out EchoObject? pt) && pt?.TagType == EchoType.String ? pt.StringValue : "";
            if (string.IsNullOrEmpty(path)) continue;
            EchoObject val = item.TryGet("Value", out EchoObject? vt) && vt != null ? vt.Clone() : EchoObject.NewCompound();
            string reason = item.TryGet("Reason", out EchoObject? rt) && rt?.TagType == EchoType.String ? rt.StringValue : "";
            long modified = item.TryGet("ModifiedAtUtcTicks", out EchoObject? mt) && mt != null ? mt.LongValue : 0L;
            data.PropertyOverrides.Add(new PropertyOverride
            {
                Path = path,
                Value = val,
                Reason = reason,
                ModifiedAtUtcTicks = modified,
            });
        }

        foreach (EchoObject item in EnumerateListTag(root, "AddedComponents"))
        {
            if (item.TagType != EchoType.Compound) continue;
            TryReadGuid(item.TryGet("TargetObjectSourceId", out EchoObject? t) ? t : null, out Guid targetId);
            TryReadGuid(item.TryGet("AddedComponentId", out EchoObject? c) ? c : null, out Guid addedId);
            int insertIdx = item.TryGet("InsertIndex", out EchoObject? idx) && idx != null ? idx.IntValue : -1;
            EchoObject compData = item.TryGet("ComponentData", out EchoObject? cd) && cd != null ? cd.Clone() : EchoObject.NewCompound();
            data.AddedComponents.Add(new AddedComponentOverride
            {
                TargetObjectSourceId = targetId,
                AddedComponentId = addedId,
                InsertIndex = insertIdx,
                ComponentData = compData,
            });
        }

        foreach (EchoObject item in EnumerateListTag(root, "RemovedComponents"))
        {
            if (item.TagType != EchoType.Compound) continue;
            TryReadGuid(item.TryGet("TargetObjectSourceId", out EchoObject? t) ? t : null, out Guid targetId);
            TryReadGuid(item.TryGet("SourceComponentId", out EchoObject? s) ? s : null, out Guid sourceCompId);
            if (sourceCompId == Guid.Empty) continue;
            data.RemovedComponents.Add(new RemovedComponentOverride
            {
                TargetObjectSourceId = targetId,
                SourceComponentId = sourceCompId,
            });
        }

        foreach (EchoObject item in EnumerateListTag(root, "AddedGameObjects"))
        {
            if (item.TagType != EchoType.Compound) continue;
            TryReadGuid(item.TryGet("ParentSourceId", out EchoObject? p) ? p : null, out Guid parentId);
            TryReadGuid(item.TryGet("AddedGameObjectId", out EchoObject? g) ? g : null, out Guid addedGoId);
            int siblingIdx = item.TryGet("SiblingIndex", out EchoObject? idx) && idx != null ? idx.IntValue : -1;
            EchoObject goData = item.TryGet("GameObjectData", out EchoObject? gd) && gd != null ? gd.Clone() : EchoObject.NewCompound();
            data.AddedGameObjects.Add(new AddedGameObjectOverride
            {
                ParentSourceId = parentId,
                AddedGameObjectId = addedGoId,
                SiblingIndex = siblingIdx,
                GameObjectData = goData,
            });
        }

        foreach (EchoObject item in EnumerateListTag(root, "RemovedGameObjects"))
        {
            if (item.TagType != EchoType.Compound) continue;
            TryReadGuid(item.TryGet("TargetObjectSourceId", out EchoObject? t) ? t : null, out Guid targetId);
            if (targetId == Guid.Empty) continue;
            data.RemovedGameObjects.Add(new RemovedGameObjectOverride
            {
                TargetObjectSourceId = targetId,
            });
        }

        return data;
    }

    private static IEnumerable<EchoObject> EnumerateListTag(EchoObject root, string key)
    {
        if (!root.TryGet(key, out EchoObject? tag) || tag == null)
            yield break;
        EchoObject? list = tag.TagType == EchoType.List
            ? tag
            : (tag.TagType == EchoType.Compound && tag.TryGet("$values", out EchoObject? vals) && vals?.TagType == EchoType.List ? vals : null);
        if (list == null) yield break;
        for (int i = 0; i < list.List.Count; i++)
            yield return list.List[i];
    }

    public static EchoObject WriteVariantData(PrefabVariantData data)
    {
        var root = EchoObject.NewCompound();
        root[PrefabVariantData.FormatKey] = new EchoObject(PrefabVariantData.VariantFormatValue);
        root["BasePrefabAssetId"] = new EchoObject(data.BasePrefabAssetId.ToString());

        if (data.PropertyOverrides.Count > 0)
        {
            var list = EchoObject.NewList();
            for (int i = 0; i < data.PropertyOverrides.Count; i++)
            {
                PropertyOverride ov = data.PropertyOverrides[i];
                var item = EchoObject.NewCompound();
                item["Path"] = new EchoObject(ov.Path);
                item["Value"] = ov.Value.Clone();
                if (!string.IsNullOrEmpty(ov.Reason))
                    item["Reason"] = new EchoObject(ov.Reason);
                if (ov.ModifiedAtUtcTicks != 0L)
                    item["ModifiedAtUtcTicks"] = new EchoObject(ov.ModifiedAtUtcTicks);
                list.ListAdd(item);
            }
            root["PropertyOverrides"] = list;
        }

        if (data.AddedComponents.Count > 0)
        {
            var list = EchoObject.NewList();
            for (int i = 0; i < data.AddedComponents.Count; i++)
            {
                AddedComponentOverride add = data.AddedComponents[i];
                var item = EchoObject.NewCompound();
                item["TargetObjectSourceId"] = new EchoObject(add.TargetObjectSourceId.ToString());
                item["AddedComponentId"] = new EchoObject(add.AddedComponentId.ToString());
                if (add.InsertIndex >= 0)
                    item["InsertIndex"] = new EchoObject(add.InsertIndex);
                item["ComponentData"] = add.ComponentData.Clone();
                list.ListAdd(item);
            }
            root["AddedComponents"] = list;
        }

        if (data.RemovedComponents.Count > 0)
        {
            var list = EchoObject.NewList();
            for (int i = 0; i < data.RemovedComponents.Count; i++)
            {
                RemovedComponentOverride rem = data.RemovedComponents[i];
                var item = EchoObject.NewCompound();
                item["TargetObjectSourceId"] = new EchoObject(rem.TargetObjectSourceId.ToString());
                item["SourceComponentId"] = new EchoObject(rem.SourceComponentId.ToString());
                list.ListAdd(item);
            }
            root["RemovedComponents"] = list;
        }

        if (data.AddedGameObjects.Count > 0)
        {
            var list = EchoObject.NewList();
            for (int i = 0; i < data.AddedGameObjects.Count; i++)
            {
                AddedGameObjectOverride add = data.AddedGameObjects[i];
                var item = EchoObject.NewCompound();
                item["ParentSourceId"] = new EchoObject(add.ParentSourceId.ToString());
                item["AddedGameObjectId"] = new EchoObject(add.AddedGameObjectId.ToString());
                if (add.SiblingIndex >= 0)
                    item["SiblingIndex"] = new EchoObject(add.SiblingIndex);
                item["GameObjectData"] = add.GameObjectData.Clone();
                list.ListAdd(item);
            }
            root["AddedGameObjects"] = list;
        }

        if (data.RemovedGameObjects.Count > 0)
        {
            var list = EchoObject.NewList();
            for (int i = 0; i < data.RemovedGameObjects.Count; i++)
            {
                var item = EchoObject.NewCompound();
                item["TargetObjectSourceId"] = new EchoObject(data.RemovedGameObjects[i].TargetObjectSourceId.ToString());
                list.ListAdd(item);
            }
            root["RemovedGameObjects"] = list;
        }

        return root;
    }

    /// <summary>
    /// Recursively resolves <paramref name="targetGuid"/> (Regular Prefab, Model Prefab, or Variant)
    /// into a live <see cref="GameObject"/> tree with source identifiers preserved. Detects cycles
    /// through <paramref name="visited"/>.
    /// </summary>
    internal static bool ResolvePrefabTree(
        Guid targetGuid,
        HashSet<Guid> visited,
        Action<Guid, string>? addDependency,
        out GameObject? resolvedTree,
        out string? error)
    {
        resolvedTree = null;
        error = null;

        if (targetGuid == Guid.Empty)
        {
            error = "Prefab variant references an empty BasePrefabAssetId.";
            return false;
        }

        if (!visited.Add(targetGuid))
        {
            error = $"Circular prefab variant inheritance detected involving {targetGuid}.";
            return false;
        }

        addDependency?.Invoke(targetGuid, "PrefabVariantBase");

        EditorAssetBackend? db = EditorAssetBackend.Instance;
        if (db != null && db.TryGetSourcePath(targetGuid, out string sourcePath)
            && sourcePath.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)
            && File.Exists(sourcePath))
        {
            string text = File.ReadAllText(sourcePath);
            EchoObject echo = EchoObject.ReadFromString(text);

            if (IsVariantEcho(echo))
            {
                PrefabVariantData nestedVariant = ReadVariantData(echo);
                if (!ResolvePrefabTree(nestedVariant.BasePrefabAssetId, visited, addDependency, out GameObject? parentTree, out error)
                    || parentTree == null)
                {
                    return false;
                }

                ApplyVariantDataToTree(parentTree, nestedVariant);
                resolvedTree = parentTree;
                return true;
            }

            // Regular .prefab source on disk — deserialize preserving its stable source identifiers.
            resolvedTree = GameObject.DeserializePreservingIdentifiers(echo);
            if (resolvedTree == null)
            {
                error = $"Failed to deserialize base prefab '{sourcePath}'.";
                return false;
            }
            return true;
        }

        // Model Prefab (.fbx/.glb/.gltf/.obj) or pre-baked PrefabAsset in AssetDatabase.
        PrefabAsset? prefabAsset = AssetDatabase.Get(targetGuid) as PrefabAsset;
        if (prefabAsset?.GameObjectData == null)
        {
            error = $"Base prefab asset {targetGuid} could not be loaded.";
            return false;
        }

        resolvedTree = GameObject.DeserializePreservingIdentifiers(prefabAsset.GameObjectData);
        if (resolvedTree == null)
        {
            error = $"Failed to deserialize baked GameObjectData for base prefab {targetGuid}.";
            return false;
        }
        return true;
    }

    /// <summary>
    /// Applies sparse <see cref="PrefabVariantData"/> onto a resolved base <see cref="GameObject"/>
    /// tree in deterministic order:
    /// <c>RemovedGameObjects -> RemovedComponents -> AddedGameObjects -> AddedComponents -> PropertyOverrides</c>.
    /// Preserves all inherited identifiers and stamps deterministic identifiers onto added nodes/components
    /// so multi-level variant chains remain stably addressable.
    /// </summary>
    public static void ApplyVariantDataToTree(GameObject baseRoot, PrefabVariantData data)
    {
        // 1. RemovedGameObjects (never remove the root itself)
        for (int i = 0; i < data.RemovedGameObjects.Count; i++)
        {
            Guid removeId = data.RemovedGameObjects[i].TargetObjectSourceId;
            if (removeId == Guid.Empty || removeId == baseRoot.Identifier) continue;
            GameObject? victim = baseRoot.FindChildByIdentifier(removeId, deep: true);
            if (victim != null && !ReferenceEquals(victim, baseRoot))
            {
                victim.SetParent(null, worldPositionStays: false);
                victim.Dispose();
            }
        }

        // 2. RemovedComponents
        for (int i = 0; i < data.RemovedComponents.Count; i++)
        {
            RemovedComponentOverride rem = data.RemovedComponents[i];
            if (rem.SourceComponentId == Guid.Empty) continue;
            GameObject? targetGo = ResolveTargetGO(baseRoot, rem.TargetObjectSourceId);
            if (targetGo == null) continue;
            MonoBehaviour? comp = targetGo.GetComponentByIdentifier(rem.SourceComponentId);
            if (comp != null)
                targetGo.RemoveComponent(comp);
        }

        // 3. AddedGameObjects
        for (int i = 0; i < data.AddedGameObjects.Count; i++)
        {
            AddedGameObjectOverride add = data.AddedGameObjects[i];
            if (add.GameObjectData == null) continue;
            GameObject? parentGo = ResolveTargetGO(baseRoot, add.ParentSourceId);
            if (parentGo == null) continue;

            GameObject? added = GameObject.DeserializePreservingIdentifiers(add.GameObjectData);
            if (added == null) continue;
            if (add.AddedGameObjectId != Guid.Empty)
                added.SetIdentifier(add.AddedGameObjectId);

            added.SetParent(parentGo, worldPositionStays: false);
            if (add.SiblingIndex >= 0 && add.SiblingIndex < parentGo.Children.Count)
                added.SetSiblingIndex(add.SiblingIndex);
        }

        // 4. AddedComponents
        for (int i = 0; i < data.AddedComponents.Count; i++)
        {
            AddedComponentOverride add = data.AddedComponents[i];
            if (add.ComponentData == null) continue;
            GameObject? targetGo = ResolveTargetGO(baseRoot, add.TargetObjectSourceId);
            if (targetGo == null) continue;

            MonoBehaviour? comp;
            using (new GameObject.IdentifierScope(true))
                comp = Serializer.Deserialize<MonoBehaviour>(add.ComponentData, new SerializationContext());
            if (comp == null || comp.IsNotValid()) continue;

            if (add.AddedComponentId != Guid.Empty)
                comp.Identifier = add.AddedComponentId;

            targetGo.AddComponent(comp);
            if (add.InsertIndex >= 0 && add.InsertIndex < targetGo._components.Count)
            {
                int currentIdx = targetGo._components.IndexOf(comp);
                if (currentIdx >= 0 && currentIdx != add.InsertIndex)
                {
                    targetGo._components.RemoveAt(currentIdx);
                    int clamped = Math.Clamp(add.InsertIndex, 0, targetGo._components.Count);
                    targetGo._components.Insert(clamped, comp);
                }
            }
        }

        // 5. PropertyOverrides
        for (int i = 0; i < data.PropertyOverrides.Count; i++)
        {
            PrefabUtility.ApplyPropertyOverrideToTree(baseRoot, data.PropertyOverrides[i]);
        }
    }

    /// <summary>
    /// Computes a minimal <see cref="PrefabVariantData"/> representing the difference between
    /// <paramref name="editedRoot"/> and <paramref name="baseRoot"/>.
    /// Works both when <paramref name="editedRoot"/> is a scene instance (using <c>SourceIdentifier</c>
    /// pairing) and when <paramref name="editedRoot"/> is a detached prefab-stage tree (using matching
    /// <c>Identifier</c>s).
    /// </summary>
    public static PrefabVariantData ComputeVariantDelta(
        GameObject editedRoot,
        GameObject baseRoot,
        Guid basePrefabAssetId,
        bool isSceneInstance)
    {
        var data = new PrefabVariantData { BasePrefabAssetId = basePrefabAssetId };

        // Map base GO identifiers -> base GO and collect surviving source GO ids.
        var baseGosById = new Dictionary<Guid, GameObject>();
        CollectGosById(baseRoot, baseGosById);

        var matchedSourceGoIds = new HashSet<Guid>();
        CollectDeltaRecursive(editedRoot, baseRoot, baseRoot, editedRoot.PrefabAssetId, isSceneInstance, baseGosById, matchedSourceGoIds, data);

        // Any inherited child in baseRoot that was not matched in editedRoot is a RemovedGameObject
        // (unless its ancestor was already marked removed).
        CollectRemovedGos(baseRoot, baseRoot, matchedSourceGoIds, data);

        return data;
    }

    private static void CollectDeltaRecursive(
        GameObject editedGo,
        GameObject baseGo,
        GameObject baseRoot,
        Guid boundaryPrefabId,
        bool isSceneInstance,
        Dictionary<Guid, GameObject> baseGosById,
        HashSet<Guid> matchedSourceGoIds,
        PrefabVariantData data)
    {
        matchedSourceGoIds.Add(baseGo.Identifier);

        string goPath = ReferenceEquals(baseGo, baseRoot) ? "" : $"i{baseGo.Identifier:N}";
        string goPrefix = string.IsNullOrEmpty(goPath) ? "$" : $"{goPath}.$";
        bool isRoot = ReferenceEquals(baseGo, baseRoot);

        // 1. Compare GO-level properties.
        // For a detached Variant stage, even root Name/Transform/IsStatic edits belong in the Variant;
        // for creating a Variant from a scene instance, root Name/Transform are per-instance placement
        // and are skipped on the root (while all child Names & Transforms ARE captured).
        PrefabUtility.CompareGoPropertiesToOverrides(
            editedGo, baseGo, goPrefix, includeNameAndTransform: !isRoot || !isSceneInstance, data.PropertyOverrides);

        // 2. Compare components: matched inherited vs added vs removed.
        var matchedSourceCompIds = new HashSet<Guid>();
        for (int i = 0; i < editedGo._components.Count; i++)
        {
            MonoBehaviour editedComp = editedGo._components[i];
            MonoBehaviour? baseComp = FindMatchingBaseComponent(editedComp, baseGo);
            if (baseComp != null)
            {
                matchedSourceCompIds.Add(baseComp.Identifier);
                string compPrefix = string.IsNullOrEmpty(goPath)
                    ? $"{baseComp.Identifier:N}"
                    : $"{goPath}.{baseComp.Identifier:N}";
                PrefabUtility.CompareComponentFieldsToOverrides(editedComp, baseComp, compPrefix, data.PropertyOverrides);
            }
            else
            {
                Guid stableId = editedComp.Identifier != Guid.Empty ? editedComp.Identifier : Guid.NewGuid();
                EchoObject? serialized = SerializeCleanComponent(editedComp, stableId);
                if (serialized != null)
                {
                    data.AddedComponents.Add(new AddedComponentOverride
                    {
                        TargetObjectSourceId = ReferenceEquals(baseGo, baseRoot) ? Guid.Empty : baseGo.Identifier,
                        AddedComponentId = stableId,
                        InsertIndex = i,
                        ComponentData = serialized,
                    });
                }
            }
        }

        for (int i = 0; i < baseGo._components.Count; i++)
        {
            MonoBehaviour baseComp = baseGo._components[i];
            if (!matchedSourceCompIds.Contains(baseComp.Identifier))
            {
                data.RemovedComponents.Add(new RemovedComponentOverride
                {
                    TargetObjectSourceId = ReferenceEquals(baseGo, baseRoot) ? Guid.Empty : baseGo.Identifier,
                    SourceComponentId = baseComp.Identifier,
                });
            }
        }

        // 3. Compare children: matched inherited vs added.
        for (int i = 0; i < editedGo.Children.Count; i++)
        {
            GameObject editedChild = editedGo.Children[i];
            GameObject? baseChild = FindMatchingBaseChild(editedChild, baseGo, baseGosById);
            if (baseChild != null)
            {
                CollectDeltaRecursive(editedChild, baseChild, baseRoot, boundaryPrefabId, isSceneInstance, baseGosById, matchedSourceGoIds, data);
            }
            else
            {
                Guid stableGoId = editedChild.Identifier != Guid.Empty ? editedChild.Identifier : Guid.NewGuid();
                EchoObject? serialized = SerializeCleanAddedSubtree(editedChild, boundaryPrefabId);
                if (serialized != null)
                {
                    data.AddedGameObjects.Add(new AddedGameObjectOverride
                    {
                        ParentSourceId = ReferenceEquals(baseGo, baseRoot) ? Guid.Empty : baseGo.Identifier,
                        AddedGameObjectId = stableGoId,
                        SiblingIndex = i,
                        GameObjectData = serialized,
                    });
                }
            }
        }
    }

    private static void CollectRemovedGos(
        GameObject current,
        GameObject baseRoot,
        HashSet<Guid> matchedSourceGoIds,
        PrefabVariantData data)
    {
        for (int i = 0; i < current.Children.Count; i++)
        {
            GameObject child = current.Children[i];
            if (!matchedSourceGoIds.Contains(child.Identifier))
            {
                data.RemovedGameObjects.Add(new RemovedGameObjectOverride
                {
                    TargetObjectSourceId = child.Identifier,
                });
                continue; // Removing a parent removes its whole subtree; do not duplicate descendants.
            }
            CollectRemovedGos(child, baseRoot, matchedSourceGoIds, data);
        }
    }

    private static MonoBehaviour? FindMatchingBaseComponent(MonoBehaviour editedComp, GameObject baseGo)
    {
        if (editedComp.SourceIdentifier != Guid.Empty)
        {
            MonoBehaviour? bySrc = baseGo.GetComponentByIdentifier(editedComp.SourceIdentifier);
            if (bySrc != null && bySrc.GetType() == editedComp.GetType())
                return bySrc;
        }
        MonoBehaviour? byId = baseGo.GetComponentByIdentifier(editedComp.Identifier);
        if (byId != null && byId.GetType() == editedComp.GetType())
            return byId;
        return null;
    }

    private static GameObject? FindMatchingBaseChild(
        GameObject editedChild,
        GameObject baseParent,
        Dictionary<Guid, GameObject> baseGosById)
    {
        if (editedChild.SourceIdentifier != Guid.Empty && baseGosById.TryGetValue(editedChild.SourceIdentifier, out GameObject? bySrc))
            return bySrc;
        if (baseGosById.TryGetValue(editedChild.Identifier, out GameObject? byId))
            return byId;
        return null;
    }

    internal static EchoObject? SerializeCleanComponent(MonoBehaviour comp, Guid stableId)
    {
        Guid oldId = comp.Identifier;
        Guid oldSrc = comp.SourceIdentifier;
        try
        {
            comp.Identifier = stableId;
            comp.SetSourceIdentifier(Guid.Empty);
            return Serializer.Serialize(typeof(object), comp);
        }
        finally
        {
            comp.Identifier = oldId;
            comp.SetSourceIdentifier(oldSrc);
        }
    }

    internal static EchoObject? SerializeCleanAddedSubtree(GameObject addedGo, Guid boundaryPrefabId)
    {
        Guid oldAssetId = addedGo.AssetID;
        try
        {
            addedGo.AssetID = Guid.Empty;
            EchoObject? raw = Serializer.Serialize(typeof(object), addedGo);
            if (raw == null) return null;
            GameObject? clone = GameObject.DeserializePreservingIdentifiers(raw);
            if (clone == null) return null;
            try
            {
                if (boundaryPrefabId != Guid.Empty)
                    StripBoundaryPrefabData(clone, boundaryPrefabId);
                return Serializer.Serialize(typeof(object), clone);
            }
            finally
            {
                clone.Dispose();
            }
        }
        finally
        {
            addedGo.AssetID = oldAssetId;
        }
    }

    private static void StripBoundaryPrefabData(GameObject go, Guid boundaryPrefabId)
    {
        if (go.PrefabAssetId == boundaryPrefabId)
            go.ClearPrefabData();
        for (int i = 0; i < go.Children.Count; i++)
        {
            if (go.Children[i].PrefabAssetId == boundaryPrefabId || !go.Children[i].IsPrefabInstance)
                StripBoundaryPrefabData(go.Children[i], boundaryPrefabId);
        }
    }

    private static void CollectGosById(GameObject go, Dictionary<Guid, GameObject> map)
    {
        map[go.Identifier] = go;
        for (int i = 0; i < go.Children.Count; i++)
            CollectGosById(go.Children[i], map);
    }

    internal static GameObject? ResolveTargetGO(GameObject root, Guid sourceId)
    {
        if (sourceId == Guid.Empty || sourceId == root.Identifier)
            return root;
        return root.FindChildByIdentifier(sourceId, deep: true);
    }

    private static bool TryReadGuid(EchoObject? tag, out Guid guid)
    {
        guid = Guid.Empty;
        if (tag == null) return false;
        string? text = null;
        if (tag.TagType == EchoType.String)
            text = tag.StringValue;
        else if (tag.TagType == EchoType.Compound && tag.TryGet("$v", out EchoObject? v) && v?.TagType == EchoType.String)
            text = v.StringValue;
        return text != null && Guid.TryParse(text, out guid) && guid != Guid.Empty;
    }
}
