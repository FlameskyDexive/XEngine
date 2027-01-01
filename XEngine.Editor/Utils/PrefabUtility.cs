using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

using XEngine.Echo;
using XEngine.Editor.Core;
using XEngine.Editor.GUI;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.Projects;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.Prefabs;

/// <summary>
/// Editor-side prefab operations: create, instantiate, break, apply, revert.
/// </summary>
public static partial class PrefabUtility
{
    // ================================================================
    //  Creation
    // ================================================================

    /// <summary>
    /// Save a GameObject hierarchy as a new .prefab file and convert the source to a prefab instance.
    /// </summary>
    /// <param name="source">The GameObject to save as a prefab.</param>
    /// <param name="relativeSavePath">Path relative to the Assets folder (e.g., "Prefabs/Enemy.prefab").</param>
    /// <returns>True if successful.</returns>
    // ================================================================
    //  Play-mode guard (prowl-sync M4.6, upstream 762faac2/c6135ae6)
    // ================================================================

    /// <summary>
    /// Prefab assets must not be written while the editor is in Play Mode: the play-mode copy of
    /// the scene holds temporary instance state that would be baked into the asset. Guarding the
    /// asset-writing entry points here keeps every caller safe. Deduplicated per operation so an
    /// offending call site does not spam the console every frame.
    /// </summary>
    private static bool EnsureNotPlaying(string operation)
    {
        if (!Application.IsPlaying) return true;
        Runtime.Debug.LogErrorOnce($"Prefab.PlayMode.{operation}",
            $"[Prefab] {operation} was attempted while the editor is in Play Mode. Exit Play Mode first — play-mode changes are temporary and must not be written into assets.");
        return false;
    }

    public static bool CreatePrefab(GameObject source, string relativeSavePath)
    {
        if (source == null || Project.Current == null) return false;
        if (!EnsureNotPlaying(nameof(CreatePrefab))) return false;

        // Clear any existing prefab data so we serialize a clean prefab source
        source.ClearPrefabDataRecursive();

        // Serialize the GO tree
        var savedId = source.AssetID;
        source.AssetID = Guid.Empty;
        var echo = Serializer.Serialize(typeof(object), source);
        source.AssetID = savedId;

        if (echo == null) return false;

        // Write the .prefab file
        string absolutePath = Path.Combine(Project.Current.AssetsPath, relativeSavePath);
        Directory.CreateDirectory(Path.GetDirectoryName(absolutePath)!);
        File.WriteAllText(absolutePath, echo.WriteToString());

        // Ensure meta file exists so asset DB picks it up with a stable GUID.
        var meta = MetaFile.EnsureMeta(absolutePath, nameof(Importers.PrefabImporter));
        if (meta.Guid == Guid.Empty) return false;

        // Stamp the source GO as a prefab instance
        StampAsPrefabInstance(source, meta.Guid);

        EditorSceneManager.MarkDirty();
        Runtime.Debug.Log($"[Prefab] Created prefab: {relativeSavePath}");

        return true;
    }

    // ================================================================
    //  Instantiation
    // ================================================================

    /// <summary>
    /// Instantiate a prefab from its asset GUID.
    /// Returns a GameObject ready to be added to a scene.
    /// </summary>
    public static GameObject? InstantiatePrefab(Guid prefabGuid)
    {
        var prefab = AssetDatabase.Get(prefabGuid) as PrefabAsset;
        if (prefab == null)
        {
            Runtime.Debug.LogWarning($"[Prefab] Failed to load prefab asset {prefabGuid}");
            return null;
        }
        return prefab.Instantiate();
    }

    // ================================================================
    //  Break
    // ================================================================

    /// <summary>
    /// Break a prefab instance removes all prefab tracking data.
    /// The GameObject becomes a plain non-prefab object.
    /// </summary>
    public static void BreakPrefabInstance(GameObject go)
    {
        // Capture prefab state for undo by Identifier (survives undo/redo swaps)
        var prefabId = go.PrefabAssetId;
        var overrides = go.PrefabOverrides.ToList();
        var compCount = go.PrefabComponentCount;
        var childCount = go.PrefabChildCount;
        var goId = go.Identifier;
        var ownerScene = go.Scene;

        Undo.RegisterAction("Break Prefab Instance",
            undo: () =>
            {
                var live = Undo.FindGO(goId);
                if (live == null) return;
                StampAsPrefabInstance(live, prefabId);
                live.PrefabOverrides = overrides.Select(o => new PropertyOverride { Path = o.Path, Value = o.Value.Clone() }).ToList();
                live.PrefabComponentCount = compCount;
                live.PrefabChildCount = childCount;
                EditorSceneManager.MarkSceneDirty(live.Scene);
            },
            redo: () =>
            {
                var live = Undo.FindGO(goId);
                if (live == null) return;
                live.ClearPrefabDataRecursive();
                EditorSceneManager.MarkSceneDirty(live.Scene);
            });

        go.ClearPrefabDataRecursive();
        EditorSceneManager.MarkSceneDirty(ownerScene);
    }

    /// <summary>
    /// Unity's "Unpack Prefab": clear prefab tracking on this instance's own subtree while nested
    /// prefab roots inside it (different PrefabAssetId) stay instances. "Unpack Completely" is
    /// <see cref="BreakPrefabInstance"/>.
    /// </summary>
    public static void UnpackPrefabInstance(GameObject go)
    {
        Guid rootPrefabId = go.PrefabAssetId;
        if (rootPrefabId == Guid.Empty) return;

        var ownerScene = go.Scene;
        var affected = new List<GameObject>();
        CollectSamePrefabSubtree(go, rootPrefabId, affected);

        var snapshots = new List<(Guid goId, Guid prefabId, List<PropertyOverride> overrides, int compCount, int childCount)>();
        foreach (var g in affected)
            snapshots.Add((g.Identifier, g.PrefabAssetId, g.PrefabOverrides.Select(o => new PropertyOverride { Path = o.Path, Value = o.Value.Clone() }).ToList(), g.PrefabComponentCount, g.PrefabChildCount));

        Undo.RegisterAction("Unpack Prefab",
            undo: () =>
            {
                foreach (var s in snapshots)
                {
                    var live = Undo.FindGO(s.goId);
                    if (live == null) continue;
                    live.PrefabAssetId = s.prefabId;
                    live.PrefabOverrides = s.overrides.Select(o => new PropertyOverride { Path = o.Path, Value = o.Value.Clone() }).ToList();
                    live.PrefabComponentCount = s.compCount;
                    live.PrefabChildCount = s.childCount;
                }
                EditorSceneManager.MarkSceneDirty(ownerScene);
            },
            redo: () =>
            {
                foreach (var s in snapshots)
                {
                    var live = Undo.FindGO(s.goId);
                    live?.ClearPrefabData();
                }
                EditorSceneManager.MarkSceneDirty(ownerScene);
            });

        foreach (var g in affected)
            g.ClearPrefabData();
        EditorSceneManager.MarkSceneDirty(ownerScene);
    }

    private static void CollectSamePrefabSubtree(GameObject go, Guid prefabId, List<GameObject> result)
    {
        result.Add(go);
        foreach (var child in go.Children)
        {
            // A different PrefabAssetId marks a nested prefab root — it stays an instance;
            // an empty one is a plain added child with nothing to clear.
            if (child.PrefabAssetId != prefabId) continue;
            CollectSamePrefabSubtree(child, prefabId, result);
        }
    }

    // ================================================================
    //  Apply / Revert
    // ================================================================

    /// <summary>
    /// Apply all overrides from this instance back to its prefab asset.
    /// Only operates within the nesting boundary of this GO's PrefabAssetId.
    /// </summary>
    public static void ApplyOverrides(GameObject instanceRoot)
        => ApplyPrefabInstance(instanceRoot, targetPrefabAssetId: null);

    /// <summary>
    /// Revert all overrides on this instance, restoring it to match the prefab source.
    /// </summary>
    public static void RevertOverrides(GameObject instanceRoot)
    {
        if (!instanceRoot.IsPrefabInstance) return;

        var prefab = AssetDatabase.Get(instanceRoot.PrefabAssetId) as PrefabAsset;
        if (prefab == null)
        {
            Runtime.Debug.LogWarning("[Prefab] Cannot revert prefab asset not found.");
            return;
        }

        // Capture old state for undo
        var oldSerialized = Serializer.Serialize(typeof(object), instanceRoot);
        var parentId = instanceRoot.Parent?.Identifier ?? Guid.Empty;
        var siblingIdx = instanceRoot.Parent != null ? instanceRoot.Parent.Children.IndexOf(instanceRoot) : -1;
        var prefabGuid = instanceRoot.PrefabAssetId;

        // Instantiate fresh from prefab
        var fresh = prefab.Instantiate();
        if (fresh == null) return;

        // Preserve identifiers so undo records stay valid
        CopyIdentifiers(instanceRoot, fresh);

        fresh.Transform.Position = instanceRoot.Transform.Position;
        fresh.Transform.Rotation = instanceRoot.Transform.Rotation;
        fresh.Transform.LocalScale = instanceRoot.Transform.LocalScale;
        fresh.Name = instanceRoot.Name;

        var scene = instanceRoot.Scene;
        var parent = instanceRoot.Parent;
        var rootIdx = parent == null && scene != null ? scene.GetRootIndex(instanceRoot) : -1;

        if (scene != null)
        {
            scene.Remove(instanceRoot);
            instanceRoot.Dispose();
            scene.Add(fresh);
            if (parent != null)
            {
                fresh.SetParent(parent);
                if (siblingIdx >= 0) fresh.SetSiblingIndex(siblingIdx);
            }
            else if (rootIdx >= 0)
            {
                scene.SetRootIndex(fresh, rootIdx);
            }
        }

        // Register undo that swaps fresh back to old, preserving GUIDs, hierarchy order, and scene refs
        var freshId = fresh.Identifier;
        var oldId = oldSerialized.Get("Identifier")?.StringValue != null
            && Guid.TryParse(oldSerialized.Get("Identifier")?.StringValue, out var parsedOldId)
            ? parsedOldId
            : freshId;
        var capturedScene = scene;
        var capturedParentId = parent?.Identifier ?? Guid.Empty;
        var capturedSiblingIdx = siblingIdx;
        var capturedRootIdx = rootIdx;

        Undo.RegisterAction("Revert Prefab Overrides",
            undo: () =>
            {
                var current = Undo.FindGO(freshId);
                var s = current?.Scene ?? capturedScene ?? Scene.Current;
                if (s == null || current == null) return;

                var restored = Serializer.Deserialize<GameObject>(oldSerialized);
                if (restored == null) return;
                Undo.RestoreIdentifiers(restored, oldSerialized);

                var p = capturedParentId != Guid.Empty ? Undo.FindGO(capturedParentId) : current.Parent;
                s.Remove(current);
                current.Dispose();
                s.Add(restored);
                if (p != null)
                {
                    restored.SetParent(p);
                    if (capturedSiblingIdx >= 0 && capturedSiblingIdx < p.Children.Count)
                        restored.SetSiblingIndex(capturedSiblingIdx);
                }
                else if (capturedRootIdx >= 0)
                {
                    s.SetRootIndex(restored, capturedRootIdx);
                }
                Undo.RelinkSceneReferences(s);
                Selection.Select(restored);
                EditorSceneManager.MarkSceneDirty(s);
            },
            redo: () =>
            {
                var oldGo = Undo.FindGO(oldId);
                var s = oldGo?.Scene ?? capturedScene ?? Scene.Current;
                if (s == null || oldGo == null) return;
                var pf = AssetDatabase.Get(prefabGuid) as PrefabAsset;
                if (pf == null) return;

                var f2 = pf.Instantiate();
                if (f2 == null) return;
                CopyIdentifiers(oldGo, f2);
                f2.SetIdentifier(freshId);
                f2.Transform.Position = oldGo.Transform.Position;
                f2.Transform.Rotation = oldGo.Transform.Rotation;
                f2.Transform.LocalScale = oldGo.Transform.LocalScale;
                f2.Name = oldGo.Name;
                var p2 = capturedParentId != Guid.Empty ? Undo.FindGO(capturedParentId) : oldGo.Parent;
                s.Remove(oldGo);
                oldGo.Dispose();
                s.Add(f2);
                if (p2 != null)
                {
                    f2.SetParent(p2);
                    if (capturedSiblingIdx >= 0 && capturedSiblingIdx < p2.Children.Count)
                        f2.SetSiblingIndex(capturedSiblingIdx);
                }
                else if (capturedRootIdx >= 0)
                {
                    s.SetRootIndex(f2, capturedRootIdx);
                }
                Undo.RelinkSceneReferences(s);
                Selection.Select(f2);
                EditorSceneManager.MarkSceneDirty(s);
            });

        Selection.Select(fresh);
        EditorSceneManager.MarkSceneDirty(scene);
    }

    private static GameObject? FindByIdentifier(Scene scene, Guid id)
    {
        foreach (var root in scene.RootObjects)
        {
            var found = root.FindChildByIdentifier(id);
            if (found != null) return found;
        }
        return null;
    }

    // ================================================================
    //  Override Detection
    // ================================================================

    /// <summary>
    /// Apply a single override from an instance to the prefab source.
    /// </summary>
    public static void ApplySingleOverride(GameObject instanceGO, PropertyOverride ov)
        => ApplyPropertyOverride(instanceGO, ov, targetPrefabAssetId: null);

    /// <summary>
    /// Revert a single override load the source value and write it back to the instance field.
    /// </summary>
    public static void RevertSingleOverride(GameObject instanceGO, string overridePath)
        => RevertSingleOverrideCore(instanceGO, overridePath, recordUndo: true);

    private static void RevertSingleOverrideCore(GameObject instanceGO, string overridePath, bool recordUndo)
    {
        if (!instanceGO.IsPrefabInstance) return;

        var source = GetCachedPrefabSource(instanceGO.PrefabAssetId);
        if (source == null) return;

        // Overrides live on the prefab instance root, with root-relative paths, so resolve and
        // mutate against the root rather than whichever GO the inspector happened to pass in.
        var root = GetPrefabInstanceRoot(instanceGO) ?? instanceGO;

        // Find the source value via the path (path ids belong to the instance tree).
        ParseOverridePath(source, overridePath, out var sourceTarget, out string sourceFieldPath, root);
        if (sourceTarget == null || string.IsNullOrEmpty(sourceFieldPath)) return;

        // Read the source value (supports both fields and properties such as Enabled, IsStatic, Name, Transform.LocalPosition)
        Type? sourceMemberType = GetMemberTypeByPath(sourceTarget, sourceFieldPath);
        if (sourceMemberType == null) return;

        // Find the instance target
        ParseOverridePath(root, overridePath, out var instanceTarget, out string instanceFieldPath);
        if (instanceTarget == null) return;

        // Capture old instance value for undo
        var oldInstanceValue = GetFieldValue(instanceTarget, instanceFieldPath);
        var oldInstanceEcho = Serializer.Serialize(sourceMemberType, oldInstanceValue);
        var removedOverrides = root.PrefabOverrides
            .Where(o => o.Path == overridePath)
            .Select(o => new PropertyOverride { Path = o.Path, Value = o.Value.Clone() })
            .ToList();
        var rootId = root.Identifier;
        var path = overridePath;

        // Copy source value to instance
        var sourceValue = GetFieldValue(sourceTarget, sourceFieldPath);
        SetFieldValue(instanceTarget, instanceFieldPath, sourceValue);

        // Remove the override entry
        root.PrefabOverrides.RemoveAll(o => o.Path == overridePath);

        if (recordUndo)
        {
            Undo.RegisterAction("Revert Single Override",
                undo: () =>
                {
                    var liveRoot = Undo.FindGO(rootId);
                    if (liveRoot == null) return;
                    ParseOverridePath(liveRoot, path, out var undoTarget, out string undoFieldPath);
                    if (undoTarget != null && oldInstanceEcho != null)
                        ApplyFieldValue(undoTarget, undoFieldPath, oldInstanceEcho);
                    liveRoot.PrefabOverrides.RemoveAll(o => o.Path == path);
                    for (int i = 0; i < removedOverrides.Count; i++)
                        liveRoot.PrefabOverrides.Add(new PropertyOverride { Path = removedOverrides[i].Path, Value = removedOverrides[i].Value.Clone() });
                    EditorSceneManager.MarkSceneDirty(liveRoot.Scene);
                },
                redo: () =>
                {
                    var liveRoot = Undo.FindGO(rootId);
                    if (liveRoot != null)
                        RevertSingleOverrideCore(liveRoot, path, recordUndo: false);
                });
        }

        EditorSceneManager.MarkSceneDirty(root.Scene);
    }

    private const BindingFlags InstanceMembers = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

    private static bool TraverseToParent(object target, string[] parts, out object parent)
    {
        parent = target;
        for (int i = 0; i < parts.Length - 1; i++)
        {
            Type t = parent.GetType();
            object? next;
            var field = t.GetField(parts[i], InstanceMembers);
            if (field != null)
            {
                next = field.GetValue(parent);
            }
            else
            {
                var prop = t.GetProperty(parts[i], InstanceMembers);
                if (prop == null || !prop.CanRead || prop.GetIndexParameters().Length != 0)
                    return false;
                next = prop.GetValue(parent);
            }
            if (next == null) return false;
            parent = next;
        }
        return true;
    }

    private static FieldInfo? GetFieldByPath(object target, string fieldPath)
    {
        string[] parts = fieldPath.Split('.');
        if (!TraverseToParent(target, parts, out var parent)) return null;
        return parent.GetType().GetField(parts[^1], InstanceMembers);
    }

    private static Type? GetMemberTypeByPath(object target, string memberPath)
    {
        string[] parts = memberPath.Split('.');
        if (!TraverseToParent(target, parts, out var parent)) return null;
        Type t = parent.GetType();
        var field = t.GetField(parts[^1], InstanceMembers);
        if (field != null) return field.FieldType;
        var prop = t.GetProperty(parts[^1], InstanceMembers);
        if (prop != null && prop.CanRead && prop.CanWrite && prop.GetIndexParameters().Length == 0)
            return prop.PropertyType;
        return null;
    }

    private static object? GetFieldValue(object target, string fieldPath)
    {
        string[] parts = fieldPath.Split('.');
        if (!TraverseToParent(target, parts, out var parent)) return null;
        Type t = parent.GetType();
        var field = t.GetField(parts[^1], InstanceMembers);
        if (field != null) return field.GetValue(parent);
        var prop = t.GetProperty(parts[^1], InstanceMembers);
        if (prop != null && prop.CanRead && prop.GetIndexParameters().Length == 0)
            return prop.GetValue(parent);
        return null;
    }

    private static void SetFieldValue(object target, string fieldPath, object? value)
    {
        string[] parts = fieldPath.Split('.');
        if (!TraverseToParent(target, parts, out var parent)) return;
        Type t = parent.GetType();
        var field = t.GetField(parts[^1], InstanceMembers);
        if (field != null) { field.SetValue(parent, value); return; }
        var prop = t.GetProperty(parts[^1], InstanceMembers);
        if (prop != null && prop.CanWrite && prop.GetIndexParameters().Length == 0)
            prop.SetValue(parent, value);
    }

    /// <summary>Build the M4.2 identifier-addressed override prefix for a component on <paramref name="go"/>.</summary>
    public static string BuildComponentOverridePrefix(GameObject go, MonoBehaviour comp)
    {
        string goPath = BuildGOPath(go);
        return string.IsNullOrEmpty(goPath)
            ? $"{comp.Identifier:N}."
            : $"{goPath}.{comp.Identifier:N}.";
    }

    /// <summary>Build the legacy index-addressed override prefix (<c>c{idx}.</c>) for pre-M4.2 overrides.</summary>
    public static string BuildLegacyComponentOverridePrefix(GameObject go, int compIdx)
    {
        string goPath = BuildGOPath(go);
        return string.IsNullOrEmpty(goPath)
            ? $"c{compIdx}."
            : $"{goPath}.c{compIdx}.";
    }

    /// <summary>Locate a recorded <see cref="PropertyOverride"/> for a component field (M4.2 identifier path first, legacy index path fallback).</summary>
    public static PropertyOverride? FindComponentPropertyOverride(GameObject go, MonoBehaviour comp, string fieldName)
    {
        if (!go.IsPrefabInstance || string.IsNullOrEmpty(fieldName)) return null;
        var overrideHost = GetPrefabInstanceRoot(go) ?? go;
        string idPath = BuildComponentOverridePrefix(go, comp) + fieldName;
        for (int i = 0; i < overrideHost.PrefabOverrides.Count; i++)
        {
            if (overrideHost.PrefabOverrides[i].Path == idPath)
                return overrideHost.PrefabOverrides[i];
        }

        int compIdx = go._components.IndexOf(comp);
        if (compIdx >= 0)
        {
            string legacyPath = BuildLegacyComponentOverridePrefix(go, compIdx) + fieldName;
            for (int i = 0; i < overrideHost.PrefabOverrides.Count; i++)
            {
                if (overrideHost.PrefabOverrides[i].Path == legacyPath)
                    return overrideHost.PrefabOverrides[i];
            }
        }
        return null;
    }

    /// <summary>Check if a specific property path is overridden on a GameObject.</summary>
    public static bool IsPropertyOverridden(GameObject go, string path)
    {
        if (!go.IsPrefabInstance) return false;
        // Overrides are stored on the instance root with root-relative paths.
        return (GetPrefabInstanceRoot(go) ?? go).PrefabOverrides.Any(o => o.Path == path);
    }

    /// <summary>Check if a prefab instance has any property or structural overrides at all.</summary>
    public static bool HasAnyOverrides(GameObject go)
    {
        if (!go.IsPrefabInstance) return false;
        GameObject root = GetPrefabInstanceRoot(go) ?? go;
        if (root.HasPrefabOverrides || root.HasPrefabRemovedComponents || root.HasPrefabRemovedGameObjects)
            return true;
        return GetAddedComponents(root).Count > 0 || GetAddedGameObjects(root).Count > 0;
    }

    // ================================================================
    //  Instance Refresh
    // ================================================================

    /// <summary>
    /// Refresh all instances of <paramref name="prefabGuid"/> (and any Prefab Variants derived
    /// transitively from it) in the current scene after the prefab asset changes.
    /// Re-instantiates from the updated source and preserves both property overrides and structural
    /// overrides (Added/Removed Components &amp; GameObjects).
    /// </summary>
    public static void RefreshAllInstances(Guid prefabGuid)
    {
        HashSet<Guid> affectedGuids = CollectAffectedPrefabGuids(prefabGuid);
        foreach (Guid guid in affectedGuids)
            _sourceCache.Remove(guid);

        var scenesToRefresh = new List<Scene>();
        for (int s = 0; s < Runtime.SceneManagement.SceneManager.SceneCount; s++)
        {
            Scene loaded = Runtime.SceneManagement.SceneManager.GetSceneAt(s);
            if (!loaded.IsDisposed && loaded.IsLoaded)
                scenesToRefresh.Add(loaded);
        }
        if (Scene.Current is { IsDisposed: false } current && !scenesToRefresh.Contains(current))
            scenesToRefresh.Add(current);
        if (scenesToRefresh.Count == 0) return;

        var selectedGO = Selection.GetSelected<GameObject>().FirstOrDefault();
        GameObject? newSelection = null;

        for (int s = 0; s < scenesToRefresh.Count; s++)
        {
            Scene scene = scenesToRefresh[s];
            var roots = new List<GameObject>();
            foreach (GameObject go in scene.AllObjects)
            {
                if (affectedGuids.Contains(go.PrefabAssetId) && IsInstanceRoot(go))
                    roots.Add(go);
            }
            if (roots.Count == 0) continue;

            for (int i = 0; i < roots.Count; i++)
            {
                GameObject root = roots[i];
                if (AssetDatabase.Get(root.PrefabAssetId) is not PrefabAsset prefab)
                    continue;

                var savedOverrides = root.PrefabOverrides.ToList();
                var savedRemovedComps = root.HasPrefabRemovedComponents ? root.PrefabRemovedComponents.ToList() : new List<RemovedComponentOverride>();
                var savedRemovedGos = root.HasPrefabRemovedGameObjects ? root.PrefabRemovedGameObjects.ToList() : new List<Guid>();
                List<AddedComponentOverride> savedAddedComps = CaptureAddedComponentOverrides(root);
                List<AddedGameObjectOverride> savedAddedGos = CaptureAddedGameObjectOverrides(root);

                var savedName = root.Name;
                var pos = root.Transform.Position;
                var rot = root.Transform.Rotation;
                var scale = root.Transform.LocalScale;
                var parent = root.Parent;
                var siblingIdx = root.GetSiblingIndex() ?? -1;
                var rootIdx = parent == null ? scene.GetRootIndex(root) : -1;

                var fresh = prefab.Instantiate();
                if (fresh == null) continue;

                // Preserve identifiers from the old instance so undo records & overrides stay valid.
                CopyIdentifiers(root, fresh);

                // Re-apply structural overrides onto the freshly instantiated tree before property overrides.
                ApplyStructuralOverridesToInstance(fresh, savedRemovedGos, savedRemovedComps, savedAddedGos, savedAddedComps);

                fresh.PrefabOverrides = savedOverrides;
                if (savedRemovedComps.Count > 0) fresh.PrefabRemovedComponents = savedRemovedComps;
                if (savedRemovedGos.Count > 0) fresh.PrefabRemovedGameObjects = savedRemovedGos;
                fresh.Name = savedName;
                ApplyPropertyOverridesToInstance(fresh, savedOverrides);
                fresh.Transform.Position = pos;
                fresh.Transform.Rotation = rot;
                fresh.Transform.LocalScale = scale;

                scene.Remove(root);
                root.Dispose();
                scene.Add(fresh);
                if (parent != null)
                {
                    fresh.SetParent(parent);
                    if (siblingIdx >= 0) fresh.SetSiblingIndex(siblingIdx);
                }
                else if (rootIdx >= 0)
                {
                    scene.SetRootIndex(fresh, rootIdx);
                }

                if (selectedGO == root)
                    newSelection = fresh;
            }
        }

        if (newSelection != null)
            Selection.Select(newSelection);
    }

    // ================================================================
    //  Nesting Helpers
    // ================================================================

    /// <summary>
    /// Find the prefab instance root by walking up the parent chain.
    /// The root is the highest ancestor with the same PrefabAssetId.
    /// </summary>
    public static GameObject? GetPrefabInstanceRoot(GameObject go)
    {
        if (!go.IsPrefabInstance) return null;

        Guid prefabId = go.PrefabAssetId;
        GameObject root = go;

        while (root.Parent != null && root.Parent.IsValid() && root.Parent.PrefabAssetId == prefabId)
            root = root.Parent;

        return root;
    }

    /// <summary>True if this GO is a prefab instance root (not just a child within a prefab).</summary>
    public static bool IsInstanceRoot(GameObject go)
    {
        if (!go.IsPrefabInstance) return false;
        // Root if parent is null, or parent has a different PrefabAssetId
        return go.Parent == null || !go.Parent.IsValid() || go.Parent.PrefabAssetId != go.PrefabAssetId;
    }

    /// <summary>True if this GO is a nested prefab root (different PrefabAssetId from parent).</summary>
    public static bool IsNestedPrefabRoot(GameObject go)
    {
        if (!go.IsPrefabInstance) return false;
        return go.Parent != null && go.Parent.IsValid() && go.Parent.IsPrefabInstance
            && go.Parent.PrefabAssetId != go.PrefabAssetId;
    }

    // ================================================================
    //  Internal Helpers
    // ================================================================

    /// <summary>
    /// Re-applies stored property overrides to a freshly instantiated GO tree.
    /// Parses index-based paths to find target GO/component/field.
    /// </summary>
    internal static void ApplyPropertyOverrideToTree(GameObject root, PropertyOverride ov, GameObject? identityRoot = null)
    {
        try
        {
            ParseOverridePath(root, ov.Path, out var targetObj, out string fieldPath, identityRoot);
            if (targetObj == null || string.IsNullOrEmpty(fieldPath))
            {
                Runtime.Debug.LogWarning($"[Prefab] Override path '{ov.Path}' no longer resolves on the instance; skipping.");
                return;
            }

            if (GetMemberTypeByPath(targetObj, fieldPath) == null)
            {
                Runtime.Debug.LogWarning($"[Prefab] Override '{ov.Path}' has no matching field/property on the current instance; skipping.");
                return;
            }

            ApplyFieldValue(targetObj, fieldPath, ov.Value);
        }
        catch (Exception ex)
        {
            Runtime.Debug.LogWarning($"[Prefab] Failed to apply override '{ov.Path}': {ex.Message}");
        }
    }

    private static void ApplyPropertyOverridesToInstance(GameObject root, List<PropertyOverride> overrides)
    {
        for (int i = 0; i < overrides.Count; i++)
            ApplyPropertyOverrideToTree(root, overrides[i]);
    }

    /// <summary>
    /// Parse an override path into a target object and remaining field path. Identifier-addressed
    /// segments carry the ids of the tree the path was RECORDED on; when resolving against the
    /// other half of the pairing (an override written from the instance being applied to the
    /// asset source), pass that instance in <paramref name="identityRoot"/> so the segments
    /// translate through the recorded SourceIdentifier pairing.
    /// </summary>
    private static void ParseOverridePath(GameObject root, string path, out object? target, out string fieldPath,
        GameObject? identityRoot = null)
    {
        target = null;
        fieldPath = "";

        var parts = path.Split('.');
        GameObject currentGO = root;
        int i = 0;

        // Walk GO path segments: identifier form ("i{guid}", prowl-sync M4.2) and the legacy
        // index form ("g0, g1, ...").
        while (i < parts.Length && parts[i].StartsWith('i') && parts[i].Length == 33
               && Guid.TryParseExact(parts[i].AsSpan(1), "N", out Guid goId))
        {
            currentGO = currentGO.FindChildByIdentifier(goId, deep: true);
            if (currentGO == null && identityRoot != null)
            {
                // The id belongs to the instance tree — translate to the source node via pairing.
                var instanceGO = identityRoot.FindChildByIdentifier(goId, deep: true);
                if (instanceGO != null && instanceGO.SourceIdentifier != Guid.Empty)
                    currentGO = root.FindChildByIdentifier(instanceGO.SourceIdentifier, deep: true);
            }
            if (currentGO == null) return;
            i++;
        }
        while (i < parts.Length && parts[i].StartsWith('g'))
        {
            if (!int.TryParse(parts[i].AsSpan(1), out int childIdx) || childIdx < 0 || childIdx >= currentGO.Children.Count)
                return;
            currentGO = currentGO.Children[childIdx];
            i++;
        }

        if (i >= parts.Length) return;

        if (parts[i] == "$")
        {
            // GO-level field
            target = currentGO;
            fieldPath = string.Join(".", parts.Skip(i + 1));
        }
        else if (parts[i].StartsWith('c') && parts[i].Length != 32)
        {
            // Legacy component-by-index segment. A 32-character component GUID can
            // also start with 'c'; let the identifier branch below resolve it.
            if (!int.TryParse(parts[i].AsSpan(1), out int compIdx)) return;
            var comps = currentGO.GetComponents<MonoBehaviour>().ToList();
            if (compIdx >= comps.Count) return;
            target = comps[compIdx];
            fieldPath = string.Join(".", parts.Skip(i + 1));
        }
        else if (parts[i].Length == 32 && Guid.TryParseExact(parts[i].AsSpan(0), "N", out Guid compId))
        {
            // Identifier-addressed component segment (prowl-sync M4.2). Resolve on this tree;
            // when the id belongs to the paired tree, translate through SourceIdentifier.
            target = currentGO.GetComponentByIdentifier(compId);
            if (target == null && identityRoot != null)
            {
                var instanceComp = FindComponentDeep(identityRoot, compId);
                if (instanceComp != null && instanceComp.SourceIdentifier != Guid.Empty)
                {
                    var sourceComp = currentGO.GetComponentByIdentifier(instanceComp.SourceIdentifier);
                    // A pairing must not silently redirect onto a different component type.
                    if (sourceComp != null && sourceComp.GetType() == instanceComp.GetType())
                        target = sourceComp;
                }
            }
            if (target == null) return;
            fieldPath = string.Join(".", parts.Skip(i + 1));
        }
    }

    private static MonoBehaviour? FindComponentDeep(GameObject root, Guid identifier)
    {
        var comp = root.GetComponentByIdentifier(identifier);
        if (comp != null) return comp;
        foreach (var child in root.Children)
        {
            comp = FindComponentDeep(child, identifier);
            if (comp != null) return comp;
        }
        return null;
    }

    private static void ApplyFieldValue(object target, string fieldPath, EchoObject value)
    {
        string[] parts = fieldPath.Split('.');
        if (!TraverseToParent(target, parts, out var parent)) return;

        Type parentType = parent.GetType();
        var finalFieldInfo = parentType.GetField(parts[^1], InstanceMembers);
        if (finalFieldInfo != null)
        {
            var deserialized = Serializer.Deserialize(value, finalFieldInfo.FieldType);
            bool fieldAllowsNull = !finalFieldInfo.FieldType.IsValueType || Nullable.GetUnderlyingType(finalFieldInfo.FieldType) != null;
            if (deserialized != null || fieldAllowsNull)
                finalFieldInfo.SetValue(parent, deserialized);
            return;
        }

        var finalPropInfo = parentType.GetProperty(parts[^1], InstanceMembers);
        if (finalPropInfo != null && finalPropInfo.CanWrite && finalPropInfo.GetIndexParameters().Length == 0)
        {
            var deserialized = Serializer.Deserialize(value, finalPropInfo.PropertyType);
            bool propAllowsNull = !finalPropInfo.PropertyType.IsValueType || Nullable.GetUnderlyingType(finalPropInfo.PropertyType) != null;
            if (deserialized != null || propAllowsNull)
                finalPropInfo.SetValue(parent, deserialized);
        }
    }

    // ================================================================
    //  Automatic Override Detection (comparison-based)
    // ================================================================

    /// <summary>
    /// Compare a component's current state against its prefab source and update overrides.
    /// Uses index-based paths. Called after each component is drawn in the inspector.
    /// </summary>
    public static void DetectComponentOverrides(GameObject instanceGO, MonoBehaviour instanceComp)
    {
        if (!instanceGO.IsPrefabInstance) return;

        var source = GetCachedPrefabSource(instanceGO.PrefabAssetId);
        if (source == null) return;

        // Build the GO path from instance root
        string goPath = BuildGOPath(instanceGO);

        // Find the matching source GO by identifier path (ids recorded on the instance tree).
        var instanceRoot = GetPrefabInstanceRoot(instanceGO) ?? instanceGO;
        var sourceGO = ResolveGOPath(source, goPath, instanceRoot);
        if (sourceGO == null) return;

        // Find the matching source component. Source pairing first (upstream StampPrefabId model):
        // the instance records which asset component it came from in SourceIdentifier, so the match
        // survives reordering and insertion even though live identities are per-instance. Raw
        // identifier equality covers pre-fix instances that still share the asset's ids; index is
        // the last resort.
        MonoBehaviour? sourceComp = instanceComp.SourceIdentifier != Guid.Empty
            ? sourceGO.GetComponentByIdentifier(instanceComp.SourceIdentifier)
            : null;
        bool byIdentifier = sourceComp != null && sourceComp.GetType() == instanceComp.GetType();
        if (!byIdentifier)
            sourceComp = sourceGO.GetComponentByIdentifier(instanceComp.Identifier);
        byIdentifier = sourceComp != null && sourceComp.GetType() == instanceComp.GetType();
        if (!byIdentifier)
        {
            // Find matching component by index (all components, not just same type)
            instanceGO.GetComponents(s_instanceComps);
            int compIndex = s_instanceComps.IndexOf(instanceComp);
            if (compIndex < 0) return;

            sourceGO.GetComponents(s_sourceComps);
            if (compIndex >= s_sourceComps.Count) return;

            sourceComp = s_sourceComps[compIndex];
            if (sourceComp.GetType() != instanceComp.GetType())
            {
                Runtime.Debug.LogWarning($"[Prefab] Component type mismatch at index {compIndex}: instance={instanceComp.GetType().Name}, source={sourceComp.GetType().Name}");
                return;
            }
        }

        // Build path prefix. Identifier-addressed when the source component matched by id; the
        // index form remains only for legacy instances whose ids no longer line up.
        string compSegment = byIdentifier
            ? instanceComp.Identifier.ToString("N")
            : $"c{s_instanceComps.IndexOf(instanceComp)}";
        string pathPrefix = string.IsNullOrEmpty(goPath)
            ? compSegment
            : $"{goPath}.{compSegment}";

        // Compare fields. Overrides are stored on the instance root (paths are root-relative) so
        // that apply/revert/refresh - which operate on the root - can see overrides on any child.
        var root = GetPrefabInstanceRoot(instanceGO) ?? instanceGO;
        CompareFields(instanceComp, sourceComp, pathPrefix, root.PrefabOverrides);
    }

    /// <summary>
    /// Detect GO-level overrides (Tag, Layer, Enabled, IsStatic — plus Name and Transform on non-root children).
    /// Root Name and Transform remain per-instance placement values matching Unity semantics.
    /// </summary>
    public static void DetectGOOverrides(GameObject instanceGO)
    {
        if (!instanceGO.IsPrefabInstance) return;

        var source = GetCachedPrefabSource(instanceGO.PrefabAssetId);
        if (source == null) return;

        string goPath = BuildGOPath(instanceGO);
        var root = GetPrefabInstanceRoot(instanceGO) ?? instanceGO;
        var sourceGO = ResolveGOPath(source, goPath, root);
        if (sourceGO == null) return;

        string pathPrefix = string.IsNullOrEmpty(goPath) ? "$" : $"{goPath}.$";
        bool includeNameAndTransform = !IsInstanceRoot(instanceGO);
        CompareGoPropertiesToOverrides(instanceGO, sourceGO, pathPrefix, includeNameAndTransform, root.PrefabOverrides);
    }

    internal static void CompareGoPropertiesToOverrides(
        GameObject instanceGO,
        GameObject sourceGO,
        string pathPrefix,
        bool includeNameAndTransform,
        List<PropertyOverride> overrides)
    {
        CompareField(pathPrefix, "TagIndex", instanceGO.TagIndex, sourceGO.TagIndex, overrides);
        CompareField(pathPrefix, "LayerIndex", instanceGO.LayerIndex, sourceGO.LayerIndex, overrides);
        CompareField(pathPrefix, "Enabled", instanceGO.Enabled, sourceGO.Enabled, overrides);
        CompareField(pathPrefix, "IsStatic", instanceGO.IsStatic, sourceGO.IsStatic, overrides);

        if (includeNameAndTransform)
        {
            CompareField(pathPrefix, "Name", instanceGO.Name, sourceGO.Name, overrides);
            CompareField(pathPrefix, "Transform.LocalPosition", instanceGO.Transform.LocalPosition, sourceGO.Transform.LocalPosition, overrides);
            CompareField(pathPrefix, "Transform.LocalRotation", instanceGO.Transform.LocalRotation, sourceGO.Transform.LocalRotation, overrides);
            CompareField(pathPrefix, "Transform.LocalScale", instanceGO.Transform.LocalScale, sourceGO.Transform.LocalScale, overrides);
        }
    }

    internal static void CompareComponentFieldsToOverrides(object instance, object source, string pathPrefix, List<PropertyOverride> overrides)
        => CompareFields(instance, source, pathPrefix, overrides);

    private static readonly List<MonoBehaviour> s_instanceComps = new();
    private static readonly List<MonoBehaviour> s_sourceComps = new();

    // Fields that should never be compared for prefab overrides
    private static readonly HashSet<string> _skipFields = new()
    {
        "_identifier", "_enabledInHierarchy", "_go",
        "_hasStarted", "_hasBeenEnabled", "_executeAlwaysCached",
        "HideFlags"
    };

    private static void CompareFields(object instance, object source, string pathPrefix, List<PropertyOverride> overrides)
    {
        var fields = PropertyGridUtils.GetSerializableFields(instance.GetType());
        foreach (var field in fields)
        {
            if (_skipFields.Contains(field.Name)) continue;

            var instanceVal = field.GetValue(instance);
            var sourceVal = field.GetValue(source);
            string path = $"{pathPrefix}.{field.Name}";

            var instanceEcho = Serializer.Serialize(field.FieldType, instanceVal);
            var sourceEcho = Serializer.Serialize(field.FieldType, sourceVal);

            bool areSame = (instanceEcho?.WriteToString() ?? "") == (sourceEcho?.WriteToString() ?? "");

            var existing = overrides.FirstOrDefault(o => o.Path == path);
            if (!areSame)
            {
                if (existing != null)
                    existing.Value = instanceEcho!;
                else if (instanceEcho != null)
                    overrides.Add(new PropertyOverride { Path = path, Value = instanceEcho });
            }
            else if (existing != null)
            {
                overrides.Remove(existing);
            }
        }
    }

    private static void CompareField<T>(string pathPrefix, string fieldName, T instanceVal, T sourceVal, List<PropertyOverride> overrides)
    {
        string path = $"{pathPrefix}.{fieldName}";
        bool areSame = EqualityComparer<T>.Default.Equals(instanceVal, sourceVal);

        var existing = overrides.FirstOrDefault(o => o.Path == path);
        if (!areSame)
        {
            var serialized = Serializer.Serialize(typeof(T), instanceVal);
            if (existing != null)
                existing.Value = serialized!;
            else if (serialized != null)
                overrides.Add(new PropertyOverride { Path = path, Value = serialized });
        }
        else if (existing != null)
        {
            overrides.Remove(existing);
        }
    }

    // ================================================================
    //  GO Path Helpers
    // ================================================================

    /// <summary>Build index path from prefab instance root to this GO. Empty string = root.</summary>
    public static string BuildGOPath(GameObject go)
    {
        var root = GetPrefabInstanceRoot(go);
        if (root == null || root == go) return "";

        // Identifier-addressed segments (prowl-sync M4.2, upstream e0c2eb8e/5d6dd959): instances and
        // prefab sources share identifiers, so overrides survive reordering, insertion and removal.
        var parts = new List<string>();
        var current = go;
        while (current != root && current.Parent != null)
        {
            parts.Insert(0, $"i{current.Identifier:N}");
            current = current.Parent;
        }
        return string.Join(".", parts);
    }

    /// <summary>
    /// Resolve an address path to a GO in the source tree. Supports identifier segments
    /// ("i{guid}") and the legacy index form ("g0.g2") for overrides stored before M4.2.
    /// Identifier segments carry the ids of the tree the path was recorded on; when resolving
    /// against the paired tree (an instance path against the asset source), pass that instance
    /// in <paramref name="identityRoot"/> so unmatched ids translate through SourceIdentifier.
    /// </summary>
    public static GameObject? ResolveGOPath(GameObject root, string path, GameObject? identityRoot = null)
    {
        if (string.IsNullOrEmpty(path)) return root;
        var current = root;
        foreach (var part in path.Split('.'))
        {
            if (part.Length == 33 && part[0] == 'i' && Guid.TryParseExact(part.AsSpan(1), "N", out Guid id))
            {
                // Identifier segment: search this node and its subtree.
                current = current.FindChildByIdentifier(id, deep: true);
                if (current == null && identityRoot != null)
                {
                    // The id belongs to the instance tree — translate to the source node via pairing.
                    var instanceGO = identityRoot.FindChildByIdentifier(id, deep: true);
                    if (instanceGO != null && instanceGO.SourceIdentifier != Guid.Empty)
                        current = root.FindChildByIdentifier(instanceGO.SourceIdentifier, deep: true);
                }
                if (current == null) return null;
                continue;
            }
            if (!part.StartsWith('g') || !int.TryParse(part.AsSpan(1), out int idx))
                return null;
            if (idx < 0 || idx >= current.Children.Count) return null;
            current = current.Children[idx];
        }
        return current;
    }

    // Cache the deserialized prefab source per prefab GUID, keyed by (mtime, ImportRevision).
    // Caching null results too prevents Inspector repaints from re-entering LoadFresh/RunImport
    // on every frame when a prefab asset fails to import.
    private static readonly Dictionary<Guid, (GameObject? go, long mtime, long revision)> _sourceCache = new();

    [OnAssemblyUnload]
    internal static void ClearSourceCacheForReload() => _sourceCache.Clear();

    private static GameObject? GetCachedPrefabSource(Guid prefabGuid)
    {
        if (prefabGuid == Guid.Empty) return null;

        long mtime = 0;
        long revision = 0;
        var entry = EditorAssetBackend.Instance?.GetEntry(prefabGuid);
        if (entry != null)
        {
            mtime = entry.LastModifiedTicks;
            revision = entry.ImportRevision;
        }

        if (_sourceCache.TryGetValue(prefabGuid, out var cached) && cached.mtime == mtime && cached.revision == revision)
            return cached.go;

        var prefab = Runtime.AssetDatabase.Get(prefabGuid) as PrefabAsset;
        // Re-read entry stamps after AssetDatabase.Get in case LoadFresh ran an on-demand import.
        if (entry != null)
        {
            mtime = entry.LastModifiedTicks;
            revision = entry.ImportRevision;
        }

        GameObject? source = prefab?.GameObjectData != null
            ? GameObject.DeserializePreservingIdentifiers(prefab.GameObjectData)
            : null;
        _sourceCache[prefabGuid] = (source, mtime, revision);
        return source;
    }

    /// <summary>
    /// Copy identifiers from an old GO tree to a fresh one (matched by source pairing, then
    /// identifier, then structure order). Preserves GO and component identifiers so undo records,
    /// selection, etc. stay valid across a prefab revert/refresh swap.
    /// </summary>
    private static void CopyIdentifiers(GameObject oldGO, GameObject freshGO)
    {
        // Fresh instances carry per-instance identities and record where each node came from in
        // SourceIdentifier; instances rebuilt from the SAME asset source therefore pair through
        // SourceIdentifier even though their live ids differ. Identifier equality stays as the
        // fallback (pre-fix instances share the asset's ids; some flows rebuild with ids kept),
        // and structure order is the last resort. Source pairing is what keeps identities pinned
        // to the right component/child when the source structure shifted between rebuilds —
        // index matching would swap identities exactly when a component is inserted or removed.
        // The old/fresh pair reaching this point was already matched by the caller (source
        // pairing, id equality, or structure order), so the fresh node adopts the old identity.
        freshGO.SetIdentifier(oldGO.Identifier);

        var oldComps = oldGO.GetComponents().ToArray();
        var freshComps = freshGO.GetComponents().ToArray();
        foreach (var oc in oldComps)
        {
            // Source pairing first: same recorded asset component.
            if (oc.SourceIdentifier != Guid.Empty)
            {
                foreach (var fc in freshComps)
                    if (fc.SourceIdentifier == oc.SourceIdentifier)
                    { fc.Identifier = oc.Identifier; goto nextComp; }
            }

            // Fresh already carries this id straight from the source data — nothing to do.
            foreach (var fc in freshComps)
                if (fc.Identifier == oc.Identifier) goto nextComp;

            // Legacy fallback: hand the old id to the first fresh component that no old component
            // claims, so pre-M4.2 instances keep their identities where the structure lines up.
            foreach (var fc in freshComps)
            {
                bool claimedByOtherOld = false;
                foreach (var oc2 in oldComps)
                    if (oc2 != oc && oc2.Identifier == fc.Identifier) { claimedByOtherOld = true; break; }
                if (claimedByOtherOld) continue;

                fc.Identifier = oc.Identifier;
                break;
            }
            nextComp: ;
        }

        // Children: source pairing first, then identifier, then structure order for leftovers.
        var unmatchedOld = new List<GameObject>();
        foreach (var oc in oldGO.Children)
        {
            GameObject? match = null;
            if (oc.SourceIdentifier != Guid.Empty)
                foreach (var fc in freshGO.Children)
                    if (fc.SourceIdentifier == oc.SourceIdentifier) { match = fc; break; }
            if (match == null)
                foreach (var fc in freshGO.Children)
                    if (fc.Identifier == oc.Identifier) { match = fc; break; }
            if (match != null) CopyIdentifiers(oc, match);
            else unmatchedOld.Add(oc);
        }
        var freshCopy = freshGO.Children.ToArray();
        for (int i = 0; i < Math.Min(unmatchedOld.Count, freshCopy.Length); i++)
        {
            // Skip fresh children whose ids already matched an old child above.
            bool claimed = false;
            foreach (var oc in oldGO.Children)
                if (oc.Identifier == freshCopy[i].Identifier) { claimed = true; break; }
            if (!claimed) CopyIdentifiers(unmatchedOld[i], freshCopy[i]);
        }
    }

    private static void StampAsPrefabInstance(GameObject go, Guid prefabGuid)
    {
        go.PrefabAssetId = prefabGuid;
        foreach (var child in go.Children)
        {
            // Don't overwrite nested prefab instances
            if (child.IsPrefabInstance && child.PrefabAssetId != prefabGuid)
                continue;
            StampAsPrefabInstance(child, prefabGuid);
        }
    }

    private static GameObject? CloneWithoutPrefabData(GameObject source)
    {
        // Serialize the source
        var savedId = source.AssetID;
        source.AssetID = Guid.Empty;
        var echo = Serializer.Serialize(typeof(object), source);
        source.AssetID = savedId;
        if (echo == null) return null;

        // Deserialize a clean copy — keeping the source tree's identifiers so the asset written
        // back below carries one coherent identity set instead of fresh random ones.
        var clone = GameObject.DeserializePreservingIdentifiers(echo);
        if (clone == null) return null;

        // Strip prefab data from the clone
        StripPrefabDataWithinBoundary(clone, source.PrefabAssetId);
        return clone;
    }

    private static void StripPrefabDataWithinBoundary(GameObject go, Guid boundaryPrefabId)
    {
        if (go.PrefabAssetId == boundaryPrefabId)
        {
            go.ClearPrefabData();
            foreach (var child in go.Children)
                StripPrefabDataWithinBoundary(child, boundaryPrefabId);
        }
        // Nested prefab children keep their own prefab data
    }

    private static void ClearOverridesWithinBoundary(GameObject go, Guid boundaryPrefabId)
    {
        if (go.PrefabAssetId == boundaryPrefabId)
        {
            go.PrefabOverrides.Clear();
            foreach (var child in go.Children)
                ClearOverridesWithinBoundary(child, boundaryPrefabId);
        }
    }
}
