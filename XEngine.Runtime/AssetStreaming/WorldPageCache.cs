// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using XEngine.Runtime.Rendering;

namespace XEngine.Runtime.AssetStreaming;

public enum WorldPageKind : byte { Geometry, Texture }

public readonly record struct WorldPageStats(
    int Queued, int Reading, int ResidentPages, long GeometryBytes, long TextureBytes, long StagingBytes,
    long CompletedReads, long TransferredBytes, long Evictions, long Failures, long UploadedThisFrame);

/// <summary>
/// Camera-owned demand queue and LRU. Only the render thread mutates the cache. IO jobs
/// publish a complete immutable page or an error, never partially initialized contents.
/// Call BeginFrame once before submitting the next view's requests.
/// </summary>
public sealed class WorldPageCache : IDisposable
{
    private const int MaxQueued = 4096;
    private const int RetryFrames = 120;
    private const int IdleFrames = 300;
    private readonly record struct Key(WorldPageKind Kind, WorldPageInfo Page);
    private readonly record struct Result(byte[]? Bytes, string? Error);

    private sealed class Entry
    {
        public Key Key;
        public WorldPageArchive? Archive;
        public int Index;
        public int Priority;
        public long LastRequest;
        public long RetryAt;
        public Task<Result>? Loading;
        public byte[]? Data;
        public LinkedListNode<Entry>? Node;
        public int Scratch => Key.Page.Compressed ? Key.Page.DecodedBytes + Key.Page.StoredBytes : Key.Page.StoredBytes;
    }

    private readonly Dictionary<Key, Entry> _entries = new();
    private readonly List<Entry> _pending = new();
    private readonly List<Entry> _reading = new();
    private readonly List<Entry> _failed = new();
    private readonly LinkedList<Entry>[] _lru = [new(), new()];
    private readonly long[] _resident = new long[2];
    private readonly CancellationTokenSource _stop = new();
    private WorldRenderBudget _limits;
    private long _clock, _scratch, _reads, _bytes, _evictions, _failures, _uploaded;
    private bool _disposed;

    public long Frame => _clock;
    public int RemainingUploadBytes => (int)Math.Max(0L, _limits.UploadBytesPerFrame - _uploaded);
    public long Revision { get; private set; }
    public string? LastError { get; private set; }
    public WorldPageStats Stats => new(_pending.Count, _reading.Count, _lru[0].Count + _lru[1].Count,
        _resident[0], _resident[1], _scratch, _reads, _bytes, _evictions, _failures, _uploaded);

    public WorldPageCache(in WorldRenderBudget limits) => _limits = limits;

    /// <summary>Returns false immediately on a miss. Priorities are compared across page kinds.
    /// A hit pins the data through this view. Duplicate requests share the read and storage.</summary>
    public bool TryGet(WorldPageArchive archive, int index, WorldPageKind kind,
        out ReadOnlyMemory<byte> data, int priority = 0)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if ((uint)kind > 1) throw new ArgumentOutOfRangeException(nameof(kind));
        var key = new Key(kind, archive[index]);
        data = default;
        if (_entries.TryGetValue(key, out var entry))
        {
            if (entry.RetryAt > _clock) return false;
            bool first = entry.LastRequest != _clock;
            entry.LastRequest = _clock;
            entry.Priority = first ? priority : Math.Max(priority, entry.Priority);
            if (entry.Data == null) return false;
            if (first)
            {
                var queue = _lru[(int)kind];
                queue.Remove(entry.Node!);
                queue.AddLast(entry.Node!);
            }
            data = entry.Data;
            return true;
        }
        if (_pending.Count >= MaxQueued) return false;
        entry = new Entry { Key = key, Archive = archive, Index = index, Priority = priority, LastRequest = _clock };
        _entries.Add(key, entry);
        _pending.Add(entry);
        return false;
    }

    /// <summary>Reserve per-view GPU upload bandwidth. Call before publishing a newly
    /// mapped tile. A page larger than one frame's quota must be submitted in strips.</summary>
    public bool TryReserveUpload(int bytes)
    {
        if (bytes < 0 || bytes > _limits.UploadBytesPerFrame - _uploaded) return false;
        _uploaded += bytes;
        return true;
    }

    public void BeginFrame(in WorldRenderBudget limits)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _limits = limits;
        _clock++;
        _uploaded = 0;
        for (int i = _failed.Count - 1; i >= 0; i--)
        {
            if (_failed[i].RetryAt > _clock) continue;
            _entries.Remove(_failed[i].Key);
            RemoveAtSwap(_failed, i);
            Revision++;
        }

        Trim(0, limits.GeometryCacheBytes);
        Trim(1, limits.TextureBytes);
        long admitted = 0;
        for (int i = _reading.Count - 1; i >= 0; i--)
        {
            Entry entry = _reading[i];
            if (!entry.Loading!.IsCompleted) continue;
            if (admitted > 0 && admitted + entry.Key.Page.DecodedBytes > limits.UploadBytesPerFrame) continue;
            RemoveAtSwap(_reading, i);
            _scratch -= entry.Scratch;
            var result = entry.Loading.GetAwaiter().GetResult();
            entry.Loading = null;
            if (result.Bytes == null)
            {
                Fail(entry, result.Error!);
                continue;
            }
            _reads++;
            _bytes += entry.Key.Page.StoredBytes;
            int kind = (int)entry.Key.Kind;
            long capacity = kind == 0 ? limits.GeometryCacheBytes : limits.TextureBytes;
            int size = result.Bytes.Length;
            // Do not let a completed prefetch from a previous shot evict visible pages.
            if (size > capacity || !Trim(kind, capacity - size))
            {
                _entries.Remove(entry.Key);
                continue;
            }

            entry.Archive = null;
            // Append in order even when transfers finish out of order. The first
            // traversal after publication gets a chance to consume the page.
            entry.LastRequest = _clock - 1;
            entry.Data = result.Bytes;
            _resident[kind] += size;
            entry.Node = _lru[kind].AddLast(entry);
            admitted += size;
            Revision++;
        }

        if (_pending.Count == 0) return;
        for (int i = _pending.Count - 1; i >= 0; i--)
        {
            Entry e = _pending[i];
            if (_clock - e.LastRequest <= 2) continue;
            _entries.Remove(e.Key);
            RemoveAtSwap(_pending, i);
        }
        while (_pending.Count > 0 && _reading.Count < limits.ConcurrentReads)
        {
            int best = -1;
            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                var e = _pending[i];
                long capacity = e.Key.Kind == WorldPageKind.Geometry ? limits.GeometryCacheBytes : limits.TextureBytes;
                if (e.Scratch > limits.StagingBytes || e.Key.Page.DecodedBytes > capacity)
                {
                    RemoveAtSwap(_pending, i);
                    if (best == _pending.Count) best = i;
                    Fail(e, "Page exceeds the current device budget");
                    continue;
                }
                if (_scratch + e.Scratch > limits.StagingBytes) continue;
                int kind = (int)e.Key.Kind;
                // Back-pressure when every page in a full pool is still in view.
                // Fetching the same unplaceable detail every frame would waste bandwidth.
                if (_resident[kind] + e.Key.Page.DecodedBytes > capacity &&
                    _lru[kind].First is { } oldest && oldest.Value.LastRequest >= _clock - 1) continue;
                if (best < 0 || e.Priority >= _pending[best].Priority) best = i;
            }
            if (best < 0) break;
            var entry = _pending[best];
            RemoveAtSwap(_pending, best);
            _scratch += entry.Scratch;
            entry.Loading = Load(entry.Archive!, entry.Index, _stop.Token);
            _reading.Add(entry);
        }
    }

    private static async Task<Result> Load(WorldPageArchive archive, int index, CancellationToken stop)
    {
        try { return new(await archive.ReadAsync(index, stop).ConfigureAwait(false), null); }
        catch (Exception ex) { return new(null, ex.Message); }
    }

    private void Fail(Entry entry, string message)
    {
        _failures++;
        LastError = $"{entry.Key.Page.Path}: {message}";
        entry.RetryAt = _clock + RetryFrames;
        entry.Archive = null;
        _failed.Add(entry);
        Revision++;
    }

    private bool Trim(int kind, long capacity)
    {
        var queue = _lru[kind];
        while (queue.First != null && (_resident[kind] > capacity ||
            _clock - queue.First.Value.LastRequest > IdleFrames))
        {
            Entry victim = queue.First.Value;
            if (victim.LastRequest >= _clock - 1) return false;
            queue.RemoveFirst();
            _entries.Remove(victim.Key);
            _resident[kind] -= victim.Key.Page.DecodedBytes;
            _evictions++;
            Revision++;
        }
        return _resident[kind] <= capacity;
    }

    private static void RemoveAtSwap(List<Entry> list, int index)
    {
        list[index] = list[^1];
        list.RemoveAt(list.Count - 1);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stop.Cancel();
        _stop.Dispose();
        _entries.Clear();
        _reading.Clear();
        _pending.Clear();
        _failed.Clear();
        _lru[0].Clear();
        _lru[1].Clear();
        _scratch = _resident[0] = _resident[1] = 0;
    }
}