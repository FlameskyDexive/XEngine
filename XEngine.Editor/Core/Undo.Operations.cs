// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Echo;
using XEngine.Editor.GUI.SceneView;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Runtime.SceneManagement;
using XEngine.Vector;

namespace XEngine.Editor.Core;

/// <summary>Undo/Redo notification payload carrying step metadata and direction.</summary>
public readonly struct UndoRedoInfo
{
    public string UndoName { get; }
    public int UndoGroup { get; }
    public bool IsRedo { get; }

    public UndoRedoInfo(string undoName, int undoGroup, bool isRedo)
    {
        UndoName = undoName ?? string.Empty;
        UndoGroup = undoGroup;
        IsRedo = isRedo;
    }
}

/// <summary>Callback signature for <see cref="Undo.UndoRedoEvent"/>.</summary>
public delegate void UndoRedoEventCallback(in UndoRedoInfo info);

/// <summary>Modification entry passed to <see cref="Undo.PostprocessModifications"/>.</summary>
public sealed record UndoPropertyModification(object Target, string Description, EchoObject Before, EchoObject After);

/// <summary>Public read-only snapshot of a single Undo/Redo stack entry for UI &amp; diagnostics.</summary>
public readonly record struct UndoStepInfo(
    int Index,
    int Group,
    string Name,
    int RecordCount,
    long EstimatedBytes,
    long TimestampMs,
    bool AffectsScene,
    bool IsCleanPoint);

public static partial class Undo
{
    // ================================================================
    //  Events & Diagnostics
    // ================================================================

    /// <summary>Callback delivering the step name, integer group, and undo/redo direction.</summary>
    public static event UndoRedoEventCallback? UndoRedoEvent;

    /// <summary>Fires immediately before pending recorded object snapshots are flushed into Undo steps.</summary>
    public static event Action? WillFlushUndoRecord;

    /// <summary>
    /// Optional hook invoked when property snapshots produce modifications. Subscribers may filter
    /// or inspect modifications before they enter the Undo stack.
    /// </summary>
    public static event Func<IReadOnlyList<UndoPropertyModification>, IReadOnlyList<UndoPropertyModification>>? PostprocessModifications;

    /// <summary>Fires when an Asset-GUID property record is restored via Undo or Redo.</summary>
    public static event Action<Guid, EngineObject>? OnAssetUndoRedo;

    /// <summary>Monotonic counter incremented whenever an Asset-GUID undo/redo restores an asset.</summary>
    internal static long AssetUndoVersion { get; private set; }
    internal static Guid LastAssetUndoGuid { get; private set; }

    /// <summary>Total approximate memory currently occupied by both Undo and Redo stacks.</summary>
    public static long CurrentMemoryBytes => CalculateTotalMemoryBytes();

    public static int UndoCount => _undoStack.Count;
    public static int RedoCount => _redoStack.Count;

    private static void NotifyAssetUndoRedo(Guid assetGuid, EngineObject asset)
    {
        AssetUndoVersion++;
        LastAssetUndoGuid = assetGuid;
        try { OnAssetUndoRedo?.Invoke(assetGuid, asset); }
        catch (Exception ex) { Runtime.Debug.LogWarning($"Undo: OnAssetUndoRedo subscriber threw: {ex.Message}"); }
    }

    // ================================================================
    //  Asset-Safe Serialization & Byte Estimation
    // ================================================================

    /// <summary>
    /// Serializes a target for Undo. Standalone <see cref="EngineObject"/> assets (e.g.
    /// <see cref="ScriptableObject"/>, <see cref="Material"/>, <see cref="AnimationClip"/>,
    /// <see cref="AudioMixer"/>) temporarily clear <see cref="EngineObject.AssetID"/> so Echo
    /// captures their actual fields instead of an <c>$extern</c> reference stub, while nested asset
    /// references inside those fields still serialize as external links.
    /// </summary>
    internal static EchoObject SerializeForUndo(object target)
    {
        if (target is EngineObject eo && eo.AssetID != Guid.Empty && target is not GameObject && target is not MonoBehaviour)
        {
            Guid savedId = eo.AssetID;
            try
            {
                eo.AssetID = Guid.Empty;
                return Serializer.Serialize(target.GetType(), target);
            }
            finally
            {
                eo.AssetID = savedId;
            }
        }
        return Serializer.Serialize(target.GetType(), target);
    }

    private static long EstimateEchoBytes(EchoObject? node)
    {
        if (node == null) return 0;
        switch (node.TagType)
        {
            case EchoType.Compound:
            {
                long sum = 48;
                foreach (var kv in node.Tags)
                    sum += 32 + (kv.Key.Length * 2L) + EstimateEchoBytes(kv.Value);
                return sum;
            }
            case EchoType.List:
            {
                long sum = 40;
                var list = node.List;
                for (int i = 0; i < list.Count; i++)
                    sum += 8 + EstimateEchoBytes(list[i]);
                return sum;
            }
            case EchoType.String:
                return 32 + ((node.StringValue?.Length ?? 0) * 2L);
            case EchoType.ByteArray:
                return 32 + (node.ByteArrayValue?.Length ?? 0);
            default:
                return 24;
        }
    }

    // ================================================================
    //  Explicit Object / Hierarchy Pending Buffer
    // ================================================================

    private sealed class PendingExplicitEntry
    {
        public required object Target;
        public required string Name;
        public required EchoObject Before;
        public bool CompleteSnapshot;
        public bool FullHierarchy;
        public Guid ParentId;
        public int SiblingIndex;
        public Scene? OwnerScene;
    }

    private static readonly List<PendingExplicitEntry> _pendingExplicitRecords = new();

    private static bool AllowPropertyModification(object target, string description, EchoObject before, EchoObject after)
    {
        if (PostprocessModifications == null) return true;
        var list = new List<UndoPropertyModification>(1) { new(target, description, before, after) };
        try
        {
            var filtered = PostprocessModifications.Invoke(list);
            return filtered != null && filtered.Count > 0;
        }
        catch (Exception ex)
        {
            Runtime.Debug.LogWarning($"Undo: PostprocessModifications threw: {ex.Message}");
            return true;
        }
    }

    private static void FlushExplicitObjectRecords()
    {
        if (_pendingExplicitRecords.Count == 0) return;

        var snapshotEntries = new List<PendingExplicitEntry>(_pendingExplicitRecords);
        _pendingExplicitRecords.Clear();

        var records = new List<UndoRecord>(snapshotEntries.Count);
        string stepName = string.Empty;
        HashSet<Scene>? dirtyScenes = null;
        bool allPropertyRecords = true;
        var propertyRecords = new List<PropertyRecord>(snapshotEntries.Count);

        for (int i = 0; i < snapshotEntries.Count; i++)
        {
            var entry = snapshotEntries[i];
            if (entry.Target is EngineObject eo && eo.IsDisposed) continue;
            if (string.IsNullOrEmpty(stepName) && !string.IsNullOrEmpty(entry.Name))
                stepName = entry.Name;

            try
            {
                if (entry.FullHierarchy && entry.Target is GameObject go)
                {
                    EchoObject afterTree = Serializer.Serialize(typeof(object), go);
                    if (entry.Before.Equals(afterTree)) continue;
                    if (!AllowPropertyModification(go, entry.Name, entry.Before, afterTree)) continue;

                    Guid goId = go.Identifier;
                    Guid beforeParentId = entry.ParentId;
                    int beforeSiblingIdx = entry.SiblingIndex;
                    Guid afterParentId = go.Parent?.Identifier ?? Guid.Empty;
                    int afterSiblingIdx = go.Parent != null ? go.Parent.Children.IndexOf(go) : go.Scene?.GetRootIndex(go) ?? -1;
                    Scene? ownerScene = go.Scene ?? entry.OwnerScene;
                    EchoObject beforeTree = entry.Before;

                    records.Add(new ActionRecord(
                        undo: () => RestoreFullHierarchyTree(ownerScene, goId, beforeTree, beforeParentId, beforeSiblingIdx),
                        redo: () => RestoreFullHierarchyTree(ownerScene, goId, afterTree, afterParentId, afterSiblingIdx),
                        affectsScene: true,
                        ownerScene: ownerScene,
                        targetGuid: goId,
                        estimatedBytes: EstimateEchoBytes(beforeTree) + EstimateEchoBytes(afterTree) + 256));
                    allPropertyRecords = false;

                    if (ownerScene != null && !ownerScene.IsDisposed)
                        (dirtyScenes ??= new HashSet<Scene>()).Add(ownerScene);
                }
                else
                {
                    EchoObject after = SerializeForUndo(entry.Target);
                    if (entry.Before.Equals(after)) continue;
                    if (!AllowPropertyModification(entry.Target, entry.Name, entry.Before, after)) continue;

                    var pr = new PropertyRecord(entry.Target, entry.Before, after, entry.CompleteSnapshot);
                    records.Add(pr);
                    propertyRecords.Add(pr);

                    Scene? targetScene = pr.GetAffectedScene();
                    if (targetScene != null && !targetScene.IsDisposed
                        && (SceneManager.IsSceneLoaded(targetScene) || ReferenceEquals(targetScene, Scene.Current)))
                        (dirtyScenes ??= new HashSet<Scene>()).Add(targetScene);
                }
            }
            catch (Exception ex)
            {
                Runtime.Debug.LogError($"Undo: failed to flush explicit record '{entry.Name}' on '{entry.Target.GetType().Name}': {ex.Message}");
            }
        }

        if (dirtyScenes != null)
            foreach (Scene dirtyScene in dirtyScenes)
                EditorSceneManager.MarkSceneDirty(dirtyScene);

        if (records.Count == 0) return;

        string finalName = string.IsNullOrEmpty(stepName) ? "Modify Properties" : stepName;
        if (allPropertyRecords && TryCoalesce(propertyRecords, finalName))
        {
            _redoStack.Clear();
            return;
        }

        PushStep(new UndoStep(finalName, records, isCoalescable: allPropertyRecords));
    }

    private static void RestoreFullHierarchyTree(Scene? preferredScene, Guid goId, EchoObject serializedTree, Guid parentId, int siblingIndex)
    {
        Scene? scene = ResolveScene(preferredScene);
        if (scene == null) return;

        GameObject? existing = FindGO(goId);
        if (existing != null)
        {
            Scene? existingScene = existing.Scene ?? scene;
            var children = new List<GameObject>();
            foreach (var child in existing.GetChildrenDeep())
                children.Add(child);
            for (int i = children.Count - 1; i >= 0; i--)
                existingScene.Remove(children[i]);
            existingScene.Remove(existing);
            existing.Dispose();
        }

        GameObject? restored = Recreate(scene, serializedTree, parentId, siblingIndex);
        if (restored != null)
            EditorSceneManager.MarkSceneDirty(scene);
    }

    // ================================================================
    //  Integer Group Transactions
    // ================================================================

    /// <summary>Returns the current integer Undo group index.</summary>
    public static int GetCurrentGroup() => s_currentGroup;

    /// <summary>
    /// Flushes pending records, increments the integer Undo group, and breaks coalescing so
    /// subsequent edits always form a distinct Undo step.
    /// </summary>
    public static void IncrementCurrentGroup()
    {
        CommitNumericEdits();
        FlushPendingRecords();
        s_currentGroup++;
        s_currentGroupName = null;
        s_groupCoalesceBroken = true;
    }

    /// <summary>Returns the name of the current Undo group, or empty string if none is set.</summary>
    public static string GetCurrentGroupName()
    {
        if (!string.IsNullOrEmpty(s_currentGroupName))
            return s_currentGroupName;
        for (int i = _undoStack.Count - 1; i >= 0; i--)
            if (_undoStack[i].Group == s_currentGroup)
                return _undoStack[i].Description;
        return string.Empty;
    }

    /// <summary>Sets the display name of the current Undo group and updates matching top steps.</summary>
    public static void SetCurrentGroupName(string name)
    {
        s_currentGroupName = name ?? string.Empty;
        for (int i = _undoStack.Count - 1; i >= 0; i--)
        {
            if (_undoStack[i].Group != s_currentGroup) break;
            _undoStack[i].Description = s_currentGroupName;
        }
    }

    /// <summary>
    /// Merges all Undo operations with <c>Group &gt;= groupIndex</c> at the top of the Undo stack
    /// into a single Undo step assigned to <paramref name="groupIndex"/>.
    /// </summary>
    public static void CollapseUndoOperations(int groupIndex)
    {
        if (Application.IsPlaying) return;
        CommitNumericEdits();
        FlushPendingRecords();

        int firstIdx = _undoStack.Count;
        while (firstIdx > 0 && _undoStack[firstIdx - 1].Group >= groupIndex)
            firstIdx--;

        int count = _undoStack.Count - firstIdx;
        if (count <= 0) return;

        if (count == 1)
        {
            _undoStack[firstIdx].Group = groupIndex;
            if (!string.IsNullOrEmpty(s_currentGroupName))
                _undoStack[firstIdx].Description = s_currentGroupName;
            _undoStack[firstIdx].IsCoalescable = false;
            return;
        }

        var mergedRecords = new List<UndoRecord>();
        string mergedName = !string.IsNullOrEmpty(s_currentGroupName)
            ? s_currentGroupName
            : _undoStack[firstIdx].Description;

        for (int i = firstIdx; i < _undoStack.Count; i++)
            mergedRecords.AddRange(_undoStack[i].Records);

        _undoStack.RemoveRange(firstIdx, count);
        var collapsed = new UndoStep(mergedName, mergedRecords, isCoalescable: false, group: groupIndex);
        collapsed.Compact();
        _undoStack.Add(collapsed);
    }

    /// <summary>
    /// Undoes and permanently discards all Undo operations belonging to the current group
    /// (without pushing them onto the Redo stack).
    /// </summary>
    public static void RevertAllInCurrentGroup()
    {
        if (Application.IsPlaying) return;
        CommitNumericEdits();
        FlushPendingRecords();
        RevertStepsMatching(s_currentGroup, inclusive: true);
    }

    /// <summary>
    /// Undoes and permanently discards all Undo operations with <c>Group &gt; groupIndex</c>
    /// (without pushing them onto the Redo stack).
    /// </summary>
    public static void RevertAllDownToGroup(int groupIndex)
    {
        if (Application.IsPlaying) return;
        CommitNumericEdits();
        FlushPendingRecords();
        RevertStepsMatching(groupIndex, inclusive: false);
    }

    private static void RevertStepsMatching(int targetGroup, bool inclusive)
    {
        bool revertedAny = false;
        while (_undoStack.Count > 0)
        {
            UndoStep top = _undoStack[^1];
            bool match = inclusive ? top.Group == targetGroup : top.Group > targetGroup;
            if (!match) break;

            _undoStack.RemoveAt(_undoStack.Count - 1);
            for (int i = top.Records.Count - 1; i >= 0; i--)
            {
                try { top.Records[i].PerformUndo(); }
                catch (Exception ex) { Runtime.Debug.LogWarning($"Undo: revert failed for record {i}: {ex.Message}"); }
            }
            UpdateDirtyStateForStep(top);
            revertedAny = true;
        }

        if (revertedAny)
            OnUndoRedo?.Invoke();
    }

    /// <summary>Flushes all pending recorded object snapshots immediately.</summary>
    public static void FlushUndoRecordObjects()
    {
        CommitNumericEdits();
        FlushPendingRecords();
    }

    /// <summary>
    /// Removes all Undo and Redo records targeting <paramref name="identifier"/> from history and
    /// pending buffers, dropping any steps that become empty.
    /// </summary>
    public static void ClearUndo(object identifier)
    {
        if (identifier == null) return;

        _pendingSnapshots.Remove(identifier);
        for (int i = _pendingExplicitRecords.Count - 1; i >= 0; i--)
            if (ReferenceEquals(_pendingExplicitRecords[i].Target, identifier))
                _pendingExplicitRecords.RemoveAt(i);

        RemoveObjectFromStack(_undoStack, identifier);
        RemoveObjectFromStack(_redoStack, identifier);
    }

    private static void RemoveObjectFromStack(List<UndoStep> stack, object identifier)
    {
        for (int i = stack.Count - 1; i >= 0; i--)
        {
            UndoStep step = stack[i];
            for (int r = step.Records.Count - 1; r >= 0; r--)
            {
                if (step.Records[r].TargetsObject(identifier))
                    step.Records.RemoveAt(r);
            }
            if (step.Records.Count == 0)
                stack.RemoveAt(i);
            else
                step.RefreshMetadata();
        }
    }

    // ================================================================
    //  Object, Component & Hierarchy Operations
    // ================================================================

    /// <summary>
    /// Records any subsequent modifications made to <paramref name="objectToUndo"/> (component,
    /// GameObject, standalone EngineObject asset, or plain serializable object) under
    /// <paramref name="name"/>. Must be called BEFORE mutating the object.
    /// </summary>
    public static void RecordObject(object objectToUndo, string name)
        => RecordExplicitObjectInternal(objectToUndo, name, completeSnapshot: false);

    /// <summary>Records subsequent modifications to multiple objects as a single named Undo step.</summary>
    public static void RecordObjects(IReadOnlyList<object> objectsToUndo, string name)
    {
        if (Application.IsPlaying || objectsToUndo == null) return;
        for (int i = 0; i < objectsToUndo.Count; i++)
            if (objectsToUndo[i] != null)
                RecordExplicitObjectInternal(objectsToUndo[i], name, completeSnapshot: false);
    }

    /// <summary>
    /// Records a full (non-delta-compacted) snapshot of <paramref name="objectToUndo"/> before
    /// complex mutations (e.g. arbitrary collection restructures).
    /// </summary>
    public static void RegisterCompleteObjectUndo(object objectToUndo, string name)
        => RecordExplicitObjectInternal(objectToUndo, name, completeSnapshot: true);

    private static void RecordExplicitObjectInternal(object objectToUndo, string name, bool completeSnapshot)
    {
        if (Application.IsPlaying || objectToUndo == null) return;
        if (objectToUndo is EngineObject eo && eo.IsDisposed) return;

        for (int i = 0; i < _pendingExplicitRecords.Count; i++)
        {
            if (ReferenceEquals(_pendingExplicitRecords[i].Target, objectToUndo))
            {
                if (completeSnapshot) _pendingExplicitRecords[i].CompleteSnapshot = true;
                if (!string.IsNullOrEmpty(name)) _pendingExplicitRecords[i].Name = name;
                return;
            }
        }

        EchoObject before = SerializeForUndo(objectToUndo);
        _pendingExplicitRecords.Add(new PendingExplicitEntry
        {
            Target = objectToUndo,
            Name = string.IsNullOrWhiteSpace(name) ? "Modify Properties" : name,
            Before = before,
            CompleteSnapshot = completeSnapshot,
            FullHierarchy = false,
        });
    }

    /// <summary>
    /// Records the entire GameObject subtree rooted at <paramref name="go"/> before arbitrary
    /// hierarchy/component mutations. Undo/Redo restores the full subtree preserving identifiers.
    /// </summary>
    public static void RegisterFullObjectHierarchyUndo(GameObject go, string name)
    {
        if (Application.IsPlaying || go == null || go.IsDisposed) return;

        for (int i = 0; i < _pendingExplicitRecords.Count; i++)
        {
            if (ReferenceEquals(_pendingExplicitRecords[i].Target, go) && _pendingExplicitRecords[i].FullHierarchy)
            {
                if (!string.IsNullOrEmpty(name)) _pendingExplicitRecords[i].Name = name;
                return;
            }
        }

        EchoObject beforeTree = Serializer.Serialize(typeof(object), go);
        Guid parentId = go.Parent?.Identifier ?? Guid.Empty;
        int siblingIdx = go.Parent != null ? go.Parent.Children.IndexOf(go) : go.Scene?.GetRootIndex(go) ?? -1;

        _pendingExplicitRecords.Add(new PendingExplicitEntry
        {
            Target = go,
            Name = string.IsNullOrWhiteSpace(name) ? "Modify Hierarchy" : name,
            Before = beforeTree,
            CompleteSnapshot = true,
            FullHierarchy = true,
            ParentId = parentId,
            SiblingIndex = siblingIdx,
            OwnerScene = go.Scene,
        });
    }

    /// <summary>
    /// Registers a newly created <see cref="GameObject"/> or <see cref="MonoBehaviour"/> component for Undo.
    /// </summary>
    public static void RegisterCreatedObjectUndo(EngineObject objectToUndo, string name)
    {
        if (Application.IsPlaying || objectToUndo == null || objectToUndo.IsDisposed) return;

        if (objectToUndo is GameObject go)
        {
            RegisterCreatedObject(go, name);
            return;
        }

        if (objectToUndo is MonoBehaviour comp && comp.GameObject is { IsDisposed: false } ownerGo)
        {
            Guid goId = ownerGo.Identifier;
            Guid compId = comp.Identifier;
            Type compType = comp.GetType();
            Scene? ownerScene = ownerGo.Scene;
            EchoObject? capturedState = null;

            _pendingActions.Add((string.IsNullOrWhiteSpace(name) ? $"Add {compType.Name}" : name,
                new ActionRecord(
                    undo: () =>
                    {
                        MonoBehaviour? live = FindComponent(compId);
                        if (live == null || live.IsDisposed || live.GameObject is not { IsDisposed: false } goLive) return;
                        capturedState = Serializer.Serialize(compType, live);
                        Scene? sc = goLive.Scene ?? ResolveScene(ownerScene);
                        goLive.RemoveComponent(live);
                        if (!live.IsDisposed) live.Dispose();
                        if (sc != null) EditorSceneManager.MarkSceneDirty(sc);
                    },
                    redo: () =>
                    {
                        GameObject? goLive = FindGO(goId);
                        if (goLive == null || goLive.IsDisposed) return;
                        MonoBehaviour? added = goLive.AddComponent(compType);
                        if (added == null) return;
                        added.Identifier = compId;
                        if (capturedState != null)
                            CopyFieldsFromEcho(added, compType, capturedState);
                        Scene? sc = goLive.Scene ?? ResolveScene(ownerScene);
                        if (sc != null) EditorSceneManager.MarkSceneDirty(sc);
                    },
                    affectsScene: true,
                    ownerScene: ownerScene,
                    targetGuid: compId)));
        }
    }

    /// <summary>
    /// Adds a component of type <typeparamref name="T"/> to <paramref name="gameObject"/> and
    /// registers an Undo operation that removes/restores it cleanly.
    /// </summary>
    public static T AddComponent<T>(GameObject gameObject) where T : MonoBehaviour, new()
    {
        ArgumentNullException.ThrowIfNull(gameObject);
        T comp = gameObject.AddComponent<T>();
        if (!Application.IsPlaying && comp != null && !comp.IsDisposed)
        {
            if (gameObject.Scene != null && !gameObject.Scene.IsDisposed)
                EditorSceneManager.MarkSceneDirty(gameObject.Scene);
            RegisterCreatedObjectUndo(comp, $"Add {typeof(T).Name}");
        }
        return comp;
    }

    /// <summary>
    /// Adds a component of <paramref name="componentType"/> to <paramref name="gameObject"/> and
    /// registers an Undo operation.
    /// </summary>
    public static MonoBehaviour? AddComponent(GameObject gameObject, Type componentType)
    {
        ArgumentNullException.ThrowIfNull(gameObject);
        ArgumentNullException.ThrowIfNull(componentType);
        MonoBehaviour? comp = gameObject.AddComponent(componentType);
        if (!Application.IsPlaying && comp != null && !comp.IsDisposed)
        {
            if (gameObject.Scene != null && !gameObject.Scene.IsDisposed)
                EditorSceneManager.MarkSceneDirty(gameObject.Scene);
            RegisterCreatedObjectUndo(comp, $"Add {componentType.Name}");
        }
        return comp;
    }

    /// <summary>
    /// Destroys a <see cref="GameObject"/> or <see cref="MonoBehaviour"/> immediately and records an
    /// Undo operation that restores it with its exact identifiers and serialized state.
    /// </summary>
    public static void DestroyObjectImmediate(EngineObject objectToUndo)
    {
        if (objectToUndo == null || objectToUndo.IsDisposed) return;

        if (objectToUndo is GameObject go)
        {
            Scene? scene = go.Scene;
            if (!Application.IsPlaying)
                RegisterDestroyObject(go, $"Destroy {go.Name}");

            if (Selection.IsSelected(go))
                Selection.RemoveFromSelection(go);

            if (scene != null && !scene.IsDisposed)
            {
                var descendants = new List<GameObject>();
                foreach (var child in go.GetChildrenDeep())
                    descendants.Add(child);
                for (int i = descendants.Count - 1; i >= 0; i--)
                    scene.Remove(descendants[i]);
                scene.Remove(go);
                if (!Application.IsPlaying)
                    EditorSceneManager.MarkSceneDirty(scene);
            }
            go.Dispose();
            return;
        }

        if (objectToUndo is MonoBehaviour comp)
        {
            GameObject? ownerGo = comp.GameObject;
            Scene? ownerScene = ownerGo?.Scene;
            if (!Application.IsPlaying && ownerGo != null && !ownerGo.IsDisposed)
            {
                Guid goId = ownerGo.Identifier;
                Guid compId = comp.Identifier;
                Type compType = comp.GetType();
                EchoObject serialized = Serializer.Serialize(compType, comp);

                _pendingActions.Add(($"Destroy {compType.Name}", new ActionRecord(
                    undo: () =>
                    {
                        GameObject? goLive = FindGO(goId);
                        if (goLive == null || goLive.IsDisposed) return;
                        MonoBehaviour? restored = goLive.AddComponent(compType);
                        if (restored == null) return;
                        restored.Identifier = compId;
                        CopyFieldsFromEcho(restored, compType, serialized);
                        Scene? sc = goLive.Scene ?? ResolveScene(ownerScene);
                        if (sc != null) EditorSceneManager.MarkSceneDirty(sc);
                    },
                    redo: () =>
                    {
                        MonoBehaviour? live = FindComponent(compId);
                        if (live == null || live.IsDisposed || live.GameObject is not { IsDisposed: false } goLive) return;
                        Scene? sc = goLive.Scene ?? ResolveScene(ownerScene);
                        goLive.RemoveComponent(live);
                        if (!live.IsDisposed) live.Dispose();
                        if (sc != null) EditorSceneManager.MarkSceneDirty(sc);
                    },
                    affectsScene: true,
                    ownerScene: ownerScene,
                    targetGuid: compId,
                    estimatedBytes: EstimateEchoBytes(serialized) + 256)));
            }

            if (ownerGo != null && !ownerGo.IsDisposed)
                ownerGo.RemoveComponent(comp);
            if (!comp.IsDisposed)
                comp.Dispose();
            if (!Application.IsPlaying && ownerScene != null && !ownerScene.IsDisposed)
                EditorSceneManager.MarkSceneDirty(ownerScene);
            return;
        }

        objectToUndo.Dispose();
    }

    /// <summary>
    /// Reparents <paramref name="transform"/> to <paramref name="newParent"/> preserving world pose,
    /// recording an Undo step that restores the previous parent, sibling/root order,
    /// and exact local TRS.
    /// </summary>
    public static void SetTransformParent(Transform transform, Transform? newParent, string name)
        => SetTransformParent(transform, newParent, worldPositionStays: true, name);

    /// <summary>
    /// Reparents <paramref name="transform"/> to <paramref name="newParent"/> with explicit
    /// <paramref name="worldPositionStays"/> semantics and full Undo/Redo support.
    /// </summary>
    public static void SetTransformParent(Transform transform, Transform? newParent, bool worldPositionStays, string name)
    {
        ArgumentNullException.ThrowIfNull(transform);
        GameObject? go = transform.GameObject;
        if (go == null || go.IsDisposed) return;

        GameObject? newParentGo = newParent?.GameObject;
        if (ReferenceEquals(go.Parent, newParentGo)) return;

        Guid goId = go.Identifier;
        Guid oldParentId = go.Parent?.Identifier ?? Guid.Empty;
        int oldSiblingIdx = go.Parent != null ? go.Parent.Children.IndexOf(go) : go.Scene?.GetRootIndex(go) ?? -1;
        Float3 oldLocalPos = go.Transform.LocalPosition;
        Quaternion oldLocalRot = go.Transform.LocalRotation;
        Float3 oldLocalScale = go.Transform.LocalScale;
        Scene? ownerScene = go.Scene;

        if (!go.SetParent(newParentGo, worldPositionStays))
            return;

        Guid newParentId = go.Parent?.Identifier ?? Guid.Empty;
        int newSiblingIdx = go.Parent != null ? go.Parent.Children.IndexOf(go) : go.Scene?.GetRootIndex(go) ?? -1;
        Float3 newLocalPos = go.Transform.LocalPosition;
        Quaternion newLocalRot = go.Transform.LocalRotation;
        Float3 newLocalScale = go.Transform.LocalScale;

        if (Application.IsPlaying) return;

        if (ownerScene != null && !ownerScene.IsDisposed)
            EditorSceneManager.MarkSceneDirty(ownerScene);

        string desc = string.IsNullOrWhiteSpace(name) ? $"Set Parent of {go.Name}" : name;
        _pendingActions.Add((desc, new ActionRecord(
            undo: () => ApplyParentAndLocalTrs(goId, oldParentId, oldSiblingIdx, oldLocalPos, oldLocalRot, oldLocalScale, ownerScene),
            redo: () => ApplyParentAndLocalTrs(goId, newParentId, newSiblingIdx, newLocalPos, newLocalRot, newLocalScale, ownerScene),
            affectsScene: true,
            ownerScene: ownerScene,
            targetGuid: goId)));
    }

    private static void ApplyParentAndLocalTrs(
        Guid goId, Guid parentId, int siblingIdx,
        Float3 localPos, Quaternion localRot, Float3 localScale, Scene? ownerScene)
    {
        GameObject? go = FindGO(goId);
        if (go == null || go.IsDisposed) return;

        GameObject? parent = parentId != Guid.Empty ? FindGO(parentId) : null;
        go.SetParent(parent, worldPositionStays: false);
        go.Transform.LocalPosition = localPos;
        go.Transform.LocalRotation = localRot;
        go.Transform.LocalScale = localScale;

        if (parent != null && siblingIdx >= 0 && siblingIdx < parent.Children.Count)
            go.SetSiblingIndex(siblingIdx);
        else if (parent == null && siblingIdx >= 0 && go.Scene is { IsDisposed: false } sc)
            sc.SetRootIndex(go, siblingIdx);

        Scene? dirty = go.Scene ?? ResolveScene(ownerScene);
        if (dirty != null && !dirty.IsDisposed)
            EditorSceneManager.MarkSceneDirty(dirty);
    }

    // ================================================================
    //  Public History Inspection & Jump-To-Step
    // ================================================================

    /// <summary>Returns the current Undo stack in chronological order (oldest at index 0, newest last).</summary>
    public static IReadOnlyList<UndoStepInfo> GetUndoList()
    {
        Scene? active = Scene.Current;
        long cleanId = active != null && s_sceneSavePoints.TryGetValue(active, out var sp) && !sp.Invalidated
            ? sp.CleanStepId
            : -1;

        var list = new List<UndoStepInfo>(_undoStack.Count);
        for (int i = 0; i < _undoStack.Count; i++)
        {
            UndoStep s = _undoStack[i];
            list.Add(new UndoStepInfo(
                Index: i + 1,
                Group: s.Group,
                Name: s.Description,
                RecordCount: s.Records.Count,
                EstimatedBytes: s.EstimatedBytes,
                TimestampMs: s.Timestamp,
                AffectsScene: s.AffectsScene,
                IsCleanPoint: cleanId > 0 && s.StepId == cleanId));
        }
        return list;
    }

    /// <summary>Returns the current Redo stack in redo order (next redo at index 0, furthest last).</summary>
    public static IReadOnlyList<UndoStepInfo> GetRedoList()
    {
        Scene? active = Scene.Current;
        long cleanId = active != null && s_sceneSavePoints.TryGetValue(active, out var sp) && !sp.Invalidated
            ? sp.CleanStepId
            : -1;

        var list = new List<UndoStepInfo>(_redoStack.Count);
        int baseIdx = _undoStack.Count;
        for (int i = _redoStack.Count - 1, order = 0; i >= 0; i--, order++)
        {
            UndoStep s = _redoStack[i];
            list.Add(new UndoStepInfo(
                Index: baseIdx + order + 1,
                Group: s.Group,
                Name: s.Description,
                RecordCount: s.Records.Count,
                EstimatedBytes: s.EstimatedBytes,
                TimestampMs: s.Timestamp,
                AffectsScene: s.AffectsScene,
                IsCleanPoint: cleanId > 0 && s.StepId == cleanId));
        }
        return list;
    }

    /// <summary>
    /// Steps Undo or Redo until the Undo stack contains exactly <paramref name="targetUndoCount"/>
    /// steps (0 = initial baseline state, <c>UndoCount + RedoCount</c> = latest redo state).
    /// </summary>
    public static void JumpToUndoIndex(int targetUndoCount)
    {
        if (Application.IsPlaying) return;
        CommitNumericEdits();
        FlushPendingRecords();

        int max = _undoStack.Count + _redoStack.Count;
        int clamped = Math.Clamp(targetUndoCount, 0, max);

        while (_undoStack.Count > clamped && CanUndo)
            PerformUndo();
        while (_undoStack.Count < clamped && CanRedo)
            PerformRedo();
    }
}
