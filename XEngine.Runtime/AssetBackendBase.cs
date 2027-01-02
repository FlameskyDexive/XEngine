// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using XEngine.Echo;
using XEngine.Runtime.Resources;
using XEngine.Runtime.SceneManagement;

namespace XEngine.Runtime;

/// <summary>
/// Base class for asset storage backends (editor project vs. built player). Owns the shared
/// loaded-asset cache and idle-timeout eviction model - subclasses only implement how an asset is
/// actually loaded from its source (disk cache, pak, import, ...) via <see cref="LoadFresh"/>.
/// </summary>
public abstract partial class AssetBackendBase
{
    /// <summary>Read an independent scene graph without constructing live engine objects on a worker.</summary>
    protected internal virtual Task<EchoObject?> ReadSceneAsync(Guid sceneGuid) =>
        throw new NotSupportedException($"{GetType().Name} does not support asynchronous scene loading.");

    /// <summary>Synchronously deserializes a fresh, uncached <see cref="Scene"/> instance by GUID.</summary>
    protected internal virtual Scene? LoadSceneSync(Guid sceneGuid)
    {
        EchoObject? echo = ReadSceneAsync(sceneGuid).GetAwaiter().GetResult();
        if (echo == null) return null;
        Scene? scene = Serializer.Deserialize<Scene>(echo);
        if (scene != null && sceneGuid != Guid.Empty)
            scene.AssetID = sceneGuid;
        return scene;
    }

    /// <summary>Number of enabled scenes registered in Build Settings for this backend.</summary>
    public virtual int SceneCountInBuildSettings => 0;

    /// <summary>Resolves an enabled Build Settings scene by zero-based build index.</summary>
    public virtual bool TryResolveSceneByBuildIndex(int buildIndex, out BuildSceneEntry entry)
    {
        entry = default;
        return false;
    }

    /// <summary>Resolves a scene by short name (without extension) or project-relative path.</summary>
    public virtual bool TryResolveSceneByNameOrPath(string nameOrPath, out BuildSceneEntry entry)
    {
        entry = default;
        return false;
    }

    /// <summary>Resolves scene metadata (build index, path, name) for a scene GUID.</summary>
    public virtual bool TryResolveSceneByGuid(Guid sceneGuid, out BuildSceneEntry entry)
    {
        entry = default;
        return false;
    }

    /// <summary>Run a scene reader off-thread on platforms with worker threads.</summary>
    protected internal static Task<EchoObject?> RunSceneReader(Func<EchoObject?> read) =>
        AssetLoader.UsesBackgroundThread ? Task.Run(read) : Task.FromResult(read());

    // Explicit main-thread publication only; cache loads/idle eviction are not source changes.
    // Graph owners subscribe for their graph's lifetime, including scene-less previews.
    internal event Action<IReadOnlyDictionary<Guid, EngineObject?>>? AssetsPublished;

    protected void NotifyAssetsPublished(IReadOnlyDictionary<Guid, EngineObject?> changes)
    {
        if (AssetsPublished == null || changes.Count == 0) return;
        foreach (Action<IReadOnlyDictionary<Guid, EngineObject?>> listener in AssetsPublished.GetInvocationList())
        {
            try { listener(changes); }
            catch (Exception ex) { Debug.LogError($"Asset publication listener failed: {ex}"); }
        }
    }

    protected void NotifyAssetRemoved(Guid guid)
    {
        if (AssetsPublished != null)
            NotifyAssetsPublished(new Dictionary<Guid, EngineObject?> { [guid] = null });
    }

    public static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan IdleSweepInterval = TimeSpan.FromSeconds(5);

    #region Loaded Asset Cache

    // Strongly held: an asset stays loaded until explicitly disposed or idle-swept. Always go
    // through TryGetLoaded/SetLoaded rather than touching this directly.
    protected readonly ConcurrentDictionary<Guid, EngineObject> _loadedAssets = new();

    // A diagnostic peek must not keep unused pages alive.
    internal bool IsResident(Guid guid) => _loadedAssets.TryGetValue(guid, out var obj) && !obj.IsDisposed;

    protected bool TryGetLoaded(Guid guid, out EngineObject obj)
    {
        if (_loadedAssets.TryGetValue(guid, out var found) && found != null && !found.IsDisposed)
        {
            obj = found;
            AssetDatabase.Touch(guid);
            return true;
        }
        obj = null!;
        return false;
    }

    protected void SetLoaded(Guid guid, EngineObject obj)
    {
        obj.CachedPayloadBytes = AssetMemory.EstimateBytes(obj);
        _loadedAssets[guid] = obj;
        AssetDatabase.Touch(guid);
        _reloadCounts.AddOrUpdate(guid, 1, (_, count) => count + 1);

        // Single chokepoint for ScriptableObject lifecycle: every backend (editor/player/built-in)
        // and every sub-asset load funnels through here, so OnEnable fires exactly once when an
        // instance first becomes resident. OnDisable fires later from ScriptableObject.OnDispose,
        // which both explicit Dispose() and the idle sweep below route through.
        if (obj is ScriptableObject scriptableObject)
            scriptableObject.NotifyEnabled();
    }

    /// <summary>Get an already-loaded asset from memory without triggering a load. Null if not loaded.</summary>
    public EngineObject? GetLoadedAsset(Guid guid) => TryGetLoaded(guid, out var obj) ? obj : null;

    // Counts fresh loads (cache misses) per GUID for this session - a GUID reloading repeatedly
    // usually means something is reading it without keeping it in use between reads (see
    // EngineObject.EnsureNotDisposed). Diagnostic-only, for the Asset Database panel.
    private readonly ConcurrentDictionary<Guid, int> _reloadCounts = new();

    /// <summary>Number of times this GUID has been freshly loaded (not counting cache hits) since the backend started.</summary>
    public int GetReloadCount(Guid guid) => _reloadCounts.GetValueOrDefault(guid);

    /// <summary>Snapshot of every currently-resident GUID and its loaded instance, for diagnostics.
    /// Not a live view, and reading it doesn't itself count as activity.</summary>
    public IEnumerable<(Guid Guid, EngineObject Asset)> GetLoadedAssets()
    {
        foreach (var kv in _loadedAssets)
            if (kv.Value != null && !kv.Value.IsDisposed)
                yield return (kv.Key, kv.Value);
    }

    #endregion

    #region Idle Sweep

    private long _lastIdleSweepTicks;

    /// <summary>UTC time the idle sweep last actually ran (not merely checked its gate). Diagnostic-only.</summary>
    public DateTime LastSweepUtc => new(Interlocked.Read(ref _lastIdleSweepTicks), DateTimeKind.Utc);

    private void MaybeSweepIdle()
    {
        var now = DateTime.UtcNow;
        long last = Interlocked.Read(ref _lastIdleSweepTicks);
        if (now.Ticks - last < IdleSweepInterval.Ticks) return;
        if (Interlocked.CompareExchange(ref _lastIdleSweepTicks, now.Ticks, last) != last) return;

        foreach (var kv in _loadedAssets)
        {
            Guid guid = kv.Key;
            if (AssetDatabase.IsLocked(guid)) continue;
            if (!AssetDatabase.IsIdle(guid, IdleTimeout)) continue;

            TryEvict(guid, kv.Value, IdleTimeout);
        }
    }

    /// <summary>Run an idle sweep immediately, bypassing <see cref="IdleSweepInterval"/>'s gate - used
    /// by manual "Sweep Now" actions, and by tests via <see cref="AssetDatabase.ForceIdle"/>.</summary>
    public void ForceIdleSweep()
    {
        Interlocked.Exchange(ref _lastIdleSweepTicks, 0);
        MaybeSweepIdle();
    }

    /// <summary>Give the idle sweep a chance to run. Cheap to call every frame - the gate above means
    /// the actual scan only happens once per <see cref="IdleSweepInterval"/>.</summary>
    public void TickIdleSweep() => MaybeSweepIdle();

    #endregion

    #region Resolution

    // Per-thread re-entrancy guard that breaks dependency cycles during deserialization.
    [ThreadStatic] private static HashSet<Guid>? _loadingStack;
    protected readonly object _loadLock = new();
    // Editor imports can update several assets together. Only backends whose sources
    // support independent reads should opt in to concurrent deserialization.
    protected virtual bool SupportsConcurrentLoads => false;
    internal bool CanStreamConcurrently => SupportsConcurrentLoads;

    // Protected by _loadLock. Entries exist only while loading or waiting.
    private readonly Dictionary<Guid, int> _loadOwners = new();
    private readonly Dictionary<int, Guid> _waitingFor = new();

    internal static bool IsResolvingAsset => _loadingStack is { Count: > 0 };

    /// <summary>
    /// Retrieves an <see cref="EngineObject"/> by its asset ID. May block while the asset is
    /// deserialized (and, in the editor, imported on demand). Called on the <see cref="AssetLoader"/>
    /// background thread for async loads, and directly on the calling thread otherwise.
    /// </summary>
    public EngineObject? Get(Guid assetId)
    {
        if (assetId == Guid.Empty) return null;
        if (TryGetLoaded(assetId, out var loaded))
            return loaded;

        var stack = _loadingStack ??= new HashSet<Guid>();
        if (!stack.Add(assetId))
            return null; // already loading higher up the call stack

        try
        {
            if (SupportsConcurrentLoads) return LoadConcurrent(assetId);
            lock (_loadLock)
                return TryGetLoaded(assetId, out loaded) ? loaded : LoadFresh(assetId);
        }
        finally
        {
            stack.Remove(assetId);
        }
    }

    private EngineObject? LoadConcurrent(Guid assetId)
    {
        int thread = Environment.CurrentManagedThreadId;
        lock (_loadLock)
        {
            while (_loadOwners.TryGetValue(assetId, out int owner))
            {
                // A dependency may already be loading on another thread. Break a
                // cross-thread cycle just as Get does for a same-thread back edge.
                while (true)
                {
                    if (owner == thread) return null;
                    if (!_waitingFor.TryGetValue(owner, out var next) ||
                        !_loadOwners.TryGetValue(next, out owner)) break;
                }
                _waitingFor.Add(thread, assetId);
                try { Monitor.Wait(_loadLock); }
                finally { _waitingFor.Remove(thread); }
            }
            if (TryGetLoaded(assetId, out var loaded)) return loaded;
            _loadOwners.Add(assetId, thread);
        }

        try { return LoadFresh(assetId); }
        finally
        {
            lock (_loadLock)
            {
                _loadOwners.Remove(assetId);
                if (_waitingFor.Count != 0) Monitor.PulseAll(_loadLock);
            }
        }
    }

    /// <summary>Non-blocking cache peek: the already-loaded instance, or null. Never deserializes,
    /// imports, or blocks. Safe from any thread.</summary>
    public EngineObject? GetCached(Guid assetId)
    {
        if (assetId == Guid.Empty) return null;
        return TryGetLoaded(assetId, out var c) ? c : null;
    }

    /// <summary>
    /// Resolves an asset's current source file when the backend owns editable source
    /// assets. Player backends use packaged payloads instead and return false.
    /// </summary>
    public virtual bool TryGetSourcePath(Guid assetId, out string path)
    {
        path = string.Empty;
        return false;
    }

    /// <summary>Load after a cache miss and call <see cref="SetLoaded"/> on success.
    /// Serialized per backend by default, or per GUID with <see cref="SupportsConcurrentLoads"/>.</summary>
    protected abstract EngineObject? LoadFresh(Guid assetId);

    #endregion
}
