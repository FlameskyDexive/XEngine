// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Runtime.Resources;

namespace XEngine.Runtime.AssetBundles;

/// <summary>
/// Handle for a scene load obtained from <see cref="AssetPackage.LoadSceneAsync(string, LoadSceneMode, bool)"/>.
/// Call <see cref="UnloadAsync"/> (or <see cref="AssetHandleBase.Release"/>) when the scene is no
/// longer needed.
/// </summary>
public sealed class SceneHandle : AssetHandleBase
{
    private readonly SceneProvider _provider;

    internal SceneHandle(SceneProvider provider) : base(provider) => _provider = provider;

    /// <summary>The loaded scene instance, or null if incomplete, failed, or unloaded.</summary>
    public Scene? SceneObject => _provider.SceneResult;

    /// <summary>The load mode requested when loading this scene.</summary>
    public LoadSceneMode SceneMode => _provider.SceneMode;

    /// <summary>The scene asset's GUID.</summary>
    public Guid AssetGuid => _provider.Info.AssetGuid;

    /// <summary>Activates a scene that was loaded with <c>activateOnLoad = false</c>.</summary>
    public bool ActivateScene() => _provider.ActivateScene();

    /// <summary>Unloads the loaded scene (if active/alive) and releases this handle's bundle reference.</summary>
    public AsyncOperationBase UnloadAsync()
    {
        var op = new UnloadSceneOperation(this, _provider);
        AsyncOperationSystem.StartOperation(op);
        return op;
    }

    private sealed class UnloadSceneOperation : AsyncOperationBase
    {
        private readonly SceneHandle _handle;
        private readonly SceneProvider _provider;

        public UnloadSceneOperation(SceneHandle handle, SceneProvider provider)
        {
            _handle = handle;
            _provider = provider;
        }

        protected override void InternalStart() { }

        protected override void InternalUpdate()
        {
            if (Async.XTaskLoopHelper.IsInitialized && Environment.CurrentManagedThreadId != Async.XTaskLoopHelper.MainThreadId)
                return;
            try
            {
                _provider.UnloadSceneObject();
                _handle.Release();
                SetResult();
            }
            catch (Exception ex)
            {
                SetError(ex.Message);
            }
        }
    }
}
