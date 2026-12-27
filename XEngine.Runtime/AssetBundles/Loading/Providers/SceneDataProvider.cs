// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.IO;
using System.Threading.Tasks;
using XEngine.Echo;

namespace XEngine.Runtime.AssetBundles;

// Keep the regular bundle dependency leases until the worker has made an independent copy.
// A scene load must never reuse a live Scene instance from the bundle cache.
internal sealed class SceneDataProvider(AssetManager manager, string key, AssetLoadInfo info)
    : AssetProviderBase(manager, key, info, prepareScene: true)
{
    private sealed class Lease(AssetProviderBase provider) : AssetHandleBase(provider);
    private EchoObject? _result;

    internal Task<EchoObject?> ReadAsync()
    {
        var lease = CreateHandle(static provider => new Lease(provider));
        var completion = new TaskCompletionSource<EchoObject?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Completed += _ =>
        {
            try
            {
                if (!lease.IsValid || Status != EOperationStatus.Succeeded)
                    completion.TrySetException(new InvalidDataException(Error ?? "Scene bundle load failed."));
                else
                    completion.TrySetResult(_result);
            }
            finally { lease.Release(); }
        };
        return completion.Task;
    }

    protected override void ProcessBundleHandle()
    {
        if (LoadedBundleHandle is not XEngineBundleHandle handle)
        {
            SetError("This bundle does not expose scene payloads.");
            return;
        }
        SceneRead ??= AssetBackendBase.RunSceneReader(() => handle.AssetBundle.ReadAssetData(Info.AssetGuid));
        if (!SceneRead.IsCompleted) return;
        _result = SceneRead.GetAwaiter().GetResult();
        SetResult();
    }
}
