using System;
using System.Runtime.CompilerServices;
using XEngine.Collections;
using XEngine.Runtime.Jobs;

namespace XEngine.Jobs;

/// <summary>Marks a job container field as read-only for safety checks and dependency analysis.</summary>
[AttributeUsage(AttributeTargets.Field, AllowMultiple = false)]
public sealed class ReadOnlyAttribute : Attribute { }

/// <summary>Marks a job container field as write-only for safety checks and dependency analysis.</summary>
[AttributeUsage(AttributeTargets.Field, AllowMultiple = false)]
public sealed class WriteOnlyAttribute : Attribute { }

/// <summary>Opt-in override allowing parallel workers to index arbitrary slots of a shared container.</summary>
[AttributeUsage(AttributeTargets.Field, AllowMultiple = false)]
public sealed class NativeDisableParallelForRestrictionAttribute : Attribute { }

/// <summary>Marks an int field populated with the active worker thread index during job execution.</summary>
[AttributeUsage(AttributeTargets.Field, AllowMultiple = false)]
public sealed class NativeSetThreadIndexAttribute : Attribute { }

/// <summary>Unit of work with no indexed input.</summary>
public interface IJob { void Execute(); }

/// <summary>Unit of work split over a contiguous integer range.</summary>
public interface IJobParallelFor { void Execute(int index); }

/// <summary>Unity-compatible name for an indexed value job.</summary>
public interface IJobFor { void Execute(int index); }

/// <summary>SIMD-friendly batch job invoked once per contiguous slice <c>[startIndex, startIndex + count)</c>.</summary>
public interface IJobParallelForBatch { void Execute(int startIndex, int count); }

/// <summary>Public DOTS job ticket that wraps the engine scheduler without exposing its internals.</summary>
public readonly struct JobHandle : IEquatable<JobHandle>
{
    internal readonly XEngine.Runtime.Jobs.JobHandle Inner;
    internal JobHandle(XEngine.Runtime.Jobs.JobHandle inner) => Inner = inner;
    public static JobHandle Completed => default;
    public bool IsCompleted => Inner.IsComplete;
    public void Complete() => Inner.Complete();
    public static JobHandle CombineDependencies(JobHandle a, JobHandle b) =>
        new(XEngine.Runtime.Jobs.JobHandle.CombineDependencies(a.Inner, b.Inner));
    public bool Equals(JobHandle other) => Inner.Equals(other.Inner);
    public override bool Equals(object? obj) => obj is JobHandle other && Equals(other);
    public override int GetHashCode() => Inner.GetHashCode();
    public static bool operator ==(JobHandle left, JobHandle right) => left.Equals(right);
    public static bool operator !=(JobHandle left, JobHandle right) => !left.Equals(right);
}

/// <summary>
/// Zero-allocation typed job scheduling facade backed by C# <c>delegate*</c> function pointers
/// and per-worker Chase-Lev work-stealing deques.
/// </summary>
public static unsafe class JobScheduler
{
    public static bool Enabled
    {
        get => XEngine.Runtime.Jobs.JobSystem.Enabled;
        set => XEngine.Runtime.Jobs.JobSystem.Enabled = value;
    }

    public static int WorkerCount => XEngine.Runtime.Jobs.JobSystem.WorkerCount;
    public static int MaxThreadCount => XEngine.Runtime.Jobs.JobSystem.MaxThreadCount;
    public static int CurrentThreadIndex => XEngine.Runtime.Jobs.JobSystem.CurrentThreadIndex;
    public static long StealCount => XEngine.Runtime.Jobs.JobSystem.StealCount;
    public static long BatchesScheduled => XEngine.Runtime.Jobs.JobSystem.BatchesScheduled;

    /// <summary>Flushes any deferred job batches so worker threads begin executing immediately.</summary>
    public static void ScheduleBatchedJobs() => XEngine.Runtime.Jobs.JobSystem.ScheduleBatchedJobs();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JobHandle Schedule<T>(ref T job, JobHandle dependency = default, bool deferWake = false)
        where T : struct, IJob
    {
        return new(XEngine.Runtime.Jobs.JobSystem.ScheduleStruct(
            in job,
            &SingleTrampoline<T>.ExecuteUnmanaged,
            &SingleTrampoline<T>.ExecuteManaged,
            dependency.Inner,
            deferWake));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JobHandle ScheduleParallelFor<T>(ref T job, int length, int batchSize = 64, JobHandle dependency = default, bool deferWake = false)
        where T : struct, IJobParallelFor
    {
        if (length <= 0) return JobHandle.Completed;
        return new(XEngine.Runtime.Jobs.JobSystem.ScheduleStructParallelFor(
            in job,
            length,
            batchSize,
            &ParallelForTrampoline<T>.ExecuteUnmanaged,
            &ParallelForTrampoline<T>.ExecuteManaged,
            dependency.Inner,
            deferWake));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JobHandle Schedule<T>(ref T job, int length, int batchSize = 64, JobHandle dependency = default, bool deferWake = false)
        where T : struct, IJobFor
    {
        if (length <= 0) return JobHandle.Completed;
        return new(XEngine.Runtime.Jobs.JobSystem.ScheduleStructParallelFor(
            in job,
            length,
            batchSize,
            &JobForTrampoline<T>.ExecuteUnmanaged,
            &JobForTrampoline<T>.ExecuteManaged,
            dependency.Inner,
            deferWake));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JobHandle ScheduleBatch<T>(ref T job, int length, int batchSize = 64, JobHandle dependency = default, bool deferWake = false)
        where T : struct, IJobParallelForBatch
    {
        if (length <= 0) return JobHandle.Completed;
        return new(XEngine.Runtime.Jobs.JobSystem.ScheduleStructParallelFor(
            in job,
            length,
            batchSize,
            &BatchTrampoline<T>.ExecuteUnmanaged,
            &BatchTrampoline<T>.ExecuteManaged,
            dependency.Inner,
            deferWake));
    }

    public static JobHandle CombineDependencies(ReadOnlySpan<JobHandle> handles)
    {
        JobHandle combined = JobHandle.Completed;
        for (int i = 0; i < handles.Length; i++) combined = JobHandle.CombineDependencies(combined, handles[i]);
        return combined;
    }

    public static void CompleteAll(ReadOnlySpan<JobHandle> handles)
    {
        for (int i = 0; i < handles.Length; i++) handles[i].Complete();
    }

    // --- Deferred disposal helpers for native collections ---
    private struct DisposeNativeArrayJob<T> : IJob where T : unmanaged
    {
        public NativeArray<T> Array;
        public void Execute() => Array.Dispose();
    }

    /// <summary>Schedules disposal of a <see cref="NativeArray{T}"/> after <paramref name="dependency"/> completes.</summary>
    public static JobHandle Dispose<T>(this NativeArray<T> array, JobHandle dependency) where T : unmanaged
    {
        var job = new DisposeNativeArrayJob<T> { Array = array };
        return Schedule(ref job, dependency);
    }

    // --- Static NativeAOT-safe delegate* trampolines (0 allocations, 0 closures) ---

    private static class SingleTrampoline<T> where T : struct, IJob
    {
        public static void ExecuteUnmanaged(void* payload, int start, int end, int workerIndex)
        {
            T copy = Unsafe.ReadUnaligned<T>(payload);
            copy.Execute();
        }

        public static void ExecuteManaged(object box, int start, int end, int workerIndex)
        {
            T copy = XEngine.Runtime.Jobs.JobSystem.UnwrapManagedJobBox<T>(box);
            copy.Execute();
        }
    }

    private static class ParallelForTrampoline<T> where T : struct, IJobParallelFor
    {
        public static void ExecuteUnmanaged(void* payload, int start, int end, int workerIndex)
        {
            T copy = Unsafe.ReadUnaligned<T>(payload);
            for (int i = start; i < end; i++) copy.Execute(i);
        }

        public static void ExecuteManaged(object box, int start, int end, int workerIndex)
        {
            T copy = XEngine.Runtime.Jobs.JobSystem.UnwrapManagedJobBox<T>(box);
            for (int i = start; i < end; i++) copy.Execute(i);
        }
    }

    private static class JobForTrampoline<T> where T : struct, IJobFor
    {
        public static void ExecuteUnmanaged(void* payload, int start, int end, int workerIndex)
        {
            T copy = Unsafe.ReadUnaligned<T>(payload);
            for (int i = start; i < end; i++) copy.Execute(i);
        }

        public static void ExecuteManaged(object box, int start, int end, int workerIndex)
        {
            T copy = XEngine.Runtime.Jobs.JobSystem.UnwrapManagedJobBox<T>(box);
            for (int i = start; i < end; i++) copy.Execute(i);
        }
    }

    private static class BatchTrampoline<T> where T : struct, IJobParallelForBatch
    {
        public static void ExecuteUnmanaged(void* payload, int start, int end, int workerIndex)
        {
            T copy = Unsafe.ReadUnaligned<T>(payload);
            copy.Execute(start, end - start);
        }

        public static void ExecuteManaged(object box, int start, int end, int workerIndex)
        {
            T copy = XEngine.Runtime.Jobs.JobSystem.UnwrapManagedJobBox<T>(box);
            copy.Execute(start, end - start);
        }
    }
}
