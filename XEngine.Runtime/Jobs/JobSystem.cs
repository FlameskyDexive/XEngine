// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace XEngine.Runtime.Jobs;

/// <summary>
/// One unit of scheduled work. Batches are pooled and each owns a permanent 256-byte 64B-aligned
/// unmanaged payload buffer so unmanaged value jobs dispatch via C# <c>delegate*</c> with zero
/// managed allocations, zero closures, and zero boxing.
/// </summary>
internal sealed unsafe class JobBatch
{
    public const int InlinePayloadBytes = 256;

    // Legacy delegate path (kept for full compatibility with existing Runtime consumers).
    public Action<int, int>? RangeBody;
    public Action? Body;

    // Zero-allocation unmanaged struct job path.
    public delegate*<void*, int, int, int, void> UnmanagedFn;
    public readonly byte* InlinePayload;
    public byte* ActivePayload;
    public bool OwnsOverflowPayload;

    // Zero-allocation pooled managed/hybrid struct job path.
    public delegate*<object, int, int, int, void> ManagedBoxFn;
    public object? ManagedBox;
    public Action<object>? ManagedBoxReturn;

    public int Count;
    public int BatchSize;
    public int ChunkCount;
    public bool IsFence;

    /// <summary>High 32 bits = generation, low 32 bits = next unclaimed chunk index.</summary>
    public long Claim;

    public int Version;
    public int RemainingChunks;
    public bool Dispatched;

    public readonly ManualResetEventSlim Done = new(false);
    public ExceptionDispatchInfo? Error;

    public int PendingDependencies;
    public readonly List<JobBatch> Dependents = new(4);
    public JobBatch?[] ReadyScratch = new JobBatch?[4];
    public readonly object DependencyGate = new();

    public JobBatch()
    {
        InlinePayload = (byte*)NativeMemory.AlignedAlloc(InlinePayloadBytes, 64);
    }

    ~JobBatch()
    {
        if (OwnsOverflowPayload && ActivePayload != null)
            NativeMemory.AlignedFree(ActivePayload);
        if (InlinePayload != null)
            NativeMemory.AlignedFree(InlinePayload);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsCompleted(int version) => Volatile.Read(ref Version) != version || Done.IsSet;

    public void Reset(int version)
    {
        ReleasePayload();
        RangeBody = null;
        Body = null;
        UnmanagedFn = null;
        ManagedBoxFn = null;
        Count = 0;
        BatchSize = 0;
        ChunkCount = 0;
        IsFence = false;
        RemainingChunks = 0;
        Error = null;
        PendingDependencies = 0;
        Dependents.Clear();
        Dispatched = false;
        Volatile.Write(ref Version, version);
        Interlocked.Exchange(ref Claim, (long)version << 32);
        Done.Reset();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void ReleasePayload()
    {
        if (OwnsOverflowPayload && ActivePayload != null)
        {
            NativeMemory.AlignedFree(ActivePayload);
            OwnsOverflowPayload = false;
        }
        ActivePayload = null;
        if (ManagedBox != null)
        {
            Action<object>? ret = ManagedBoxReturn;
            object box = ManagedBox;
            ManagedBox = null;
            ManagedBoxReturn = null;
            ret?.Invoke(box);
        }
    }
}

/// <summary>
/// Lock-free Chase-Lev work-stealing circular deque (single owner PushBottom/PopBottom,
/// concurrent StealTop from thief workers). Cache-line padded head/tail avoid false sharing.
/// </summary>
internal sealed class WorkStealingDeque<T> where T : struct
{
    private const int Capacity = 1024;
    private const int Mask = Capacity - 1;

    private readonly T[] _buffer = new T[Capacity];

    // Separate cache-line padding fields to keep Top and Bottom on distinct 64-byte lines.
#pragma warning disable CS0169
    private long _pad0, _pad1, _pad2, _pad3, _pad4, _pad5, _pad6;
    private long _top;
    private long _pad7, _pad8, _pad9, _pad10, _pad11, _pad12, _pad13;
    private long _bottom;
#pragma warning restore CS0169

    public bool IsEmpty
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => Volatile.Read(ref _top) >= Volatile.Read(ref _bottom);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryPushBottom(in T item)
    {
        long b = _bottom;
        long t = Volatile.Read(ref _top);
        if (b - t >= Capacity - 1) return false;
        _buffer[b & Mask] = item;
        Interlocked.MemoryBarrier();
        Volatile.Write(ref _bottom, b + 1);
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryPopBottom(out T item)
    {
        long b = _bottom - 1;
        Volatile.Write(ref _bottom, b);
        Interlocked.MemoryBarrier();
        long t = Volatile.Read(ref _top);
        if (t <= b)
        {
            item = _buffer[b & Mask];
            if (t == b)
            {
                if (Interlocked.CompareExchange(ref _top, t + 1, t) != t)
                {
                    Volatile.Write(ref _bottom, t + 1);
                    item = default;
                    return false;
                }
                Volatile.Write(ref _bottom, t + 1);
            }
            return true;
        }
        Volatile.Write(ref _bottom, t);
        item = default;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryStealTop(out T item)
    {
        long t = Volatile.Read(ref _top);
        long b = Volatile.Read(ref _bottom);
        if (t >= b)
        {
            item = default;
            return false;
        }
        item = _buffer[t & Mask];
        if (Interlocked.CompareExchange(ref _top, t + 1, t) == t)
            return true;
        item = default;
        return false;
    }
}

/// <summary>
/// Bounded lock-free Vyukov MPMC ring queue. Allocates once at startup and performs strictly
/// zero managed allocations on Enqueue/TryDequeue under any level of thread contention.
/// </summary>
internal sealed class LockFreeRingQueue<T> where T : struct
{
    private struct Cell
    {
        public long Sequence;
        public T Value;
    }

    private readonly Cell[] _cells;
    private readonly int _mask;
#pragma warning disable CS0169
    private long _pad0, _pad1, _pad2, _pad3, _pad4, _pad5, _pad6;
    private long _enqueuePos;
    private long _pad7, _pad8, _pad9, _pad10, _pad11, _pad12, _pad13;
    private long _dequeuePos;
#pragma warning restore CS0169

    public LockFreeRingQueue(int powerOfTwoCapacity = 4096)
    {
        _cells = new Cell[powerOfTwoCapacity];
        _mask = powerOfTwoCapacity - 1;
        for (int i = 0; i < powerOfTwoCapacity; i++)
            _cells[i].Sequence = i;
    }

    public bool IsEmpty
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => Volatile.Read(ref _dequeuePos) >= Volatile.Read(ref _enqueuePos);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryEnqueue(in T item)
    {
        var spinner = new SpinWait();
        while (true)
        {
            long pos = Volatile.Read(ref _enqueuePos);
            ref Cell cell = ref _cells[pos & _mask];
            long diff = Volatile.Read(ref cell.Sequence) - pos;
            if (diff == 0)
            {
                if (Interlocked.CompareExchange(ref _enqueuePos, pos + 1, pos) == pos)
                {
                    cell.Value = item;
                    Volatile.Write(ref cell.Sequence, pos + 1);
                    return true;
                }
            }
            else if (diff < 0)
            {
                return false; // Ring full
            }
            else
            {
                spinner.SpinOnce(-1);
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryDequeue(out T item)
    {
        var spinner = new SpinWait();
        while (true)
        {
            long pos = Volatile.Read(ref _dequeuePos);
            ref Cell cell = ref _cells[pos & _mask];
            long diff = Volatile.Read(ref cell.Sequence) - (pos + 1);
            if (diff == 0)
            {
                if (Interlocked.CompareExchange(ref _dequeuePos, pos + 1, pos) == pos)
                {
                    item = cell.Value;
                    Volatile.Write(ref cell.Sequence, pos + _mask + 1);
                    return true;
                }
            }
            else if (diff < 0)
            {
                item = default;
                return false; // Ring empty
            }
            else
            {
                spinner.SpinOnce(-1);
            }
        }
    }
}

/// <summary>Per-type zero-steady-state-allocation box pool for hybrid struct jobs containing managed references.</summary>
internal sealed class PooledJobBox<T> where T : struct
{
    public T Value;
    private static readonly ConcurrentBag<PooledJobBox<T>> s_pool = new();
    public static readonly Action<object> ReturnCallback = static obj =>
    {
        var box = (PooledJobBox<T>)obj;
        box.Value = default;
        s_pool.Add(box);
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static PooledJobBox<T> Rent(in T value)
    {
        if (!s_pool.TryTake(out PooledJobBox<T>? box))
            box = new PooledJobBox<T>();
        box.Value = value;
        return box;
    }
}

/// <summary>
/// High-throughput work-stealing data-parallel job system supporting both zero-allocation
/// unmanaged/struct jobs via C# <c>delegate*</c> function pointers and legacy delegate APIs.
///
/// <para>Workers maintain per-thread Chase-Lev deques, steal from sibling workers on starvation,
/// spin adaptively before parking, and expose a deterministic <see cref="CurrentThreadIndex"/>
/// so DOTS jobs can use lock-free per-worker Temp arenas, NativeStreams, and ECB writers.</para>
/// </summary>
public static unsafe class JobSystem
{
    internal readonly struct QueueEntry
    {
        public readonly JobBatch Batch;
        public readonly int Version;
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public QueueEntry(JobBatch batch, int version)
        {
            Batch = batch;
            Version = version;
        }
    }

    private static readonly LockFreeRingQueue<QueueEntry> s_globalQueue = new(8192);
    private static readonly ConcurrentQueue<QueueEntry> s_overflowQueue = new();
    private static readonly SemaphoreSlim s_signal = new(0);
    private static readonly ConcurrentBag<JobBatch> s_pool = new();
    private static readonly object s_workerGate = new();

    private static Thread[]? s_workers;
    private static WorkStealingDeque<QueueEntry>[]? s_workerDeques;
    private static int s_nextVersion;
    private static bool? s_enabled;
    private static volatile bool s_shutdown;
    private static int s_sleepingWorkers;
    private static int s_pendingWakeRequests;
    private static int s_dequeWorkCount;

    // Diagnostics & telemetry counters.
    private static long s_workerChunks;
    private static long s_callerChunks;
    private static long s_stealCount;
    private static long s_batchesScheduled;
    private static long s_completeWaitTicks;

    // Worker index: 0 = main/caller thread, 1..WorkerCount = pool worker threads.
    [ThreadStatic]
    private static int t_workerThreadIndex;

    /// <summary>
    /// Master switch. Defaults to on when the machine has more than one core, unless
    /// <c>XENGINE_JOBS=0</c> is set. Turning it off runs every schedule inline on the caller.
    /// </summary>
    public static bool Enabled
    {
        get => s_enabled ??= ResolveDefaultEnabled();
        set => s_enabled = value;
    }

    /// <summary>Worker threads in the pool. The thread calling <see cref="Complete"/> helps too.</summary>
    public static int WorkerCount { get; private set; }

    /// <summary>Total number of thread slots (main/caller index 0 plus worker indices 1..WorkerCount).</summary>
    public static int MaxThreadCount => Math.Max(1, WorkerCount) + 1;

    /// <summary>
    /// Deterministic worker index for the calling thread: <c>0</c> on the main/caller thread,
    /// <c>1..WorkerCount</c> on job worker threads.
    /// </summary>
    public static int CurrentThreadIndex => t_workerThreadIndex;

    /// <summary>Chunks executed by worker threads (diagnostics / tests).</summary>
    public static long WorkerChunksExecuted => Interlocked.Read(ref s_workerChunks);

    /// <summary>Chunks executed by the thread that called <see cref="Complete"/>.</summary>
    public static long CallerChunksExecuted => Interlocked.Read(ref s_callerChunks);

    /// <summary>Number of successful work-steal operations between worker deques.</summary>
    public static long StealCount => Interlocked.Read(ref s_stealCount);

    /// <summary>Total job batches scheduled since startup or reset.</summary>
    public static long BatchesScheduled => Interlocked.Read(ref s_batchesScheduled);

    /// <summary>Cumulative Stopwatch ticks spent blocked waiting in <see cref="Complete"/>.</summary>
    public static long CompleteWaitTicks => Interlocked.Read(ref s_completeWaitTicks);

    internal static void ResetCountersForTests()
    {
        Interlocked.Exchange(ref s_workerChunks, 0);
        Interlocked.Exchange(ref s_callerChunks, 0);
        Interlocked.Exchange(ref s_stealCount, 0);
        Interlocked.Exchange(ref s_batchesScheduled, 0);
        Interlocked.Exchange(ref s_completeWaitTicks, 0);
    }

    private static bool ResolveDefaultEnabled()
    {
        try
        {
            string? env = Environment.GetEnvironmentVariable("XENGINE_JOBS");
            if (env != null)
            {
                switch (env.Trim().ToLowerInvariant())
                {
                    case "0" or "off" or "false" or "no": return false;
                    case "1" or "on" or "true" or "yes": return true;
                }
            }
        }
        catch (Exception)
        {
            // Restricted hosts fall through to the core-count default.
        }
        return Environment.ProcessorCount > 1;
    }

    private static void EnsureWorkers()
    {
        if (s_workers != null) return;
        lock (s_workerGate)
        {
            if (s_workers != null) return;
            int count = Math.Max(1, Environment.ProcessorCount - 1);
            var deques = new WorkStealingDeque<QueueEntry>[count];
            for (int i = 0; i < count; i++) deques[i] = new WorkStealingDeque<QueueEntry>();
            s_workerDeques = deques;

            var workers = new Thread[count];
            WorkerCount = count;
            for (int i = 0; i < count; i++)
            {
                int workerId = i + 1; // 1-based; 0 is reserved for main/caller thread.
                workers[i] = new Thread(() => WorkerLoop(workerId))
                {
                    IsBackground = true,
                    Name = $"XEngine Job Worker {i}",
                };
                workers[i].Start();
            }
            s_workers = workers;
        }
    }

    /// <summary>
    /// Flushes any deferred worker wakeups so queued jobs begin draining immediately across all cores.
    /// </summary>
    public static void ScheduleBatchedJobs()
    {
        int pending = Interlocked.Exchange(ref s_pendingWakeRequests, 0);
        if (pending <= 0) return;
        WakeWorkers(pending);
    }

    // =========================================================================
    // Zero-Allocation Typed Struct Job Entry Points (DOTS Fast Path)
    // =========================================================================

    /// <summary>
    /// Schedules a single-execution value-type job with zero managed heap allocations.
    /// For unmanaged structs, payload bytes are copied inline into the pooled batch buffer and
    /// executed through <paramref name="unmanagedFn"/>. Hybrid structs with managed fields use
    /// a pooled typed box and <paramref name="managedFn"/>.
    /// </summary>
    public static JobHandle ScheduleStruct<T>(
        in T job,
        delegate*<void*, int, int, int, void> unmanagedFn,
        delegate*<object, int, int, int, void> managedFn,
        JobHandle dependency = default,
        bool deferWake = false) where T : struct
    {
        if (!Enabled)
        {
            Complete(dependency);
            if (!RuntimeHelpers.IsReferenceOrContainsReferences<T>())
            {
                T local = job;
                unmanagedFn(Unsafe.AsPointer(ref local), 0, 1, t_workerThreadIndex);
            }
            else
            {
                var box = PooledJobBox<T>.Rent(in job);
                try { managedFn(box, 0, 1, t_workerThreadIndex); }
                finally { PooledJobBox<T>.ReturnCallback(box); }
            }
            return JobHandle.Null;
        }

        EnsureWorkers();
        JobBatch batch = RentBatch();
        PopulateStructPayload(batch, in job, unmanagedFn, managedFn);
        batch.Count = 1;
        batch.BatchSize = 1;
        batch.ChunkCount = 1;
        batch.RemainingChunks = 1;
        Interlocked.Increment(ref s_batchesScheduled);
        var handle = new JobHandle(batch, batch.Version);
        Dispatch(batch, dependency, deferWake);
        return handle;
    }

    /// <summary>
    /// Schedules a parallel-for value-type job over <c>[0, count)</c> in batches of
    /// <paramref name="batchSize"/> with zero closure or delegate allocations.
    /// </summary>
    public static JobHandle ScheduleStructParallelFor<T>(
        in T job,
        int count,
        int batchSize,
        delegate*<void*, int, int, int, void> unmanagedFn,
        delegate*<object, int, int, int, void> managedFn,
        JobHandle dependency = default,
        bool deferWake = false) where T : struct
    {
        if (count <= 0) return JobHandle.Null;
        if (batchSize <= 0) batchSize = count;

        int chunkCount = (count + batchSize - 1) / batchSize;
        if (chunkCount <= 1 || !Enabled)
        {
            Complete(dependency);
            if (!RuntimeHelpers.IsReferenceOrContainsReferences<T>())
            {
                T local = job;
                unmanagedFn(Unsafe.AsPointer(ref local), 0, count, t_workerThreadIndex);
            }
            else
            {
                var box = PooledJobBox<T>.Rent(in job);
                try { managedFn(box, 0, count, t_workerThreadIndex); }
                finally { PooledJobBox<T>.ReturnCallback(box); }
            }
            return JobHandle.Null;
        }

        EnsureWorkers();
        JobBatch batch = RentBatch();
        PopulateStructPayload(batch, in job, unmanagedFn, managedFn);
        batch.Count = count;
        batch.BatchSize = batchSize;
        batch.ChunkCount = chunkCount;
        batch.RemainingChunks = chunkCount;
        Interlocked.Increment(ref s_batchesScheduled);
        var handle = new JobHandle(batch, batch.Version);
        Dispatch(batch, dependency, deferWake);
        return handle;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void PopulateStructPayload<T>(
        JobBatch batch,
        in T job,
        delegate*<void*, int, int, int, void> unmanagedFn,
        delegate*<object, int, int, int, void> managedFn) where T : struct
    {
        if (!RuntimeHelpers.IsReferenceOrContainsReferences<T>())
        {
            int size = Unsafe.SizeOf<T>();
            byte* dst;
            if (size <= JobBatch.InlinePayloadBytes)
            {
                dst = batch.InlinePayload;
                batch.OwnsOverflowPayload = false;
            }
            else
            {
                dst = (byte*)NativeMemory.AlignedAlloc((nuint)size, 64);
                batch.OwnsOverflowPayload = true;
            }
            Unsafe.WriteUnaligned(dst, job);
            batch.ActivePayload = dst;
            batch.UnmanagedFn = unmanagedFn;
        }
        else
        {
            batch.ManagedBox = PooledJobBox<T>.Rent(in job);
            batch.ManagedBoxReturn = PooledJobBox<T>.ReturnCallback;
            batch.ManagedBoxFn = managedFn;
        }
    }

    /// <summary>Helper allowing typed trampolines in com.xengine.jobs to unwrap a pooled hybrid box.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ref T UnwrapManagedJobBox<T>(object box) where T : struct
        => ref ((PooledJobBox<T>)box).Value;

    // =========================================================================
    // Legacy Delegate APIs (100% Compatible with Existing XEngine.Runtime)
    // =========================================================================

    public static JobHandle ParallelFor(
        int count,
        int batchSize,
        Action<int, int> body,
        JobHandle dependency = default)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (count <= 0) return JobHandle.Null;
        if (batchSize <= 0) batchSize = count;

        int chunkCount = (count + batchSize - 1) / batchSize;
        if (chunkCount <= 1 || !Enabled)
        {
            Complete(dependency);
            body(0, count);
            return JobHandle.Null;
        }

        EnsureWorkers();
        JobBatch batch = RentBatch();
        batch.RangeBody = body;
        batch.Count = count;
        batch.BatchSize = batchSize;
        batch.ChunkCount = chunkCount;
        batch.RemainingChunks = chunkCount;
        Interlocked.Increment(ref s_batchesScheduled);
        var handle = new JobHandle(batch, batch.Version);
        Dispatch(batch, dependency, deferWake: false);
        return handle;
    }

    public static JobHandle Schedule(Action body, JobHandle dependency = default)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (!Enabled)
        {
            Complete(dependency);
            body();
            return JobHandle.Null;
        }

        EnsureWorkers();
        JobBatch batch = RentBatch();
        batch.Body = body;
        batch.Count = 1;
        batch.BatchSize = 1;
        batch.ChunkCount = 1;
        batch.RemainingChunks = 1;
        Interlocked.Increment(ref s_batchesScheduled);
        var handle = new JobHandle(batch, batch.Version);
        Dispatch(batch, dependency, deferWake: false);
        return handle;
    }

    // =========================================================================
    // Lightweight Zero-Worker Fence CombineDependencies
    // =========================================================================

    internal static JobHandle Combine(JobHandle a, JobHandle b)
    {
        if (a.IsComplete) return b;
        if (b.IsComplete) return a;

        EnsureWorkers();
        JobBatch fence = RentBatch();
        fence.IsFence = true;
        fence.Count = 0;
        fence.BatchSize = 0;
        fence.ChunkCount = 0;
        fence.RemainingChunks = 0;
        var handle = new JobHandle(fence, fence.Version);

        Interlocked.Add(ref fence.PendingDependencies, 2);
        int resolved = 0;
        if (!TryAddDependent(a, fence)) resolved++;
        if (!TryAddDependent(b, fence)) resolved++;
        if (resolved > 0 && Interlocked.Add(ref fence.PendingDependencies, -resolved) == 0)
            FinishBatch(fence);
        return handle;
    }

    private static void Dispatch(JobBatch batch, JobHandle dependency, bool deferWake)
    {
        if (dependency.Batch == null)
        {
            Enqueue(batch, deferWake);
            return;
        }

        Interlocked.Increment(ref batch.PendingDependencies);
        if (!TryAddDependent(dependency, batch)
            && Interlocked.Decrement(ref batch.PendingDependencies) == 0)
        {
            Enqueue(batch, deferWake);
        }
    }

    private static bool TryAddDependent(JobHandle handle, JobBatch dependent)
    {
        JobBatch? source = handle.Batch;
        if (source == null) return false;
        lock (source.DependencyGate)
        {
            if (source.IsCompleted(handle.Version)) return false;
            source.Dependents.Add(dependent);
            return true;
        }
    }

    private static void Enqueue(JobBatch batch, bool deferWake)
    {
        if (batch.IsFence)
        {
            FinishBatch(batch);
            return;
        }

        batch.Dispatched = true;
        int copies = Math.Min(Math.Max(WorkerCount, 1), batch.ChunkCount);
        var entry = new QueueEntry(batch, batch.Version);

        // If executing on a worker thread, push the first copy to its local Chase-Lev deque for L1 locality.
        int tid = t_workerThreadIndex;
        int remainingCopies = copies;
        if (tid > 0 && s_workerDeques != null)
        {
            if (s_workerDeques[tid - 1].TryPushBottom(in entry))
            {
                Interlocked.Increment(ref s_dequeWorkCount);
                remainingCopies--;
            }
        }

        for (int i = 0; i < remainingCopies; i++)
        {
            if (!s_globalQueue.TryEnqueue(in entry))
                s_overflowQueue.Enqueue(entry);
        }

        if (deferWake)
        {
            Interlocked.Add(ref s_pendingWakeRequests, copies);
            return;
        }
        WakeWorkers(copies);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WakeWorkers(int requested)
    {
        while (true)
        {
            int sleeping = Volatile.Read(ref s_sleepingWorkers);
            if (sleeping <= 0) return;
            int toWake = Math.Min(requested, sleeping);
            if (Interlocked.CompareExchange(ref s_sleepingWorkers, sleeping - toWake, sleeping) == sleeping)
            {
                s_signal.Release(toWake);
                return;
            }
        }
    }

    private static JobBatch RentBatch()
    {
        if (!s_pool.TryTake(out JobBatch? batch))
            batch = new JobBatch();
        batch.Reset(Interlocked.Increment(ref s_nextVersion));
        return batch;
    }

    private static void WorkerLoop(int workerId)
    {
        t_workerThreadIndex = workerId;
        int dequeIdx = workerId - 1;
        WorkStealingDeque<QueueEntry>[]? deques = s_workerDeques;
        WorkStealingDeque<QueueEntry>? localDeque = deques != null ? deques[dequeIdx] : null;
        int stealCursor = workerId;

        while (!s_shutdown)
        {
            if (TryPopWorkerTask(localDeque, deques, dequeIdx, ref stealCursor, out QueueEntry entry))
            {
                RunChunks(entry.Batch, entry.Version, worker: true);
                continue;
            }

            // Brief low-contention spin before kernel sleep avoids unnecessary bus traffic.
            bool found = false;
            for (int spin = 0; spin < 8; spin++)
            {
                if (s_shutdown) return;
                if (TryPopWorkerTask(localDeque, deques, dequeIdx, ref stealCursor, out entry))
                {
                    found = true;
                    break;
                }
                Thread.SpinWait(4);
            }
            if (found)
            {
                RunChunks(entry.Batch, entry.Version, worker: true);
                continue;
            }

            Interlocked.Increment(ref s_sleepingWorkers);
            // Re-check queue after publishing sleeping status to eliminate missed-wake race.
            if (!s_globalQueue.IsEmpty || !s_overflowQueue.IsEmpty || Volatile.Read(ref s_dequeWorkCount) > 0)
            {
                if (TryClaimSelfWake())
                {
                    if (TryPopWorkerTask(localDeque, deques, dequeIdx, ref stealCursor, out entry))
                        RunChunks(entry.Batch, entry.Version, worker: true);
                    continue;
                }
            }

            try
            {
                s_signal.Wait();
            }
            catch (ObjectDisposedException)
            {
                return;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryClaimSelfWake()
    {
        while (true)
        {
            int sleeping = Volatile.Read(ref s_sleepingWorkers);
            if (sleeping <= 0) return false; // Someone already released a semaphore permit for us.
            if (Interlocked.CompareExchange(ref s_sleepingWorkers, sleeping - 1, sleeping) == sleeping)
                return true;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryPopWorkerTask(
        WorkStealingDeque<QueueEntry>? localDeque,
        WorkStealingDeque<QueueEntry>[]? allDeques,
        int selfIndex,
        ref int stealCursor,
        out QueueEntry entry)
    {
        if (localDeque != null && !localDeque.IsEmpty && localDeque.TryPopBottom(out entry))
        {
            Interlocked.Decrement(ref s_dequeWorkCount);
            return true;
        }

        if (s_globalQueue.TryDequeue(out entry))
            return true;

        if (!s_overflowQueue.IsEmpty && s_overflowQueue.TryDequeue(out entry))
            return true;

        if (Volatile.Read(ref s_dequeWorkCount) > 0 && allDeques != null && allDeques.Length > 1)
        {
            int count = allDeques.Length;
            for (int i = 0; i < count - 1; i++)
            {
                int victim = (stealCursor + i) % count;
                if (victim == selfIndex) victim = (victim + 1) % count;
                if (allDeques[victim].TryStealTop(out entry))
                {
                    Interlocked.Decrement(ref s_dequeWorkCount);
                    stealCursor = (victim + 1) % count;
                    Interlocked.Increment(ref s_stealCount);
                    return true;
                }
            }
        }

        entry = default;
        return false;
    }

    private static void RunChunks(JobBatch batch, int version, bool worker)
    {
        int tid = t_workerThreadIndex;
        while (true)
        {
            int chunk;
            while (true)
            {
                long snapshot = Interlocked.Read(ref batch.Claim);
                if ((int)(snapshot >> 32) != version)
                    return; // Recycled under us.
                int next = (int)(uint)snapshot;
                if (next >= batch.ChunkCount)
                    return; // Drained.
                long desired = ((long)version << 32) | (uint)(next + 1);
                if (Interlocked.CompareExchange(ref batch.Claim, desired, snapshot) == snapshot)
                {
                    chunk = next;
                    break;
                }
            }

            try
            {
                int start = chunk * batch.BatchSize;
                int end = Math.Min(start + batch.BatchSize, batch.Count);

                if (batch.UnmanagedFn != null)
                {
                    batch.UnmanagedFn(batch.ActivePayload, start, end, tid);
                }
                else if (batch.ManagedBoxFn != null)
                {
                    batch.ManagedBoxFn(batch.ManagedBox!, start, end, tid);
                }
                else if (batch.RangeBody is { } range)
                {
                    range(start, end);
                }
                else
                {
                    batch.Body?.Invoke();
                }
            }
            catch (Exception ex)
            {
                Interlocked.CompareExchange(ref batch.Error, ExceptionDispatchInfo.Capture(ex), null);
            }
            finally
            {
                if (worker) Interlocked.Increment(ref s_workerChunks);
                else Interlocked.Increment(ref s_callerChunks);

                if (Interlocked.Decrement(ref batch.RemainingChunks) == 0)
                    FinishBatch(batch);
            }
        }
    }

    private static void FinishBatch(JobBatch batch)
    {
        int readyCount = 0;
        JobBatch?[] scratch;
        lock (batch.DependencyGate)
        {
            batch.Done.Set();
            int count = batch.Dependents.Count;
            if (count > 0)
            {
                if (batch.ReadyScratch.Length < count)
                    batch.ReadyScratch = new JobBatch?[Math.Max(count, batch.ReadyScratch.Length * 2)];
                scratch = batch.ReadyScratch;
                for (int i = 0; i < count; i++)
                    scratch[i] = batch.Dependents[i];
                batch.Dependents.Clear();
                readyCount = count;
            }
            else
            {
                return;
            }
        }

        for (int i = 0; i < readyCount; i++)
        {
            JobBatch dep = scratch[i]!;
            scratch[i] = null;
            if (Interlocked.Decrement(ref dep.PendingDependencies) == 0)
                Enqueue(dep, deferWake: false);
        }
    }

    public static void Complete(JobHandle handle)
    {
        JobBatch? batch = handle.Batch;
        if (batch == null) return;
        if (Volatile.Read(ref batch.Version) != handle.Version)
            return; // Already retired.

        // Ensure any deferred schedules are visible to worker threads.
        if (Volatile.Read(ref s_pendingWakeRequests) > 0)
            ScheduleBatchedJobs();

        if (!batch.IsFence && Volatile.Read(ref batch.PendingDependencies) == 0 && batch.Dispatched)
            RunChunks(batch, handle.Version, worker: false);

        if (!batch.Done.IsSet)
        {
            long waitStart = Stopwatch.GetTimestamp();
            var spinner = new SpinWait();
            while (!batch.Done.IsSet)
            {
                if (s_globalQueue.TryDequeue(out QueueEntry helped)
                    || (!s_overflowQueue.IsEmpty && s_overflowQueue.TryDequeue(out helped)))
                {
                    RunChunks(helped.Batch, helped.Version, worker: false);
                    continue;
                }
                if (batch.Done.IsSet) break;
                if (spinner.Count < 16)
                {
                    spinner.SpinOnce(-1);
                    continue;
                }
                batch.Done.Wait();
            }
            Interlocked.Add(ref s_completeWaitTicks, Stopwatch.GetTimestamp() - waitStart);
        }

        if (Interlocked.CompareExchange(ref batch.Version, handle.Version + 1, handle.Version) != handle.Version)
            return; // Another Complete() on a copy already retired this batch.

        Interlocked.Exchange(ref batch.Claim, (long)(handle.Version + 1) << 32);
        ExceptionDispatchInfo? error = batch.Error;
        batch.ReleasePayload();
        batch.RangeBody = null;
        batch.Body = null;
        batch.UnmanagedFn = null;
        batch.ManagedBoxFn = null;
        batch.Error = null;
        s_pool.Add(batch);
        error?.Throw();
    }

    /// <summary>Stops the worker threads. Only used by hosts tearing the runtime down.</summary>
    public static void Shutdown()
    {
        Thread[]? workers;
        lock (s_workerGate)
        {
            workers = s_workers;
            if (workers == null) return;
            s_shutdown = true;
            s_signal.Release(workers.Length);
            s_workers = null;
            s_workerDeques = null;
            WorkerCount = 0;
        }
        for (int i = 0; i < workers.Length; i++)
        {
            if (!workers[i].Join(TimeSpan.FromSeconds(2)))
                Debug.LogWarning($"Job worker '{workers[i].Name}' did not exit in time.");
        }
        s_shutdown = false;
    }
}
