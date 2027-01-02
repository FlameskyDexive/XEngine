using System;
using System.Collections.Generic;
using XEngine.Collections;
using XEngine.Jobs;

namespace XEngine.Ecs;

/// <summary>
/// Chunk-oriented unmanaged job. Scheduled across worker threads with one invocation per 16 KiB
/// <see cref="Chunk"/> directly mutating contiguous unmanaged columns (zero shadow sync, zero boxing).
/// </summary>
public interface IJobChunk
{
    void Execute(Chunk chunk);
}

/// <summary>Extended chunk job receiving the deterministic <c>unfilteredChunkIndex</c> for parallel ECB sort keys.</summary>
public interface IJobChunkIndexed
{
    void Execute(Chunk chunk, int unfilteredChunkIndex);
}

/// <summary>True multi-threaded chunk job scheduler using zero-allocation unmanaged <see cref="JobScheduler"/>.</summary>
public static unsafe class ChunkJobScheduler
{
    /// <summary>Schedules <paramref name="job"/> in parallel over all chunks matching <paramref name="query"/>.</summary>
    public static JobHandle ScheduleParallel<T>(ref T job, EntityQuery query, JobHandle dependency = default, int chunksPerBatch = 1)
        where T : struct, IJobChunk
    {
        ArgumentNullException.ThrowIfNull(query);
        int count = query.CalculateChunkCount();
        if (count == 0) return dependency;

        NativeArray<Chunk> chunkArray = query.ToArchetypeChunkArray(Allocator.TempJob);
        var parallelJob = new ParallelChunkWrapper<T> { Job = job, Chunks = chunkArray };
        JobHandle work = JobScheduler.ScheduleParallelFor(ref parallelJob, count, Math.Max(1, chunksPerBatch), dependency);
        return chunkArray.Dispose(work);
    }

    /// <summary>Schedules <paramref name="job"/> in parallel with deterministic chunk indices over <paramref name="query"/>.</summary>
    public static JobHandle ScheduleParallelIndexed<T>(ref T job, EntityQuery query, JobHandle dependency = default, int chunksPerBatch = 1)
        where T : struct, IJobChunkIndexed
    {
        ArgumentNullException.ThrowIfNull(query);
        int count = query.CalculateChunkCount();
        if (count == 0) return dependency;

        NativeArray<Chunk> chunkArray = query.ToArchetypeChunkArray(Allocator.TempJob);
        var parallelJob = new ParallelChunkIndexedWrapper<T> { Job = job, Chunks = chunkArray };
        JobHandle work = JobScheduler.ScheduleParallelFor(ref parallelJob, count, Math.Max(1, chunksPerBatch), dependency);
        return chunkArray.Dispose(work);
    }

    /// <summary>
    /// Zero-allocation synchronous-array parallel schedule over a caller-owned <see cref="NativeArray{Chunk}"/>.
    /// Avoids even temporary chunk-list allocation when a system reuses a frame chunk list.
    /// </summary>
    public static JobHandle ScheduleParallel<T>(ref T job, NativeArray<Chunk> chunks, JobHandle dependency = default, int chunksPerBatch = 1)
        where T : struct, IJobChunk
    {
        if (!chunks.IsCreated || chunks.Length == 0) return dependency;
        var parallelJob = new ParallelChunkWrapper<T> { Job = job, Chunks = chunks };
        return JobScheduler.ScheduleParallelFor(ref parallelJob, chunks.Length, Math.Max(1, chunksPerBatch), dependency);
    }

    /// <summary>Schedules <paramref name="job"/> in parallel across a supplied chunk list.</summary>
    public static JobHandle Schedule<T>(ref T job, IReadOnlyList<Chunk> chunks, JobHandle dependency = default)
        where T : struct, IJobChunk
    {
        ArgumentNullException.ThrowIfNull(chunks);
        int count = chunks.Count;
        if (count == 0) return dependency;
        NativeArray<Chunk> nativeChunks = new(count, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
        for (int i = 0; i < count; i++) nativeChunks[i] = chunks[i];
        var wrapper = new ParallelChunkWrapper<T> { Job = job, Chunks = nativeChunks };
        JobHandle work = JobScheduler.ScheduleParallelFor(ref wrapper, count, 1, dependency);
        return nativeChunks.Dispose(work);
    }

    /// <summary>Compatibility overload: chunks are now the single source of truth, so no SyncChunkColumns pass is needed.</summary>
    public static JobHandle Schedule<T>(EntityManager entityManager, ref T job, IReadOnlyList<Chunk> chunks, JobHandle dependency = default)
        where T : struct, IJobChunk
    {
        ArgumentNullException.ThrowIfNull(entityManager);
        return Schedule(ref job, chunks, dependency);
    }

    private struct ParallelChunkWrapper<T> : IJobParallelFor where T : struct, IJobChunk
    {
        public T Job;
        public NativeArray<Chunk> Chunks;
        public void Execute(int index)
        {
            Chunk c = Chunks[index];
            if (c.Count > 0) Job.Execute(c);
        }
    }

    private struct ParallelChunkIndexedWrapper<T> : IJobParallelFor where T : struct, IJobChunkIndexed
    {
        public T Job;
        public NativeArray<Chunk> Chunks;
        public void Execute(int index)
        {
            Chunk c = Chunks[index];
            if (c.Count > 0) Job.Execute(c, index);
        }
    }
}
