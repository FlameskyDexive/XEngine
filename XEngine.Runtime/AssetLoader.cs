// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace XEngine.Runtime;

/// <summary>
/// Deserializes assets off the main/render thread on desktop,
/// so a scene can appear immediately while its meshes/textures stream in.
///
/// <para>On WASM and mobile players with background loading disabled, requests stay in the
/// same queues and <see cref="Tick"/> drains them with a per-frame time budget.</para>
///
/// <para>One shared set de-duplicates blocking, awaited and speculative loads. On backends
/// that support concurrent reads, a second worker handles new awaited requests so a long
/// texture decode cannot block a newly requested clip or a small data file.</para>
///
/// <para>The actual deserialize runs via <see cref="AssetDatabase.Get"/>. GPU resources created
/// during load are safe because <c>Graphics.Submit</c> is thread-safe and the render thread drains
/// continuously on desktop.</para>
/// </summary>
public static class AssetLoader
{
    internal const int DefaultFrameBudgetMilliseconds = 4;
    private static readonly Profiling.ProfilerMarker s_blockingLoad = new("Blocking asset load");

    private static readonly object _lock = new();
    private static readonly Queue<Guid> _high = new();
    private static readonly Queue<Guid> _awaited = new();
    private static readonly LinkedList<Guid> _normal = new();
    private static readonly Queue<(AssetBackendBase Backend, Guid Id)> _dependencies = new();
    private static readonly HashSet<Guid> _prefetched = new();

    internal static void Prefetch(Guid id)
    {
        if (!AssetLoadingConfig.AsyncEnabled || !AssetLoadingConfig.PreloadDependencies ||
            AssetDatabase.Current is not { } backend) return;
        // Only redirect the speculative texture request from the sprite being streamed.
        // Its AssetRef still resolves the original on demand, e.g. for a tiled renderer.
        if (IsStreaming) id = Resources.SpriteAtlas.ResolvePrefetch(_streamingAsset, id);
        if (backend.GetCached(id) != null) return;
        lock (_lock)
        {
            if (_dependencies.Count < 4096 && !_queued.Contains(id) && _prefetched.Add(id))
                _dependencies.Enqueue((backend, id));
        }
    }

    private static void AdmitDependencies()
    {
        int limit = AssetLoadingConfig.DependencyRequestsPerFrame;
        for (int i = 0; i < limit; i++)
        {
            (AssetBackendBase Backend, Guid Id) next;
            lock (_lock)
            {
                if (_normal.Count >= limit || !_dependencies.TryDequeue(out next)) break;
                _prefetched.Remove(next.Id);
            }
            if (AssetLoadingConfig.AsyncEnabled && AssetLoadingConfig.PreloadDependencies &&
                AssetDatabase.Current == next.Backend) Request(next.Id);
        }
    }

    // Ids currently queued or in-flight (dedup so an asset is only loaded once at a time).
    private static readonly HashSet<Guid> _queued = new();

#if !XENGINE_WEB
    // Completion events for callers blocked in LoadBlocking, keyed by asset id.
    private static readonly Dictionary<Guid, ManualResetEventSlim> _waiters = new();

    // Counts pending items so the loop sleeps when idle instead of spinning.
    private static readonly SemaphoreSlim _signal = new(0);

    private static readonly object _startLock = new();
    private static Thread? _thread;
    private static Thread? _demandThread;
    private static readonly Queue<Guid> _demand = new();
    private static readonly SemaphoreSlim _demandSignal = new(0);
    private static volatile bool _running;

    // True only on the loader thread itself. Lets LoadBlocking detect a re-entrant blocking
    // load (e.g. a deserialize that calls EnsureLoaded on a dependency) and load it inline
    // instead of enqueueing and waiting on the single loader thread which would deadlock.
    [ThreadStatic] private static bool _isLoaderThread;
#endif

    [ThreadStatic] private static Guid _streamingAsset;
    internal static bool IsStreaming => _streamingAsset != Guid.Empty;

#if XENGINE_WEB
    internal static bool UsesBackgroundThread => false;
#else
    private static volatile bool _useBackgroundThread = true;
    internal static bool UsesBackgroundThread => _useBackgroundThread;

    // Startup setting only. Changing consumers mid-load could strand worker permits
    // or leave a queued blocking request without a thread to wake it.
    internal static void ConfigureBackgroundLoading(bool enabled)
    {
        lock (_lock)
        {
            if (_useBackgroundThread == enabled) return;
            if (_running || _queued.Count != 0)
                throw new InvalidOperationException("Configure asset threads before loading assets.");
            _useBackgroundThread = enabled;
        }
    }
#endif

    internal static bool IsPending(Guid id)
    {
        lock (_lock) return _queued.Contains(id);
    }

    /// <summary>Queue a non-blocking load. No-op if already cached/queued/in-flight.</summary>
    public static void Request(Guid id) => Request(id, awaited: false);

    // Explicitly awaited assets must drain before speculative dependencies. They still
    // stream (including deferred GPU uploads), unlike requests from LoadBlocking.
    internal static void Request(Guid id, bool awaited)
    {
        if (id == Guid.Empty) return;
        if (AssetDatabase.GetCached(id) != null) return;
        bool parallel = UsesBackgroundThread && awaited && AssetDatabase.Current?.CanStreamConcurrently == true;
        if (!TryEnqueue(id, awaited, parallel)) return;
#if !XENGINE_WEB
        if (!UsesBackgroundThread) return;
        EnsureStarted(parallel);
        (parallel ? _demandSignal : _signal).Release();
#endif
    }

    /// <summary>
    /// Load <paramref name="id"/> with priority and block until it finishes, returning the
    /// instance (or null if it couldn't be loaded). Used by <see cref="AssetRef{T}.EnsureLoaded"/>.
    /// On WASM this loads inline on the calling (rAF) thread — a <c>Wait</c> would freeze the frame.
    /// </summary>
    public static EngineObject? LoadBlocking(Guid id)
    {
        using var timing = s_blockingLoad.OnGameThread();
        var asset = ResolveBlocking(id);
        if (asset is Resources.Texture2D texture) texture.CompleteUpload();
        return asset;
    }

    private static EngineObject? ResolveBlocking(Guid id)
    {
        if (id == Guid.Empty) return null;

        var cached = AssetDatabase.GetCached(id);
        if (cached != null) return cached;

#if XENGINE_WEB
        return LoadNow(id);
#else
        if (!UsesBackgroundThread) return LoadNow(id);
        // Re-entrant from the loader thread (a deserialize asked to block on a dependency):
        // load inline on this thread. Enqueueing would wait on the only thread that drains.
        if (_isLoaderThread)
            return AssetDatabase.Get(id);

        // Resolve nested dependencies inline so the backend can detect cycles even
        // when the loader thread is already waiting for this asset.
        if (AssetBackendBase.IsResolvingAsset)
            return AssetDatabase.Get(id);

        EnsureStarted();

        ManualResetEventSlim ev;
        lock (_lock)
        {
            if (!_waiters.TryGetValue(id, out ev!))
            {
                ev = new ManualResetEventSlim(false);
                _waiters[id] = ev;
            }
            if (_queued.Add(id))
            {
                _high.Enqueue(id);
                // One semaphore permit per newly queued id, matching the drain loop's Wait().
                _signal.Release();
            }
            // else: an entry for this id is already queued with its own permit and _waiters[id]
            // is already registered (possibly by this call above). The loader sets that event
            // when the load finishes, so every waiter shares it. Enqueueing an extra copy here
            // would be permit-less: if its permit was already consumed it becomes a stale entry
            // that TryDequeue discards without ever waking the waiters — a permanent hang.
        }

        ev.Wait();
        return AssetDatabase.GetCached(id);
#endif
    }

    /// <summary>
    /// Admit a bounded set of dependencies. Without workers, drain queued loads
    /// here until the millisecond budget is exhausted.
    /// </summary>
    public static void Tick(int budgetMilliseconds = DefaultFrameBudgetMilliseconds)
    {
        AdmitDependencies();
        if (!UsesBackgroundThread) Drain(budgetMilliseconds);
    }

#if !XENGINE_WEB
    private static void EnsureStarted(bool parallel = false)
    {
        if (_running && (parallel ? _demandThread : _thread) != null) return;
        lock (_startLock)
        {
            ref Thread? worker = ref (parallel ? ref _demandThread : ref _thread);
            if (worker != null) return;
            _running = true;
            worker = new Thread(() => Loop(parallel))
            {
                IsBackground = true,
                Name = parallel ? "XEngine Awaited Assets" : "XEngine Asset Loader",
            };
            worker.Start();
        }
    }

    private static void Loop(bool parallel)
    {
        _isLoaderThread = true;
        var signal = parallel ? _demandSignal : _signal;
        while (_running)
        {
            signal.Wait();
            if (!_running) break;
            if (parallel)
            {
                Guid id;
                lock (_lock)
                    if (!_demand.TryDequeue(out id)) continue;
                LoadNow(id, stream: true);
            }
            else if (TryDequeue(out Guid next, out bool stream))
                LoadNow(next, stream);
        }
    }
#endif

    private static void Drain(int budgetMilliseconds)
    {
        int budget = Math.Max(0, budgetMilliseconds);
        long start = Stopwatch.GetTimestamp();
        long budgetTicks = budget <= 0 ? 0 : budget * Stopwatch.Frequency / 1000L;
        while (TryDequeue(out Guid id, out bool stream))
        {
            LoadNow(id, stream);
            if (budgetTicks == 0 || Stopwatch.GetTimestamp() - start >= budgetTicks)
                break;
        }
    }

    private static bool TryEnqueue(Guid id, bool awaited, bool parallel)
    {
        lock (_lock)
        {
            if (!_queued.Add(id))
            {
                // Move the existing work item, preserving its single semaphore permit.
                // Already in-flight requests stay owned by the worker.
                if (awaited && _normal.Find(id) is { } node)
                {
                    _normal.Remove(node);
                    _awaited.Enqueue(id);
                }
                return false;
            }
#if !XENGINE_WEB
            if (parallel) _demand.Enqueue(id);
            else
#endif
            if (awaited) _awaited.Enqueue(id);
            else _normal.AddLast(id);
            return true;
        }
    }

    private static bool TryDequeue(out Guid id, out bool stream)
    {
        lock (_lock)
        {
            while (true)
            {
                stream = _high.Count == 0;
                if (!stream)
                    id = _high.Dequeue();
                else if (_awaited.Count > 0)
                    id = _awaited.Dequeue();
                else if (_normal.First is { } first)
                {
                    id = first.Value;
                    _normal.RemoveFirst();
                }
                else
                {
                    id = Guid.Empty;
                    return false;
                }

                // LoadBlocking / a previous drain may have completed this id already.
                if (_queued.Contains(id))
                    return true;

#if !XENGINE_WEB
                // Stale duplicate entry: the load finished through another path. Wake any waiters
                // registered on this id so they re-check the cache instead of waiting forever on
                // an event this discarded entry would otherwise never set.
                if (_waiters.Remove(id, out ManualResetEventSlim? stale))
                    stale.Set();
#endif
            }
        }
    }

    private static EngineObject? LoadNow(Guid id, bool stream = false)
    {
        EngineObject? result = null;
        Guid previous = _streamingAsset;
        _streamingAsset = stream ? id : default;
        try { result = AssetDatabase.Get(id); }
        catch (Exception ex) { Debug.LogError($"[AssetLoader] Failed to load asset {id}: {ex}"); }
        finally { _streamingAsset = previous; }

        lock (_lock)
        {
            _queued.Remove(id);
#if !XENGINE_WEB
            if (_waiters.TryGetValue(id, out ManualResetEventSlim? ev))
            {
                _waiters.Remove(id);
                ev.Set();
            }
#endif
        }
        return result;
    }

    /// <summary>Stop the loader thread (desktop) and release any blocked callers. Called at shutdown.</summary>
    public static void Stop()
    {
        Resources.SceneLoadOperation.CancelPending();
        AsyncInstantiateOperation.CancelAll();
#if !XENGINE_WEB
        if (_running)
        {
            _running = false;
            if (_thread != null) _signal.Release();
            if (_demandThread != null) _demandSignal.Release();
            _thread?.Join(2000);
            _demandThread?.Join(2000);
            _thread = _demandThread = null;
        }
#endif

        Resources.TextureUpload.Clear();
        Resources.ShaderWarmup.Clear();
        lock (_lock)
        {
            _high.Clear();
            _awaited.Clear();
            _normal.Clear();
            _dependencies.Clear();
            _prefetched.Clear();
            _queued.Clear();
#if !XENGINE_WEB
            _demand.Clear();
            foreach (var ev in _waiters.Values) ev.Set();
            _waiters.Clear();
#endif
        }
    }
}
