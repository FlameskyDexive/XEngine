// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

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
    private bool _activated;

    public LoadSceneMode SceneMode { get; }
    public bool ActivateOnLoad { get; }
    public Scene? SceneResult { get; private set; }

    public SceneProvider(AssetManager manager, string providerKey, AssetLoadInfo info,
        LoadSceneMode sceneMode, bool activateOnLoad)
        : base(manager, providerKey, info)
    {
        SceneMode = sceneMode;
        ActivateOnLoad = activateOnLoad;
    }

    protected override void ProcessBundleHandle()
    {
        var handle = LoadedBundleHandle;
        if (handle == null) { SetError("Bundle handle was null after load."); return; }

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

        SceneResult = scene;
        if (ActivateOnLoad)
            ActivateScene();

        SetResult();
    }

    public bool ActivateScene()
    {
        if (SceneResult == null || SceneResult.IsDisposed) return false;
        if (_activated) return true;

        _activated = true;
        if (SceneMode == LoadSceneMode.Single)
        {
            Scene.Load(SceneResult);
        }
        else if (!SceneResult.IsActive)
        {
            SceneResult.Enable();
        }
        return true;
    }

    public void UnloadSceneObject()
    {
        var scene = SceneResult;
        if (scene == null || scene.IsDisposed) return;

        if (ReferenceEquals(Scene.Current, scene))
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
