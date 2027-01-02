// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.RHI;

namespace XEngine.Runtime.Profiling;

/// <summary>
/// Named CPU instrumentation scope for the profiler's hierarchy, timeline, and counter views.
/// Marker names are interned to integer ids at construction (static-init time), and recording
/// a scope captures Stopwatch timestamps + per-thread GC allocation deltas into preallocated
/// lock-free per-thread buffers — the steady-state hot path allocates zero bytes.
/// </summary>
public readonly struct ProfilerMarker
{
    internal readonly int Id;
    internal readonly byte CategoryId;

    public ProfilerMarker(string name)
        : this(ProfilerCategory.Scripts, name)
    {
    }

    public ProfilerMarker(ProfilerCategory category, string name)
    {
        CategoryId = category.Id;
        Id = ProfilerFrames.Intern(name, category.Id);
    }

    public ProfilerCategory Category => new(CategoryId);

    /// <summary>Open a scope closed by disposing the returned struct (<c>using</c>).</summary>
    [HotPath]
    public ProfilerScope Auto() => ProfilerFrames.Begin(Id, CategoryId);

    internal ProfilerScope OnGameThread() =>
        Async.XTaskLoopHelper.IsInitialized && Environment.CurrentManagedThreadId == Async.XTaskLoopHelper.MainThreadId
            ? Auto() : new ProfilerScope(-1, null, 0);
}

/// <summary>Live marker scope; <see cref="Dispose"/> stamps the end time and GC allocation delta.</summary>
public readonly struct ProfilerScope : IDisposable
{
    private readonly int _index; // slot in the thread's buffer; -1 when full or skipped
    private readonly ProfilerFrames.WorkerThreadStream? _workerStream; // null = main thread
    private readonly long _startAllocBytes;

    internal ProfilerScope(int index, ProfilerFrames.WorkerThreadStream? workerStream, long startAllocBytes)
    {
        _index = index;
        _workerStream = workerStream;
        _startAllocBytes = startAllocBytes;
    }

    [HotPath]
    public void Dispose()
    {
        if (_index < 0) return;
        if (_workerStream == null)
            ProfilerFrames.EndMain(_index, _startAllocBytes);
        else
            _workerStream.End(_index, _startAllocBytes);
    }
}

/// <summary>Per-pass resolved GPU command timing captured on the completed frame.</summary>
public readonly record struct ProfilerGpuPassTiming(string Name, float DurationMs, ulong FrameId);

/// <summary>Human-readable thread metadata for multi-thread profiler timelines.</summary>
public readonly record struct ProfilerThreadInfo(int ThreadId, string Name, bool IsMainThread);

/// <summary>Aggregate timing, GC, and category breakdown for the last completed profiler frame.</summary>
public readonly record struct ProfilerFrameSummary(
    long FrameIndex,
    long StartTicks,
    long EndTicks,
    long MainThreadAllocBytes,
    int Gen0Collections,
    int Gen1Collections,
    int Gen2Collections,
    float GpuFrameTimeMs,
    int MainScopeCount,
    int TotalScopeCount,
    int DroppedScopeCount,
    int ThreadCount,
    int GpuPassCount);

/// <summary>
/// Lock-free multi-thread per-frame scope and GPU pass timing storage.
/// The main thread writes into an unsynchronized double buffer flipped once per simulation step
/// (<see cref="BeginFrame"/>); worker threads write into dedicated lock-free per-thread rings
/// drained into the completed frame snapshot without blocking writers or allocating.
/// </summary>
public static class ProfilerFrames
{
    public const int MaxScopesPerFrame = 2048;
    public const int MaxAllThreadsScopesPerFrame = 4096;
    public const int MaxWorkerThreads = 32;
    public const int MaxGpuPassesPerFrame = 64;

    public struct Entry
    {
        public int Id;
        public long StartTicks;
        public long EndTicks;
        public int GcAllocBytes;
        public int ThreadId;
        public byte Depth;
        public byte CategoryId;
    }

    internal sealed class WorkerThreadStream
    {
        public const int RingCapacity = 1024;
        public const int RingMask = RingCapacity - 1;

        public readonly int ThreadId;
        public string Name;
        private readonly Entry[] _ring = new Entry[RingCapacity];
        private long _writeSeq; // monotonically incremented as slots are claimed
        private long _readSeq;  // monotonically incremented by BeginFrame on main thread
        private int _depth;
        private int _dropped;

        public WorkerThreadStream(int threadId, string name)
        {
            ThreadId = threadId;
            Name = name;
        }

        [HotPath]
        public ProfilerScope Begin(int id, byte categoryId)
        {
            long seq = _writeSeq;
            if (seq - Volatile.Read(ref _readSeq) >= RingCapacity)
            {
                Interlocked.Increment(ref _dropped);
                return new ProfilerScope(-1, this, 0);
            }

            int slot = (int)(seq & RingMask);
            long startAlloc = GC.GetAllocatedBytesForCurrentThread();
            ref Entry e = ref _ring[slot];
            e.Id = id;
            e.StartTicks = Stopwatch.GetTimestamp();
            e.EndTicks = 0; // 0 indicates still open
            e.GcAllocBytes = 0;
            e.ThreadId = ThreadId;
            e.Depth = (byte)(_depth > 255 ? 255 : _depth);
            e.CategoryId = categoryId;
            _depth++;
            Volatile.Write(ref _writeSeq, seq + 1);
            return new ProfilerScope(slot, this, startAlloc);
        }

        [HotPath]
        public void End(int slot, long startAlloc)
        {
            if (_depth > 0) _depth--;
            long allocDelta = GC.GetAllocatedBytesForCurrentThread() - startAlloc;
            int clampedAlloc = allocDelta <= 0 ? 0 : (allocDelta > int.MaxValue ? int.MaxValue : (int)allocDelta);
            ref Entry e = ref _ring[slot];
            e.GcAllocBytes = clampedAlloc;
            Volatile.Write(ref e.EndTicks, Stopwatch.GetTimestamp());
        }

        [HotPath]
        public int DrainCompleted(long windowEndTicks, Entry[] destination, int destOffset, int destLimit, ref int droppedOut)
        {
            droppedOut += Interlocked.Exchange(ref _dropped, 0);
            long read = _readSeq;
            long write = Volatile.Read(ref _writeSeq);
            int copied = 0;
            while (read < write)
            {
                int slot = (int)(read & RingMask);
                long endTicks = Volatile.Read(ref _ring[slot].EndTicks);
                if (endTicks == 0)
                    break; // Still executing on worker thread; pick it up on the next frame
                if (endTicks > windowEndTicks)
                    break; // Completed after this frame boundary

                if (destOffset + copied < destLimit)
                    destination[destOffset + copied++] = _ring[slot];
                else
                    droppedOut++;
                read++;
            }
            Volatile.Write(ref _readSeq, read);
            return copied;
        }
    }

    private static readonly List<string> s_names = new(512);
    private static readonly List<byte> s_categories = new(512);
    private static readonly Dictionary<string, int> s_nameToId = new(512, StringComparer.Ordinal);
    private static readonly object s_internLock = new();

    private static readonly Entry[] s_bufferA = new Entry[MaxScopesPerFrame];
    private static readonly Entry[] s_bufferB = new Entry[MaxScopesPerFrame];
    private static Entry[] s_current = s_bufferA;
    private static Entry[] s_completed = s_bufferB;
    private static int s_count;
    private static int s_completedCount;
    private static int s_depth;
    private static int s_mainDropped;
    private static int s_mainThreadId = Environment.CurrentManagedThreadId;
    private static string s_mainThreadName = "Main Thread";

    // Multi-thread worker registry (append-only bounded array; lock taken only when a new thread registers).
    private static readonly object s_workerLock = new();
    private static readonly WorkerThreadStream?[] s_workers = new WorkerThreadStream?[MaxWorkerThreads];
    private static int s_workerCount;
    [ThreadStatic] private static WorkerThreadStream? t_workerStream;

    // Completed frame all-threads snapshot & breakdown (preallocated, zero-alloc in BeginFrame).
    private static readonly Entry[] s_completedAll = new Entry[MaxAllThreadsScopesPerFrame];
    private static int s_completedAllCount;
    private static readonly long[] s_completedCategoryTicks = new long[ProfilerCategory.MaxCategories];
    private static readonly ProfilerGpuPassTiming[] s_completedGpuPasses = new ProfilerGpuPassTiming[MaxGpuPassesPerFrame];
    private static int s_completedGpuPassCount;

    private static long s_frameIndex;
    private static long s_completedFrameIndex = -1;
    private static long s_frameStartTicks = Stopwatch.GetTimestamp();
    private static long s_prevMainAllocBytes = GC.GetAllocatedBytesForCurrentThread();
    private static int s_prevGen0 = GC.CollectionCount(0);
    private static int s_prevGen1 = GC.CollectionCount(1);
    private static int s_prevGen2 = GC.CollectionCount(2);
    private static ProfilerFrameSummary s_completedSummary;

    /// <summary>When true, render pass command buffers opt into hardware GPU pass timestamps.</summary>
    public static bool CaptureGpuPassTimings { get; set; }

    /// <summary>When true, editor-side <c>EditorProfiler.BeginCpuScope</c> calls are also recorded as Editor-category scopes.</summary>
    public static bool CaptureEditorScopes { get; set; } = true;

    /// <summary>Milliseconds per Stopwatch tick, for converting recorded spans.</summary>
    public static readonly double MsPerTick = 1000.0 / Stopwatch.Frequency;

    /// <summary>Nanoseconds per Stopwatch tick.</summary>
    public static readonly double NsPerTick = 1_000_000_000.0 / Stopwatch.Frequency;

    /// <summary>Managed thread id currently treated as the main simulation thread.</summary>
    public static int MainThreadId => Volatile.Read(ref s_mainThreadId);

    /// <summary>Register a human-readable display name for the calling thread in Timeline views.</summary>
    public static void RegisterThread(string name, bool isMainThread = false)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        int tid = Environment.CurrentManagedThreadId;
        if (isMainThread || tid == Volatile.Read(ref s_mainThreadId))
        {
            Volatile.Write(ref s_mainThreadId, tid);
            s_mainThreadName = name;
            return;
        }

        WorkerThreadStream? stream = t_workerStream ?? RegisterWorkerCold(tid, name);
        if (stream != null)
            stream.Name = name;
    }

    public static int Intern(string name) => Intern(name, ProfilerCategory.Scripts.Id);

    public static int Intern(string name, byte categoryId)
    {
        lock (s_internLock)
        {
            if (s_nameToId.TryGetValue(name, out int id)) return id;
            id = s_names.Count;
            s_names.Add(name);
            s_categories.Add(categoryId < ProfilerCategory.MaxCategories ? categoryId : ProfilerCategory.Other.Id);
            s_nameToId[name] = id;
            return id;
        }
    }

    public static int FindId(string name)
    {
        if (string.IsNullOrEmpty(name)) return -1;
        lock (s_internLock)
        {
            return s_nameToId.TryGetValue(name, out int id) ? id : -1;
        }
    }

    public static int InternedCount
    {
        get
        {
            lock (s_internLock)
                return s_names.Count;
        }
    }

    public static string NameOf(int id)
    {
        lock (s_internLock)
        {
            return (uint)id < (uint)s_names.Count ? s_names[id] : "?";
        }
    }

    public static byte CategoryOf(int id)
    {
        lock (s_internLock)
        {
            return (uint)id < (uint)s_categories.Count ? s_categories[id] : ProfilerCategory.Other.Id;
        }
    }

    /// <summary>Returns the human-readable name for a thread id recorded in profiler scopes.</summary>
    public static string GetThreadName(int threadId)
    {
        if (threadId == Volatile.Read(ref s_mainThreadId))
            return s_mainThreadName;
        int wc = Volatile.Read(ref s_workerCount);
        for (int i = 0; i < wc; i++)
        {
            WorkerThreadStream? w = s_workers[i];
            if (w != null && w.ThreadId == threadId)
                return w.Name;
        }
        return $"Worker #{threadId}";
    }

    /// <summary>Copies metadata for all threads known to the profiler.</summary>
    public static int CopyThreads(List<ProfilerThreadInfo> destination)
    {
        destination.Clear();
        destination.Add(new ProfilerThreadInfo(Volatile.Read(ref s_mainThreadId), s_mainThreadName, true));
        int wc = Volatile.Read(ref s_workerCount);
        for (int i = 0; i < wc; i++)
        {
            WorkerThreadStream? w = s_workers[i];
            if (w != null)
                destination.Add(new ProfilerThreadInfo(w.ThreadId, w.Name, false));
        }
        return destination.Count;
    }

    /// <summary>Main loop, once per simulation step: publish the frame just recorded and start a new one.</summary>
    [HotPath]
    public static void BeginFrame()
    {
        long now = Stopwatch.GetTimestamp();
        int mainTid = Environment.CurrentManagedThreadId;
        Volatile.Write(ref s_mainThreadId, mainTid);

        Entry[] finished = s_current;
        s_current = s_completed;
        s_completed = finished;
        s_completedCount = s_count;
        int dropped = s_mainDropped;
        s_count = 0;
        s_depth = 0;
        s_mainDropped = 0;

        long frameIndex = s_frameIndex++;
        s_completedFrameIndex = frameIndex;

        // Publish counters snapshot before analyzing scopes.
        ProfilerCounters.PublishFrame();

        // Compute per-category inclusive ticks on top-level/self spans and copy main scopes into unified buffer.
        Array.Clear(s_completedCategoryTicks, 0, s_completedCategoryTicks.Length);
        int allCount = 0;
        for (int i = 0; i < s_completedCount; i++)
        {
            ref readonly Entry e = ref s_completed[i];
            if (allCount < MaxAllThreadsScopesPerFrame)
                s_completedAll[allCount++] = e;

            if (e.Depth == 0 && e.EndTicks > e.StartTicks)
            {
                byte cat = e.CategoryId < ProfilerCategory.MaxCategories ? e.CategoryId : ProfilerCategory.Other.Id;
                s_completedCategoryTicks[cat] += e.EndTicks - e.StartTicks;
            }
        }

        // Drain completed worker-thread scopes up to 'now' without locking or allocating.
        int wc = Volatile.Read(ref s_workerCount);
        int activeThreads = 1;
        for (int i = 0; i < wc; i++)
        {
            WorkerThreadStream? w = s_workers[i];
            if (w == null) continue;
            int added = w.DrainCompleted(now, s_completedAll, allCount, MaxAllThreadsScopesPerFrame, ref dropped);
            if (added > 0)
            {
                allCount += added;
                activeThreads++;
            }
        }
        s_completedAllCount = allCount;

        // Drain completed per-pass GPU timings (only when FrameDebugger is not actively capturing them).
        int gpuPassCount = 0;
        if (CaptureGpuPassTimings && !FrameDebugger.IsEnabled)
        {
            IGraphicsDevice? device = Graphics.Device;
            if (device != null && device.SupportsGpuCommandTimings)
            {
                while (gpuPassCount < MaxGpuPassesPerFrame && device.TryDequeueGpuCommandTiming(out GpuCommandTiming timing))
                {
                    s_completedGpuPasses[gpuPassCount++] = new ProfilerGpuPassTiming(
                        timing.Name, timing.DurationMs, timing.FrameId);
                }
            }
        }
        s_completedGpuPassCount = gpuPassCount;

        long curAlloc = GC.GetAllocatedBytesForCurrentThread();
        long frameAlloc = Math.Max(0, curAlloc - s_prevMainAllocBytes);
        s_prevMainAllocBytes = curAlloc;

        int g0 = GC.CollectionCount(0);
        int g1 = GC.CollectionCount(1);
        int g2 = GC.CollectionCount(2);
        int dg0 = Math.Max(0, g0 - s_prevGen0);
        int dg1 = Math.Max(0, g1 - s_prevGen1);
        int dg2 = Math.Max(0, g2 - s_prevGen2);
        s_prevGen0 = g0;
        s_prevGen1 = g1;
        s_prevGen2 = g2;

        float gpuFrameMs = Graphics.LastGpuTimestampFrame?.DurationMs ?? -1f;
        s_completedSummary = new ProfilerFrameSummary(
            frameIndex,
            s_frameStartTicks,
            now,
            frameAlloc,
            dg0,
            dg1,
            dg2,
            gpuFrameMs,
            s_completedCount,
            allCount,
            dropped,
            activeThreads,
            gpuPassCount);
        s_frameStartTicks = now;

        FrameStutterDiagnostics.Analyze(s_completedFrameIndex, s_completed.AsSpan(0, s_completedCount));
    }

    [HotPath]
    internal static ProfilerScope Begin(int id, byte categoryId)
    {
        int tid = Environment.CurrentManagedThreadId;
        if (tid == Volatile.Read(ref s_mainThreadId))
        {
            int index = s_count;
            if (index >= MaxScopesPerFrame)
            {
                s_mainDropped++;
                return new ProfilerScope(-1, null, 0);
            }
            s_count = index + 1;
            long startAlloc = GC.GetAllocatedBytesForCurrentThread();
            ref Entry e = ref s_current[index];
            e.Id = id;
            e.StartTicks = Stopwatch.GetTimestamp();
            e.EndTicks = 0;
            e.GcAllocBytes = 0;
            e.ThreadId = tid;
            e.Depth = (byte)(s_depth > 255 ? 255 : s_depth);
            e.CategoryId = categoryId;
            s_depth++;
            return new ProfilerScope(index, null, startAlloc);
        }

        WorkerThreadStream? worker = t_workerStream;
        if (worker == null)
        {
            worker = RegisterWorkerCold(tid, null);
            if (worker == null)
                return new ProfilerScope(-1, null, 0);
        }
        return worker.Begin(id, categoryId);
    }

    [HotPath]
    internal static void EndMain(int index, long startAlloc)
    {
        if (index < 0) return;
        if (s_depth > 0) s_depth--;
        long allocDelta = GC.GetAllocatedBytesForCurrentThread() - startAlloc;
        int clampedAlloc = allocDelta <= 0 ? 0 : (allocDelta > int.MaxValue ? int.MaxValue : (int)allocDelta);
        ref Entry e = ref s_current[index];
        e.GcAllocBytes = clampedAlloc;
        e.EndTicks = Stopwatch.GetTimestamp();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WorkerThreadStream? RegisterWorkerCold(int tid, string? explicitName)
    {
        lock (s_workerLock)
        {
            int wc = s_workerCount;
            for (int i = 0; i < wc; i++)
            {
                if (s_workers[i]?.ThreadId == tid)
                {
                    if (!string.IsNullOrWhiteSpace(explicitName))
                        s_workers[i]!.Name = explicitName!;
                    t_workerStream = s_workers[i];
                    return t_workerStream;
                }
            }
            if (wc >= MaxWorkerThreads)
                return null;
            string name = !string.IsNullOrWhiteSpace(explicitName)
                ? explicitName!
                : (Thread.CurrentThread.Name is { Length: > 0 } tn ? tn : $"Worker #{tid}");
            var created = new WorkerThreadStream(tid, name);
            s_workers[wc] = created;
            Volatile.Write(ref s_workerCount, wc + 1);
            t_workerStream = created;
            return created;
        }
    }

    /// <summary>Monotonic index of the last completed frame (-1 before the first flip).</summary>
    public static long CompletedFrameIndex => s_completedFrameIndex;

    /// <summary>Aggregate summary of the last completed frame.</summary>
    public static ProfilerFrameSummary CompletedSummary => s_completedSummary;

    /// <summary>Inclusive top-level CPU milliseconds spent in <paramref name="category"/> on the last completed frame.</summary>
    public static double GetCompletedCategoryMs(ProfilerCategory category) =>
        s_completedCategoryTicks[category.Id] * MsPerTick;

    /// <summary>Copies all 16 per-category CPU millisecond totals for the last completed frame.</summary>
    public static void CopyCompletedCategoryMs(Span<float> destination)
    {
        int n = Math.Min(destination.Length, ProfilerCategory.MaxCategories);
        for (int i = 0; i < n; i++)
            destination[i] = (float)(s_completedCategoryTicks[i] * MsPerTick);
    }

    /// <summary>Total nanoseconds and call count of <paramref name="markerId"/> in the completed frame.</summary>
    public static long GetCompletedMarkerNanoseconds(int markerId, out int calls)
    {
        long ticks = 0;
        int c = 0;
        for (int i = 0; i < s_completedAllCount; i++)
        {
            ref readonly Entry e = ref s_completedAll[i];
            if (e.Id == markerId && e.EndTicks > e.StartTicks)
            {
                ticks += e.EndTicks - e.StartTicks;
                c++;
            }
        }
        calls = c;
        return (long)(ticks * NsPerTick);
    }

    /// <summary>Copy the last completed frame's main-thread scopes into the caller's buffer. Returns the count.</summary>
    public static int CopyCompletedFrame(Entry[] destination, out long frameIndex)
    {
        int n = Math.Min(s_completedCount, destination.Length);
        Array.Copy(s_completed, destination, n);
        frameIndex = s_completedFrameIndex;
        return n;
    }

    /// <summary>Copy all threads' scopes from the last completed frame into the caller's buffer.</summary>
    public static int CopyCompletedFrameAllThreads(Entry[] destination, out long frameIndex, out int threadCount)
    {
        int n = Math.Min(s_completedAllCount, destination.Length);
        Array.Copy(s_completedAll, destination, n);
        frameIndex = s_completedFrameIndex;
        threadCount = s_completedSummary.ThreadCount;
        return n;
    }

    /// <summary>Copy resolved per-pass GPU timings collected on the last completed frame.</summary>
    public static int CopyCompletedGpuTimings(Span<ProfilerGpuPassTiming> destination)
    {
        int n = Math.Min(s_completedGpuPassCount, destination.Length);
        for (int i = 0; i < n; i++)
            destination[i] = s_completedGpuPasses[i];
        return n;
    }
}
