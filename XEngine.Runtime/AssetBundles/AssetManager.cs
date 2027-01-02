// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.
//
// AssetManager - the orchestrator. Owns the provider pool (keyed by asset key) and the bundle loader
// pool (keyed by bundle GUID). For each LoadAsset it: resolves the asset's bundles via the manifest,
// creates/looks-up the bundle loaders and increments their refcounts, creates/looks-up the provider
// and returns a handle. Drives auto-unload when providers become idle.
//
// Independent rewrite of YooAsset's ResourceManager (Apache-2.0). The dual-pool + refcount model
// matches that design; the bundle-handle factory is injected by the Storage layer (Stage C).

using System;
using System.Collections.Generic;

namespace XEngine.Runtime.AssetBundles;

/// <summary>
/// Owns the provider and bundle-loader pools for one <see cref="AssetPackage"/>. Not created
/// directly - obtained from <see cref="AssetPackage"/> after the manifest is loaded.
/// </summary>
public sealed class AssetManager
{
    // Provider creation, handle references and bundle leases share one short
    // critical section. Never pump the scheduler or deserialize while acquiring a handle.
    internal readonly object PoolGate = new();
    private readonly Dictionary<string, AssetProviderBase> _providers = new();
    private readonly Dictionary<BundleHash, BundleLoader> _bundleLoaders = new();

    private readonly PackageManifest _manifest;
    private readonly Func<BundleInfo, AsyncOperationBase<IBundleHandle>> _bundleHandleFactory;

    private int _bundleLoadingCount;
    private int _maxBundleLoadConcurrency = int.MaxValue;
    private bool _autoUnloadBundleWhenUnused;
    private volatile Action? _onRetired;

    public AssetManager(PackageManifest manifest, Func<BundleInfo, AsyncOperationBase<IBundleHandle>> bundleHandleFactory)
    {
        _manifest = manifest ?? throw new ArgumentNullException(nameof(manifest));
        _bundleHandleFactory = bundleHandleFactory ?? throw new ArgumentNullException(nameof(bundleHandleFactory));
    }

    /// <summary>Maximum number of bundle file loads that may be in flight at once.</summary>
    public int BundleLoadingMaxConcurrency
    {
        get => _maxBundleLoadConcurrency;
        set => _maxBundleLoadConcurrency = Math.Max(1, value);
    }

    /// <summary>If true, a bundle whose refcount reaches zero is unloaded immediately (rather than
    /// waiting for the next explicit UnloadUnusedAssets call).</summary>
    public bool AutoUnloadBundleWhenUnused
    {
        get => _autoUnloadBundleWhenUnused;
        set => _autoUnloadBundleWhenUnused = value;
    }

    // ---- Public load API ----

    /// <summary>Begin loading a single asset by addressable location. Returns a typed handle; the
    /// caller owns the handle and must Release() it.</summary>
    public AssetHandle LoadAssetAsync<T>(string location) where T : EngineObject
        => AcquireAsset(Resolve(location, typeof(T)), false);

    /// <summary>Begin loading by GUID directly.</summary>
    public AssetHandle LoadAssetAsync<T>(Guid guid) where T : EngineObject
        => AcquireAsset(ResolveByGuid(guid, typeof(T)), false);

    internal AssetHandle LoadAssetSync<T>(string location) where T : EngineObject
        => LoadAssetSync(Resolve(location, typeof(T)));

    internal AssetHandle LoadAssetSync<T>(Guid guid) where T : EngineObject
        => LoadAssetSync(ResolveByGuid(guid, typeof(T)));

    private AssetHandle LoadAssetSync(AssetLoadInfo info)
    {
        var handle = AcquireAsset(info, true);
        var provider = (AssetProvider)handle.Provider;
        try { AsyncOperationSystem.PumpUntilDone(provider); }
        finally { provider.ReleaseSynchronousOwner(); }
        return handle;
    }

    private AssetHandle AcquireAsset(AssetLoadInfo info, bool synchronous)
        => Acquire(BuildProviderKey(info), info, synchronous,
            static (m, k, i, sync) => new AssetProvider(m, k, i, sync), static p => p.CreateHandle());

    /// <summary>Begin loading all assets of type <typeparamref name="T"/> from the bundle containing <paramref name="location"/>.</summary>
    public AllAssetsHandle LoadAllAssetsAsync<T>(string location) where T : EngineObject
    {
        var info = Resolve(location, typeof(T));
        string key = $"all:{info.Asset.BundleId}:{typeof(T).FullName}";
        return Acquire(key, info, 0, static (m, k, i, _) => new AllAssetsProvider(m, k, i),
            static p => p.CreateHandle());
    }

    /// <summary>Begin loading a raw binary/text asset by addressable location.</summary>
    public RawFileHandle LoadRawFileAsync(string location)
        => AcquireRawFile(Resolve(location, typeof(Resources.TextAsset)));

    /// <summary>Begin loading a raw binary/text asset by GUID.</summary>
    public RawFileHandle LoadRawFileAsync(Guid guid)
        => AcquireRawFile(ResolveByGuid(guid, typeof(Resources.TextAsset)));

    private RawFileHandle AcquireRawFile(AssetLoadInfo info)
        => Acquire($"raw:{info.AssetGuid}", info, 0, static (m, k, i, _) => new RawFileProvider(m, k, i),
            static p => p.CreateHandle());

    /// <summary>Begin loading a scene asset by addressable location.</summary>
    public SceneHandle LoadSceneAsync(string location, LoadSceneMode mode = LoadSceneMode.Single, bool activateOnLoad = true)
        => AcquireScene(Resolve(location, typeof(Resources.Scene)), mode, activateOnLoad);

    /// <summary>Begin loading a scene asset by GUID.</summary>
    public SceneHandle LoadSceneAsync(Guid guid, LoadSceneMode mode = LoadSceneMode.Single, bool activateOnLoad = true)
        => AcquireScene(ResolveByGuid(guid, typeof(Resources.Scene)), mode, activateOnLoad);

    private SceneHandle AcquireScene(AssetLoadInfo info, LoadSceneMode mode, bool activateOnLoad)
        => Acquire($"scene:{info.AssetGuid}:{mode}:{activateOnLoad}", info, (mode, activateOnLoad),
            static (m, k, i, options) => new SceneProvider(m, k, i, options.mode, options.activateOnLoad),
            static p => p.CreateHandle());

    /// <summary>Unload every provider whose refcount is zero and every bundle loader that is
    /// releasable. Called periodically by the package / explicitly by the user.</summary>
    public void UnloadUnusedAssets()
    {
        lock (PoolGate)
        {
            TryDestroyIdleProviders();
            TryDestroyReleasableBundles();
        }
    }

    /// <summary>Unload ALL providers and bundles regardless of refcount. Used by AssetPackage.Destroy.</summary>
    public void UnloadAllAssets()
    {
        lock (PoolGate)
        {
            foreach (var kv in _providers)
            {
                kv.Value.Destroy();
                kv.Value.AbortOperation();
            }
            _providers.Clear();

            foreach (var kv in _bundleLoaders)
            {
                kv.Value.Destroy();
                kv.Value.AbortOperation();
            }
            _bundleLoaders.Clear();
            _bundleLoadingCount = 0;
        }
    }

    // ---- Internal: provider pool ----

    // Close admission and observe the last provider under the same lock as Acquire.
    // Existing handles, including in-flight scene reads, continue using this manager.
    internal void Retire(Action onRetired)
    {
        lock (PoolGate)
        {
            _onRetired = onRetired;
            TryDestroyIdleProviders();
            if (_providers.Count == 0) onRetired();
        }
    }

    internal void OnProviderFinished(AssetProviderBase provider)
    {
        if (_onRetired == null) return;
        lock (PoolGate)
            if (!provider.IsDestroyed && provider.IsIdle) OnProviderIdle(provider);
    }

    // Take the first reference before scheduling. Concurrent release/unload must never
    // observe a provider between lookup and handle creation.
    private THandle Acquire<TOptions, TProvider, THandle>(string key, AssetLoadInfo info, TOptions options,
        Func<AssetManager, string, AssetLoadInfo, TOptions, TProvider> createProvider,
        Func<TProvider, THandle> createHandle) where TProvider : AssetProviderBase
    {
        lock (PoolGate)
        {
            ObjectDisposedException.ThrowIf(_onRetired != null, this);
            if (_providers.TryGetValue(key, out var existing))
                return createHandle((TProvider)existing);

            var provider = createProvider(this, key, info, options);
            _providers.Add(key, provider);
            var handle = createHandle(provider);
            AsyncOperationSystem.StartOperation(provider);
            return handle;
        }
    }

    private static string BuildProviderKey(AssetLoadInfo info)
        => $"{info.AssetGuid}:{info.AssetType.FullName}";

    internal void OnProviderIdle(AssetProviderBase provider)
    {
        // Drop idle providers so the next load re-creates them. (A pool-with-eviction could keep
        // them warm; for now idle = removable.) Destroy the provider here so its bundle-loader
        // references are released (which in turn lets the bundles unload).
        if (provider.IsIdle)
        {
            _providers.Remove(provider.ProviderKey);
            provider.Destroy();
            provider.AbortOperation();
        }

        if (_providers.Count == 0 && _onRetired != null) _onRetired();
        else if (_autoUnloadBundleWhenUnused) UnloadUnusedAssets();
    }

    private void TryDestroyIdleProviders()
    {
        List<string>? toRemove = null;
        foreach (var kv in _providers)
        {
            if (kv.Value.IsIdle)
            {
                (toRemove ??= new List<string>()).Add(kv.Key);
                kv.Value.Destroy();
                kv.Value.AbortOperation();
            }
        }
        if (toRemove != null)
            foreach (var key in toRemove) _providers.Remove(key);
    }

    // ---- Internal: bundle loader pool ----

    /// <summary>Get the main bundle loader + dependency loaders for an asset. The provider calls
    /// Reference() on each (in its constructor) and Release() in Dispose.</summary>
    internal IReadOnlyList<BundleLoader> GetOrCreateBundleLoaders(ManifestAsset asset)
    {
        var deps = _manifest.GetAllAssetDependencies(asset);
        var result = new List<BundleLoader>(deps.Count);
        foreach (var bundle in deps)
        {
            if (!_bundleLoaders.TryGetValue(bundle.BundleGuid, out var loader))
            {
                loader = new BundleLoader(this, bundle, CreateBundleHandleOperation);
                _bundleLoaders[bundle.BundleGuid] = loader;
            }
            result.Add(loader);
        }
        return result;
    }

    private AsyncOperationBase<IBundleHandle> CreateBundleHandleOperation(BundleLoader loader)
    {
        return _bundleHandleFactory(loader.BundleInfo);
    }

    /// <summary>Called by a bundle loader when its refcount hits zero.</summary>
    internal void TryDestroyBundle(BundleLoader loader)
    {
        if (!_autoUnloadBundleWhenUnused) return;
        TryDestroyReleasableBundles();
    }

    private void TryDestroyReleasableBundles()
    {
        List<BundleHash>? toRemove = null;
        foreach (var kv in _bundleLoaders)
        {
            if (kv.Value.CanDestroy())
            {
                (toRemove ??= new List<BundleHash>()).Add(kv.Key);
                kv.Value.Destroy();
                kv.Value.AbortOperation();
            }
        }
        if (toRemove != null)
            foreach (var key in toRemove) _bundleLoaders.Remove(key);
    }

    internal bool IsBundleLoaded(int bundleListIndex)
    {
        // Used by BundleLoader.CanDestroy to check referrer liveness.
        if (bundleListIndex < 0 || bundleListIndex >= _manifest.BundleList.Count) return false;
        var bundle = _manifest.BundleList[bundleListIndex];
        return _bundleLoaders.TryGetValue(bundle.BundleGuid, out var loader) && loader.IsBundleLoaded;
    }

    internal bool TryBeginBundleLoad(bool synchronous)
    {
        lock (PoolGate)
        {
            if (!synchronous && _bundleLoadingCount >= _maxBundleLoadConcurrency) return false;
            _bundleLoadingCount++;
            return true;
        }
    }

    internal void DecrementBundleLoadingCounter()
    {
        lock (PoolGate)
            if (_bundleLoadingCount > 0) _bundleLoadingCount--;
    }

    /// <summary>Lookup the bundle info by manifest index (used by providers to find the asset's own
    /// bundle among its dependency closure).</summary>
    internal BundleInfo GetBundleInfo(int bundleId)
    {
        if (bundleId < 0 || bundleId >= _manifest.BundleList.Count)
            throw new ArgumentOutOfRangeException(nameof(bundleId));
        return _manifest.BundleList[bundleId];
    }

    // ---- Resolution ----

    internal System.Threading.Tasks.Task<Echo.EchoObject?> ReadSceneAsync(Guid guid)
    {
        var info = ResolveByGuid(guid, typeof(SceneDataProvider));
        lock (PoolGate)
        {
            ObjectDisposedException.ThrowIf(_onRetired != null, this);
            string key = BuildProviderKey(info);
            if (_providers.TryGetValue(key, out var existing))
                return ((SceneDataProvider)existing).ReadAsync();
            var provider = new SceneDataProvider(this, key, info);
            _providers.Add(key, provider);
            var read = provider.ReadAsync();
            AsyncOperationSystem.StartOperation(provider);
            return read;
        }
    }

    private AssetLoadInfo ResolveByGuid(Guid guid, Type type)
    {
        if (!_manifest.TryGetAssetByGuid(guid, out var asset))
            throw new KeyNotFoundException($"Asset GUID not found in package '{_manifest.PackageName}': {guid}");
        return new AssetLoadInfo { Asset = asset, AssetType = type, Address = guid.ToString() };
    }

    private AssetLoadInfo Resolve(string location, Type type)
    {
        if (!_manifest.TryGetAssetByAddress(location, out var asset))
            throw new KeyNotFoundException($"Asset not found in package '{_manifest.PackageName}': {location}");
        return new AssetLoadInfo { Asset = asset, AssetType = type, Address = location };
    }
}
