// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

namespace XEngine.Runtime.AssetBundles;

/// <summary>
/// Provider that loads every asset of a requested type contained in the target asset's bundle.
/// Uses <see cref="IBundleHandle.LoadAllAssetsAsync"/> and stores the results for
/// <see cref="AllAssetsHandle"/>.
/// </summary>
internal sealed class AllAssetsProvider : AssetProviderBase
{
    private AsyncOperationBase<IReadOnlyList<EngineObject>>? _loadAllOp;

    /// <summary>Loaded assets matching <see cref="AssetLoadInfo.AssetType"/>.</summary>
    public IReadOnlyList<EngineObject> AllAssetsResult { get; private set; } = Array.Empty<EngineObject>();

    public AllAssetsProvider(AssetManager manager, string providerKey, AssetLoadInfo info)
        : base(manager, providerKey, info) { }

    protected override void ProcessBundleHandle()
    {
        var handle = LoadedBundleHandle;
        if (handle == null) { SetError("Bundle handle was null after load."); return; }

        if (_loadAllOp == null)
        {
            _loadAllOp = handle.LoadAllAssetsAsync(Info.AssetType);
        }

        if (!_loadAllOp.IsDone)
        {
            if (IsWaitForCompletion) _loadAllOp.WaitForCompletion();
            else return;
        }

        if (_loadAllOp.Status == EOperationStatus.Failed)
        {
            SetError(_loadAllOp.Error ?? "load all assets failed");
            return;
        }

        AllAssetsResult = _loadAllOp.Result ?? Array.Empty<EngineObject>();
        SetResult();
    }

    public AllAssetsHandle CreateHandle() => CreateHandle<AllAssetsHandle>(p => new AllAssetsHandle((AllAssetsProvider)p));
}
