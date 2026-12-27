// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

namespace XEngine.Runtime.AssetBundles;

/// <summary>
/// Provider that loads a single asset from its bundle. Started by <see cref="AssetManager"/>; once
/// the bundle handle is ready, issues <see cref="IBundleHandle.LoadAssetAsync"/> and stores the
/// result for <see cref="AssetHandle.AssetObject"/>.
/// </summary>
internal sealed class AssetProvider : AssetProviderBase
{
    private AsyncOperationBase<EngineObject?>? _loadAssetOp;
    private volatile int _synchronousOwner;

    /// <summary>The loaded asset (null until the bundle+asset are both loaded).</summary>
    public EngineObject? AssetResult { get; private set; }

    public AssetProvider(AssetManager manager, string providerKey, AssetLoadInfo info, bool synchronous = false)
        : base(manager, providerKey, info, prepareScene: synchronous &&
            (info.AssetType == typeof(Resources.Scene) || info.Asset.AssetPath.EndsWith(".scene", StringComparison.OrdinalIgnoreCase)))
    {
        if (synchronous) _synchronousOwner = Environment.CurrentManagedThreadId;
    }

    internal void ReleaseSynchronousOwner()
    {
        if (_synchronousOwner == Environment.CurrentManagedThreadId) _synchronousOwner = 0;
    }

    protected override void BeginSceneRead(AssetBundle bundle)
    {
        SceneRead = AssetBackendBase.RunSceneReader(() => bundle.ReadAssetData(Info.AssetGuid, skipCached: true));
    }

    protected override void ProcessBundleHandle()
    {
        var handle = LoadedBundleHandle;
        if (handle == null) { SetError("Bundle handle was null after load."); return; }

        // Both the frame and blocking loads pump the scheduler. Run built-in
        // deserialization on the requester so another pump cannot steal a large
        // streaming texture or lose the dependency stack of a nested load.
        int owner = _synchronousOwner;
        if (owner != 0 && handle is XEngineBundleHandle builtin)
        {
            if (owner != Environment.CurrentManagedThreadId) return;
            if (SceneRead is { IsCompleted: false }) return;
            AssetResult = builtin.AssetBundle.GetCachedOrLoad(Info.AssetGuid, Info.AssetType, SceneRead?.GetAwaiter().GetResult());
            SetResult();
            return;
        }

        if (_loadAssetOp == null)
        {
            _loadAssetOp = handle.LoadAssetAsync(Info.AssetGuid, Info.AssetType);
        }

        if (!_loadAssetOp.IsDone)
        {
            if (IsWaitForCompletion) _loadAssetOp.WaitForCompletion();
            else return;
        }

        if (_loadAssetOp.Status == EOperationStatus.Failed)
        {
            SetError(_loadAssetOp.Error ?? "asset load failed");
            return;
        }

        AssetResult = _loadAssetOp.Result;
        SetResult();
    }

    /// <summary>Create the typed handle handed to the caller.</summary>
    public AssetHandle CreateHandle() => CreateHandle<AssetHandle>(p => new AssetHandle((AssetProvider)p));
}
