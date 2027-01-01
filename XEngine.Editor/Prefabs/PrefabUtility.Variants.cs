// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using XEngine.Echo;
using XEngine.Editor.Core;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.Importers;
using XEngine.Editor.Projects;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.Prefabs;

/// <summary>Descriptor for a component added onto a prefab instance (not present in its prefab source).</summary>
public readonly record struct AddedComponentInfo(GameObject TargetGameObject, MonoBehaviour Component);

/// <summary>Descriptor for an inherited component removed from a prefab instance.</summary>
public readonly record struct RemovedComponentInfo(
    GameObject TargetGameObject,
    RemovedComponentOverride Override,
    MonoBehaviour? SourceComponent);

/// <summary>Descriptor for a child GameObject added under a prefab instance.</summary>
public readonly record struct AddedGameObjectInfo(GameObject ParentGameObject, GameObject AddedGameObject);

/// <summary>Descriptor for an inherited child GameObject removed from a prefab instance.</summary>
public readonly record struct RemovedGameObjectInfo(Guid SourceObjectId, string Name, Guid ParentSourceId);

/// <summary>
/// Headless disposable scope (Unity <c>PrefabUtility.EditPrefabContentsScope</c> equivalent) for
/// safely loading, mutating, and saving a Regular Prefab or Prefab Variant without entering the
/// visual Prefab Stage.
/// </summary>
public sealed class EditPrefabContentsScope : IDisposable
{
    public GameObject PrefabContentsRoot { get; }
    public string AssetPath { get; }
    public Guid AssetGuid { get; }
    public bool IsVariant { get; }
    public Guid BasePrefabAssetId { get; }

    /// <summary>When true (default), <see cref="Dispose"/> writes changes back to disk and reimports.</summary>
    public bool SaveOnDispose { get; set; } = true;

    private bool _disposed;

    public EditPrefabContentsScope(string assetPath)
        : this(ResolveGuidFromPath(assetPath))
    {
    }

    public EditPrefabContentsScope(Guid prefabGuid)
    {
        if (prefabGuid == Guid.Empty)
            throw new ArgumentException("Prefab asset GUID cannot be empty.", nameof(prefabGuid));

        EditorAssetBackend db = EditorAssetBackend.Instance
            ?? throw new InvalidOperationException("EditorAssetBackend is not initialized.");
        AssetEntry entry = db.GetEntry(prefabGuid)
            ?? throw new FileNotFoundException($"Prefab asset '{prefabGuid}' is not indexed in AssetDatabase.");
        PrefabAsset prefab = AssetDatabase.Get(prefabGuid) as PrefabAsset
            ?? throw new InvalidOperationException($"Asset '{entry.Path}' is not a valid PrefabAsset.");

        if (prefab.IsReadOnly)
            throw new InvalidOperationException($"Prefab '{entry.Path}' is a read-only Model prefab and cannot be edited directly. Create a Prefab Variant instead.");
        if (prefab.GameObjectData == null)
            throw new InvalidOperationException($"Prefab '{entry.Path}' has no serialized GameObjectData.");

        GameObject? root = GameObject.DeserializePreservingIdentifiers(prefab.GameObjectData);
        if (root == null)
            throw new InvalidOperationException($"Failed to deserialize prefab contents for '{entry.Path}'.");

        AssetGuid = prefabGuid;
        AssetPath = AssetImporter.ToUnityAssetPath(entry.Path);
        IsVariant = prefab.IsVariant;
        BasePrefabAssetId = prefab.BasePrefabAssetId;
        PrefabContentsRoot = root;
    }

    private static Guid ResolveGuidFromPath(string assetPath)
    {
        EditorAssetBackend db = EditorAssetBackend.Instance
            ?? throw new InvalidOperationException("EditorAssetBackend is not initialized.");
        string rel = AssetImporter.ToRelativeAssetPath(assetPath);
        Guid guid = db.PathToGuid(rel);
        if (guid == Guid.Empty)
            throw new FileNotFoundException($"Prefab asset not found at '{assetPath}'.");
        return guid;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try
        {
            if (SaveOnDispose)
                PrefabUtility.SavePrefabContentsInternal(AssetGuid, PrefabContentsRoot, IsVariant, BasePrefabAssetId);
        }
        finally
        {
            PrefabContentsRoot.Dispose();
        }
    }
}

public static partial class PrefabUtility
{
    // ================================================================
    //  Prefab Variant Creation & Introspection
    // ================================================================

    /// <summary>
    /// Creates an empty sparse Prefab Variant inheriting from <paramref name="basePrefabGuid"/>
    /// (which may be a Regular Prefab, Model Prefab, or another Prefab Variant).
    /// Returns the new variant's asset GUID, or <see cref="Guid.Empty"/> on failure.
    /// </summary>
    public static Guid CreatePrefabVariant(Guid basePrefabGuid, string relativeSavePath)
    {
        if (basePrefabGuid == Guid.Empty || string.IsNullOrWhiteSpace(relativeSavePath) || Project.Current == null)
            return Guid.Empty;
        if (!EnsureNotPlaying(nameof(CreatePrefabVariant))) return Guid.Empty;

        EditorAssetBackend? db = EditorAssetBackend.Instance;
        if (db == null) return Guid.Empty;

        if (AssetDatabase.Get(basePrefabGuid) is not PrefabAsset)
        {
            Runtime.Debug.LogWarning($"[Prefab] Cannot create variant: base asset {basePrefabGuid} is not a PrefabAsset.");
            return Guid.Empty;
        }

        string rel = AssetImporter.ToRelativeAssetPath(relativeSavePath);
        if (!rel.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
            rel += ".prefab";
        if (!Project.Current.TryGetEditableAssetPath(rel, out string absolutePath))
            return Guid.Empty;

        var variantData = new PrefabVariantData { BasePrefabAssetId = basePrefabGuid };
        EchoObject echo = PrefabVariantCodec.WriteVariantData(variantData);

        Directory.CreateDirectory(Path.GetDirectoryName(absolutePath)!);
        File.WriteAllText(absolutePath, echo.WriteToString());
        MetaFile.EnsureMeta(absolutePath, nameof(PrefabImporter));

        Guid variantGuid = db.ImportFile(rel);
        Runtime.Debug.Log($"[Prefab] Created prefab variant: {rel} (base={basePrefabGuid})");
        return variantGuid;
    }

    /// <summary>
    /// Creates a Prefab Variant from a live prefab instance in the scene, capturing all of its
    /// current property and structural overrides into a sparse Variant <c>.prefab</c> file and
    /// rebinding the scene instance to the newly created Variant.
    /// </summary>
    public static Guid CreatePrefabVariant(GameObject sourceInstance, string relativeSavePath)
    {
        if (sourceInstance == null || !sourceInstance.IsPrefabInstance || Project.Current == null)
            return Guid.Empty;
        if (!EnsureNotPlaying(nameof(CreatePrefabVariant))) return Guid.Empty;

        EditorAssetBackend? db = EditorAssetBackend.Instance;
        if (db == null) return Guid.Empty;

        GameObject root = GetPrefabInstanceRoot(sourceInstance) ?? sourceInstance;
        Guid baseGuid = root.PrefabAssetId;
        GameObject? baseTree = GetCachedPrefabSource(baseGuid);
        if (baseTree == null) return Guid.Empty;

        string rel = AssetImporter.ToRelativeAssetPath(relativeSavePath);
        if (!rel.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
            rel += ".prefab";
        if (!Project.Current.TryGetEditableAssetPath(rel, out string absolutePath))
            return Guid.Empty;

        PrefabVariantData variantData = PrefabVariantCodec.ComputeVariantDelta(root, baseTree, baseGuid, isSceneInstance: true);
        EchoObject echo = PrefabVariantCodec.WriteVariantData(variantData);

        Directory.CreateDirectory(Path.GetDirectoryName(absolutePath)!);
        File.WriteAllText(absolutePath, echo.WriteToString());
        MetaFile.EnsureMeta(absolutePath, nameof(PrefabImporter));

        Guid variantGuid = db.ImportFile(rel);
        if (variantGuid == Guid.Empty) return Guid.Empty;

        // Rebind the live instance to the newly created variant and clear instance-level overrides.
        RebindInstanceToPrefab(root, variantGuid);
        EditorSceneManager.MarkDirty();
        Runtime.Debug.Log($"[Prefab] Created prefab variant from instance: {rel} (base={baseGuid})");
        return variantGuid;
    }

    /// <summary>Unity-aligned <see cref="PrefabAssetType"/> classification for a prefab asset, instance GO, or component.</summary>
    public static PrefabAssetType GetPrefabAssetType(EngineObject? obj)
    {
        if (obj == null) return PrefabAssetType.NotAPrefab;

        if (obj is PrefabAsset asset)
        {
            return asset.InstanceType switch
            {
                PrefabInstanceType.Model => PrefabAssetType.Model,
                PrefabInstanceType.Variant => PrefabAssetType.Variant,
                _ => PrefabAssetType.Regular,
            };
        }

        GameObject? go = obj as GameObject ?? (obj as MonoBehaviour)?.GameObject;
        if (go == null || !go.IsPrefabInstance)
            return PrefabAssetType.NotAPrefab;

        if (AssetDatabase.Get(go.PrefabAssetId) is not PrefabAsset resolved)
            return PrefabAssetType.MissingAsset;

        return GetPrefabAssetType(resolved);
    }

    /// <summary>Unity-aligned <see cref="PrefabInstanceStatus"/> for a scene object or component.</summary>
    public static PrefabInstanceStatus GetPrefabInstanceStatus(EngineObject? obj)
    {
        GameObject? go = obj as GameObject ?? (obj as MonoBehaviour)?.GameObject;
        if (go == null || !go.IsPrefabInstance)
            return PrefabInstanceStatus.NotAPrefab;

        return AssetDatabase.Get(go.PrefabAssetId) is PrefabAsset
            ? PrefabInstanceStatus.Connected
            : PrefabInstanceStatus.MissingAsset;
    }

    /// <summary>
    /// Returns the inheritance chain starting at <paramref name="prefabGuid"/> and walking
    /// <see cref="PrefabAsset.BasePrefabAssetId"/> up to the root Regular or Model prefab.
    /// Cycle-safe.
    /// </summary>
    public static List<Guid> GetPrefabVariantChain(Guid prefabGuid)
    {
        var chain = new List<Guid>();
        if (prefabGuid == Guid.Empty) return chain;

        var visited = new HashSet<Guid>();
        Guid current = prefabGuid;
        while (current != Guid.Empty && visited.Add(current))
        {
            chain.Add(current);
            if (AssetDatabase.Get(current) is PrefabAsset pa && pa.IsVariant)
                current = pa.BasePrefabAssetId;
            else
                break;
        }
        return chain;
    }

    /// <summary>
    /// Returns the corresponding object in the direct source prefab asset for a prefab instance
    /// <see cref="GameObject"/> or <see cref="MonoBehaviour"/>, or null if it was added on the instance.
    /// </summary>
    public static T? GetCorrespondingObjectFromSource<T>(T componentOrObject) where T : EngineObject
    {
        if (componentOrObject == null) return null;

        if (componentOrObject is GameObject go)
        {
            if (!go.IsPrefabInstance || go.SourceIdentifier == Guid.Empty) return null;
            GameObject? sourceRoot = GetCachedPrefabSource(go.PrefabAssetId);
            if (sourceRoot == null) return null;
            GameObject? match = sourceRoot.Identifier == go.SourceIdentifier
                ? sourceRoot
                : sourceRoot.FindChildByIdentifier(go.SourceIdentifier, deep: true);
            return match as T;
        }

        if (componentOrObject is MonoBehaviour comp && comp.GameObject is { IsPrefabInstance: true } owner)
        {
            if (comp.SourceIdentifier == Guid.Empty) return null;
            GameObject? sourceRoot = GetCachedPrefabSource(owner.PrefabAssetId);
            if (sourceRoot == null) return null;
            GameObject? sourceGo = owner.SourceIdentifier == Guid.Empty || sourceRoot.Identifier == owner.SourceIdentifier
                ? sourceRoot
                : sourceRoot.FindChildByIdentifier(owner.SourceIdentifier, deep: true);
            MonoBehaviour? sourceComp = sourceGo?.GetComponentByIdentifier(comp.SourceIdentifier);
            return sourceComp as T;
        }

        return null;
    }

    /// <summary>
    /// Walks the variant inheritance chain to return the corresponding object from the earliest
    /// (most original) prefab asset in the chain where this object/component first existed.
    /// </summary>
    public static T? GetCorrespondingObjectFromOriginalSource<T>(T componentOrObject) where T : EngineObject
    {
        if (componentOrObject == null) return null;

        GameObject? ownerGo = componentOrObject as GameObject ?? (componentOrObject as MonoBehaviour)?.GameObject;
        if (ownerGo == null || !ownerGo.IsPrefabInstance) return null;

        List<Guid> chain = GetPrefabVariantChain(ownerGo.PrefabAssetId);
        // Walk from the original ancestor (end of chain) toward the derived variant (start of chain).
        for (int i = chain.Count - 1; i >= 0; i--)
        {
            GameObject? sourceRoot = GetCachedPrefabSource(chain[i]);
            if (sourceRoot == null) continue;

            if (componentOrObject is GameObject go)
            {
                if (go.SourceIdentifier == Guid.Empty) return null;
                GameObject? match = sourceRoot.Identifier == go.SourceIdentifier
                    ? sourceRoot
                    : sourceRoot.FindChildByIdentifier(go.SourceIdentifier, deep: true);
                if (match is T typed) return typed;
            }
            else if (componentOrObject is MonoBehaviour comp)
            {
                if (comp.SourceIdentifier == Guid.Empty) return null;
                GameObject? sourceGo = ownerGo.SourceIdentifier == Guid.Empty || sourceRoot.Identifier == ownerGo.SourceIdentifier
                    ? sourceRoot
                    : sourceRoot.FindChildByIdentifier(ownerGo.SourceIdentifier, deep: true);
                MonoBehaviour? sourceComp = sourceGo?.GetComponentByIdentifier(comp.SourceIdentifier);
                if (sourceComp is T typed) return typed;
            }
        }

        return null;
    }

    // ================================================================
    //  Structural Overrides Inspection & Manipulation
    // ================================================================

    /// <summary>Lists all components added to GameObjects inside <paramref name="instanceRoot"/>'s prefab boundary.</summary>
    public static List<AddedComponentInfo> GetAddedComponents(GameObject instanceRoot)
    {
        var result = new List<AddedComponentInfo>();
        if (instanceRoot == null || !instanceRoot.IsPrefabInstance) return result;

        GameObject root = GetPrefabInstanceRoot(instanceRoot) ?? instanceRoot;
        Guid boundaryId = root.PrefabAssetId;
        GameObject? sourceRoot = GetCachedPrefabSource(boundaryId);

        CollectAddedComponentsRecursive(root, root, boundaryId, sourceRoot, result);
        return result;
    }

    private static void CollectAddedComponentsRecursive(
        GameObject current,
        GameObject instanceRoot,
        Guid boundaryId,
        GameObject? sourceRoot,
        List<AddedComponentInfo> result)
    {
        if (current.PrefabAssetId != boundaryId) return;

        GameObject? sourceGo = sourceRoot != null
            ? (ReferenceEquals(current, instanceRoot) ? sourceRoot : ResolveSourceNode(sourceRoot, current))
            : null;

        for (int i = 0; i < current._components.Count; i++)
        {
            MonoBehaviour comp = current._components[i];
            if (comp.SourceIdentifier == Guid.Empty)
            {
                // Verify it's not a legacy pre-SourceIdentifier inherited component matching by Identifier.
                bool matchesSourceById = sourceGo != null && sourceGo.GetComponentByIdentifier(comp.Identifier) != null;
                if (!matchesSourceById)
                    result.Add(new AddedComponentInfo(current, comp));
            }
        }

        for (int i = 0; i < current.Children.Count; i++)
        {
            GameObject child = current.Children[i];
            if (child.PrefabAssetId == boundaryId)
                CollectAddedComponentsRecursive(child, instanceRoot, boundaryId, sourceRoot, result);
        }
    }

    /// <summary>Lists all inherited components removed from <paramref name="instanceRoot"/>.</summary>
    public static List<RemovedComponentInfo> GetRemovedComponents(GameObject instanceRoot)
    {
        var result = new List<RemovedComponentInfo>();
        if (instanceRoot == null || !instanceRoot.IsPrefabInstance) return result;

        GameObject root = GetPrefabInstanceRoot(instanceRoot) ?? instanceRoot;
        if (!root.HasPrefabRemovedComponents) return result;

        GameObject? sourceRoot = GetCachedPrefabSource(root.PrefabAssetId);
        for (int i = 0; i < root.PrefabRemovedComponents.Count; i++)
        {
            RemovedComponentOverride rem = root.PrefabRemovedComponents[i];
            GameObject? instanceGo = FindInstanceNodeBySourceId(root, rem.TargetObjectSourceId);
            if (instanceGo == null) continue;

            GameObject? sourceGo = sourceRoot != null ? PrefabVariantCodec.ResolveTargetGO(sourceRoot, rem.TargetObjectSourceId) : null;
            MonoBehaviour? sourceComp = sourceGo?.GetComponentByIdentifier(rem.SourceComponentId);
            result.Add(new RemovedComponentInfo(instanceGo, rem, sourceComp));
        }
        return result;
    }

    /// <summary>Lists all child GameObjects added under <paramref name="instanceRoot"/>'s prefab boundary.</summary>
    public static List<AddedGameObjectInfo> GetAddedGameObjects(GameObject instanceRoot)
    {
        var result = new List<AddedGameObjectInfo>();
        if (instanceRoot == null || !instanceRoot.IsPrefabInstance) return result;

        GameObject root = GetPrefabInstanceRoot(instanceRoot) ?? instanceRoot;
        Guid boundaryId = root.PrefabAssetId;
        GameObject? sourceRoot = GetCachedPrefabSource(boundaryId);

        CollectAddedGameObjectsRecursive(root, boundaryId, sourceRoot, result);
        return result;
    }

    private static void CollectAddedGameObjectsRecursive(
        GameObject current,
        Guid boundaryId,
        GameObject? sourceRoot,
        List<AddedGameObjectInfo> result)
    {
        for (int i = 0; i < current.Children.Count; i++)
        {
            GameObject child = current.Children[i];
            if (!child.IsPrefabInstance)
            {
                result.Add(new AddedGameObjectInfo(current, child));
                continue; // Do not double-report descendants of an added GO subtree.
            }

            if (child.PrefabAssetId == boundaryId)
            {
                // An inherited child always carries a non-empty SourceIdentifier (stamped at instantiation),
                // even if the source .prefab file was rewritten from scratch with new identifiers.
                if (child.SourceIdentifier == Guid.Empty && (sourceRoot == null || ResolveSourceNode(sourceRoot, child) == null))
                {
                    result.Add(new AddedGameObjectInfo(current, child));
                    continue;
                }
                CollectAddedGameObjectsRecursive(child, boundaryId, sourceRoot, result);
            }
            else
            {
                // Different PrefabAssetId => nested prefab instance; check whether it existed in the parent source.
                bool nestedInSource = sourceRoot != null
                    && (sourceRoot.FindChildByIdentifier(child.Identifier, deep: true) != null
                        || (child.SourceIdentifier != Guid.Empty && sourceRoot.FindChildByIdentifier(child.SourceIdentifier, deep: true) != null));
                if (!nestedInSource)
                    result.Add(new AddedGameObjectInfo(current, child));
            }
        }
    }

    /// <summary>Lists all inherited child GameObjects explicitly removed from <paramref name="instanceRoot"/>.</summary>
    public static List<RemovedGameObjectInfo> GetRemovedGameObjects(GameObject instanceRoot)
    {
        var result = new List<RemovedGameObjectInfo>();
        if (instanceRoot == null || !instanceRoot.IsPrefabInstance) return result;

        GameObject root = GetPrefabInstanceRoot(instanceRoot) ?? instanceRoot;
        if (!root.HasPrefabRemovedGameObjects) return result;

        GameObject? sourceRoot = GetCachedPrefabSource(root.PrefabAssetId);
        for (int i = 0; i < root.PrefabRemovedGameObjects.Count; i++)
        {
            Guid srcId = root.PrefabRemovedGameObjects[i];
            GameObject? sourceNode = sourceRoot?.FindChildByIdentifier(srcId, deep: true);
            string name = sourceNode?.Name ?? srcId.ToString("N")[..8];
            Guid parentId = sourceNode?.Parent != null && !ReferenceEquals(sourceNode.Parent, sourceRoot)
                ? sourceNode.Parent.Identifier
                : Guid.Empty;
            result.Add(new RemovedGameObjectInfo(srcId, name, parentId));
        }
        return result;
    }

    /// <summary>
    /// Removes a component from a prefab instance. If the component was inherited from the prefab
    /// asset, records a <see cref="RemovedComponentOverride"/> on the instance root; if it was added
    /// on the instance, removes it directly without creating a removal override.
    /// </summary>
    public static bool RemoveComponentFromPrefabInstance(GameObject targetGo, MonoBehaviour comp)
    {
        if (targetGo == null || comp == null) return false;
        if (!targetGo.IsPrefabInstance)
        {
            targetGo.RemoveComponent(comp);
            EditorSceneManager.MarkDirty();
            return true;
        }

        GameObject root = GetPrefabInstanceRoot(targetGo) ?? targetGo;
        Guid sourceCompId = comp.SourceIdentifier;
        if (sourceCompId == Guid.Empty)
        {
            GameObject? sourceRoot = GetCachedPrefabSource(root.PrefabAssetId);
            GameObject? sourceGo = sourceRoot != null
                ? (ReferenceEquals(targetGo, root) ? sourceRoot : ResolveSourceNode(sourceRoot, targetGo))
                : null;
            if (sourceGo?.GetComponentByIdentifier(comp.Identifier) != null)
                sourceCompId = comp.Identifier;
        }

        if (sourceCompId != Guid.Empty)
        {
            Guid targetSrcId = ReferenceEquals(targetGo, root) ? Guid.Empty : targetGo.SourceIdentifier;
            bool alreadyRecorded = false;
            for (int i = 0; i < root.PrefabRemovedComponents.Count; i++)
            {
                RemovedComponentOverride existing = root.PrefabRemovedComponents[i];
                if (existing.TargetObjectSourceId == targetSrcId && existing.SourceComponentId == sourceCompId)
                {
                    alreadyRecorded = true;
                    break;
                }
            }
            if (!alreadyRecorded)
            {
                root.PrefabRemovedComponents.Add(new RemovedComponentOverride
                {
                    TargetObjectSourceId = targetSrcId,
                    SourceComponentId = sourceCompId,
                });
            }
        }

        // Purge any property overrides targeting the removed component.
        string prefix = BuildComponentOverridePrefix(targetGo, comp);
        root.PrefabOverrides.RemoveAll(o => o.Path.StartsWith(prefix, StringComparison.Ordinal));

        targetGo.RemoveComponent(comp);
        EditorSceneManager.MarkDirty();
        return true;
    }

    /// <summary>
    /// Removes a child GameObject from a prefab instance (never the instance root itself).
    /// Inherited children record their <see cref="GameObject.SourceIdentifier"/> into
    /// <see cref="GameObject.PrefabRemovedGameObjects"/>; added children are removed cleanly.
    /// </summary>
    public static bool RemoveGameObjectFromPrefabInstance(GameObject targetGo)
    {
        if (targetGo == null || targetGo.Parent == null) return false;

        GameObject? root = targetGo.IsPrefabInstance ? GetPrefabInstanceRoot(targetGo) : FindAncestorPrefabRoot(targetGo);
        if (root == null || ReferenceEquals(targetGo, root))
            return false;

        bool isInherited = targetGo.PrefabAssetId == root.PrefabAssetId && targetGo.SourceIdentifier != Guid.Empty;
        if (isInherited)
        {
            if (!root.PrefabRemovedGameObjects.Contains(targetGo.SourceIdentifier))
                root.PrefabRemovedGameObjects.Add(targetGo.SourceIdentifier);

            string goSeg = $"i{targetGo.Identifier:N}";
            root.PrefabOverrides.RemoveAll(o => o.Path.Contains(goSeg, StringComparison.Ordinal));
        }

        Scene? scene = targetGo.Scene;
        targetGo.SetParent(null, worldPositionStays: false);
        scene?.Remove(targetGo);
        targetGo.Dispose();
        EditorSceneManager.MarkDirty();
        return true;
    }

    // ================================================================
    //  Per-Item Structural Apply / Revert
    // ================================================================

    public static bool ApplyAddedComponent(GameObject instanceRoot, MonoBehaviour addedComp, Guid? targetPrefabAssetId = null)
    {
        if (instanceRoot == null || addedComp == null || addedComp.GameObject == null) return false;
        if (!EnsureNotPlaying(nameof(ApplyAddedComponent))) return false;

        GameObject root = GetPrefabInstanceRoot(instanceRoot) ?? instanceRoot;
        Guid targetGuid = targetPrefabAssetId ?? root.PrefabAssetId;
        GameObject targetGo = addedComp.GameObject;
        Guid targetSrcId = ReferenceEquals(targetGo, root) ? Guid.Empty : targetGo.SourceIdentifier;
        Guid stableCompId = addedComp.Identifier != Guid.Empty ? addedComp.Identifier : Guid.NewGuid();
        EchoObject? serialized = PrefabVariantCodec.SerializeCleanComponent(addedComp, stableCompId);
        if (serialized == null) return false;

        int insertIdx = targetGo._components.IndexOf(addedComp);
        bool ok = MutateTargetPrefab(root.PrefabAssetId, targetGuid, prefabTree =>
        {
            GameObject? destGo = PrefabVariantCodec.ResolveTargetGO(prefabTree, targetSrcId);
            if (destGo == null) return false;

            MonoBehaviour? clone;
            using (new GameObject.IdentifierScope(true))
                clone = Serializer.Deserialize<MonoBehaviour>(serialized, new SerializationContext());
            if (clone == null || clone.IsNotValid()) return false;
            clone.Identifier = stableCompId;
            destGo.AddComponent(clone);
            if (insertIdx >= 0 && insertIdx < destGo._components.Count)
            {
                int cur = destGo._components.IndexOf(clone);
                if (cur >= 0 && cur != insertIdx)
                {
                    destGo._components.RemoveAt(cur);
                    destGo._components.Insert(Math.Clamp(insertIdx, 0, destGo._components.Count), clone);
                }
            }
            return true;
        });

        if (!ok) return false;
        addedComp.SetSourceIdentifier(stableCompId);
        RefreshAllInstances(targetGuid);
        EditorSceneManager.MarkDirty();
        return true;
    }

    public static bool RevertAddedComponent(GameObject instanceRoot, MonoBehaviour addedComp)
    {
        if (instanceRoot == null || addedComp == null || addedComp.GameObject == null) return false;
        GameObject targetGo = addedComp.GameObject;
        GameObject root = GetPrefabInstanceRoot(instanceRoot) ?? instanceRoot;
        string prefix = BuildComponentOverridePrefix(targetGo, addedComp);
        root.PrefabOverrides.RemoveAll(o => o.Path.StartsWith(prefix, StringComparison.Ordinal));
        targetGo.RemoveComponent(addedComp);
        EditorSceneManager.MarkDirty();
        return true;
    }

    public static bool ApplyRemovedComponent(GameObject instanceRoot, RemovedComponentOverride removed, Guid? targetPrefabAssetId = null)
    {
        if (instanceRoot == null || removed == null) return false;
        if (!EnsureNotPlaying(nameof(ApplyRemovedComponent))) return false;

        GameObject root = GetPrefabInstanceRoot(instanceRoot) ?? instanceRoot;
        Guid targetGuid = targetPrefabAssetId ?? root.PrefabAssetId;

        bool ok = MutateTargetPrefab(root.PrefabAssetId, targetGuid, prefabTree =>
        {
            GameObject? destGo = PrefabVariantCodec.ResolveTargetGO(prefabTree, removed.TargetObjectSourceId);
            if (destGo == null) return false;
            MonoBehaviour? comp = destGo.GetComponentByIdentifier(removed.SourceComponentId);
            if (comp == null) return false;
            destGo.RemoveComponent(comp);
            return true;
        });

        if (!ok) return false;
        root.PrefabRemovedComponents.RemoveAll(r =>
            r.TargetObjectSourceId == removed.TargetObjectSourceId && r.SourceComponentId == removed.SourceComponentId);
        RefreshAllInstances(targetGuid);
        EditorSceneManager.MarkDirty();
        return true;
    }

    public static bool RevertRemovedComponent(GameObject instanceRoot, RemovedComponentOverride removed)
    {
        if (instanceRoot == null || removed == null) return false;
        GameObject root = GetPrefabInstanceRoot(instanceRoot) ?? instanceRoot;
        GameObject? sourceRoot = GetCachedPrefabSource(root.PrefabAssetId);
        if (sourceRoot == null) return false;

        GameObject? sourceGo = PrefabVariantCodec.ResolveTargetGO(sourceRoot, removed.TargetObjectSourceId);
        MonoBehaviour? sourceComp = sourceGo?.GetComponentByIdentifier(removed.SourceComponentId);
        GameObject? instanceGo = FindInstanceNodeBySourceId(root, removed.TargetObjectSourceId);
        if (sourceComp == null || instanceGo == null) return false;

        EchoObject? serialized = PrefabVariantCodec.SerializeCleanComponent(sourceComp, sourceComp.Identifier);
        if (serialized == null) return false;

        MonoBehaviour? restored;
        using (new GameObject.IdentifierScope(true))
            restored = Serializer.Deserialize<MonoBehaviour>(serialized, new SerializationContext());
        if (restored == null || restored.IsNotValid()) return false;

        restored.SetSourceIdentifier(sourceComp.Identifier);
        restored.Identifier = Guid.NewGuid();
        instanceGo.AddComponent(restored);

        root.PrefabRemovedComponents.RemoveAll(r =>
            r.TargetObjectSourceId == removed.TargetObjectSourceId && r.SourceComponentId == removed.SourceComponentId);
        EditorSceneManager.MarkDirty();
        return true;
    }

    public static bool ApplyAddedGameObject(GameObject instanceRoot, GameObject addedGo, Guid? targetPrefabAssetId = null)
    {
        if (instanceRoot == null || addedGo == null || addedGo.Parent == null) return false;
        if (!EnsureNotPlaying(nameof(ApplyAddedGameObject))) return false;

        GameObject root = GetPrefabInstanceRoot(instanceRoot) ?? instanceRoot;
        Guid targetGuid = targetPrefabAssetId ?? root.PrefabAssetId;
        GameObject parentGo = addedGo.Parent;
        Guid parentSrcId = ReferenceEquals(parentGo, root) ? Guid.Empty : parentGo.SourceIdentifier;
        int siblingIdx = addedGo.GetSiblingIndex() ?? -1;

        EchoObject? serialized = PrefabVariantCodec.SerializeCleanAddedSubtree(addedGo, root.PrefabAssetId);
        if (serialized == null) return false;

        bool ok = MutateTargetPrefab(root.PrefabAssetId, targetGuid, prefabTree =>
        {
            GameObject? destParent = PrefabVariantCodec.ResolveTargetGO(prefabTree, parentSrcId);
            if (destParent == null) return false;
            GameObject? clone = GameObject.DeserializePreservingIdentifiers(serialized);
            if (clone == null) return false;
            clone.SetParent(destParent, worldPositionStays: false);
            if (siblingIdx >= 0 && siblingIdx < destParent.Children.Count)
                clone.SetSiblingIndex(siblingIdx);
            return true;
        });

        if (!ok) return false;
        StampAddedNodeAsSourcePaired(addedGo, root.PrefabAssetId);
        RefreshAllInstances(targetGuid);
        EditorSceneManager.MarkDirty();
        return true;
    }

    public static bool RevertAddedGameObject(GameObject instanceRoot, GameObject addedGo)
    {
        if (instanceRoot == null || addedGo == null) return false;
        Scene? scene = addedGo.Scene;
        addedGo.SetParent(null, worldPositionStays: false);
        scene?.Remove(addedGo);
        addedGo.Dispose();
        EditorSceneManager.MarkDirty();
        return true;
    }

    public static bool ApplyRemovedGameObject(GameObject instanceRoot, Guid removedSourceId, Guid? targetPrefabAssetId = null)
    {
        if (instanceRoot == null || removedSourceId == Guid.Empty) return false;
        if (!EnsureNotPlaying(nameof(ApplyRemovedGameObject))) return false;

        GameObject root = GetPrefabInstanceRoot(instanceRoot) ?? instanceRoot;
        Guid targetGuid = targetPrefabAssetId ?? root.PrefabAssetId;

        bool ok = MutateTargetPrefab(root.PrefabAssetId, targetGuid, prefabTree =>
        {
            GameObject? victim = prefabTree.FindChildByIdentifier(removedSourceId, deep: true);
            if (victim == null || ReferenceEquals(victim, prefabTree)) return false;
            victim.SetParent(null, worldPositionStays: false);
            victim.Dispose();
            return true;
        });

        if (!ok) return false;
        root.PrefabRemovedGameObjects.Remove(removedSourceId);
        RefreshAllInstances(targetGuid);
        EditorSceneManager.MarkDirty();
        return true;
    }

    public static bool RevertRemovedGameObject(GameObject instanceRoot, Guid removedSourceId)
    {
        if (instanceRoot == null || removedSourceId == Guid.Empty) return false;
        GameObject root = GetPrefabInstanceRoot(instanceRoot) ?? instanceRoot;
        GameObject? sourceRoot = GetCachedPrefabSource(root.PrefabAssetId);
        if (sourceRoot == null) return false;

        GameObject? sourceNode = sourceRoot.FindChildByIdentifier(removedSourceId, deep: true);
        if (sourceNode == null || ReferenceEquals(sourceNode, sourceRoot)) return false;

        Guid parentSrcId = sourceNode.Parent != null && !ReferenceEquals(sourceNode.Parent, sourceRoot)
            ? sourceNode.Parent.Identifier
            : Guid.Empty;
        GameObject? instanceParent = FindInstanceNodeBySourceId(root, parentSrcId);
        if (instanceParent == null) return false;

        EchoObject? serialized = Serializer.Serialize(typeof(object), sourceNode);
        if (serialized == null) return false;
        GameObject? restored = GameObject.DeserializePreservingIdentifiers(serialized);
        if (restored == null) return false;

        StampSubtreeFromPrefab(restored, root.PrefabAssetId);
        restored.SetParent(instanceParent, worldPositionStays: false);
        root.Scene?.Add(restored);

        root.PrefabRemovedGameObjects.Remove(removedSourceId);
        EditorSceneManager.MarkDirty();
        return true;
    }

    // ================================================================
    //  Target-Aware Property & Whole-Instance Apply (Regular & Variant)
    // ================================================================

    /// <summary>
    /// Applies a single <see cref="PropertyOverride"/> from an instance to either its direct prefab
    /// asset (Regular or Variant) or a specified editable ancestor prefab in its variant chain.
    /// </summary>
    public static bool ApplyPropertyOverride(GameObject instanceGO, PropertyOverride ov, Guid? targetPrefabAssetId = null)
        => ApplyPropertyOverrideCore(instanceGO, ov, targetPrefabAssetId, recordUndo: true);

    private static bool ApplyPropertyOverrideCore(GameObject instanceGO, PropertyOverride ov, Guid? targetPrefabAssetId, bool recordUndo)
    {
        if (instanceGO == null || !instanceGO.IsPrefabInstance || ov == null) return false;
        if (!EnsureNotPlaying(nameof(ApplyPropertyOverride))) return false;

        GameObject root = GetPrefabInstanceRoot(instanceGO) ?? instanceGO;
        Guid rootId = root.Identifier;
        Guid targetGuid = targetPrefabAssetId ?? root.PrefabAssetId;

        EditorAssetBackend? db = EditorAssetBackend.Instance;
        if (db == null || Project.Current == null) return false;
        AssetEntry? targetEntry = db.GetEntry(targetGuid);
        if (targetEntry == null || !Project.Current.TryGetEditableAssetPath(targetEntry.Path, out string absolutePath))
            return false;
        string? oldFileContent = File.Exists(absolutePath) ? File.ReadAllText(absolutePath) : null;
        string ovPath = ov.Path;
        EchoObject ovValue = ov.Value.Clone();

        bool ok = MutateTargetPrefab(root.PrefabAssetId, targetGuid, prefabTree =>
        {
            ParseOverridePath(prefabTree, ov.Path, out var targetObj, out string fieldPath, root);
            if (targetObj == null || string.IsNullOrEmpty(fieldPath)) return false;
            ApplyFieldValue(targetObj, fieldPath, ov.Value);
            return true;
        }, stripFromIntermediateVariants: (variantData, intermediateTree) =>
        {
            // Translate instance path to source path so intermediate variants stop masking the ancestor edit.
            string? sourcePath = TranslateInstancePathToSourcePath(root, ov.Path);
            if (!string.IsNullOrEmpty(sourcePath))
                variantData.PropertyOverrides.RemoveAll(o => o.Path == sourcePath);
        });

        if (!ok) return false;

        root.PrefabOverrides.RemoveAll(o => o.Path == ov.Path);

        if (recordUndo)
        {
            Undo.RegisterAction("Apply Single Override",
                undo: () =>
                {
                    if (oldFileContent != null) File.WriteAllText(absolutePath, oldFileContent);
                    _sourceCache.Remove(targetGuid);
                    db.Reimport(targetGuid);
                    var liveRoot = Undo.FindGO(rootId);
                    if (liveRoot != null)
                    {
                        liveRoot.PrefabOverrides.RemoveAll(o => o.Path == ovPath);
                        liveRoot.PrefabOverrides.Add(new PropertyOverride { Path = ovPath, Value = ovValue.Clone() });
                        EditorSceneManager.MarkSceneDirty(liveRoot.Scene);
                    }
                    RefreshAllInstances(targetGuid);
                },
                redo: () =>
                {
                    var liveRoot = Undo.FindGO(rootId);
                    if (liveRoot != null)
                        ApplyPropertyOverrideCore(liveRoot, new PropertyOverride { Path = ovPath, Value = ovValue.Clone() }, targetGuid, recordUndo: false);
                });
        }

        RefreshAllInstances(targetGuid);
        EditorSceneManager.MarkSceneDirty(root.Scene);
        return true;
    }

    /// <summary>
    /// Applies all property and structural overrides on <paramref name="instanceRoot"/> to its
    /// direct prefab (Regular or Variant) or to an editable ancestor prefab in its variant chain.
    /// </summary>
    public static bool ApplyPrefabInstance(GameObject instanceRoot, Guid? targetPrefabAssetId = null)
        => ApplyPrefabInstanceCore(instanceRoot, targetPrefabAssetId, recordUndo: true);

    private static bool ApplyPrefabInstanceCore(GameObject instanceRoot, Guid? targetPrefabAssetId, bool recordUndo)
    {
        if (instanceRoot == null || !instanceRoot.IsPrefabInstance) return false;
        if (!EnsureNotPlaying(nameof(ApplyPrefabInstance))) return false;

        EditorAssetBackend? db = EditorAssetBackend.Instance;
        if (db == null || Project.Current == null) return false;

        GameObject root = GetPrefabInstanceRoot(instanceRoot) ?? instanceRoot;
        Guid rootId = root.Identifier;
        Guid directGuid = root.PrefabAssetId;
        Guid targetGuid = targetPrefabAssetId ?? directGuid;

        if (AssetDatabase.Get(targetGuid) is not PrefabAsset targetPrefab || targetPrefab.IsReadOnly)
        {
            Runtime.Debug.LogWarning($"[Prefab] Cannot apply to read-only or missing prefab asset {targetGuid}.");
            return false;
        }

        AssetEntry? targetEntry = db.GetEntry(targetGuid);
        if (targetEntry == null || !Project.Current.TryGetEditableAssetPath(targetEntry.Path, out string absolutePath))
            return false;

        string? oldFileContent = File.Exists(absolutePath) ? File.ReadAllText(absolutePath) : null;
        var oldOverrides = root.PrefabOverrides.ToList();
        var oldRemovedComps = root.HasPrefabRemovedComponents ? root.PrefabRemovedComponents.ToList() : new List<RemovedComponentOverride>();
        var oldRemovedGos = root.HasPrefabRemovedGameObjects ? root.PrefabRemovedGameObjects.ToList() : new List<Guid>();

        if (targetGuid == directGuid && !targetPrefab.IsVariant)
        {
            // Fast path: direct Regular Prefab — write clean stripped tree directly (preserving source identifiers).
            GameObject? cleanCopy = BuildSourcePairedCleanCopy(root, targetPrefab);
            if (cleanCopy == null) return false;
            try
            {
                EchoObject? echo = Serializer.Serialize(typeof(object), cleanCopy);
                if (echo == null) return false;
                File.WriteAllText(absolutePath, echo.WriteToString());
            }
            finally
            {
                cleanCopy.Dispose();
            }
        }
        else if (targetGuid == directGuid && targetPrefab.IsVariant)
        {
            // Direct Prefab Variant: compute delta of instance against variant's base prefab and persist sparse variant.
            GameObject? baseTree = GetCachedPrefabSource(targetPrefab.BasePrefabAssetId);
            if (baseTree == null) return false;

            PrefabVariantData newDelta = PrefabVariantCodec.ComputeVariantDelta(root, baseTree, targetPrefab.BasePrefabAssetId, isSceneInstance: true);
            EchoObject variantEcho = PrefabVariantCodec.WriteVariantData(newDelta);
            File.WriteAllText(absolutePath, variantEcho.WriteToString());
        }
        else
        {
            // Ancestor target in the variant chain: apply all current property + structural overrides to targetGuid.
            List<AddedComponentOverride> addedComps = CaptureAddedComponentOverrides(root);
            List<AddedGameObjectOverride> addedGos = CaptureAddedGameObjectOverrides(root);
            var propOverrides = root.PrefabOverrides.ToList();

            bool ok = MutateTargetPrefab(directGuid, targetGuid, prefabTree =>
            {
                ApplyStructuralOverridesToTree(prefabTree, oldRemovedGos, oldRemovedComps, addedGos, addedComps);
                for (int i = 0; i < propOverrides.Count; i++)
                    ApplyPropertyOverrideToTree(prefabTree, propOverrides[i], root);
                return true;
            }, stripFromIntermediateVariants: (variantData, _) =>
            {
                for (int i = 0; i < propOverrides.Count; i++)
                {
                    string? srcPath = TranslateInstancePathToSourcePath(root, propOverrides[i].Path);
                    if (!string.IsNullOrEmpty(srcPath))
                        variantData.PropertyOverrides.RemoveAll(o => o.Path == srcPath);
                }
            });

            if (!ok) return false;
        }

        // Clear instance-level overrides & re-pair newly applied additions.
        ClearOverridesWithinBoundary(root, directGuid);
        root.PrefabRemovedComponents.Clear();
        root.PrefabRemovedGameObjects.Clear();

        _sourceCache.Remove(targetGuid);
        _sourceCache.Remove(directGuid);
        db.Reimport(targetGuid);
        if (targetGuid != directGuid)
            db.Reimport(directGuid);
        RefreshAllInstances(targetGuid);

        if (recordUndo)
        {
            var clonedOldOverrides = oldOverrides.Select(o => new PropertyOverride { Path = o.Path, Value = o.Value.Clone() }).ToList();
            Undo.RegisterAction("Apply Prefab Overrides",
                undo: () =>
                {
                    if (oldFileContent != null) File.WriteAllText(absolutePath, oldFileContent);
                    _sourceCache.Remove(targetGuid);
                    _sourceCache.Remove(directGuid);
                    db.Reimport(targetGuid);
                    if (targetGuid != directGuid) db.Reimport(directGuid);
                    var liveRoot = Undo.FindGO(rootId);
                    if (liveRoot != null)
                    {
                        liveRoot.PrefabOverrides = clonedOldOverrides.Select(o => new PropertyOverride { Path = o.Path, Value = o.Value.Clone() }).ToList();
                        liveRoot.PrefabRemovedComponents = oldRemovedComps.ToList();
                        liveRoot.PrefabRemovedGameObjects = oldRemovedGos.ToList();
                        EditorSceneManager.MarkSceneDirty(liveRoot.Scene);
                    }
                    RefreshAllInstances(targetGuid);
                },
                redo: () =>
                {
                    var liveRoot = Undo.FindGO(rootId);
                    if (liveRoot != null)
                        ApplyPrefabInstanceCore(liveRoot, targetGuid, recordUndo: false);
                });
        }

        EditorSceneManager.MarkSceneDirty(root.Scene);
        Runtime.Debug.Log($"[Prefab] Applied overrides to {targetEntry.Path}");
        return true;
    }

    // ================================================================
    //  Internal Persistence & Structural Refresh Helpers
    // ================================================================

    internal static bool SavePrefabContentsInternal(Guid prefabGuid, GameObject contentsRoot, bool isVariant, Guid basePrefabAssetId)
    {
        if (!EnsureNotPlaying(nameof(SavePrefabContentsInternal))) return false;
        EditorAssetBackend? db = EditorAssetBackend.Instance;
        if (db == null || Project.Current == null) return false;

        AssetEntry? entry = db.GetEntry(prefabGuid);
        if (entry == null || !Project.Current.TryGetEditableAssetPath(entry.Path, out string absolutePath))
            return false;
        if (!AssetModificationProcessorPipeline.AllowSaveAsset(entry.Path))
            return false;

        if (isVariant && basePrefabAssetId != Guid.Empty)
        {
            GameObject? baseTree = GetCachedPrefabSource(basePrefabAssetId);
            if (baseTree == null) return false;
            PrefabVariantData delta = PrefabVariantCodec.ComputeVariantDelta(contentsRoot, baseTree, basePrefabAssetId, isSceneInstance: false);
            EchoObject variantEcho = PrefabVariantCodec.WriteVariantData(delta);
            File.WriteAllText(absolutePath, variantEcho.WriteToString());
        }
        else
        {
            Guid savedAssetId = contentsRoot.AssetID;
            contentsRoot.AssetID = Guid.Empty;
            EchoObject? echo = Serializer.Serialize(typeof(object), contentsRoot);
            contentsRoot.AssetID = savedAssetId;
            if (echo == null) return false;
            File.WriteAllText(absolutePath, echo.WriteToString());
        }

        _sourceCache.Remove(prefabGuid);
        db.Reimport(prefabGuid);
        RefreshAllInstances(prefabGuid);
        return true;
    }

    private static bool MutateTargetPrefab(
        Guid instanceDirectPrefabGuid,
        Guid targetPrefabGuid,
        Func<GameObject, bool> mutateTree,
        Action<PrefabVariantData, GameObject>? stripFromIntermediateVariants = null)
    {
        EditorAssetBackend? db = EditorAssetBackend.Instance;
        if (db == null || Project.Current == null) return false;

        if (AssetDatabase.Get(targetPrefabGuid) is not PrefabAsset targetPrefab || targetPrefab.IsReadOnly)
        {
            Runtime.Debug.LogWarning($"[Prefab] Target prefab {targetPrefabGuid} is missing or read-only.");
            return false;
        }

        // Validate targetGuid is in the instance's variant chain.
        List<Guid> chain = GetPrefabVariantChain(instanceDirectPrefabGuid);
        int targetIdx = chain.IndexOf(targetPrefabGuid);
        if (targetIdx < 0)
        {
            Runtime.Debug.LogWarning($"[Prefab] Target prefab {targetPrefabGuid} is not in the inheritance chain of {instanceDirectPrefabGuid}.");
            return false;
        }

        AssetEntry? targetEntry = db.GetEntry(targetPrefabGuid);
        if (targetEntry == null || !Project.Current.TryGetEditableAssetPath(targetEntry.Path, out string absolutePath))
            return false;
        if (!AssetModificationProcessorPipeline.AllowSaveAsset(targetEntry.Path))
            return false;

        GameObject? tree = targetPrefab.GameObjectData != null
            ? GameObject.DeserializePreservingIdentifiers(targetPrefab.GameObjectData)
            : null;
        if (tree == null) return false;

        try
        {
            if (!mutateTree(tree)) return false;

            if (targetPrefab.IsVariant)
            {
                GameObject? baseTree = GetCachedPrefabSource(targetPrefab.BasePrefabAssetId);
                if (baseTree == null) return false;
                PrefabVariantData updatedDelta = PrefabVariantCodec.ComputeVariantDelta(tree, baseTree, targetPrefab.BasePrefabAssetId, isSceneInstance: false);
                File.WriteAllText(absolutePath, PrefabVariantCodec.WriteVariantData(updatedDelta).WriteToString());
            }
            else
            {
                EchoObject? echo = Serializer.Serialize(typeof(object), tree);
                if (echo == null) return false;
                File.WriteAllText(absolutePath, echo.WriteToString());
            }
        }
        finally
        {
            tree.Dispose();
        }

        // Clean matching overrides out of intermediate variants between instanceDirectPrefabGuid and targetPrefabGuid.
        if (stripFromIntermediateVariants != null && targetIdx > 0)
        {
            for (int i = targetIdx - 1; i >= 0; i--)
            {
                Guid interGuid = chain[i];
                AssetEntry? interEntry = db.GetEntry(interGuid);
                if (interEntry == null || !Project.Current.TryGetEditableAssetPath(interEntry.Path, out string interAbs))
                    continue;
                if (!File.Exists(interAbs)) continue;

                EchoObject interEcho = EchoObject.ReadFromString(File.ReadAllText(interAbs));
                if (!PrefabVariantCodec.IsVariantEcho(interEcho)) continue;

                PrefabVariantData interData = PrefabVariantCodec.ReadVariantData(interEcho);
                stripFromIntermediateVariants(interData, GetCachedPrefabSource(interGuid) ?? new GameObject());
                File.WriteAllText(interAbs, PrefabVariantCodec.WriteVariantData(interData).WriteToString());
                _sourceCache.Remove(interGuid);
            }
        }

        _sourceCache.Remove(targetPrefabGuid);
        db.Reimport(targetPrefabGuid);
        return true;
    }

    private static HashSet<Guid> CollectAffectedPrefabGuids(Guid rootPrefabGuid)
    {
        var result = new HashSet<Guid> { rootPrefabGuid };
        EditorAssetBackend? db = EditorAssetBackend.Instance;
        if (db == null) return result;

        var queue = new Queue<Guid>();
        queue.Enqueue(rootPrefabGuid);
        while (queue.Count > 0)
        {
            Guid current = queue.Dequeue();
            foreach (Guid dependent in db.Dependencies.GetDependents(current))
            {
                if (!result.Add(dependent)) continue;
                AssetEntry? depEntry = db.GetEntry(dependent);
                if (depEntry != null && depEntry.MainAssetType == typeof(PrefabAsset))
                    queue.Enqueue(dependent);
            }
        }
        return result;
    }

    private static List<AddedComponentOverride> CaptureAddedComponentOverrides(GameObject root)
    {
        List<AddedComponentInfo> added = GetAddedComponents(root);
        var list = new List<AddedComponentOverride>(added.Count);
        for (int i = 0; i < added.Count; i++)
        {
            GameObject target = added[i].TargetGameObject;
            MonoBehaviour comp = added[i].Component;
            Guid targetSrcId = ReferenceEquals(target, root) ? Guid.Empty : target.SourceIdentifier;
            EchoObject? serialized = PrefabVariantCodec.SerializeCleanComponent(comp, comp.Identifier);
            if (serialized == null) continue;
            list.Add(new AddedComponentOverride
            {
                TargetObjectSourceId = targetSrcId,
                AddedComponentId = comp.Identifier,
                InsertIndex = target._components.IndexOf(comp),
                ComponentData = serialized,
            });
        }
        return list;
    }

    private static List<AddedGameObjectOverride> CaptureAddedGameObjectOverrides(GameObject root)
    {
        List<AddedGameObjectInfo> added = GetAddedGameObjects(root);
        var list = new List<AddedGameObjectOverride>(added.Count);
        for (int i = 0; i < added.Count; i++)
        {
            GameObject parent = added[i].ParentGameObject;
            GameObject child = added[i].AddedGameObject;
            Guid parentSrcId = ReferenceEquals(parent, root) ? Guid.Empty : parent.SourceIdentifier;
            EchoObject? serialized = PrefabVariantCodec.SerializeCleanAddedSubtree(child, root.PrefabAssetId);
            if (serialized == null) continue;
            list.Add(new AddedGameObjectOverride
            {
                ParentSourceId = parentSrcId,
                AddedGameObjectId = child.Identifier,
                SiblingIndex = child.GetSiblingIndex() ?? -1,
                GameObjectData = serialized,
            });
        }
        return list;
    }

    private static void ApplyStructuralOverridesToInstance(
        GameObject freshRoot,
        List<Guid> removedGos,
        List<RemovedComponentOverride> removedComps,
        List<AddedGameObjectOverride> addedGos,
        List<AddedComponentOverride> addedComps)
    {
        // 1. Removed GameObjects (matched by SourceIdentifier on fresh instance)
        for (int i = 0; i < removedGos.Count; i++)
        {
            GameObject? victim = FindInstanceNodeBySourceId(freshRoot, removedGos[i]);
            if (victim != null && !ReferenceEquals(victim, freshRoot))
            {
                victim.SetParent(null, worldPositionStays: false);
                victim.Dispose();
            }
        }

        // 2. Removed Components (matched by TargetObjectSourceId + SourceComponentId)
        for (int i = 0; i < removedComps.Count; i++)
        {
            RemovedComponentOverride rem = removedComps[i];
            GameObject? targetGo = FindInstanceNodeBySourceId(freshRoot, rem.TargetObjectSourceId);
            if (targetGo == null) continue;
            for (int c = targetGo._components.Count - 1; c >= 0; c--)
            {
                if (targetGo._components[c].SourceIdentifier == rem.SourceComponentId)
                {
                    targetGo.RemoveComponent(targetGo._components[c]);
                    break;
                }
            }
        }

        // 3. Added GameObjects
        for (int i = 0; i < addedGos.Count; i++)
        {
            AddedGameObjectOverride add = addedGos[i];
            GameObject? parentGo = FindInstanceNodeBySourceId(freshRoot, add.ParentSourceId);
            if (parentGo == null || add.GameObjectData == null) continue;
            GameObject? clone = GameObject.DeserializePreservingIdentifiers(add.GameObjectData);
            if (clone == null) continue;
            if (add.AddedGameObjectId != Guid.Empty)
                clone.SetIdentifier(add.AddedGameObjectId);
            clone.SetParent(parentGo, worldPositionStays: false);
            if (add.SiblingIndex >= 0 && add.SiblingIndex < parentGo.Children.Count)
                clone.SetSiblingIndex(add.SiblingIndex);
        }

        // 4. Added Components
        for (int i = 0; i < addedComps.Count; i++)
        {
            AddedComponentOverride add = addedComps[i];
            GameObject? targetGo = FindInstanceNodeBySourceId(freshRoot, add.TargetObjectSourceId);
            if (targetGo == null || add.ComponentData == null) continue;
            MonoBehaviour? comp;
            using (new GameObject.IdentifierScope(true))
                comp = Serializer.Deserialize<MonoBehaviour>(add.ComponentData, new SerializationContext());
            if (comp == null || comp.IsNotValid()) continue;
            comp.SetSourceIdentifier(Guid.Empty);
            if (add.AddedComponentId != Guid.Empty)
                comp.Identifier = add.AddedComponentId;
            targetGo.AddComponent(comp);
            if (add.InsertIndex >= 0 && add.InsertIndex < targetGo._components.Count)
            {
                int cur = targetGo._components.IndexOf(comp);
                if (cur >= 0 && cur != add.InsertIndex)
                {
                    targetGo._components.RemoveAt(cur);
                    targetGo._components.Insert(Math.Clamp(add.InsertIndex, 0, targetGo._components.Count), comp);
                }
            }
        }
    }

    private static void ApplyStructuralOverridesToTree(
        GameObject prefabTree,
        List<Guid> removedGos,
        List<RemovedComponentOverride> removedComps,
        List<AddedGameObjectOverride> addedGos,
        List<AddedComponentOverride> addedComps)
    {
        var tempVariant = new PrefabVariantData
        {
            RemovedComponents = removedComps,
            AddedComponents = addedComps,
            AddedGameObjects = addedGos,
        };
        for (int i = 0; i < removedGos.Count; i++)
            tempVariant.RemovedGameObjects.Add(new RemovedGameObjectOverride { TargetObjectSourceId = removedGos[i] });
        PrefabVariantCodec.ApplyVariantDataToTree(prefabTree, tempVariant);
    }

    private static GameObject? BuildSourcePairedCleanCopy(GameObject instanceRoot, PrefabAsset currentPrefab)
    {
        GameObject? cleanCopy = CloneWithoutPrefabData(instanceRoot);
        if (cleanCopy == null) return null;

        // Restore source identifiers onto inherited nodes/components so applying a Regular Prefab
        // preserves its stable asset identifiers rather than replacing them with the instance's random IDs.
        RestoreSourceIdentifiersFromInstance(instanceRoot, cleanCopy, instanceRoot.PrefabAssetId);
        return cleanCopy;
    }

    private static void RestoreSourceIdentifiersFromInstance(GameObject instNode, GameObject cleanNode, Guid boundaryId)
    {
        if (instNode.PrefabAssetId == boundaryId && instNode.SourceIdentifier != Guid.Empty)
            cleanNode.SetIdentifier(instNode.SourceIdentifier);

        int compCount = Math.Min(instNode._components.Count, cleanNode._components.Count);
        for (int i = 0; i < compCount; i++)
        {
            if (instNode._components[i].SourceIdentifier != Guid.Empty)
                cleanNode._components[i].Identifier = instNode._components[i].SourceIdentifier;
        }

        int childCount = Math.Min(instNode.Children.Count, cleanNode.Children.Count);
        for (int i = 0; i < childCount; i++)
        {
            if (instNode.Children[i].PrefabAssetId == boundaryId)
                RestoreSourceIdentifiersFromInstance(instNode.Children[i], cleanNode.Children[i], boundaryId);
        }
    }

    private static void RebindInstanceToPrefab(GameObject root, Guid newPrefabGuid)
    {
        GameObject? sourceRoot = GetCachedPrefabSource(newPrefabGuid);
        Guid oldBoundary = root.PrefabAssetId;
        root.PrefabOverrides.Clear();
        root.PrefabRemovedComponents.Clear();
        root.PrefabRemovedGameObjects.Clear();

        RebindNodeRecursive(root, root, oldBoundary, newPrefabGuid, sourceRoot);
    }

    private static void RebindNodeRecursive(
        GameObject node,
        GameObject instanceRoot,
        Guid oldBoundary,
        Guid newPrefabGuid,
        GameObject? sourceRoot)
    {
        bool ownedByBoundary = !node.IsPrefabInstance || node.PrefabAssetId == oldBoundary;
        if (!ownedByBoundary) return;

        node.PrefabAssetId = newPrefabGuid;
        if (sourceRoot != null)
        {
            GameObject? matchedSource = ReferenceEquals(node, instanceRoot)
                ? sourceRoot
                : ResolveSourceNode(sourceRoot, node);
            if (matchedSource != null)
            {
                node.SetSourceIdentifier(matchedSource.Identifier);
                for (int i = 0; i < node._components.Count; i++)
                {
                    MonoBehaviour c = node._components[i];
                    MonoBehaviour? sc = (c.SourceIdentifier != Guid.Empty ? matchedSource.GetComponentByIdentifier(c.SourceIdentifier) : null)
                        ?? matchedSource.GetComponentByIdentifier(c.Identifier);
                    if (sc != null)
                        c.SetSourceIdentifier(sc.Identifier);
                }
            }
        }

        for (int i = 0; i < node.Children.Count; i++)
            RebindNodeRecursive(node.Children[i], instanceRoot, oldBoundary, newPrefabGuid, sourceRoot);
    }

    private static GameObject? ResolveSourceNode(GameObject sourceRoot, GameObject instanceNode)
    {
        if (instanceNode.SourceIdentifier != Guid.Empty)
        {
            GameObject? bySrc = sourceRoot.Identifier == instanceNode.SourceIdentifier
                ? sourceRoot
                : sourceRoot.FindChildByIdentifier(instanceNode.SourceIdentifier, deep: true);
            if (bySrc != null) return bySrc;
        }
        return sourceRoot.Identifier == instanceNode.Identifier
            ? sourceRoot
            : sourceRoot.FindChildByIdentifier(instanceNode.Identifier, deep: true);
    }

    private static GameObject? FindInstanceNodeBySourceId(GameObject instanceRoot, Guid sourceId)
    {
        if (sourceId == Guid.Empty || instanceRoot.SourceIdentifier == sourceId || instanceRoot.Identifier == sourceId)
            return instanceRoot;
        return FindInstanceNodeBySourceIdRecursive(instanceRoot, sourceId, instanceRoot.PrefabAssetId);
    }

    private static GameObject? FindInstanceNodeBySourceIdRecursive(GameObject node, Guid sourceId, Guid boundaryId)
    {
        for (int i = 0; i < node.Children.Count; i++)
        {
            GameObject child = node.Children[i];
            if (child.PrefabAssetId != boundaryId) continue;
            if (child.SourceIdentifier == sourceId || child.Identifier == sourceId)
                return child;
            GameObject? deep = FindInstanceNodeBySourceIdRecursive(child, sourceId, boundaryId);
            if (deep != null) return deep;
        }
        return null;
    }

    private static GameObject? FindAncestorPrefabRoot(GameObject go)
    {
        GameObject? current = go.Parent;
        while (current != null)
        {
            if (current.IsPrefabInstance)
                return GetPrefabInstanceRoot(current);
            current = current.Parent;
        }
        return null;
    }

    private static void StampAddedNodeAsSourcePaired(GameObject go, Guid prefabGuid)
    {
        if (go.IsPrefabInstance && go.PrefabAssetId != prefabGuid) return;
        go.PrefabAssetId = prefabGuid;
        go.SetSourceIdentifier(go.Identifier);
        for (int i = 0; i < go._components.Count; i++)
            go._components[i].SetSourceIdentifier(go._components[i].Identifier);
        for (int i = 0; i < go.Children.Count; i++)
            StampAddedNodeAsSourcePaired(go.Children[i], prefabGuid);
    }

    private static void StampSubtreeFromPrefab(GameObject go, Guid prefabGuid)
    {
        if (!PrefabAsset.StampPrefabNode(go, prefabGuid)) return;
        for (int i = 0; i < go.Children.Count; i++)
            StampSubtreeFromPrefab(go.Children[i], prefabGuid);
    }

    private static string? TranslateInstancePathToSourcePath(GameObject instanceRoot, string instancePath)
    {
        if (string.IsNullOrEmpty(instancePath)) return null;
        string[] parts = instancePath.Split('.');
        var outParts = new string[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            string seg = parts[i];
            if (seg.Length == 33 && seg[0] == 'i' && Guid.TryParseExact(seg.AsSpan(1), "N", out Guid goId))
            {
                GameObject? instGo = instanceRoot.FindChildByIdentifier(goId, deep: true);
                Guid srcId = instGo != null && instGo.SourceIdentifier != Guid.Empty ? instGo.SourceIdentifier : goId;
                outParts[i] = $"i{srcId:N}";
            }
            else if (seg.Length == 32 && Guid.TryParseExact(seg.AsSpan(), "N", out Guid compId))
            {
                MonoBehaviour? instComp = FindComponentDeep(instanceRoot, compId);
                Guid srcId = instComp != null && instComp.SourceIdentifier != Guid.Empty ? instComp.SourceIdentifier : compId;
                outParts[i] = $"{srcId:N}";
            }
            else
            {
                outParts[i] = seg;
            }
        }
        return string.Join(".", outParts);
    }
}
