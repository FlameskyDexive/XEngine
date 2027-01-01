// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

using XEngine.Animation;
using XEngine.Echo;
using XEngine.Editor.Core;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.Importers;
using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Settings;
using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Runtime.SceneManagement;

namespace XEngine.Editor.GUI.SceneView;

/// <summary>Controls how <see cref="EditorSceneManager.OpenScene(string, OpenSceneMode)"/> opens a scene.</summary>
public enum OpenSceneMode
{
    /// <summary>Closes all currently open scenes and opens the target scene as the active scene.</summary>
    Single = 0,

    /// <summary>Loads the target scene alongside currently open scenes without closing them.</summary>
    Additive = 1,

    /// <summary>Adds the target scene to the Hierarchy as an unloaded placeholder without deserializing it.</summary>
    AdditiveWithoutLoading = 2,
}

/// <summary>Controls whether a newly created editor scene starts empty or with default Camera/Light objects.</summary>
public enum NewSceneSetup
{
    /// <summary>Creates an empty scene with no GameObjects.</summary>
    EmptyScene = 0,

    /// <summary>Creates a scene containing default camera, directional light, and volume profile.</summary>
    DefaultGameObjects = 1,
}

/// <summary>Controls whether a newly created editor scene replaces open scenes or opens additively.</summary>
public enum NewSceneMode
{
    /// <summary>Closes all currently open scenes and replaces them with the new scene.</summary>
    Single = 0,

    /// <summary>Adds the new scene alongside currently open scenes.</summary>
    Additive = 1,
}

/// <summary>Serializable descriptor of one scene entry in the editor's multi-scene setup.</summary>
public sealed class SceneSetup
{
    public string Path { get; set; } = string.Empty;
    public bool IsLoaded { get; set; } = true;
    public bool IsActive { get; set; }
}

/// <summary>Live tracking slot for an open or unloaded scene in <see cref="EditorSceneManager"/>.</summary>
public sealed class EditorSceneSlot
{
    public Scene? Scene { get; internal set; }
    public string? Path { get; internal set; }
    public string DisplayName { get; internal set; } = "Untitled Scene";
    public bool IsLoaded { get; internal set; }
    public bool IsDirty { get; internal set; }
    public Guid AssetGuid { get; internal set; }
    public bool IsActive => IsLoaded && Scene != null && !Scene.IsDisposed && ReferenceEquals(Scene, Runtime.Resources.Scene.Current);
}

/// <summary>
/// Manages single- and multi-scene loading, saving, dirty tracking, active scene switching,
/// and session persistence (<c>Library/LastSceneSetup.json</c>) for the editor.
/// </summary>
public static class EditorSceneManager
{
    private static readonly List<EditorSceneSlot> s_slots = new();
    private static readonly Dictionary<string, long> s_suppressedWatcherPaths = new(StringComparer.OrdinalIgnoreCase);

    private static string? s_currentScenePath;
    private static bool s_legacyDirty;
    private static long s_changeVersion;

    /// <summary>Ordered open scene slots (including unloaded placeholder slots).</summary>
    public static IReadOnlyList<EditorSceneSlot> OpenScenes
    {
        get
        {
            SyncSlotsWithSceneManager();
            return s_slots;
        }
    }

    /// <summary>Total number of scene slots open in the editor (loaded + unloaded).</summary>
    public static int SceneCount
    {
        get
        {
            SyncSlotsWithSceneManager();
            return s_slots.Count;
        }
    }

    /// <summary>Number of currently loaded scenes open in the editor.</summary>
    public static int LoadedSceneCount
    {
        get
        {
            SyncSlotsWithSceneManager();
            int count = 0;
            for (int i = 0; i < s_slots.Count; i++)
                if (s_slots[i].IsLoaded && s_slots[i].Scene is { IsDisposed: false })
                    count++;
            return count;
        }
    }

    /// <summary>Path to the currently active scene file (relative to Assets/). Null for unsaved scenes.</summary>
    public static string? CurrentScenePath
    {
        get
        {
            SyncSlotsWithSceneManager();
            EditorSceneSlot? active = FindSlot(Scene.Current);
            return active != null ? active.Path : s_currentScenePath;
        }
        internal set
        {
            string? normalized = string.IsNullOrWhiteSpace(value) ? null : NormalizeScenePath(value);
            s_currentScenePath = normalized;
            SyncSlotsWithSceneManager();
            EditorSceneSlot? active = FindSlot(Scene.Current);
            if (active != null)
            {
                active.Path = normalized;
                if (!string.IsNullOrEmpty(normalized))
                {
                    active.DisplayName = Path.GetFileNameWithoutExtension(normalized);
                    if (active.Scene is { IsDisposed: false } s)
                        s.Path = normalized;
                }
            }
        }
    }

    /// <summary>True if ANY open loaded scene has unsaved changes.</summary>
    public static bool IsDirty
    {
        get
        {
            SyncSlotsWithSceneManager();
            if (s_slots.Count == 0)
                return s_legacyDirty;
            for (int i = 0; i < s_slots.Count; i++)
                if (s_slots[i].IsLoaded && s_slots[i].IsDirty)
                    return true;
            return false;
        }
        set
        {
            SyncSlotsWithSceneManager();
            s_legacyDirty = value;
            if (value)
            {
                EditorSceneSlot? active = FindSlot(Scene.Current);
                if (active != null)
                    active.IsDirty = true;
                NotifySceneMutated(Scene.Current);
            }
            else
            {
                for (int i = 0; i < s_slots.Count; i++)
                    s_slots[i].IsDirty = false;
            }
        }
    }

    /// <summary>Monotonic editor-scene version used by cached preview views and Hierarchy.</summary>
    public static long ChangeVersion => s_changeVersion;

    // ---- Lifecycle Events ----

    /// <summary>Legacy event fired after any scene is saved. Use for auto-saving dependent assets.</summary>
    public static event Action? OnSceneSaved;

    public static event Action<Scene, OpenSceneMode>? SceneOpened;
    public static event Action<Scene, bool>? SceneClosing;
    public static event Action<Scene>? SceneClosed;
    public static event Action<Scene, string>? SceneSaving;
    public static event Action<Scene>? SceneSaved;
    public static event Action<Scene, NewSceneSetup, NewSceneMode>? NewSceneCreated;
    public static event Action<Scene?, Scene?>? ActiveSceneChangedInEditMode;

    [OnAssemblyUnload]
    internal static void ClearSceneSavedEvent()
    {
        OnSceneSaved = null;
        SceneOpened = null;
        SceneClosing = null;
        SceneClosed = null;
        SceneSaving = null;
        SceneSaved = null;
        NewSceneCreated = null;
        ActiveSceneChangedInEditMode = null;
    }

    // ---- Slot & Dirty Helpers ----

    /// <summary>Finds the editor slot tracking <paramref name="scene"/>, or null if not tracked.</summary>
    public static EditorSceneSlot? FindSlot(Scene? scene)
    {
        if (scene == null) return null;
        for (int i = 0; i < s_slots.Count; i++)
            if (ReferenceEquals(s_slots[i].Scene, scene))
                return s_slots[i];
        return null;
    }

    /// <summary>Finds the editor slot matching project-relative <paramref name="relativePath"/>.</summary>
    public static EditorSceneSlot? FindSlotByPath(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) return null;
        string norm = NormalizeScenePath(relativePath);
        for (int i = 0; i < s_slots.Count; i++)
            if (!string.IsNullOrEmpty(s_slots[i].Path)
                && string.Equals(NormalizeScenePath(s_slots[i].Path!), norm, StringComparison.OrdinalIgnoreCase))
                return s_slots[i];
        return null;
    }

    /// <summary>Returns true if the specific <paramref name="scene"/> has unsaved changes.</summary>
    public static bool IsSceneDirty(Scene? scene)
    {
        SyncSlotsWithSceneManager();
        EditorSceneSlot? slot = FindSlot(scene);
        return slot != null && slot.IsLoaded && slot.IsDirty;
    }

    /// <summary>Collects all loaded dirty scenes in Hierarchy order.</summary>
    public static List<EditorSceneSlot> GetDirtySceneSlots()
    {
        SyncSlotsWithSceneManager();
        var dirty = new List<EditorSceneSlot>();
        for (int i = 0; i < s_slots.Count; i++)
        {
            EditorSceneSlot slot = s_slots[i];
            if (slot.IsLoaded && slot.IsDirty && slot.Scene is { IsDisposed: false })
                dirty.Add(slot);
        }
        return dirty;
    }

    /// <summary>Marks the active scene dirty.</summary>
    public static void MarkDirty() => MarkSceneDirty(Scene.Current);

    /// <summary>Marks the active scene dirty and stamps its provenance.</summary>
    public static void MarkDirty(string? reason, string source = "editor")
        => MarkSceneDirty(Scene.Current, reason, source);

    /// <summary>Sets the dirty flag on a specific open scene (used by Undo save-point restoration).</summary>
    internal static void SetSceneDirty(Scene? scene, bool isDirty)
    {
        SyncSlotsWithSceneManager();
        Scene? target = scene ?? Scene.Current;
        if (target == null || target.IsDisposed || target.IsDontDestroyOnLoadScene)
        {
            s_legacyDirty = isDirty;
            s_changeVersion++;
            return;
        }

        EditorSceneSlot? slot = FindSlot(target);
        if (slot != null)
            slot.IsDirty = isDirty;
        else
            s_legacyDirty = isDirty;

        NotifySceneMutated(target);
    }

    /// <summary>Marks a specific open scene dirty and optionally stamps its provenance.</summary>
    public static void MarkSceneDirty(Scene? scene, string? reason = null, string source = "editor")
    {
        SyncSlotsWithSceneManager();
        Scene? target = scene ?? Scene.Current;
        if (target == null || target.IsDisposed || target.IsDontDestroyOnLoadScene)
        {
            s_legacyDirty = true;
            s_changeVersion++;
            return;
        }

        EditorSceneSlot? slot = FindSlot(target);
        if (slot != null)
            slot.IsDirty = true;
        else
            s_legacyDirty = true;

        if (reason != null)
        {
            target.Provenance.Intent = reason;
            target.Provenance.Source = source;
            target.Provenance.LastEditAtUtcTicks = DateTimeOffset.UtcNow.UtcTicks;
        }

        NotifySceneMutated(target);
    }

    private static void NotifySceneMutated(Scene? scene)
    {
        s_changeVersion++;
        if (!Application.IsPlaying && scene is { IsDisposed: false })
            NotifyEditModeStaticBatches(scene);
        EditorApplication.Instance?.InvalidateSurface(EditorSurfaceDirtyReason.ExplicitRepaint);
    }

    private static void NotifyEditModeStaticBatches(Scene scene)
    {
        var selected = Selection.Selected;
        if (selected.Count == 0)
        {
            scene.InvalidateStaticBatches();
            return;
        }
        for (int i = 0; i < selected.Count; i++)
        {
            if (selected[i] is not GameObject go || !ReferenceEquals(go.Scene, scene))
            {
                scene.InvalidateStaticBatches();
                return;
            }
            MarkStaticSubtreeDirty(scene, go);
        }
    }

    private static void MarkStaticSubtreeDirty(Scene scene, GameObject go)
    {
        if (go.IsDisposed) return;
        if (go.IsStatic)
            scene.MarkStaticDirty(go);
        var children = go.Children;
        for (int i = 0; i < children.Count; i++)
            MarkStaticSubtreeDirty(scene, children[i]);
    }

    /// <summary>
    /// Ensures <see cref="s_slots"/> reflects scenes loaded/unloaded directly through
    /// <see cref="Scene.Load"/> or <see cref="SceneManager"/> (e.g. unit tests, Prefab Stage).
    /// </summary>
    internal static void SyncSlotsWithSceneManager()
    {
        // Drop slots whose loaded Scene was disposed externally or is no longer active/managed
        // (keep unloaded placeholder stubs intact!).
        for (int i = s_slots.Count - 1; i >= 0; i--)
        {
            EditorSceneSlot slot = s_slots[i];
            if (slot.IsLoaded)
            {
                if (slot.Scene == null || slot.Scene.IsDisposed)
                {
                    s_slots.RemoveAt(i);
                }
                else if (!SceneManager.IsSceneLoaded(slot.Scene) && !ReferenceEquals(slot.Scene, Scene.Current))
                {
                    s_slots.RemoveAt(i);
                }
            }
        }

        // Register any loaded runtime SceneManager scene not yet represented in s_slots.
        int smCount = SceneManager.SceneCount;
        for (int i = 0; i < smCount; i++)
        {
            Scene s = SceneManager.GetSceneAt(i);
            if (s.IsDisposed || s.IsDontDestroyOnLoadScene) continue;
            if (FindSlot(s) != null) continue;

            string? path = string.IsNullOrEmpty(s.Path) ? null : NormalizeScenePath(s.Path);
            string displayName = !string.IsNullOrEmpty(s.Name)
                ? s.Name
                : (!string.IsNullOrEmpty(path) ? Path.GetFileNameWithoutExtension(path) : "Untitled Scene");
            s_slots.Add(new EditorSceneSlot
            {
                Scene = s,
                Path = path,
                DisplayName = displayName,
                IsLoaded = true,
                IsDirty = false,
                AssetGuid = s.AssetID,
            });
        }

        // Also cover a legacy reflection-set Scene.Current not inside SceneManager.
        if (Scene.Current is { IsDisposed: false, IsDontDestroyOnLoadScene: false } rawCurrent
            && FindSlot(rawCurrent) == null)
        {
            string? path = string.IsNullOrEmpty(rawCurrent.Path) ? s_currentScenePath : NormalizeScenePath(rawCurrent.Path);
            s_slots.Add(new EditorSceneSlot
            {
                Scene = rawCurrent,
                Path = path,
                DisplayName = string.IsNullOrEmpty(rawCurrent.Name) ? "Untitled Scene" : rawCurrent.Name,
                IsLoaded = true,
                IsDirty = s_legacyDirty,
                AssetGuid = rawCurrent.AssetID,
            });
        }
    }

    // ---- New / Open / Close / SetActive ----

    /// <summary>Create and load a new default scene replacing currently open scenes.</summary>
    public static void NewScene()
        => _ = NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);

    /// <summary>Creates a new editor scene in Single or Additive mode.</summary>
    public static Scene? NewScene(NewSceneSetup setup, NewSceneMode mode = NewSceneMode.Single)
    {
        if (Application.IsPlaying)
        {
            Debug.LogWarning("Cannot create new scene during play mode.");
            return null;
        }

        SyncSlotsWithSceneManager();
        string sceneName = GenerateUntitledSceneName(mode == NewSceneMode.Additive);

        Scene scene;
        if (setup == NewSceneSetup.DefaultGameObjects)
        {
            Guid volumeGuid = Guid.Empty;
            if (EditorAssetBackend.Instance != null)
                volumeGuid = EditorAssetBackend.Instance.PathToGuid(StandardProjectTemplate.VolumeProfilePath);
            scene = StandardProjectTemplate.CreateEmptyScene(volumeGuid, sceneName);
        }
        else
        {
            scene = new Scene { Name = sceneName };
        }

        Scene? prevActive = Scene.Current;
        if (mode == NewSceneMode.Single)
        {
            s_slots.Clear();
            SceneManager.LoadScene(scene, LoadSceneMode.Single);
            s_slots.Add(new EditorSceneSlot
            {
                Scene = scene,
                Path = null,
                DisplayName = scene.Name,
                IsLoaded = true,
                IsDirty = false,
                AssetGuid = Guid.Empty,
            });
            s_currentScenePath = null;
            s_legacyDirty = false;
            Undo.Clear();
            Selection.Clear();
            SceneVisibilityManager.BindScene(null);
        }
        else
        {
            SceneManager.LoadScene(scene, LoadSceneMode.Additive);
            s_slots.Add(new EditorSceneSlot
            {
                Scene = scene,
                Path = null,
                DisplayName = scene.Name,
                IsLoaded = true,
                IsDirty = true, // unsaved additive scene starts dirty until saved
                AssetGuid = Guid.Empty,
            });
        }

        s_changeVersion++;
        PersistLastSceneSetup();
        EditorApplication.Instance?.InvalidateSurface(EditorSurfaceDirtyReason.ExplicitRepaint);

        InvokeNewSceneCreated(scene, setup, mode);
        if (!ReferenceEquals(prevActive, Scene.Current))
            InvokeActiveSceneChanged(prevActive, Scene.Current);
        return scene;
    }

    /// <summary>Open a scene from a project-relative path (Single mode).</summary>
    public static bool OpenScene(string relativePath)
        => OpenScene(relativePath, OpenSceneMode.Single) != null;

    /// <summary>Open a scene in Single, Additive, or AdditiveWithoutLoading mode.</summary>
    public static Scene? OpenScene(string relativePath, OpenSceneMode mode)
    {
        if (Application.IsPlaying)
        {
            Debug.LogWarning("Cannot open scenes during play mode.");
            return null;
        }
        if (Project.Current == null || string.IsNullOrWhiteSpace(relativePath))
            return null;

        SyncSlotsWithSceneManager();

        string normalized = NormalizeScenePath(relativePath);
        string absolutePath = Path.Combine(Project.Current.AssetsPath, normalized);
        if (!File.Exists(absolutePath))
        {
            Debug.LogError($"Scene file not found: {absolutePath}");
            return null;
        }

        Guid sceneGuid = ResolveSceneGuid(normalized, absolutePath);
        string displayName = Path.GetFileNameWithoutExtension(normalized);

        if (mode == OpenSceneMode.AdditiveWithoutLoading)
        {
            EditorSceneSlot? existing = FindSlotByPath(normalized);
            if (existing != null)
                return existing.IsLoaded ? existing.Scene : null;

            s_slots.Add(new EditorSceneSlot
            {
                Scene = null,
                Path = normalized,
                DisplayName = displayName,
                IsLoaded = false,
                IsDirty = false,
                AssetGuid = sceneGuid,
            });
            s_changeVersion++;
            PersistLastSceneSetup();
            EditorApplication.Instance?.InvalidateSurface(EditorSurfaceDirtyReason.ExplicitRepaint);
            Debug.Log($"Added unloaded scene to hierarchy: {normalized}");
            return null;
        }

        if (mode == OpenSceneMode.Additive)
        {
            EditorSceneSlot? existing = FindSlotByPath(normalized);
            if (existing != null && existing.IsLoaded && existing.Scene is { IsDisposed: false } alreadyLoaded)
                return alreadyLoaded;
        }

        try
        {
            string text = File.ReadAllText(absolutePath);
            var echo = EchoObject.ReadFromString(text);
            var ctx = ImportHelper.CreateTrackingContext();
            var scene = Serializer.Deserialize<Scene>(echo, ctx);

            if (scene == null)
            {
                Debug.LogError($"Failed to deserialize scene: {normalized}");
                return null;
            }

            scene.Name = displayName;
            scene.Path = normalized;
            if (sceneGuid != Guid.Empty)
                scene.AssetID = sceneGuid;

            Scene? prevActive = Scene.Current;

            if (mode == OpenSceneMode.Single)
            {
                s_slots.Clear();
                SceneManager.LoadScene(scene, LoadSceneMode.Single);
                EditorAssetBackend.Instance?.PrepareSceneAnimationAssets(scene);
                s_slots.Add(new EditorSceneSlot
                {
                    Scene = scene,
                    Path = normalized,
                    DisplayName = displayName,
                    IsLoaded = true,
                    IsDirty = false,
                    AssetGuid = sceneGuid,
                });
                s_currentScenePath = normalized;
                s_legacyDirty = false;
                Undo.Clear();
                Selection.Clear();
                SceneVisibilityManager.BindScene(normalized);
            }
            else
            {
                EditorSceneSlot? existingStub = FindSlotByPath(normalized);
                SceneManager.LoadScene(scene, LoadSceneMode.Additive);
                EditorAssetBackend.Instance?.PrepareSceneAnimationAssets(scene);
                if (existingStub != null)
                {
                    existingStub.Scene = scene;
                    existingStub.DisplayName = displayName;
                    existingStub.IsLoaded = true;
                    existingStub.IsDirty = false;
                    existingStub.AssetGuid = sceneGuid;
                }
                else
                {
                    s_slots.Add(new EditorSceneSlot
                    {
                        Scene = scene,
                        Path = normalized,
                        DisplayName = displayName,
                        IsLoaded = true,
                        IsDirty = false,
                        AssetGuid = sceneGuid,
                    });
                }

                if (ReferenceEquals(Scene.Current, scene))
                    s_currentScenePath = normalized;
                SceneVisibilityManager.AttachScene(normalized);
            }

            s_changeVersion++;
            PersistLastSceneSetup();
            EditorApplication.Instance?.InvalidateSurface(EditorSurfaceDirtyReason.ExplicitRepaint);

            InvokeSceneOpened(scene, mode);
            if (!ReferenceEquals(prevActive, Scene.Current))
                InvokeActiveSceneChanged(prevActive, Scene.Current);

            Debug.Log($"Opened scene ({mode}): {normalized}");
            return scene;
        }
        catch (Exception ex)
        {
            Debug.LogError($"Failed to open scene '{normalized}': {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Unloads a loaded scene in Edit Mode. When <paramref name="removeScene"/> is false and the
    /// scene has an on-disk path, it remains in the Hierarchy as an unloaded placeholder.
    /// Closing the last loaded scene is disallowed.
    /// </summary>
    public static bool CloseScene(Scene scene, bool removeScene)
    {
        if (Application.IsPlaying)
        {
            Debug.LogWarning("Cannot close editor scenes during play mode.");
            return false;
        }
        if (scene == null || scene.IsDisposed || scene.IsDontDestroyOnLoadScene)
            return false;

        SyncSlotsWithSceneManager();
        EditorSceneSlot? slot = FindSlot(scene);
        if (slot == null || !slot.IsLoaded)
            return false;

        if (LoadedSceneCount <= 1)
        {
            Debug.LogWarning("Cannot unload or remove the last loaded scene.");
            return false;
        }

        // Remove if explicitly requested OR if the scene has no path on disk (cannot be reloaded as a stub).
        bool actuallyRemove = removeScene || string.IsNullOrEmpty(slot.Path);

        InvokeSceneClosing(scene, actuallyRemove);

        // Drop selection items belonging to the closing scene.
        var toDeselect = new List<object>();
        foreach (object item in Selection.Selected)
        {
            if (item is GameObject go && ReferenceEquals(go.Scene, scene))
                toDeselect.Add(go);
        }
        for (int i = 0; i < toDeselect.Count; i++)
            Selection.RemoveFromSelection(toDeselect[i]);

        Scene? prevActive = Scene.Current;
        string? scenePath = slot.Path;

        if (actuallyRemove)
            s_slots.Remove(slot);
        else
        {
            slot.Scene = null;
            slot.IsLoaded = false;
            slot.IsDirty = false;
        }

        Undo.PruneScene(scene);
        SceneManager.UnloadSceneAsync(scene);

        if (!string.IsNullOrEmpty(scenePath))
            SceneVisibilityManager.DetachScene(scenePath);

        EditorSceneSlot? newActiveSlot = FindSlot(Scene.Current);
        s_currentScenePath = newActiveSlot?.Path;
        s_changeVersion++;
        PersistLastSceneSetup();
        EditorApplication.Instance?.InvalidateSurface(EditorSurfaceDirtyReason.ExplicitRepaint);

        InvokeSceneClosed(scene);
        if (!ReferenceEquals(prevActive, Scene.Current))
            InvokeActiveSceneChanged(prevActive, Scene.Current);

        return true;
    }

    /// <summary>Removes an unloaded placeholder slot from the editor scene list.</summary>
    public static bool RemoveUnloadedScene(EditorSceneSlot slot)
    {
        if (Application.IsPlaying || slot == null || slot.IsLoaded)
            return false;

        if (!s_slots.Remove(slot))
            return false;

        s_changeVersion++;
        PersistLastSceneSetup();
        EditorApplication.Instance?.InvalidateSurface(EditorSurfaceDirtyReason.ExplicitRepaint);
        return true;
    }

    /// <summary>Discards unsaved edits in <paramref name="scene"/> by reloading it from disk in-place.</summary>
    public static bool DiscardSceneChanges(Scene scene)
    {
        if (Application.IsPlaying || Project.Current == null || scene == null || scene.IsDisposed)
            return false;

        SyncSlotsWithSceneManager();
        EditorSceneSlot? slot = FindSlot(scene);
        if (slot == null || !slot.IsLoaded || string.IsNullOrEmpty(slot.Path))
            return false;

        string path = slot.Path!;
        bool wasActive = ReferenceEquals(Scene.Current, scene);

        if (LoadedSceneCount == 1)
            return OpenScene(path, OpenSceneMode.Single) != null;

        if (!CloseScene(scene, removeScene: false))
            return false;

        Scene? reloaded = OpenScene(path, OpenSceneMode.Additive);
        if (reloaded != null && wasActive)
            SetActiveScene(reloaded);
        return reloaded != null;
    }

    /// <summary>Sets the active scene in Edit Mode (owns Lighting/Environment settings and new-object target).</summary>
    public static bool SetActiveScene(Scene scene)
    {
        if (scene == null || scene.IsDisposed || scene.IsDontDestroyOnLoadScene)
            return false;

        SyncSlotsWithSceneManager();
        Scene? prevActive = Scene.Current;
        if (!SceneManager.SetActiveScene(scene))
            return false;

        EditorSceneSlot? slot = FindSlot(scene);
        s_currentScenePath = slot?.Path;
        s_changeVersion++;
        PersistLastSceneSetup();
        EditorApplication.Instance?.InvalidateSurface(EditorSurfaceDirtyReason.ExplicitRepaint);

        if (!ReferenceEquals(prevActive, scene))
            InvokeActiveSceneChanged(prevActive, scene);
        return true;
    }

    /// <summary>
    /// Moves a GameObject (and its entire subtree) to <paramref name="targetScene"/> with full Undo/Redo
    /// support and dual dirty marking on both the source and target scenes.
    /// </summary>
    public static bool MoveGameObjectToScene(GameObject go, Scene targetScene, bool recordUndo = true)
    {
        if (go == null || go.IsDisposed || targetScene == null || targetScene.IsDisposed || !targetScene.IsLoaded)
            return false;

        Scene? sourceScene = go.Scene;
        if (ReferenceEquals(sourceScene, targetScene))
            return true;

        Guid goId = go.Identifier;
        Guid oldParentId = go.Parent?.Identifier ?? Guid.Empty;
        int oldSiblingIdx = go.GetSiblingIndex() ?? -1;
        int oldRootIdx = oldParentId == Guid.Empty && sourceScene != null ? sourceScene.GetRootIndex(go) : -1;

        if (go.Parent.IsValid())
            go.SetParent(null);

        SceneManager.MoveGameObjectToScene(go, targetScene);

        if (!Application.IsPlaying)
        {
            if (sourceScene != null && !sourceScene.IsDisposed)
                MarkSceneDirty(sourceScene, $"Move '{go.Name}' to '{targetScene.Name}'");
            MarkSceneDirty(targetScene, $"Move '{go.Name}' from '{sourceScene?.Name ?? "None"}'");

            if (recordUndo && sourceScene != null)
            {
                Scene capturedSource = sourceScene;
                Scene capturedTarget = targetScene;
                Undo.RegisterAction($"Move '{go.Name}' to {targetScene.Name}",
                    undo: () =>
                    {
                        GameObject? live = Undo.FindGO(goId);
                        if (live == null || capturedSource.IsDisposed || !capturedSource.IsLoaded) return;
                        if (live.Parent.IsValid()) live.SetParent(null);
                        SceneManager.MoveGameObjectToScene(live, capturedSource);
                        if (oldParentId != Guid.Empty)
                        {
                            GameObject? oldParent = Undo.FindGO(oldParentId);
                            if (oldParent != null && ReferenceEquals(oldParent.Scene, capturedSource))
                            {
                                live.SetParent(oldParent);
                                if (oldSiblingIdx >= 0) live.SetSiblingIndex(oldSiblingIdx);
                            }
                        }
                        else if (oldRootIdx >= 0)
                        {
                            capturedSource.SetRootIndex(live, oldRootIdx);
                        }
                        MarkSceneDirty(capturedSource);
                        if (!capturedTarget.IsDisposed) MarkSceneDirty(capturedTarget);
                    },
                    redo: () =>
                    {
                        GameObject? live = Undo.FindGO(goId);
                        if (live == null || capturedTarget.IsDisposed || !capturedTarget.IsLoaded) return;
                        if (live.Parent.IsValid()) live.SetParent(null);
                        SceneManager.MoveGameObjectToScene(live, capturedTarget);
                        if (!capturedSource.IsDisposed) MarkSceneDirty(capturedSource);
                        MarkSceneDirty(capturedTarget);
                    });
            }
        }

        return true;
    }

    /// <summary>
    /// Moves multiple GameObjects to <paramref name="targetScene"/> as a single grouped Undo step.
    /// </summary>
    public static int MoveGameObjectsToScene(IReadOnlyList<GameObject> gos, Scene targetScene, bool recordUndo = true)
    {
        if (gos == null || gos.Count == 0 || targetScene == null || targetScene.IsDisposed || !targetScene.IsLoaded)
            return 0;

        var actions = new List<(Action undo, Action redo)>(gos.Count);
        int moved = 0;
        for (int i = 0; i < gos.Count; i++)
        {
            GameObject go = gos[i];
            if (go == null || go.IsDisposed || ReferenceEquals(go.Scene, targetScene)) continue;
            Scene? sourceScene = go.Scene;
            Guid goId = go.Identifier;
            Guid oldParentId = go.Parent?.Identifier ?? Guid.Empty;
            int oldSiblingIdx = go.GetSiblingIndex() ?? -1;
            int oldRootIdx = oldParentId == Guid.Empty && sourceScene != null ? sourceScene.GetRootIndex(go) : -1;

            if (go.Parent.IsValid()) go.SetParent(null);
            SceneManager.MoveGameObjectToScene(go, targetScene);
            moved++;

            if (!Application.IsPlaying)
            {
                if (sourceScene != null && !sourceScene.IsDisposed)
                    MarkSceneDirty(sourceScene, $"Move '{go.Name}' to '{targetScene.Name}'");
                MarkSceneDirty(targetScene, $"Move '{go.Name}' from '{sourceScene?.Name ?? "None"}'");

                if (recordUndo && sourceScene != null)
                {
                    Scene capturedSource = sourceScene;
                    Scene capturedTarget = targetScene;
                    actions.Add((
                        undo: () =>
                        {
                            GameObject? live = Undo.FindGO(goId);
                            if (live == null || capturedSource.IsDisposed || !capturedSource.IsLoaded) return;
                            if (live.Parent.IsValid()) live.SetParent(null);
                            SceneManager.MoveGameObjectToScene(live, capturedSource);
                            if (oldParentId != Guid.Empty)
                            {
                                GameObject? oldParent = Undo.FindGO(oldParentId);
                                if (oldParent != null && ReferenceEquals(oldParent.Scene, capturedSource))
                                {
                                    live.SetParent(oldParent);
                                    if (oldSiblingIdx >= 0) live.SetSiblingIndex(oldSiblingIdx);
                                }
                            }
                            else if (oldRootIdx >= 0)
                                capturedSource.SetRootIndex(live, oldRootIdx);
                            MarkSceneDirty(capturedSource);
                            if (!capturedTarget.IsDisposed) MarkSceneDirty(capturedTarget);
                        },
                        redo: () =>
                        {
                            GameObject? live = Undo.FindGO(goId);
                            if (live == null || capturedTarget.IsDisposed || !capturedTarget.IsLoaded) return;
                            if (live.Parent.IsValid()) live.SetParent(null);
                            SceneManager.MoveGameObjectToScene(live, capturedTarget);
                            if (!capturedSource.IsDisposed) MarkSceneDirty(capturedSource);
                            MarkSceneDirty(capturedTarget);
                        }));
                }
            }
        }

        if (actions.Count > 0)
        {
            string desc = actions.Count == 1
                ? $"Move Object to {targetScene.Name}"
                : $"Move {actions.Count} Objects to {targetScene.Name}";
            Undo.RegisterActionGroup(desc, actions);
        }
        return moved;
    }

    // ---- Save ----

    /// <summary>Save the active scene to its existing path. Returns false if no path set (use SaveAs).</summary>
    public static bool Save()
    {
        if (Application.IsPlaying)
        {
            Debug.LogWarning("Cannot save scenes during play mode.");
            return false;
        }
        Scene? active = Scene.Current;
        if (active == null || CurrentScenePath == null) return false;
        return SaveScene(active, CurrentScenePath);
    }

    /// <summary>Save the active scene to a specific project-relative path.</summary>
    public static bool SaveAs(string relativePath)
    {
        Scene? active = Scene.Current;
        if (active == null) return false;
        return SaveScene(active, relativePath);
    }

    /// <summary>Saves a specific open scene to <paramref name="dstPath"/> (or its current slot path).</summary>
    public static bool SaveScene(Scene scene, string? dstPath = null)
    {
        if (Application.IsPlaying)
        {
            Debug.LogWarning("Cannot save scenes during play mode.");
            return false;
        }
        if (Project.Current == null || scene == null || scene.IsDisposed)
            return false;

        SyncSlotsWithSceneManager();
        EditorSceneSlot? slot = FindSlot(scene);
        string? targetPath = !string.IsNullOrWhiteSpace(dstPath) ? NormalizeScenePath(dstPath) : slot?.Path;
        if (string.IsNullOrWhiteSpace(targetPath))
            return false;

        Undo.CommitNumericEdits();

        string absolutePath = Path.Combine(Project.Current.AssetsPath, targetPath);
        try
        {
            InvokeSceneSaving(scene, targetPath);

            if (!File.Exists(absolutePath))
                AssetModificationProcessorPipeline.NotifyWillCreateAsset(targetPath);
            if (!AssetModificationProcessorPipeline.AllowSaveAsset(targetPath))
            {
                Debug.Log($"[AssetModificationProcessor] Cancelled saving scene '{targetPath}'.");
                return false;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(absolutePath)!);
            var echo = Serializer.Serialize(typeof(object), scene);
            if (echo == null)
            {
                Debug.LogError("Failed to serialize scene.");
                return false;
            }

            File.WriteAllText(absolutePath, echo.WriteToString());
            MetaFile.EnsureMeta(absolutePath, "SceneImporter");

            SuppressWatcherImport(targetPath);

            string displayName = Path.GetFileNameWithoutExtension(targetPath);
            scene.Name = displayName;
            scene.Path = targetPath;
            Guid guid = ResolveSceneGuid(targetPath, absolutePath);
            if (guid != Guid.Empty)
                scene.AssetID = guid;

            if (slot != null)
            {
                slot.Path = targetPath;
                slot.DisplayName = displayName;
                slot.IsDirty = false;
                if (guid != Guid.Empty) slot.AssetGuid = guid;
            }
            Undo.MarkSceneSaved(scene);

            if (ReferenceEquals(scene, Scene.Current))
                s_currentScenePath = targetPath;

            s_changeVersion++;
            PersistLastSceneSetup();

            InvokeSceneSaved(scene);
            OnSceneSaved?.Invoke();

            Debug.Log($"Saved scene: {targetPath}");
            return true;
        }
        catch (Exception ex)
        {
            Debug.LogError($"Failed to save scene '{targetPath}': {ex.Message}");
            return false;
        }
    }

    /// <summary>Saves all loaded scenes that currently have an on-disk path.</summary>
    public static bool SaveOpenScenes()
    {
        if (Application.IsPlaying)
        {
            Debug.LogWarning("Cannot save scenes during play mode.");
            return false;
        }

        SyncSlotsWithSceneManager();
        bool allSaved = true;
        for (int i = 0; i < s_slots.Count; i++)
        {
            EditorSceneSlot slot = s_slots[i];
            if (!slot.IsLoaded || slot.Scene == null || slot.Scene.IsDisposed) continue;
            if (!slot.IsDirty) continue;
            if (string.IsNullOrEmpty(slot.Path))
            {
                allSaved = false;
                continue;
            }
            if (!SaveScene(slot.Scene, slot.Path))
                allSaved = false;
        }
        return allSaved;
    }

    /// <summary>
    /// Non-blocking check for modified scenes: returns true immediately when no open scenes are dirty;
    /// otherwise opens the save confirmation modal if a UI host is running and returns false.
    /// </summary>
    public static bool SaveCurrentModifiedScenesIfUserWantsTo()
    {
        if (!IsDirty) return true;
        return false;
    }

    // ---- Setup Snapshot & Persistence ----

    /// <summary>Exports the current ordered multi-scene layout (paths, loaded flags, active flag).</summary>
    public static SceneSetup[] GetSceneManagerSetup()
    {
        SyncSlotsWithSceneManager();
        var result = new SceneSetup[s_slots.Count];
        for (int i = 0; i < s_slots.Count; i++)
        {
            EditorSceneSlot slot = s_slots[i];
            result[i] = new SceneSetup
            {
                Path = slot.Path ?? string.Empty,
                IsLoaded = slot.IsLoaded,
                IsActive = slot.IsActive,
            };
        }
        return result;
    }

    /// <summary>Restores a multi-scene layout from <paramref name="setup"/>.</summary>
    public static bool RestoreSceneManagerSetup(SceneSetup[] setup)
    {
        if (Application.IsPlaying || Project.Current == null || setup == null || setup.Length == 0)
            return false;

        bool loadedAny = false;
        Scene? desiredActive = null;

        for (int i = 0; i < setup.Length; i++)
        {
            SceneSetup item = setup[i];
            if (string.IsNullOrWhiteSpace(item.Path))
                continue;

            string norm = NormalizeScenePath(item.Path);
            string abs = Path.Combine(Project.Current.AssetsPath, norm);
            if (!File.Exists(abs))
                continue;

            if (!item.IsLoaded)
            {
                if (!loadedAny)
                {
                    // Defer adding unloaded stubs until at least one loaded scene initializes Single mode,
                    // or add directly if an active loaded scene already exists later.
                    continue;
                }
                OpenScene(norm, OpenSceneMode.AdditiveWithoutLoading);
                continue;
            }

            OpenSceneMode mode = loadedAny ? OpenSceneMode.Additive : OpenSceneMode.Single;
            Scene? opened = OpenScene(norm, mode);
            if (opened != null)
            {
                loadedAny = true;
                if (item.IsActive)
                    desiredActive = opened;
            }
        }

        if (!loadedAny)
            return false;

        // Re-insert any leading unloaded stubs in their original relative positions!
        for (int i = 0; i < setup.Length; i++)
        {
            SceneSetup item = setup[i];
            if (item.IsLoaded || string.IsNullOrWhiteSpace(item.Path)) continue;
            string norm = NormalizeScenePath(item.Path);
            if (FindSlotByPath(norm) != null) continue;
            string abs = Path.Combine(Project.Current.AssetsPath, norm);
            if (!File.Exists(abs)) continue;

            var stub = new EditorSceneSlot
            {
                Scene = null,
                Path = norm,
                DisplayName = Path.GetFileNameWithoutExtension(norm),
                IsLoaded = false,
                IsDirty = false,
                AssetGuid = ResolveSceneGuid(norm, abs),
            };
            int insertIndex = Math.Clamp(i, 0, s_slots.Count);
            s_slots.Insert(insertIndex, stub);
        }

        if (desiredActive != null && !desiredActive.IsDisposed)
            SetActiveScene(desiredActive);

        PersistLastSceneSetup();
        return true;
    }

    /// <summary>
    /// Captures full in-memory snapshots of all open scenes (including unsaved changes, unloaded stubs,
    /// dirty flags, and active index) for Play Mode / Prefab Stage / hot-reload restore.
    /// </summary>
    internal sealed class MultiSceneMemorySnapshot
    {
        public sealed class Entry
        {
            public EchoObject? SerializedScene;
            public string? Path;
            public string DisplayName = "Untitled Scene";
            public bool IsLoaded;
            public bool IsDirty;
            public Guid AssetGuid;
        }

        public List<Entry> Entries { get; } = new();
        public int ActiveIndex { get; set; } = -1;
    }

    internal static MultiSceneMemorySnapshot CaptureMemorySnapshot()
    {
        SyncSlotsWithSceneManager();
        var snap = new MultiSceneMemorySnapshot();
        for (int i = 0; i < s_slots.Count; i++)
        {
            EditorSceneSlot slot = s_slots[i];
            if (slot.IsActive)
                snap.ActiveIndex = i;

            EchoObject? serialized = null;
            if (slot.IsLoaded && slot.Scene is { IsDisposed: false } scene)
                serialized = Serializer.Serialize(scene);

            snap.Entries.Add(new MultiSceneMemorySnapshot.Entry
            {
                SerializedScene = serialized,
                Path = slot.Path,
                DisplayName = slot.DisplayName,
                IsLoaded = slot.IsLoaded && serialized != null,
                IsDirty = slot.IsDirty,
                AssetGuid = slot.AssetGuid,
            });
        }
        return snap;
    }

    internal static bool RestoreMemorySnapshot(MultiSceneMemorySnapshot? snapshot)
    {
        if (snapshot == null || snapshot.Entries.Count == 0)
            return false;

        SceneManager.UnloadAll();
        s_slots.Clear();

        bool loadedAny = false;
        Scene? desiredActive = null;

        for (int i = 0; i < snapshot.Entries.Count; i++)
        {
            var entry = snapshot.Entries[i];
            if (!entry.IsLoaded || entry.SerializedScene == null)
            {
                s_slots.Add(new EditorSceneSlot
                {
                    Scene = null,
                    Path = entry.Path,
                    DisplayName = entry.DisplayName,
                    IsLoaded = false,
                    IsDirty = false,
                    AssetGuid = entry.AssetGuid,
                });
                continue;
            }

            var ctx = ImportHelper.CreateTrackingContext();
            var scene = Serializer.Deserialize<Scene>(entry.SerializedScene, ctx);
            if (scene == null) continue;

            scene.Name = entry.DisplayName;
            if (!string.IsNullOrEmpty(entry.Path))
                scene.Path = entry.Path;
            if (entry.AssetGuid != Guid.Empty)
                scene.AssetID = entry.AssetGuid;

            LoadSceneMode mode = loadedAny ? LoadSceneMode.Additive : LoadSceneMode.Single;
            SceneManager.LoadScene(scene, mode);
            EditorAssetBackend.Instance?.PrepareSceneAnimationAssets(scene);
            loadedAny = true;

            s_slots.Add(new EditorSceneSlot
            {
                Scene = scene,
                Path = entry.Path,
                DisplayName = entry.DisplayName,
                IsLoaded = true,
                IsDirty = entry.IsDirty,
                AssetGuid = entry.AssetGuid,
            });

            if (i == snapshot.ActiveIndex)
                desiredActive = scene;
        }

        if (!loadedAny)
            return false;

        if (desiredActive != null && !desiredActive.IsDisposed)
            SceneManager.SetActiveScene(desiredActive);

        EditorSceneSlot? activeSlot = FindSlot(Scene.Current);
        s_currentScenePath = activeSlot?.Path;
        Undo.Clear();
        s_changeVersion++;
        EditorApplication.Instance?.InvalidateSurface(EditorSurfaceDirtyReason.ExplicitRepaint);
        return true;
    }

    /// <summary>
    /// Ensure at least one scene is loaded. Restores <c>Library/LastSceneSetup.json</c> (or legacy
    /// <c>Library/LastScene.txt</c>), falling back to creating a default scene.
    /// </summary>
    public static void EnsureSceneLoaded()
    {
        if (Scene.Current != null) return;

        SceneSetup[]? setup = LoadLastSceneSetup();
        if (setup != null && setup.Length > 0)
        {
            if (RestoreSceneManagerSetup(setup))
                return;
            ClearLastSceneCache();
        }

        string? lastScene = LoadLastScenePath();
        if (!string.IsNullOrEmpty(lastScene))
        {
            if (OpenScene(lastScene, OpenSceneMode.Single) != null)
                return;
            ClearLastSceneCache();
        }

        NewScene();
    }

    // ---- Asset Double-Click Handlers ----

    public static bool HandleAssetDoubleClick(string relativePath, Guid guid)
        => EditorRegistries.DispatchDoubleClick(relativePath, guid);

    [AssetDoubleClickHandler(".scene")]
    private static bool OpenSceneHandler(string relativePath, Guid guid)
    {
        SceneFileCommands.Open(relativePath);
        return true;
    }

    [AssetDoubleClickHandler(".prefab")]
    private static bool OpenPrefabHandler(string relativePath, Guid guid)
    {
        PrefabEditingMode.Enter(guid);
        return true;
    }

    [AssetDoubleClickHandler(".shadergraph")]
    private static bool OpenShaderGraphHandler(string relativePath, Guid guid)
    {
        if (AssetDatabase.Get(guid) is not ShaderGraphAsset graph) return false;
        ShaderGraphWindow.OpenGraph(graph);
        return true;
    }

    [AssetDoubleClickHandler(".anim")]
    private static bool OpenAnimationClipHandler(string relativePath, Guid guid) => OpenAnimationClip(guid);

    internal static bool OpenAnimationClip(Guid guid)
    {
        if (AssetDatabase.Get(guid) is not AnimationClip clip) return false;
        var app = EditorApplication.Instance;
        if (app == null) return false;
        app.OpenPanel(typeof(AnimationClipWindow));
        if (app.FindOpenPanel(typeof(AnimationClipWindow)) is not AnimationClipWindow window) return false;
        window.SetClip(clip);
        return true;
    }

    [AssetDoubleClickHandler(".controller")]
    private static bool OpenAnimatorControllerHandler(string relativePath, Guid guid)
    {
        if (AssetDatabase.Get(guid) is not AnimatorController controller) return false;
        var app = EditorApplication.Instance;
        if (app == null) return false;
        app.OpenPanel(typeof(AnimatorWindow));
        if (app.FindOpenPanel(typeof(AnimatorWindow)) is not AnimatorWindow window) return false;
        window.SetController(controller);
        return true;
    }

    // ---- Persistence (Library/LastSceneSetup.json + legacy Library/LastScene.txt) ----

    private static string? LastSceneSetupPath
        => Project.Current == null ? null : Path.Combine(Project.Current.LibraryPath, "LastSceneSetup.json");

    private static string? LastSceneCachePath
        => Project.Current == null ? null : Path.Combine(Project.Current.LibraryPath, "LastScene.txt");

    private static void PersistLastSceneSetup()
    {
        if (PrefabEditingMode.IsEditing) return;

        try
        {
            string? setupPath = LastSceneSetupPath;
            if (setupPath != null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(setupPath)!);
                var savedEntries = new List<SceneSetup>(s_slots.Count);
                for (int i = 0; i < s_slots.Count; i++)
                {
                    EditorSceneSlot slot = s_slots[i];
                    if (string.IsNullOrWhiteSpace(slot.Path)) continue;
                    savedEntries.Add(new SceneSetup
                    {
                        Path = NormalizeScenePath(slot.Path!),
                        IsLoaded = slot.IsLoaded,
                        IsActive = slot.IsActive,
                    });
                }

                if (savedEntries.Count == 0)
                {
                    if (File.Exists(setupPath)) File.Delete(setupPath);
                }
                else
                {
                    string json = JsonSerializer.Serialize(savedEntries, new JsonSerializerOptions { WriteIndented = true });
                    File.WriteAllText(setupPath, json);
                }
            }
        }
        catch { }

        SaveLastScenePath(CurrentScenePath);
    }

    private static SceneSetup[]? LoadLastSceneSetup()
    {
        try
        {
            string? setupPath = LastSceneSetupPath;
            if (setupPath == null || !File.Exists(setupPath)) return null;
            string json = File.ReadAllText(setupPath);
            if (string.IsNullOrWhiteSpace(json)) return null;
            return JsonSerializer.Deserialize<SceneSetup[]>(json);
        }
        catch { return null; }
    }

    private static void SaveLastScenePath(string? path)
    {
        try
        {
            var cache = LastSceneCachePath;
            if (cache == null) return;
            Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
            string normalized = path is null ? "" : NormalizeScenePath(path);
            if (normalized.Length == 0)
                File.Delete(cache);
            else
                File.WriteAllText(cache, normalized);
        }
        catch { }
    }

    private static string? LoadLastScenePath()
    {
        try
        {
            var cache = LastSceneCachePath;
            if (cache == null || !File.Exists(cache)) return null;
            string text = File.ReadAllText(cache).Trim();
            return text.Length > 0 ? text : null;
        }
        catch { return null; }
    }

    private static void ClearLastSceneCache()
    {
        try
        {
            var setupPath = LastSceneSetupPath;
            if (setupPath != null && File.Exists(setupPath)) File.Delete(setupPath);
            var cache = LastSceneCachePath;
            if (cache != null && File.Exists(cache)) File.Delete(cache);
        }
        catch { }
    }

    // ---- Multi-Scene Watcher Suppression ----

    /// <summary>Ignore asset-watcher imports of <paramref name="relativePath"/> for a short window.</summary>
    public static void SuppressWatcherImport(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) return;
        s_suppressedWatcherPaths[NormalizeScenePath(relativePath)] = Environment.TickCount64 + 2000;
    }

    /// <summary>True when the watcher is looking at a scene file the editor just wrote.</summary>
    public static bool ShouldSkipWatcherImport(string relativePath)
    {
        if (s_suppressedWatcherPaths.Count == 0 || string.IsNullOrWhiteSpace(relativePath))
            return false;

        string key = NormalizeScenePath(relativePath);
        if (!s_suppressedWatcherPaths.TryGetValue(key, out long untilMs))
            return false;

        if (Environment.TickCount64 > untilMs)
        {
            s_suppressedWatcherPaths.Remove(key);
            return false;
        }
        return true;
    }

    /// <summary>Test hook so static suppress state cannot leak across cases.</summary>
    public static void ClearWatcherImportSuppress()
    {
        s_suppressedWatcherPaths.Clear();
    }

    /// <summary>Test/teardown hook to clear editor slot list alongside <see cref="SceneManager.UnloadAll"/>.</summary>
    internal static void ResetSlots()
    {
        s_slots.Clear();
        s_currentScenePath = null;
        s_legacyDirty = false;
        s_changeVersion++;
    }

    // ---- Helpers ----

    private static string GenerateUntitledSceneName(bool additive)
    {
        if (!additive) return "Untitled Scene";
        string candidate = "Untitled Scene";
        int suffix = 1;
        while (SceneManager.GetSceneByName(candidate) != null)
            candidate = $"Untitled Scene {++suffix}";
        return candidate;
    }

    private static Guid ResolveSceneGuid(string relativePath, string absolutePath)
    {
        Guid guid = EditorAssetBackend.Instance?.PathToGuid(relativePath) ?? Guid.Empty;
        if (guid != Guid.Empty) return guid;
        try
        {
            string metaPath = MetaFile.GetMetaPath(absolutePath);
            if (File.Exists(metaPath))
                guid = MetaFile.Read(metaPath).Guid;
        }
        catch { }
        return guid;
    }

    internal static string NormalizeScenePath(string path)
    {
        string norm = path.Replace('\\', '/').Trim().TrimStart('/');
        if (norm.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
            norm = norm["Assets/".Length..];
        return norm;
    }

    private static void InvokeSceneOpened(Scene scene, OpenSceneMode mode)
    {
        var handlers = SceneOpened;
        if (handlers == null) return;
        foreach (Action<Scene, OpenSceneMode> h in handlers.GetInvocationList())
        {
            try { h(scene, mode); }
            catch (Exception ex) { Debug.LogError($"[EditorSceneManager] SceneOpened handler threw: {ex}"); }
        }
    }

    private static void InvokeSceneClosing(Scene scene, bool removing)
    {
        var handlers = SceneClosing;
        if (handlers == null) return;
        foreach (Action<Scene, bool> h in handlers.GetInvocationList())
        {
            try { h(scene, removing); }
            catch (Exception ex) { Debug.LogError($"[EditorSceneManager] SceneClosing handler threw: {ex}"); }
        }
    }

    private static void InvokeSceneClosed(Scene scene)
    {
        var handlers = SceneClosed;
        if (handlers == null) return;
        foreach (Action<Scene> h in handlers.GetInvocationList())
        {
            try { h(scene); }
            catch (Exception ex) { Debug.LogError($"[EditorSceneManager] SceneClosed handler threw: {ex}"); }
        }
    }

    private static void InvokeSceneSaving(Scene scene, string path)
    {
        var handlers = SceneSaving;
        if (handlers == null) return;
        foreach (Action<Scene, string> h in handlers.GetInvocationList())
        {
            try { h(scene, path); }
            catch (Exception ex) { Debug.LogError($"[EditorSceneManager] SceneSaving handler threw: {ex}"); }
        }
    }

    private static void InvokeSceneSaved(Scene scene)
    {
        var handlers = SceneSaved;
        if (handlers == null) return;
        foreach (Action<Scene> h in handlers.GetInvocationList())
        {
            try { h(scene); }
            catch (Exception ex) { Debug.LogError($"[EditorSceneManager] SceneSaved handler threw: {ex}"); }
        }
    }

    private static void InvokeNewSceneCreated(Scene scene, NewSceneSetup setup, NewSceneMode mode)
    {
        var handlers = NewSceneCreated;
        if (handlers == null) return;
        foreach (Action<Scene, NewSceneSetup, NewSceneMode> h in handlers.GetInvocationList())
        {
            try { h(scene, setup, mode); }
            catch (Exception ex) { Debug.LogError($"[EditorSceneManager] NewSceneCreated handler threw: {ex}"); }
        }
    }

    private static void InvokeActiveSceneChanged(Scene? prev, Scene? next)
    {
        var handlers = ActiveSceneChangedInEditMode;
        if (handlers == null) return;
        foreach (Action<Scene?, Scene?> h in handlers.GetInvocationList())
        {
            try { h(prev, next); }
            catch (Exception ex) { Debug.LogError($"[EditorSceneManager] ActiveSceneChangedInEditMode handler threw: {ex}"); }
        }
    }
}
