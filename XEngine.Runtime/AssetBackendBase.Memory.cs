// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Threading;
using XEngine.Runtime.Resources;

namespace XEngine.Runtime;

public abstract partial class AssetBackendBase
{
    private static readonly TimeSpan RecentUse = TimeSpan.FromSeconds(2);
    private readonly PriorityQueue<Guid, long> _cold = new();
    private readonly HashSet<EngineObject> _seen = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<EngineObject> _aliases = new(ReferenceEqualityComparer.Instance);
    private long _nextScan;
    private long _lastLimit;
    private long _trimTarget;

    /// <summary>Estimated live payload bytes at the last scan, less pressure evictions.</summary>
    public long EstimatedCacheBytes { get; private set; }
    /// <summary>Number of assets evicted under memory pressure this session.</summary>
    public long BudgetEvictions { get; private set; }

    internal void TickCacheBudget()
    {
        long limit = AssetLoadingConfig.CacheBudgetBytes;
        if (limit <= 0) return;
        if (limit != _lastLimit || Environment.TickCount64 >= _nextScan) TrimCache();
        else if (_trimTarget > 0 && EstimatedCacheBytes > _trimTarget) ReleaseColdAssets();
    }

    /// <summary>Refresh cache accounting and run one bounded eviction step on the game thread.</summary>
    public void TrimCache()
    {
        _nextScan = Environment.TickCount64 + 1000;
        _cold.Clear();
        _aliases.Clear();
        long total = 0;
        foreach (var pair in _loadedAssets)
        {
            var asset = pair.Value;
            if (asset.IsDisposed || asset.CachedPayloadBytes <= 0) continue;
            if (_seen.Add(asset)) total += asset.CachedPayloadBytes;
            else _aliases.Add(asset);
        }
        _seen.Clear();
        EstimatedCacheBytes = total;
        long limit = _lastLimit = AssetLoadingConfig.CacheBudgetBytes;
        _trimTarget = 0;
        if (limit > 0 && total > limit)
        {
            // Leave some room for new requests instead of churning at the limit.
            _trimTarget = limit - limit / 10;
            foreach (var pair in _loadedAssets)
            {
                if (pair.Value.CachedPayloadBytes <= 0 || _aliases.Contains(pair.Value) ||
                    !AssetDatabase.IsIdle(pair.Key, RecentUse)) continue;
                AssetDatabase.TryGetLastTouched(pair.Key, out var touched);
                _cold.Enqueue(pair.Key, touched.Ticks);
            }
            ReleaseColdAssets();
        }
        _aliases.Clear();
    }

    private void ReleaseColdAssets()
    {
        int left = AssetLoadingConfig.CacheEvictionsPerFrame;
        int checks = Math.Max(16, left);
        while (left > 0 && checks-- > 0 && EstimatedCacheBytes > _trimTarget &&
               _cold.TryDequeue(out var guid, out _))
        {
            if (!_loadedAssets.TryGetValue(guid, out var asset) || !TryEvict(guid, asset, RecentUse)) continue;
            EstimatedCacheBytes = Math.Max(0, EstimatedCacheBytes - asset.CachedPayloadBytes);
            BudgetEvictions++;
            left--;
        }
    }

    private bool TryEvict(Guid id, EngineObject asset, TimeSpan age)
    {
        // Do not stall the game thread behind a deserializer. Recheck activity after selection.
        if (!Monitor.TryEnter(_loadLock)) return false;
        try
        {
            // Keep dependencies resident until in-flight deserializers finish binding them.
            if (_loadOwners.Count != 0 || !CanEvict(id) || asset is Texture { IsDisposed: false, IsReadyForRendering: false } ||
                AssetDatabase.IsLocked(id) || !AssetDatabase.IsIdle(id, age) ||
                !_loadedAssets.TryRemove(new KeyValuePair<Guid, EngineObject>(id, asset))) return false;
            try { OnCacheEvicted(id); }
            catch (Exception ex) { Debug.LogWarning($"Failed to release cached asset {id}: {ex.Message}"); }
            AssetDatabase.Forget(id);
        }
        finally { Monitor.Exit(_loadLock); }
        try
        {
            if (!Graphics.IsHeadless && asset is Texture or Mesh or RenderTexture)
                Graphics.DeferDispose(asset);
            else asset.Dispose();
        }
        catch (Exception ex) { Debug.LogWarning($"Error disposing cached asset {id}: {ex.Message}"); }
        return true;
    }

    /// <summary>Check for additional residency constraints while holding the load lock.</summary>
    protected virtual bool CanEvict(Guid id) => true;

    /// <summary>Release backend-specific residency handles while holding the cache load lock.</summary>
    protected virtual void OnCacheEvicted(Guid id) { }
}
