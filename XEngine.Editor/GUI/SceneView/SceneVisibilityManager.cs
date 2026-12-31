// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

using XEngine.Editor.Core;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.Projects;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Runtime.SceneManagement;

namespace XEngine.Editor.GUI.SceneView;

/// <summary>
/// Editor-only Scene Visibility / Pickability. Hidden objects stay enabled for Game View
/// and play mode; they are skipped only for the Scene View camera and Scene View picking.
/// Supports multiple simultaneously open scenes, persisting per-scene state under
/// <c>Library/SceneVisibility/</c> without polluting <c>.scene</c> files.
/// </summary>
public static class SceneVisibilityManager
{
    private sealed class SceneBucket
    {
        public readonly HashSet<Guid> Hidden = new();
        public readonly HashSet<Guid> Unpickable = new();
    }

    private static readonly Dictionary<string, SceneBucket> s_sceneBuckets = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<Guid> s_hidden = new();
    private static readonly HashSet<Guid> s_unpickable = new();
    private static string? s_boundKey;
    private static bool s_installed;
    private static int s_version;

    public static int Version => s_version;

    public static void Install()
    {
        if (s_installed) return;
        s_installed = true;
        Scene.RenderCollectFilter = AllowRenderCollect;
    }

    [OnAssemblyUnload]
    internal static void Unload()
    {
        if (ReferenceEquals(Scene.RenderCollectFilter, (Func<GameObject, Camera, bool>)AllowRenderCollect))
            Scene.RenderCollectFilter = null;
        s_installed = false;
        Reset();
    }

    public static void Reset()
    {
        s_sceneBuckets.Clear();
        s_hidden.Clear();
        s_unpickable.Clear();
        s_boundKey = null;
        s_version++;
    }

    public static void BindScene(string? scenePath)
    {
        Install();
        SaveAllBuckets();
        s_sceneBuckets.Clear();
        s_hidden.Clear();
        s_unpickable.Clear();
        s_boundKey = string.IsNullOrEmpty(scenePath) ? null : NormalizeKey(scenePath);
        if (s_boundKey != null)
            LoadBucket(s_boundKey);
        RebuildUnionSets();
        NotifyChanged();
    }

    /// <summary>Loads and merges visibility state for an additively opened scene without clearing existing scenes.</summary>
    public static void AttachScene(string? scenePath)
    {
        Install();
        if (string.IsNullOrWhiteSpace(scenePath)) return;
        string key = NormalizeKey(scenePath);
        if (!s_sceneBuckets.ContainsKey(key))
            LoadBucket(key);
        RebuildUnionSets();
        NotifyChanged();
    }

    /// <summary>Persists and detaches visibility state when an editor scene is closed.</summary>
    public static void DetachScene(string? scenePath)
    {
        if (string.IsNullOrWhiteSpace(scenePath)) return;
        string key = NormalizeKey(scenePath);
        if (s_sceneBuckets.TryGetValue(key, out SceneBucket? bucket))
        {
            SaveBucket(key, bucket);
            s_sceneBuckets.Remove(key);
            if (string.Equals(s_boundKey, key, StringComparison.OrdinalIgnoreCase))
                s_boundKey = null;
            RebuildUnionSets();
            NotifyChanged();
        }
    }

    public static bool IsHidden(GameObject? go)
        => go != null && s_hidden.Contains(go.Identifier);

    public static bool IsPickingEnabled(GameObject? go)
        => go == null || !s_unpickable.Contains(go.Identifier);

    public static bool IsVisibleInHierarchy(GameObject? go)
    {
        while (go != null)
        {
            if (s_hidden.Contains(go.Identifier))
                return false;
            go = go.Parent;
        }
        return true;
    }

    public static bool IsPickingEnabledInHierarchy(GameObject? go)
    {
        while (go != null)
        {
            if (s_unpickable.Contains(go.Identifier) || s_hidden.Contains(go.Identifier))
                return false;
            go = go.Parent;
        }
        return true;
    }

    public static void SetHidden(GameObject go, bool hidden)
    {
        if (go == null) return;
        bool changed = hidden ? s_hidden.Add(go.Identifier) : s_hidden.Remove(go.Identifier);
        if (!changed) return;
        UpdateBucket(go, hidden, isHiddenChannel: true);
        NotifyChanged();
    }

    /// <summary>Applies explicit visibility marks as one persisted editor-state change.</summary>
    public static void SetHidden(IReadOnlyList<GameObject> gameObjects, IReadOnlyList<bool> hiddenStates)
    {
        if (gameObjects == null || hiddenStates == null) return;
        int count = Math.Min(gameObjects.Count, hiddenStates.Count);
        bool changed = false;
        HashSet<string>? dirtyKeys = null;
        for (int i = 0; i < count; i++)
        {
            var go = gameObjects[i];
            if (go == null) continue;
            bool itemChanged = hiddenStates[i] ? s_hidden.Add(go.Identifier) : s_hidden.Remove(go.Identifier);
            if (itemChanged)
            {
                changed = true;
                string? key = ApplyToBucketWithoutSave(go, hiddenStates[i], isHiddenChannel: true);
                if (key != null) (dirtyKeys ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase)).Add(key);
            }
        }
        if (!changed) return;
        if (dirtyKeys != null)
            foreach (string key in dirtyKeys)
                if (s_sceneBuckets.TryGetValue(key, out var b)) SaveBucket(key, b);
        NotifyChanged();
    }

    public static void SetPickingEnabled(GameObject go, bool enabled)
    {
        if (go == null) return;
        bool changed = enabled ? s_unpickable.Remove(go.Identifier) : s_unpickable.Add(go.Identifier);
        if (!changed) return;
        UpdateBucket(go, !enabled, isHiddenChannel: false);
        NotifyChanged();
    }

    /// <summary>Applies explicit picking marks as one persisted editor-state change.</summary>
    public static void SetPickingEnabled(IReadOnlyList<GameObject> gameObjects, IReadOnlyList<bool> enabledStates)
    {
        if (gameObjects == null || enabledStates == null) return;
        int count = Math.Min(gameObjects.Count, enabledStates.Count);
        bool changed = false;
        HashSet<string>? dirtyKeys = null;
        for (int i = 0; i < count; i++)
        {
            var go = gameObjects[i];
            if (go == null) continue;
            bool itemChanged = enabledStates[i] ? s_unpickable.Remove(go.Identifier) : s_unpickable.Add(go.Identifier);
            if (itemChanged)
            {
                changed = true;
                string? key = ApplyToBucketWithoutSave(go, !enabledStates[i], isHiddenChannel: false);
                if (key != null) (dirtyKeys ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase)).Add(key);
            }
        }
        if (!changed) return;
        if (dirtyKeys != null)
            foreach (string key in dirtyKeys)
                if (s_sceneBuckets.TryGetValue(key, out var b)) SaveBucket(key, b);
        NotifyChanged();
    }

    public static void ToggleHidden(GameObject go)
        => SetHidden(go, !IsHidden(go));

    public static void TogglePicking(GameObject go)
        => SetPickingEnabled(go, !IsPickingEnabled(go));

    /// <summary>Scene View camera only. Game View, preview, and other cameras always pass.</summary>
    public static bool AllowRenderCollect(GameObject go, Camera camera)
    {
        if (go == null || camera == null) return true;
        var sceneCam = SceneViewPanel.ActiveCamera;
        if (sceneCam == null || !ReferenceEquals(camera, sceneCam.Camera))
            return true;
        return IsVisibleInHierarchy(go);
    }

    public static string SerializeState()
    {
        var dto = new SceneVisibilityFile
        {
            Hidden = ToIdList(s_hidden),
            Unpickable = ToIdList(s_unpickable),
        };
        return JsonSerializer.Serialize(dto);
    }

    public static void DeserializeState(string json)
    {
        s_hidden.Clear();
        s_unpickable.Clear();
        if (string.IsNullOrWhiteSpace(json)) return;
        var dto = JsonSerializer.Deserialize<SceneVisibilityFile>(json);
        if (dto == null) return;
        AddIds(dto.Hidden, s_hidden);
        AddIds(dto.Unpickable, s_unpickable);
        s_version++;
        Scene.Current?.InvalidateStaticBatches();
    }

    private static void NotifyChanged()
    {
        s_version++;
        for (int i = 0; i < SceneManager.SceneCount; i++)
        {
            Scene s = SceneManager.GetSceneAt(i);
            if (!s.IsDisposed) s.InvalidateStaticBatches();
        }
        Scene.Current?.InvalidateStaticBatches();
        SceneViewPanel.InvalidateAll();
        EditorApplication.Instance?.InvalidateSurface(EditorSurfaceDirtyReason.ExplicitRepaint);
    }

    private static string NormalizeKey(string scenePath) => EditorSceneManager.NormalizeScenePath(scenePath);

    private static string? ResolveBucketKey(GameObject go)
    {
        if (go.Scene != null)
        {
            EditorSceneSlot? slot = EditorSceneManager.FindSlot(go.Scene);
            if (!string.IsNullOrEmpty(slot?.Path))
                return NormalizeKey(slot!.Path!);
            if (!string.IsNullOrEmpty(go.Scene.Path))
                return NormalizeKey(go.Scene.Path);
        }
        return s_boundKey;
    }

    private static void UpdateBucket(GameObject go, bool marked, bool isHiddenChannel)
    {
        string? key = ApplyToBucketWithoutSave(go, marked, isHiddenChannel);
        if (key != null && s_sceneBuckets.TryGetValue(key, out SceneBucket? bucket))
            SaveBucket(key, bucket);
    }

    private static string? ApplyToBucketWithoutSave(GameObject go, bool marked, bool isHiddenChannel)
    {
        string? key = ResolveBucketKey(go);
        if (key == null) return null;
        if (!s_sceneBuckets.TryGetValue(key, out SceneBucket? bucket))
        {
            bucket = new SceneBucket();
            s_sceneBuckets[key] = bucket;
        }
        HashSet<Guid> target = isHiddenChannel ? bucket.Hidden : bucket.Unpickable;
        if (marked) target.Add(go.Identifier);
        else target.Remove(go.Identifier);
        return key;
    }

    private static void RebuildUnionSets()
    {
        s_hidden.Clear();
        s_unpickable.Clear();
        foreach (SceneBucket bucket in s_sceneBuckets.Values)
        {
            foreach (Guid id in bucket.Hidden) s_hidden.Add(id);
            foreach (Guid id in bucket.Unpickable) s_unpickable.Add(id);
        }
    }

    private static void SaveAllBuckets()
    {
        foreach (KeyValuePair<string, SceneBucket> kv in s_sceneBuckets)
            SaveBucket(kv.Key, kv.Value);
    }

    private static void SaveBucket(string key, SceneBucket bucket)
    {
        if (Project.Current == null) return;
        try
        {
            string path = FilePath(key);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var dto = new SceneVisibilityFile
            {
                Hidden = ToIdList(bucket.Hidden),
                Unpickable = ToIdList(bucket.Unpickable),
            };
            File.WriteAllText(path, JsonSerializer.Serialize(dto));
        }
        catch (Exception ex)
        {
            Runtime.Debug.LogWarning($"[SceneVisibility] Save failed: {ex.Message}");
        }
    }

    private static void LoadBucket(string key)
    {
        var bucket = new SceneBucket();
        s_sceneBuckets[key] = bucket;
        if (Project.Current == null) return;
        string path = FilePath(key);
        if (!File.Exists(path)) return;
        try
        {
            string json = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(json)) return;
            var dto = JsonSerializer.Deserialize<SceneVisibilityFile>(json);
            if (dto == null) return;
            AddIds(dto.Hidden, bucket.Hidden);
            AddIds(dto.Unpickable, bucket.Unpickable);
        }
        catch (Exception ex)
        {
            Runtime.Debug.LogWarning($"[SceneVisibility] Load failed: {ex.Message}");
        }
    }

    private static string FilePath(string scenePath)
    {
        string safe = scenePath.Replace('\\', '_').Replace('/', '_');
        return Path.Combine(Project.Current!.LibraryPath, "SceneVisibility", safe + ".json");
    }

    private static List<string> ToIdList(HashSet<Guid> set)
    {
        var list = new List<string>(set.Count);
        foreach (Guid id in set)
            list.Add(id.ToString("N"));
        return list;
    }

    private static void AddIds(List<string>? ids, HashSet<Guid> dest)
    {
        if (ids == null) return;
        for (int i = 0; i < ids.Count; i++)
        {
            if (Guid.TryParse(ids[i], out Guid id))
                dest.Add(id);
        }
    }

    private sealed class SceneVisibilityFile
    {
        public List<string> Hidden { get; set; } = new();
        public List<string> Unpickable { get; set; } = new();
    }
}
