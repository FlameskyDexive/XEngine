// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using XEngine.PaperUI;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Build;
using XEngine.Runtime.Resources;

namespace XEngine.Runtime.SceneManagement;

/// <summary>
/// Runtime multi-scene manager supporting Single and Additive loading, concurrent async scene loads,
/// ActiveScene selection, persistent DontDestroyOnLoad scene ownership, scene merging, object migration,
/// and shared vs. isolated local physics worlds.
/// </summary>
public static class SceneManager
{
    private static readonly List<Scene> s_loadedScenes = new(4);
    private static readonly List<Scene> s_dispatchScratch = new(8);
    private static readonly List<Scene> s_updateScratch = new(8);
    private static readonly List<Scene> s_guiScratch = new(8);
    private static readonly List<Scene> s_renderScenesScratch = new(8);
    private static readonly List<Camera> s_collectedCameras = new(8);
    private static readonly List<Camera> s_baseCameras = new(8);
    private static readonly List<Camera> s_orderedCameras = new(8);
    private static readonly HashSet<Camera> s_usedOverlays = new();
    private static bool s_dispatchScratchInUse;
    private static bool s_updateScratchInUse;
    private static bool s_guiScratchInUse;
    private static RenderTexture? s_captureTarget;
    private static bool s_captured;

    private static Scene? s_activeScene;
    private static Scene? s_dontDestroyOnLoadScene;

    private static object? s_defaultPhysics;
    private static object? s_defaultPhysics2D;
    private static ScenePhysicsSettings? s_defaultPhysicsSettings;

    /// <summary>Total number of currently managed scenes (excluding the persistent DontDestroyOnLoad scene).</summary>
    public static int SceneCount => s_loadedScenes.Count;

    /// <summary>Number of currently loaded, non-disposed managed scenes (excluding DontDestroyOnLoad).</summary>
    public static int LoadedSceneCount
    {
        get
        {
            int count = 0;
            for (int i = 0; i < s_loadedScenes.Count; i++)
            {
                Scene s = s_loadedScenes[i];
                if (!s.IsDisposed && s.IsLoaded)
                    count++;
            }
            return count;
        }
    }

    /// <summary>Number of enabled scenes registered in Build Settings.</summary>
    public static int SceneCountInBuildSettings => AssetDatabase.Current?.SceneCountInBuildSettings ?? 0;

    /// <summary>Fires after a scene is loaded and activated into SceneManager.</summary>
    public static event Action<Scene, LoadSceneMode>? SceneLoaded;

    /// <summary>Fires after a scene is unloaded from SceneManager.</summary>
    public static event Action<Scene>? SceneUnloaded;

    /// <summary>Fires whenever the active scene changes (previous active, new active).</summary>
    public static event Action<Scene?, Scene?>? ActiveSceneChanged;

    [OnAssemblyUnload]
    internal static void ClearStaticCallbacks()
    {
        SceneLoadOperation.CancelPending();
        SceneLoaded = null;
        SceneUnloaded = null;
        ActiveSceneChanged = null;
        s_defaultPhysicsSettings = null;
        s_dispatchScratch.Clear();
        s_updateScratch.Clear();
        s_guiScratch.Clear();
        s_renderScenesScratch.Clear();
        s_collectedCameras.Clear();
        s_baseCameras.Clear();
        s_orderedCameras.Clear();
        s_usedOverlays.Clear();
        s_dispatchScratchInUse = false;
        s_updateScratchInUse = false;
        s_guiScratchInUse = false;
        s_captureTarget = null;
        s_captured = false;
    }

    // ---- Queries ----

    /// <summary>Gets the currently active scene (or null if none is loaded).</summary>
    public static Scene? GetActiveScene() => s_activeScene;

    /// <summary>
    /// Sets the active scene. The scene must be loaded and managed by SceneManager (and cannot be
    /// the DontDestroyOnLoad scene).
    /// </summary>
    public static bool SetActiveScene(Scene scene)
    {
        if (scene == null || scene.IsDisposed || !scene.IsLoaded || scene.IsDontDestroyOnLoadScene)
            return false;
        if (!ContainsLoadedScene(scene))
            return false;
        if (ReferenceEquals(s_activeScene, scene))
            return true;

        Scene? previous = s_activeScene;
        s_activeScene = scene;
        InvokeActiveSceneChanged(previous, scene);
        return true;
    }

    /// <summary>Gets the managed scene at the given zero-based index.</summary>
    public static Scene GetSceneAt(int index)
    {
        if ((uint)index >= (uint)s_loadedScenes.Count)
            throw new ArgumentOutOfRangeException(nameof(index), index, $"Scene index out of range (SceneCount={s_loadedScenes.Count}).");
        return s_loadedScenes[index];
    }

    /// <summary>Finds the first loaded managed scene matching <paramref name="name"/> (case-insensitive).</summary>
    public static Scene? GetSceneByName(string name)
    {
        if (string.IsNullOrEmpty(name))
            return null;

        for (int i = 0; i < s_loadedScenes.Count; i++)
        {
            Scene s = s_loadedScenes[i];
            if (s.IsDisposed) continue;
            if (string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase))
                return s;
            if (!string.IsNullOrEmpty(s.Path))
            {
                string fileName = Path.GetFileNameWithoutExtension(s.Path);
                if (string.Equals(fileName, name, StringComparison.OrdinalIgnoreCase))
                    return s;
            }
        }
        return null;
    }

    /// <summary>Finds the first loaded managed scene matching project-relative <paramref name="path"/>.</summary>
    public static Scene? GetSceneByPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        string normalized = NormalizeScenePath(path);
        for (int i = 0; i < s_loadedScenes.Count; i++)
        {
            Scene s = s_loadedScenes[i];
            if (s.IsDisposed || string.IsNullOrEmpty(s.Path)) continue;
            if (PathsMatch(s.Path, normalized))
                return s;
        }
        return null;
    }

    /// <summary>Finds the first loaded managed scene with the given <paramref name="buildIndex"/>.</summary>
    public static Scene? GetSceneByBuildIndex(int buildIndex)
    {
        if (buildIndex < 0)
            return null;

        for (int i = 0; i < s_loadedScenes.Count; i++)
        {
            Scene s = s_loadedScenes[i];
            if (!s.IsDisposed && s.BuildIndex == buildIndex)
                return s;
        }
        return null;
    }

    /// <summary>Gets the persistent DontDestroyOnLoad scene if one has been created and is alive.</summary>
    public static Scene? GetDontDestroyOnLoadScene()
        => s_dontDestroyOnLoadScene is { IsDisposed: false } s ? s : null;

    internal static bool IsSceneLoaded(Scene? scene)
        => scene != null && !scene.IsDisposed && scene.IsLoaded && ContainsLoadedScene(scene);

    /// <summary>
    /// Low-level setter backing <see cref="Scene.Current"/>'s private setter for legacy/test reflection.
    /// Does not unload or dispose any scenes.
    /// </summary>
    internal static void SetCurrentSceneRaw(Scene? scene)
    {
        s_activeScene = scene;
    }

    // ---- Shared Default Physics Worlds ----

    internal static PhysicsWorld? DefaultPhysics =>
        RuntimeFeatureSwitches.IsPhysics3DEnabled ? s_defaultPhysics as PhysicsWorld : null;
    internal static PhysicsWorld2D? DefaultPhysics2D =>
        RuntimeFeatureSwitches.IsPhysics2DEnabled ? s_defaultPhysics2D as PhysicsWorld2D : null;
    internal static ScenePhysicsSettings? DefaultPhysicsSettings => s_defaultPhysicsSettings;

    internal static PhysicsWorld GetOrCreateDefaultPhysics()
    {
        if (!RuntimeFeatureSwitches.IsPhysics3DEnabled)
            throw new NotSupportedException("3D physics was stripped by XEngine.Features.EnablePhysics3D=false.");
        if (s_defaultPhysics == null)
        {
            var world = new PhysicsWorld();
            s_defaultPhysicsSettings?.Apply(world);
            s_defaultPhysics = world;
        }
        return (PhysicsWorld)s_defaultPhysics;
    }

    internal static PhysicsWorld2D GetOrCreateDefaultPhysics2D()
    {
        if (!RuntimeFeatureSwitches.IsPhysics2DEnabled)
            throw new NotSupportedException("2D physics was stripped by XEngine.Features.EnablePhysics2D=false.");
        if (s_defaultPhysics2D == null)
        {
            var world = new PhysicsWorld2D();
            s_defaultPhysicsSettings?.Apply(world);
            s_defaultPhysics2D = world;
        }
        return (PhysicsWorld2D)s_defaultPhysics2D;
    }

    internal static void ConfigureDefaultPhysics(ScenePhysicsSettings settings)
    {
        s_defaultPhysicsSettings = settings;
        if (RuntimeFeatureSwitches.IsPhysics3DEnabled && s_defaultPhysics is PhysicsWorld world3D)
            settings.Apply(world3D);
        if (RuntimeFeatureSwitches.IsPhysics2DEnabled && s_defaultPhysics2D is PhysicsWorld2D world2D)
            settings.Apply(world2D);
    }

    internal static void StepSharedPhysics()
    {
        if (RuntimeFeatureSwitches.IsPhysics3DEnabled && s_defaultPhysics is PhysicsWorld world3D)
        {
            try { world3D.Update(); }
            catch (Exception ex) { Debug.LogError($"[Physics] Shared step threw and was skipped this frame: {ex.Message}\n{ex.StackTrace}"); }
        }

        if (RuntimeFeatureSwitches.IsPhysics2DEnabled && s_defaultPhysics2D is PhysicsWorld2D world2D)
        {
            try { world2D.Update(); }
            catch (Exception ex) { Debug.LogError($"[Physics2D] Shared step threw and was skipped this frame: {ex.Message}\n{ex.StackTrace}"); }
        }
    }

    // ---- Synchronous Load ----

    public static Scene LoadScene(string sceneNameOrPath, LoadSceneMode mode = LoadSceneMode.Single)
        => LoadScene(sceneNameOrPath, new LoadSceneParameters(mode));

    public static Scene LoadScene(string sceneNameOrPath, LoadSceneParameters parameters)
    {
        BuildSceneEntry entry = ResolveSceneOrThrow(sceneNameOrPath);
        return LoadResolvedScene(entry, parameters);
    }

    public static Scene LoadScene(int buildIndex, LoadSceneMode mode = LoadSceneMode.Single)
        => LoadScene(buildIndex, new LoadSceneParameters(mode));

    public static Scene LoadScene(int buildIndex, LoadSceneParameters parameters)
    {
        BuildSceneEntry entry = ResolveSceneOrThrow(buildIndex);
        return LoadResolvedScene(entry, parameters);
    }

    public static Scene LoadScene(Guid sceneGuid, LoadSceneParameters parameters = default)
    {
        if (sceneGuid == Guid.Empty)
            throw new ArgumentException("Scene GUID cannot be empty.", nameof(sceneGuid));

        AssetBackendBase backend = RequireBackend();
        BuildSceneEntry entry = backend.TryResolveSceneByGuid(sceneGuid, out BuildSceneEntry resolved)
            ? resolved
            : new BuildSceneEntry(-1, string.Empty, string.Empty, sceneGuid);

        return LoadResolvedScene(entry, parameters);
    }

    public static void LoadScene(Scene scene, LoadSceneMode mode = LoadSceneMode.Single)
        => LoadScene(scene, new LoadSceneParameters(mode));

    public static void LoadScene(Scene scene, LoadSceneParameters parameters)
    {
        if (scene == null)
            throw new ArgumentNullException(nameof(scene));
        if (scene.IsDisposed)
            throw new ObjectDisposedException(nameof(Scene), "Cannot load a disposed Scene.");
        if (scene.IsDontDestroyOnLoadScene)
            throw new ArgumentException("Cannot load the DontDestroyOnLoad scene directly.", nameof(scene));

        if (parameters.LoadSceneMode == LoadSceneMode.Single)
        {
            LoadSceneSingle(scene, parameters.LocalPhysicsMode);
        }
        else
        {
            LoadSceneAdditive(scene, parameters.LocalPhysicsMode);
        }
    }

    private static Scene LoadResolvedScene(BuildSceneEntry entry, LoadSceneParameters parameters)
    {
        AssetBackendBase backend = RequireBackend();
        Scene? scene = backend.LoadSceneSync(entry.Guid);
        if (scene == null)
            throw new InvalidDataException($"Failed to load scene '{entry.Path}' ({entry.Guid}).");

        ApplyBuildMetadata(scene, entry);
        LoadScene(scene, parameters);
        return scene;
    }

    private static void LoadSceneSingle(Scene scene, LocalPhysicsMode localPhysicsMode)
    {
        SceneLoadOperation.CancelPendingSingle();

        Scene? previousActive = s_activeScene;
        List<Scene>? toUnload = null;
        for (int i = 0; i < s_loadedScenes.Count; i++)
        {
            Scene existing = s_loadedScenes[i];
            if (ReferenceEquals(existing, scene)) continue;
            (toUnload ??= new List<Scene>(s_loadedScenes.Count)).Add(existing);
        }

        // Also dispose a raw Scene.Current set via legacy reflection if it wasn't in s_loadedScenes.
        if (previousActive != null && !previousActive.IsDisposed
            && !ReferenceEquals(previousActive, scene)
            && !previousActive.IsDontDestroyOnLoadScene
            && (toUnload == null || !toUnload.Contains(previousActive)))
        {
            (toUnload ??= new List<Scene>(1)).Add(previousActive);
        }

        s_loadedScenes.Clear();
        s_activeScene = null;

        if (toUnload != null)
        {
            for (int i = 0; i < toUnload.Count; i++)
            {
                Scene old = toUnload[i];
                if (old.IsDisposed) continue;
                DisposeManagedScene(old, fireUnloaded: true);
            }
        }

        // Apply default physics settings to local-physics scenes so they match project gravity/solver.
        scene.LocalPhysicsMode = localPhysicsMode;
        scene.IsManagedBySceneManager = true;
        scene.IsLoaded = true;
        if (localPhysicsMode != LocalPhysicsMode.None && s_defaultPhysicsSettings != null)
            scene.ConfigurePhysicsLocalOnly(s_defaultPhysicsSettings);

        s_loadedScenes.Add(scene);
        s_activeScene = scene;

        if (!scene.IsActive)
            scene.Enable();

        InvokeSceneLoaded(scene, LoadSceneMode.Single);
        if (!ReferenceEquals(previousActive, s_activeScene))
            InvokeActiveSceneChanged(previousActive, s_activeScene);
        Scene.InvokeLegacyOnSceneLoaded();
    }

    private static void LoadSceneAdditive(Scene scene, LocalPhysicsMode localPhysicsMode)
    {
        if (ContainsLoadedScene(scene))
        {
            if (!scene.IsActive)
                scene.Enable();
            return;
        }

        Scene? previousActive = s_activeScene;
        scene.LocalPhysicsMode = localPhysicsMode;
        scene.IsManagedBySceneManager = true;
        scene.IsLoaded = true;
        if (localPhysicsMode != LocalPhysicsMode.None && s_defaultPhysicsSettings != null)
            scene.ConfigurePhysicsLocalOnly(s_defaultPhysicsSettings);

        s_loadedScenes.Add(scene);

        bool becameActive = false;
        if (s_activeScene == null || s_activeScene.IsDisposed)
        {
            s_activeScene = scene;
            becameActive = true;
        }

        if (!scene.IsActive)
            scene.Enable();

        InvokeSceneLoaded(scene, LoadSceneMode.Additive);
        if (becameActive && !ReferenceEquals(previousActive, s_activeScene))
            InvokeActiveSceneChanged(previousActive, s_activeScene);
    }

    // ---- Asynchronous Load & Unload ----

    public static SceneLoadOperation LoadSceneAsync(string sceneNameOrPath, LoadSceneParameters parameters = default)
    {
        BuildSceneEntry entry = ResolveSceneOrThrow(sceneNameOrPath);
        return SceneLoadOperation.Start(entry.Guid, parameters, snapshot: null, buildEntry: entry);
    }

    public static SceneLoadOperation LoadSceneAsync(string sceneNameOrPath, LoadSceneMode mode)
        => LoadSceneAsync(sceneNameOrPath, new LoadSceneParameters(mode));

    public static SceneLoadOperation LoadSceneAsync(int buildIndex, LoadSceneParameters parameters = default)
    {
        BuildSceneEntry entry = ResolveSceneOrThrow(buildIndex);
        return SceneLoadOperation.Start(entry.Guid, parameters, snapshot: null, buildEntry: entry);
    }

    public static SceneLoadOperation LoadSceneAsync(int buildIndex, LoadSceneMode mode)
        => LoadSceneAsync(buildIndex, new LoadSceneParameters(mode));

    public static SceneLoadOperation LoadSceneAsync(Guid sceneGuid, LoadSceneParameters parameters = default)
    {
        if (sceneGuid == Guid.Empty)
            throw new ArgumentException("Scene GUID cannot be empty.", nameof(sceneGuid));

        BuildSceneEntry? entry = null;
        if (AssetDatabase.Current != null && AssetDatabase.Current.TryResolveSceneByGuid(sceneGuid, out BuildSceneEntry resolved))
            entry = resolved;

        return SceneLoadOperation.Start(sceneGuid, parameters, snapshot: null, buildEntry: entry);
    }

    public static SceneLoadOperation LoadSceneAsync(Guid sceneGuid, LoadSceneMode mode)
        => LoadSceneAsync(sceneGuid, new LoadSceneParameters(mode));

    public static SceneUnloadOperation UnloadSceneAsync(Scene scene)
    {
        if (scene == null)
            throw new ArgumentNullException(nameof(scene));
        if (scene.IsDontDestroyOnLoadScene)
            throw new InvalidOperationException("Cannot unload the persistent DontDestroyOnLoad scene.");

        var op = new SceneUnloadOperation(scene);
        if (scene.IsDisposed || !ContainsLoadedScene(scene))
        {
            op.CompleteFailure(new ArgumentException($"Scene '{scene.Name}' is not currently loaded in SceneManager.", nameof(scene)));
            return op;
        }

        try
        {
            UnloadSceneImmediate(scene);
            op.CompleteSuccess();
        }
        catch (Exception ex)
        {
            op.CompleteFailure(ex);
        }
        return op;
    }

    public static SceneUnloadOperation UnloadSceneAsync(string sceneNameOrPath)
    {
        Scene? scene = GetSceneByPath(sceneNameOrPath) ?? GetSceneByName(sceneNameOrPath);
        if (scene == null)
        {
            var op = new SceneUnloadOperation(null);
            op.CompleteFailure(new ArgumentException($"No loaded scene matches '{sceneNameOrPath}'.", nameof(sceneNameOrPath)));
            return op;
        }
        return UnloadSceneAsync(scene);
    }

    public static SceneUnloadOperation UnloadSceneAsync(int buildIndex)
    {
        Scene? scene = GetSceneByBuildIndex(buildIndex);
        if (scene == null)
        {
            var op = new SceneUnloadOperation(null);
            op.CompleteFailure(new ArgumentException($"No loaded scene has build index {buildIndex}.", nameof(buildIndex)));
            return op;
        }
        return UnloadSceneAsync(scene);
    }

    internal static void UnloadSceneImmediate(Scene scene)
    {
        if (scene == null || scene.IsDisposed) return;

        int index = s_loadedScenes.IndexOf(scene);
        if (index >= 0)
            s_loadedScenes.RemoveAt(index);

        Scene? previousActive = s_activeScene;
        bool activeChanged = false;
        if (ReferenceEquals(s_activeScene, scene))
        {
            s_activeScene = FindFallbackActiveScene();
            activeChanged = !ReferenceEquals(previousActive, s_activeScene);
        }

        DisposeManagedScene(scene, fireUnloaded: true);

        if (activeChanged)
            InvokeActiveSceneChanged(previousActive, s_activeScene);
    }

    /// <summary>
    /// Unloads and disposes all loaded scenes, the persistent DontDestroyOnLoad scene, and resets
    /// shared default physics worlds. Called by <see cref="Scene.Unload"/> and Play Mode exit.
    /// </summary>
    public static void UnloadAll()
    {
        SceneLoadOperation.CancelPending();
        AsyncInstantiateOperation.CancelAll();

        Scene? previousActive = s_activeScene;
        List<Scene>? toUnload = s_loadedScenes.Count > 0 ? new List<Scene>(s_loadedScenes) : null;
        if (previousActive != null && !previousActive.IsDisposed
            && !previousActive.IsDontDestroyOnLoadScene
            && (toUnload == null || !toUnload.Contains(previousActive)))
        {
            (toUnload ??= new List<Scene>(1)).Add(previousActive);
        }

        s_loadedScenes.Clear();
        s_activeScene = null;

        if (toUnload != null)
        {
            for (int i = 0; i < toUnload.Count; i++)
            {
                Scene old = toUnload[i];
                if (!old.IsDisposed)
                    DisposeManagedScene(old, fireUnloaded: true);
            }
        }

        if (s_dontDestroyOnLoadScene != null)
        {
            Scene ddol = s_dontDestroyOnLoadScene;
            s_dontDestroyOnLoadScene = null;
            if (!ddol.IsDisposed)
                DisposeManagedScene(ddol, fireUnloaded: false);
        }

        if (RuntimeFeatureSwitches.IsPhysics3DEnabled && s_defaultPhysics is PhysicsWorld sharedWorld3D)
            sharedWorld3D.Clear();
        s_defaultPhysics = null;
        if (RuntimeFeatureSwitches.IsPhysics2DEnabled && s_defaultPhysics2D is PhysicsWorld2D sharedWorld2D)
            sharedWorld2D.Clear();
        s_defaultPhysics2D = null;
        s_defaultPhysicsSettings = null;

        if (previousActive != null)
            InvokeActiveSceneChanged(previousActive, null);
    }

    // ---- Create, Merge, Move, DontDestroyOnLoad ----

    /// <summary>Creates a new empty runtime scene and adds it to SceneManager additively.</summary>
    public static Scene CreateScene(string sceneName, LocalPhysicsMode localPhysicsMode = LocalPhysicsMode.None)
    {
        if (sceneName == null)
            throw new ArgumentNullException(nameof(sceneName));

        var scene = new Scene
        {
            Name = sceneName,
            Path = string.Empty,
            BuildIndex = -1,
            IsLoaded = true,
            LocalPhysicsMode = localPhysicsMode,
        };

        LoadSceneAdditive(scene, localPhysicsMode);
        return scene;
    }

    /// <summary>
    /// Moves all root GameObjects from <paramref name="sourceScene"/> into
    /// <paramref name="destinationScene"/> and then unloads <paramref name="sourceScene"/>.
    /// </summary>
    public static void MergeScenes(Scene sourceScene, Scene destinationScene)
    {
        if (sourceScene == null) throw new ArgumentNullException(nameof(sourceScene));
        if (destinationScene == null) throw new ArgumentNullException(nameof(destinationScene));
        if (sourceScene.IsDisposed) throw new ObjectDisposedException(nameof(sourceScene));
        if (destinationScene.IsDisposed) throw new ObjectDisposedException(nameof(destinationScene));
        if (ReferenceEquals(sourceScene, destinationScene))
            throw new ArgumentException("Source and destination scenes must be different.", nameof(destinationScene));
        if (sourceScene.IsDontDestroyOnLoadScene)
            throw new ArgumentException("Cannot merge the DontDestroyOnLoad scene as source.", nameof(sourceScene));
        if (!sourceScene.IsLoaded)
            throw new ArgumentException("Source scene must be loaded.", nameof(sourceScene));
        if (!destinationScene.IsLoaded)
            throw new ArgumentException("Destination scene must be loaded.", nameof(destinationScene));

        if (ReferenceEquals(s_activeScene, sourceScene) && !destinationScene.IsDontDestroyOnLoadScene && ContainsLoadedScene(destinationScene))
            SetActiveScene(destinationScene);

        var roots = new List<GameObject>();
        foreach (GameObject root in sourceScene.RootObjects)
            roots.Add(root);

        for (int i = 0; i < roots.Count; i++)
        {
            GameObject root = roots[i];
            if (!root.IsDisposed && ReferenceEquals(root.Scene, sourceScene))
                MoveGameObjectToSceneCore(root, destinationScene);
        }

        if (ContainsLoadedScene(sourceScene))
        {
            UnloadSceneImmediate(sourceScene);
        }
        else if (!sourceScene.IsDisposed)
        {
            if (sourceScene.IsActive)
                sourceScene.Disable();
            sourceScene.Dispose();
        }
    }

    /// <summary>
    /// Moves a root GameObject (and its entire child hierarchy) to <paramref name="scene"/>.
    /// Preserves physics bodies and avoids OnDisable/OnEnable churn when both scenes are active
    /// and share the same 3D and 2D physics worlds.
    /// </summary>
    public static void MoveGameObjectToScene(GameObject go, Scene scene)
    {
        if (go == null) throw new ArgumentNullException(nameof(go));
        if (scene == null) throw new ArgumentNullException(nameof(scene));
        if (go.IsDisposed) throw new ObjectDisposedException(nameof(go));
        if (scene.IsDisposed) throw new ObjectDisposedException(nameof(scene));
        if (go.Parent.IsValid())
            throw new ArgumentException("GameObject must be a root object (no parent) to move between scenes.", nameof(go));
        if (!scene.IsLoaded)
            throw new ArgumentException("Target scene must be loaded.", nameof(scene));

        if (ReferenceEquals(go.Scene, scene))
            return;

        MoveGameObjectToSceneCore(go, scene);
    }

    /// <summary>
    /// Moves a root GameObject into the persistent DontDestroyOnLoad scene so it survives
    /// <see cref="LoadSceneMode.Single"/> scene transitions.
    /// </summary>
    internal static void DontDestroyOnLoad(GameObject gameObject)
    {
        if (gameObject == null || gameObject.IsDisposed) return;
        if (gameObject.Parent.IsValid())
        {
            Debug.LogWarning($"[SceneManager] DontDestroyOnLoad only works for root GameObjects ('{gameObject.Name}' has a parent).");
            return;
        }

        Scene ddol = GetOrCreateDontDestroyOnLoadScene();
        if (ReferenceEquals(gameObject.Scene, ddol))
            return;

        MoveGameObjectToSceneCore(gameObject, ddol);
    }

    private static Scene GetOrCreateDontDestroyOnLoadScene()
    {
        if (s_dontDestroyOnLoadScene == null || s_dontDestroyOnLoadScene.IsDisposed)
        {
            var ddol = new Scene
            {
                Name = "DontDestroyOnLoad",
                Path = string.Empty,
                BuildIndex = -1,
                IsLoaded = true,
                IsDontDestroyOnLoadScene = true,
                LocalPhysicsMode = LocalPhysicsMode.None,
                IsManagedBySceneManager = true,
            };
            ddol.Enable();
            s_dontDestroyOnLoadScene = ddol;
        }
        return s_dontDestroyOnLoadScene;
    }

    private static void MoveGameObjectToSceneCore(GameObject root, Scene destination)
    {
        Scene? source = root.Scene;
        if (source == null || source.IsDisposed)
        {
            destination.Add(root);
            return;
        }

        if (ReferenceEquals(source, destination))
            return;

        bool canPreserveLifecycle = source.IsActive && destination.IsActive
            && SharesSamePhysicsWorlds(source, destination);

        if (canPreserveLifecycle)
        {
            source.TransferSubtreePreservingLifecycle(root, destination);
        }
        else
        {
            source.Remove(root);
            destination.Add(root);
        }
    }

    private static bool SharesSamePhysicsWorlds(Scene a, Scene b)
    {
        bool same3D = a.UsesSharedPhysics3D && b.UsesSharedPhysics3D;
        bool same2D = a.UsesSharedPhysics2D && b.UsesSharedPhysics2D;
        return same3D && same2D;
    }

    // ---- Tick & Lifecycle Dispatch Helpers (Zero-Allocation Hot Paths) ----

    internal static bool HasAnyManagedScenes()
        => s_loadedScenes.Count > 0 || (s_dontDestroyOnLoadScene is { IsDisposed: false });

    /// <summary>
    /// Copies all currently loaded, active, non-disposed scenes (including the persistent
    /// DontDestroyOnLoad scene and any legacy raw active scene) into <paramref name="destination"/>
    /// without heap allocations.
    /// </summary>
    internal static void CopyTickableScenes(List<Scene> destination)
    {
        destination.Clear();
        bool sawActive = false;

        for (int i = 0; i < s_loadedScenes.Count; i++)
        {
            Scene s = s_loadedScenes[i];
            if (s.IsDisposed || !s.IsLoaded || !s.IsActive) continue;
            destination.Add(s);
            if (ReferenceEquals(s, s_activeScene))
                sawActive = true;
        }

        if (!sawActive && s_activeScene is { IsDisposed: false, IsLoaded: true, IsActive: true } rawActive
            && !rawActive.IsDontDestroyOnLoadScene)
        {
            destination.Add(rawActive);
        }

        if (s_dontDestroyOnLoadScene is { IsDisposed: false, IsActive: true } ddol)
            destination.Add(ddol);
    }

    /// <summary>
    /// Runs the multi-scene frame update order: all Start callbacks across all loaded
    /// active scenes, then all Update callbacks, then all LateUpdate callbacks, optional DrawGizmos,
    /// and Flush. Zero heap allocations in steady state.
    /// </summary>
    [HotPath]
    internal static void UpdateAll(bool drawGizmos)
    {
        List<Scene> scenes = AcquireUpdateScratch(out bool pooled);
        try
        {
            CopyTickableScenes(scenes);
            int count = scenes.Count;
            if (count == 0) return;

            for (int i = 0; i < count; i++)
            {
                Scene s = scenes[i];
                if (!s.IsDisposed) s.RunStartCallbacks();
            }

            for (int i = 0; i < count; i++)
            {
                Scene s = scenes[i];
                if (!s.IsDisposed) s.RunUpdateCallbacks();
            }

            for (int i = 0; i < count; i++)
            {
                Scene s = scenes[i];
                if (!s.IsDisposed) s.RunLateUpdateCallbacks();
            }

            if (drawGizmos)
            {
                for (int i = 0; i < count; i++)
                {
                    Scene s = scenes[i];
                    if (!s.IsDisposed) s.DrawGizmos();
                }
            }

            for (int i = 0; i < count; i++)
            {
                Scene s = scenes[i];
                if (!s.IsDisposed) s.Flush();
            }
        }
        finally
        {
            ReleaseUpdateScratch(scenes, pooled);
        }
    }

    /// <summary>Zero-allocation check for whether any loaded active scene has a PaperUI <c>OnGui</c> callback.</summary>
    internal static bool AnySceneHasOnGui()
    {
        for (int i = 0; i < s_loadedScenes.Count; i++)
        {
            Scene s = s_loadedScenes[i];
            if (!s.IsDisposed && s.IsActive && s.HasOnGuiComponents)
                return true;
        }
        if (s_dontDestroyOnLoadScene is { IsDisposed: false, IsActive: true } ddol && ddol.HasOnGuiComponents)
            return true;
        return false;
    }

    /// <summary>Invokes OnGui across all loaded active scenes (including DontDestroyOnLoad).</summary>
    internal static void OnGuiAll(Paper paper)
    {
        List<Scene> scenes = AcquireGuiScratch(out bool pooled);
        try
        {
            CopyTickableScenes(scenes);
            for (int i = 0; i < scenes.Count; i++)
            {
                Scene s = scenes[i];
                if (!s.IsDisposed && s.IsActive)
                    s.OnGui(paper);
            }
        }
        finally
        {
            ReleaseGuiScratch(scenes, pooled);
        }
    }

    /// <summary>
    /// Renders enabled cameras across all loaded active scenes (including DontDestroyOnLoad),
    /// ordered by <see cref="Camera.Depth"/> with full cross-scene Base + Overlay camera stacking.
    /// </summary>
    public static bool RenderAll(RenderTexture? target = null)
    {
        if (target is null && s_captureTarget is { } capture)
        {
            if (!s_captured)
                s_captured = RenderAllCameras(capture, publishTargetColorEncoding: true);
            return s_captured;
        }
        return RenderAllCameras(target, publishTargetColorEncoding: false);
    }

    internal static bool RenderCapture(RenderTexture target, Action<Scene?> render)
    {
        if (s_captureTarget is not null)
            throw new InvalidOperationException("Nested camera capture is not supported.");
        try
        {
            s_captureTarget = target;
            s_captured = false;
            render(s_activeScene);
            return s_captured || RenderAll();
        }
        finally
        {
            s_captureTarget = null;
            s_captured = false;
        }
    }

    internal static bool RenderAllCameras(RenderTexture? target, bool publishTargetColorEncoding)
    {
        CopyTickableScenes(s_renderScenesScratch);
        s_collectedCameras.Clear();
        for (int i = 0; i < s_renderScenesScratch.Count; i++)
        {
            Scene s = s_renderScenesScratch[i];
            if (!s.IsDisposed)
                s.CollectEnabledCameras(s_collectedCameras);
        }
        s_renderScenesScratch.Clear();

        Camera.BuildRenderOrder(s_collectedCameras, s_baseCameras, s_orderedCameras, s_usedOverlays);
        if (s_orderedCameras.Count == 0)
            return false;

        if (target == null && s_activeScene is { IsDisposed: false } active && !active.PrepareOverlayIfNeeded())
            return false;

        bool ownsRenderStatsFrame = !RenderStats.IsFrameActive;
        if (ownsRenderStatsFrame)
            RenderStats.BeginFrame();

        try
        {
            Camera? currentBaseCamera = null;
            for (int i = 0; i < s_orderedCameras.Count; i++)
            {
                Camera cam = s_orderedCameras[i];
                if (cam.IsDisposed || cam.GameObject.IsNotValid()) continue;
                bool shareColor = cam.RenderType == CameraRenderType.Overlay;
                if (!shareColor)
                    currentBaseCamera = cam;
                bool skipBlit = i + 1 < s_orderedCameras.Count
                    && s_orderedCameras[i + 1].RenderType == CameraRenderType.Overlay;

                try
                {
                    RenderPipeline pipeline = cam.Pipeline ?? StandardRenderPipeline.Default;
                    var data = new RenderingData
                    {
                        StackShareColor = shareColor,
                        StackBaseCamera = shareColor ? currentBaseCamera : null,
                        StackSkipFinalBlit = skipBlit,
                    };

                    RenderTexture? inheritedTarget = null;
                    if (cam.Target.IsNotValid())
                    {
                        if (shareColor && currentBaseCamera != null && currentBaseCamera.Target.IsValid())
                            inheritedTarget = currentBaseCamera.Target;
                        else if (target.IsValid())
                            inheritedTarget = target;
                    }

                    if (inheritedTarget != null)
                    {
                        data.PublishTargetColorEncoding = publishTargetColorEncoding && ReferenceEquals(inheritedTarget, target);
                        try { cam.Target = inheritedTarget; pipeline.Render(cam, data); }
                        finally { cam.Target = null; }
                    }
                    else
                    {
                        pipeline.Render(cam, data);
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogError($"[Render] Camera '{cam.GameObject?.Name}' render threw and was skipped: {ex.Message}\n{ex.StackTrace}");
                }
            }
        }
        finally
        {
            if (ownsRenderStatsFrame)
                RenderStats.EndFrame();
        }

        return true;
    }

    internal static void CollectOrderedCamerasAll(List<Camera> orderedOutput)
    {
        orderedOutput.Clear();
        CopyTickableScenes(s_renderScenesScratch);
        s_collectedCameras.Clear();
        for (int i = 0; i < s_renderScenesScratch.Count; i++)
        {
            Scene s = s_renderScenesScratch[i];
            if (!s.IsDisposed)
                s.CollectEnabledCameras(s_collectedCameras);
        }
        s_renderScenesScratch.Clear();
        Camera.BuildRenderOrder(s_collectedCameras, s_baseCameras, orderedOutput, s_usedOverlays);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<Scene> AllocateFallbackScratch() => new(s_loadedScenes.Count + 1);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static List<Scene> AcquireUpdateScratch(out bool pooled)
    {
        if (!s_updateScratchInUse)
        {
            s_updateScratchInUse = true;
            pooled = true;
            return s_updateScratch;
        }
        pooled = false;
        return AllocateFallbackScratch();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ReleaseUpdateScratch(List<Scene> list, bool pooled)
    {
        list.Clear();
        if (pooled)
            s_updateScratchInUse = false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static List<Scene> AcquireGuiScratch(out bool pooled)
    {
        if (!s_guiScratchInUse)
        {
            s_guiScratchInUse = true;
            pooled = true;
            return s_guiScratch;
        }
        pooled = false;
        return AllocateFallbackScratch();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ReleaseGuiScratch(List<Scene> list, bool pooled)
    {
        list.Clear();
        if (pooled)
            s_guiScratchInUse = false;
    }

    internal static void DispatchApplicationPause(bool pauseStatus)
    {
        List<Scene> snapshot = AcquireDispatchScratch(out bool pooled);
        try
        {
            CopyTickableScenes(snapshot);
            for (int i = 0; i < snapshot.Count; i++)
            {
                Scene s = snapshot[i];
                if (!s.IsDisposed && s.IsActive)
                    s.ComponentRegistry.RunApplicationPause(pauseStatus);
            }
        }
        finally
        {
            ReleaseDispatchScratch(snapshot, pooled);
        }
    }

    internal static void DispatchApplicationFocus(bool hasFocus)
    {
        List<Scene> snapshot = AcquireDispatchScratch(out bool pooled);
        try
        {
            CopyTickableScenes(snapshot);
            for (int i = 0; i < snapshot.Count; i++)
            {
                Scene s = snapshot[i];
                if (!s.IsDisposed && s.IsActive)
                    s.ComponentRegistry.RunApplicationFocus(hasFocus);
            }
        }
        finally
        {
            ReleaseDispatchScratch(snapshot, pooled);
        }
    }

    internal static void DispatchApplicationQuit()
    {
        List<Scene> snapshot = AcquireDispatchScratch(out bool pooled);
        try
        {
            CopyTickableScenes(snapshot);
            for (int i = 0; i < snapshot.Count; i++)
            {
                Scene s = snapshot[i];
                if (!s.IsDisposed && s.IsActive)
                    s.ComponentRegistry.RunApplicationQuit();
            }
        }
        finally
        {
            ReleaseDispatchScratch(snapshot, pooled);
        }
    }

    internal static void DispatchLowMemory()
    {
        List<Scene> snapshot = AcquireDispatchScratch(out bool pooled);
        try
        {
            CopyTickableScenes(snapshot);
            for (int i = 0; i < snapshot.Count; i++)
            {
                Scene s = snapshot[i];
                if (!s.IsDisposed && s.IsActive)
                    s.ComponentRegistry.RunLowMemory();
            }
        }
        finally
        {
            ReleaseDispatchScratch(snapshot, pooled);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static List<Scene> AcquireDispatchScratch(out bool pooled)
    {
        if (!s_dispatchScratchInUse)
        {
            s_dispatchScratchInUse = true;
            pooled = true;
            return s_dispatchScratch;
        }
        pooled = false;
        return new List<Scene>(s_loadedScenes.Count + 1);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ReleaseDispatchScratch(List<Scene> list, bool pooled)
    {
        list.Clear();
        if (pooled)
            s_dispatchScratchInUse = false;
    }

    // ---- Internal Hooks ----

    internal static void OnSceneDisposed(Scene scene)
    {
        int index = s_loadedScenes.IndexOf(scene);
        if (index >= 0)
            s_loadedScenes.RemoveAt(index);

        if (ReferenceEquals(s_dontDestroyOnLoadScene, scene))
            s_dontDestroyOnLoadScene = null;

        if (ReferenceEquals(s_activeScene, scene))
        {
            Scene? fallback = FindFallbackActiveScene();
            s_activeScene = fallback;
        }

        scene.IsManagedBySceneManager = false;
        scene.IsLoaded = false;
    }

    internal static void ApplyBuildMetadata(Scene scene, BuildSceneEntry entry)
    {
        if (entry.Guid != Guid.Empty)
            scene.AssetID = entry.Guid;
        if (!string.IsNullOrEmpty(entry.Path))
            scene.Path = entry.Path;
        if (entry.BuildIndex >= 0)
            scene.BuildIndex = entry.BuildIndex;
        if (string.IsNullOrEmpty(scene.Name) && !string.IsNullOrEmpty(entry.Name))
            scene.Name = entry.Name;
    }

    private static void DisposeManagedScene(Scene scene, bool fireUnloaded)
    {
        if (scene.IsActive)
            scene.Disable();

        // Keep IsManagedBySceneManager true through Disable() so physics components unregister from
        // the shared default world, then detach before Dispose().
        scene.IsManagedBySceneManager = false;
        scene.IsLoaded = false;
        scene.Dispose();

        if (fireUnloaded)
            InvokeSceneUnloaded(scene);
    }

    private static Scene? FindFallbackActiveScene()
    {
        for (int i = 0; i < s_loadedScenes.Count; i++)
        {
            Scene s = s_loadedScenes[i];
            if (!s.IsDisposed && s.IsLoaded && !s.IsDontDestroyOnLoadScene)
                return s;
        }
        return null;
    }

    private static bool ContainsLoadedScene(Scene scene)
    {
        for (int i = 0; i < s_loadedScenes.Count; i++)
            if (ReferenceEquals(s_loadedScenes[i], scene))
                return true;
        return false;
    }

    private static AssetBackendBase RequireBackend()
        => AssetDatabase.Current ?? throw new InvalidOperationException("No active AssetBackendBase is installed in AssetDatabase.Current.");

    private static BuildSceneEntry ResolveSceneOrThrow(string sceneNameOrPath)
    {
        if (string.IsNullOrWhiteSpace(sceneNameOrPath))
            throw new ArgumentException("Scene name or path cannot be empty.", nameof(sceneNameOrPath));

        AssetBackendBase backend = RequireBackend();
        if (!backend.TryResolveSceneByNameOrPath(sceneNameOrPath, out BuildSceneEntry entry))
            throw new FileNotFoundException($"Scene '{sceneNameOrPath}' could not be resolved in Build Settings or AssetDatabase.");
        return entry;
    }

    private static BuildSceneEntry ResolveSceneOrThrow(int buildIndex)
    {
        AssetBackendBase backend = RequireBackend();
        if (buildIndex < 0 || !backend.TryResolveSceneByBuildIndex(buildIndex, out BuildSceneEntry entry))
            throw new ArgumentOutOfRangeException(nameof(buildIndex), buildIndex,
                $"Scene build index {buildIndex} is out of range (SceneCountInBuildSettings={backend.SceneCountInBuildSettings}).");
        return entry;
    }

    private static void InvokeSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        var handlers = SceneLoaded;
        if (handlers == null) return;
        foreach (Action<Scene, LoadSceneMode> handler in handlers.GetInvocationList())
        {
            try { handler(scene, mode); }
            catch (Exception ex) { Debug.LogError($"[SceneManager] SceneLoaded handler threw: {ex}"); }
        }
    }

    private static void InvokeSceneUnloaded(Scene scene)
    {
        var handlers = SceneUnloaded;
        if (handlers == null) return;
        foreach (Action<Scene> handler in handlers.GetInvocationList())
        {
            try { handler(scene); }
            catch (Exception ex) { Debug.LogError($"[SceneManager] SceneUnloaded handler threw: {ex}"); }
        }
    }

    private static void InvokeActiveSceneChanged(Scene? previous, Scene? next)
    {
        var handlers = ActiveSceneChanged;
        if (handlers == null) return;
        foreach (Action<Scene?, Scene?> handler in handlers.GetInvocationList())
        {
            try { handler(previous, next); }
            catch (Exception ex) { Debug.LogError($"[SceneManager] ActiveSceneChanged handler threw: {ex}"); }
        }
    }

    internal static string NormalizeScenePath(string path)
        => path.Replace('\\', '/').Trim().TrimStart('/');

    internal static bool PathsMatch(string scenePath, string queryNormalized)
    {
        string a = NormalizeScenePath(scenePath);
        if (string.Equals(a, queryNormalized, StringComparison.OrdinalIgnoreCase))
            return true;

        string aNoExt = StripSceneExtension(a);
        string qNoExt = StripSceneExtension(queryNormalized);
        if (string.Equals(aNoExt, qNoExt, StringComparison.OrdinalIgnoreCase))
            return true;

        if (aNoExt.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
        {
            string aRel = aNoExt["Assets/".Length..];
            if (string.Equals(aRel, qNoExt, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static string StripSceneExtension(string path)
        => path.EndsWith(".scene", StringComparison.OrdinalIgnoreCase)
            ? path[..^".scene".Length]
            : path;
}
