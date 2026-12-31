// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Async;
using XEngine.Runtime.Resources;

namespace XEngine.Runtime.AssetBundles;

/// <summary>Controls how a loaded <see cref="Scene"/> is activated by <see cref="AssetPackage.LoadSceneAsync(string, LoadSceneMode, bool)"/>.</summary>
public enum LoadSceneMode
{
    /// <summary>Replaces <see cref="Scene.Current"/> via <see cref="Scene.Load(Scene)"/>.</summary>
    Single = 0,

    /// <summary>Activates the loaded scene alongside the current scene without unloading <see cref="Scene.Current"/>.</summary>
    Additive = 1,
}

/// <summary>
/// Provider that loads a <see cref="Scene"/> asset from its bundle and optionally activates it in
/// <see cref="LoadSceneMode.Single"/> or <see cref="LoadSceneMode.Additive"/> mode.
/// </summary>
internal sealed class SceneProvider : AssetProviderBase
{
    private AsyncOperationBase<EngineObject?>? _loadSceneOp;
    private SceneLoadOperation? _construction;
    private bool _activated;

    public LoadSceneMode SceneMode { get; }
    public bool ActivateOnLoad { get; }
    public Scene? SceneResult { get; private set; }

    public SceneProvider(AssetManager manager, string providerKey, AssetLoadInfo info,
        LoadSceneMode sceneMode, bool activateOnLoad)
        : base(manager, providerKey, info, prepareScene: true)
    {
        SceneMode = sceneMode;
        ActivateOnLoad = activateOnLoad;
    }

    protected override void ProcessBundleHandle()
    {
        var handle = LoadedBundleHandle;
        if (handle == null) { SetError("Bundle handle was null after load."); return; }

        // Background synchronous loads may also pump the scheduler. Scene objects
        // must be constructed and activated on the game thread.
        if (XTaskLoopHelper.IsInitialized && Environment.CurrentManagedThreadId != XTaskLoopHelper.MainThreadId)
            return;
        if (handle is XEngineBundleHandle builtin)
        {
            if (SceneRead == null) BeginSceneRead(builtin.AssetBundle);
            _construction ??= SceneLoadOperation.ForBundle(Info.AssetGuid, SceneRead!);
            _construction.AdvanceConstruction();
            Progress = _construction.Progress;
            if (!_construction.IsDone) return;
            CompleteScene(_construction.GetAwaiter().GetResult());
            return;
        }

        // Custom storage may expose only the IBundleHandle object-loading API.
        if (_loadSceneOp == null)
        {
            _loadSceneOp = handle.LoadAssetAsync(Info.AssetGuid, typeof(Scene));
        }

        if (!_loadSceneOp.IsDone)
        {
            if (IsWaitForCompletion) _loadSceneOp.WaitForCompletion();
            else return;
        }

        if (_loadSceneOp.Status == EOperationStatus.Failed)
        {
            SetError(_loadSceneOp.Error ?? "scene load failed");
            return;
        }

        if (_loadSceneOp.Result is not Scene scene)
        {
            SetError($"Scene asset '{Info.Address}' did not deserialize as Scene.");
            return;
        }

        CompleteScene(scene);
    }

    private void CompleteScene(Scene scene)
    {
        SceneResult = scene;
        if (ActivateOnLoad)
            ActivateScene();

        SetResult();
    }

    protected override void InternalDispose()
    {
        _construction?.Cancel();
        _construction = null;
        base.InternalDispose();
    }

    public bool ActivateScene()
    {
        if (SceneResult == null || SceneResult.IsDisposed) return false;
        if (_activated) return true;

        _activated = true;
        var mode = SceneMode == LoadSceneMode.Additive
            ? SceneManagement.LoadSceneMode.Additive
            : SceneManagement.LoadSceneMode.Single;
        SceneManagement.SceneManager.LoadScene(SceneResult, mode);
        return true;
    }

    public void UnloadSceneObject()
    {
        // An unload can overtake bundle I/O or a partially constructed scene.
        // Stop the provider before releasing its last lease so it cannot activate later.
        if (!IsDone) AbortOperation();
        var scene = SceneResult;
        if (scene == null || scene.IsDisposed) return;

        if (SceneManagement.SceneManager.IsSceneLoaded(scene))
        {
            SceneManagement.SceneManager.UnloadSceneImmediate(scene);
        }
        else if (ReferenceEquals(Scene.Current, scene))
        {
            Scene.Unload();
        }
        else
        {
            if (scene.IsActive)
                scene.Disable();
            scene.Dispose();
        }
        SceneResult = null;
        _activated = false;
    }

    public SceneHandle CreateHandle() => CreateHandle<SceneHandle>(p => new SceneHandle((SceneProvider)p));
}
