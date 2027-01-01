using System;
using System.Buffers;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using XEngine.Collections;
using XEngine.Ecs;
using XEngine.Jobs;
using XEngine.Vector;

namespace XEngine.Ecs.Graphics;

public struct LocalToWorld : IComponentData { public Float4x4 Value; }
public struct RenderMesh : IComponentData { public int MeshId; public int MaterialId; public int Layer; }
public struct RenderBounds : IComponentData { public Float3 Center; public Float3 Extents; }
public struct RenderInstance { public Entity Entity; public LocalToWorld Transform; public RenderMesh Mesh; public RenderBounds Bounds; }

/// <summary>
/// Shared-component mesh/material/layer descriptor matching Unity Entities.Graphics <c>RenderMeshDescription</c>.
/// Assigning entities the same <see cref="RenderMeshDescription"/> automatically buckets them into contiguous
/// 16 KiB chunks inside the same <see cref="Archetype"/>, enabling O(N) zero-sort GPU instanced batch extraction.
/// </summary>
public struct RenderMeshDescription : ISharedComponentData, IEquatable<RenderMeshDescription>
{
    public int MeshId;
    public int MaterialId;
    public int Layer;
    public uint RenderingLayerMask;
    public byte ShadowCastingMode;
    public bool ReceiveShadows;

    public RenderMeshDescription(int meshId, int materialId, int layer = 0, uint renderingLayerMask = 0xFFFFFFFFu,
        byte shadowCastingMode = 1, bool receiveShadows = true)
    {
        MeshId = meshId;
        MaterialId = materialId;
        Layer = layer;
        RenderingLayerMask = renderingLayerMask;
        ShadowCastingMode = shadowCastingMode;
        ReceiveShadows = receiveShadows;
    }

    public readonly RenderBatchKey BatchKey => new(MeshId, MaterialId, Layer);
    public readonly RenderMesh ToRenderMesh() => new() { MeshId = MeshId, MaterialId = MaterialId, Layer = Layer };

    public bool Equals(RenderMeshDescription other)
        => MeshId == other.MeshId && MaterialId == other.MaterialId && Layer == other.Layer
        && RenderingLayerMask == other.RenderingLayerMask && ShadowCastingMode == other.ShadowCastingMode
        && ReceiveShadows == other.ReceiveShadows;

    public override bool Equals(object? obj) => obj is RenderMeshDescription other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(MeshId, MaterialId, Layer, RenderingLayerMask, ShadowCastingMode, ReceiveShadows);
    public static bool operator ==(RenderMeshDescription left, RenderMeshDescription right) => left.Equals(right);
    public static bool operator !=(RenderMeshDescription left, RenderMeshDescription right) => !left.Equals(right);
}

internal readonly struct RenderInstanceComparer : IComparer<RenderInstance>
{
    public int Compare(RenderInstance left, RenderInstance right)
    {
        int result = left.Mesh.MeshId.CompareTo(right.Mesh.MeshId);
        if (result != 0) return result;
        result = left.Mesh.MaterialId.CompareTo(right.Mesh.MaterialId);
        if (result != 0) return result;
        result = left.Mesh.Layer.CompareTo(right.Mesh.Layer);
        if (result != 0) return result;
        return left.Entity.Index.CompareTo(right.Entity.Index);
    }
}

/// <summary>Stable grouping key for one ECS render batch.</summary>
public readonly struct RenderBatchKey : IEquatable<RenderBatchKey>
{
    public RenderBatchKey(int meshId, int materialId, int layer)
    {
        MeshId = meshId;
        MaterialId = materialId;
        Layer = layer;
    }

    public int MeshId { get; }
    public int MaterialId { get; }
    public int Layer { get; }

    public bool Equals(RenderBatchKey other)
        => MeshId == other.MeshId && MaterialId == other.MaterialId && Layer == other.Layer;

    public override bool Equals(object? obj) => obj is RenderBatchKey other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(MeshId, MaterialId, Layer);
    public static bool operator ==(RenderBatchKey left, RenderBatchKey right) => left.Equals(right);
    public static bool operator !=(RenderBatchKey left, RenderBatchKey right) => !left.Equals(right);
}

/// <summary>One contiguous range in the frame instance buffer.</summary>
public readonly struct RenderBatch
{
    public RenderBatch(RenderBatchKey key, int firstInstance, int instanceCount)
    {
        Key = key;
        FirstInstance = firstInstance;
        InstanceCount = instanceCount;
    }

    public RenderBatchKey Key { get; }
    public int FirstInstance { get; }
    public int InstanceCount { get; }
}

/// <summary>
/// Backend extension used when the active renderer consumes one instance buffer and one draw
/// submission per mesh/material/layer group. Implementations consume both spans synchronously.
/// </summary>
public interface IEcsGraphicsBatchBackend : IEcsGraphicsBackend
{
    void SubmitBatches(ReadOnlySpan<RenderBatch> batches, ReadOnlySpan<RenderInstance> instances);
}

/// <summary>Sink contract for connecting ECS batches to the engine RHI.</summary>
public interface IEcsGraphicsRhiSink : IDisposable
{
    void UploadInstances(ReadOnlySpan<RenderInstance> instances);
    void SubmitBatch(in RenderBatch batch);
}

/// <summary>
/// Minimal RHI adapter. It forwards one instance upload and one draw-range callback per batch,
/// leaving structured-buffer lifetime and mesh/material pipeline selection to the host renderer.
/// </summary>
public sealed class XEngineRhiGraphicsBackend : IEcsGraphicsBatchBackend, IDisposable
{
    private readonly IEcsGraphicsRhiSink _sink;
    private RenderBatch[] _batchScratch = Array.Empty<RenderBatch>();

    public XEngineRhiGraphicsBackend(IEcsGraphicsRhiSink sink)
        => _sink = sink ?? throw new ArgumentNullException(nameof(sink));

    public void Submit(ReadOnlySpan<RenderInstance> instances)
    {
        EnsureBatchCapacity(instances.Length);
        BuildBatches(instances, _batchScratch, out int batchCount);
        SubmitBatches(_batchScratch.AsSpan(0, batchCount), instances);
    }

    public void SubmitBatches(ReadOnlySpan<RenderBatch> batches, ReadOnlySpan<RenderInstance> instances)
    {
        _sink.UploadInstances(instances);
        for (int i = 0; i < batches.Length; i++)
            _sink.SubmitBatch(batches[i]);
    }

    public static RenderBatch[] BuildBatches(ReadOnlySpan<RenderInstance> instances, out int batchCount)
    {
        RenderBatch[] result = ArrayPool<RenderBatch>.Shared.Rent(Math.Max(1, instances.Length));
        BuildBatches(instances, result, out batchCount);
        return result;
    }

    internal static void BuildBatches(ReadOnlySpan<RenderInstance> instances, Span<RenderBatch> destination, out int batchCount)
    {
        if (destination.Length < Math.Max(1, instances.Length)) throw new ArgumentException("Destination is too small.", nameof(destination));
        batchCount = 0;
        if (instances.Length == 0) return;

        RenderBatchKey current = KeyOf(instances[0]);
        int first = 0;
        for (int i = 1; i < instances.Length; i++)
        {
            RenderBatchKey key = KeyOf(instances[i]);
            if (key == current) continue;
            destination[batchCount++] = new RenderBatch(current, first, i - first);
            current = key;
            first = i;
        }
        destination[batchCount++] = new RenderBatch(current, first, instances.Length - first);
    }

    private void EnsureBatchCapacity(int count)
    {
        if (_batchScratch.Length >= Math.Max(1, count)) return;
        int capacity = Math.Max(16, _batchScratch.Length * 2);
        while (capacity < count) capacity *= 2;
        _batchScratch = new RenderBatch[capacity];
    }

    internal static RenderBatchKey KeyOf(in RenderInstance instance)
        => new(instance.Mesh.MeshId, instance.Mesh.MaterialId, instance.Mesh.Layer);

    public void Dispose() => _sink.Dispose();
}

/// <summary>Headless RHI sink used by dedicated servers and contract tests.</summary>
public sealed class NullEcsGraphicsRhiSink : IEcsGraphicsRhiSink
{
    public int UploadedInstanceCount { get; private set; }
    public int SubmittedBatchCount { get; private set; }

    public void UploadInstances(ReadOnlySpan<RenderInstance> instances)
        => UploadedInstanceCount = instances.Length;

    public void SubmitBatch(in RenderBatch batch)
    {
        if (batch.InstanceCount <= 0) throw new ArgumentOutOfRangeException(nameof(batch));
        SubmittedBatchCount++;
    }

    public void Dispose() { }
}

/// <summary>Rendering backend contract. Existing RHI implementations consume submitted instances.</summary>
public interface IEcsGraphicsBackend
{
    void Submit(ReadOnlySpan<RenderInstance> instances);
}

/// <summary>
/// High-performance chunk-direct render extraction, 2-level SIMD frustum culling, and zero-sort
/// shared-component instanced batching world (0 B steady-state GC allocation).
/// </summary>
public sealed unsafe class EcsRenderWorld : IDisposable
{
    private const int BitsetWordsPerChunk = 16; // Covers up to 1,024 entities per 16 KiB chunk.

    private readonly EntityManager _entityManager;
    private readonly IEcsGraphicsBackend _backend;
    private readonly EntityQuery _renderMeshQuery;
    private readonly EntityQuery _sharedMeshQuery;

    private RenderInstance[] _instanceScratch = Array.Empty<RenderInstance>();
    private RenderBatch[] _batchScratch = Array.Empty<RenderBatch>();

    // Reusable unmanaged parallel culling buffers (0 B GC steady-state).
    private Chunk* _chunkList;
    private RenderMesh* _chunkMeshMeta;
    private int* _chunkVisibleCounts;
    private int* _chunkOutputOffsets;
    private ulong* _chunkVisibleBitsets;
    private byte* _chunkTriviallyInside;
    private int _chunkScratchCapacity;
    private bool _disposed;

    public EcsRenderWorld(EntityManager entityManager, IEcsGraphicsBackend backend)
    {
        _entityManager = entityManager ?? throw new ArgumentNullException(nameof(entityManager));
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _renderMeshQuery = entityManager.Query(new EntityQueryBuilder()
            .WithAll<LocalToWorld>()
            .WithAll<RenderMesh>()
            .Build()).Inner;
        _sharedMeshQuery = entityManager.Query(new EntityQueryBuilder()
            .WithAll<LocalToWorld>()
            .WithAll<RenderMeshDescription>()
            .Build()).Inner;
    }

    public int InstanceScratchCapacity => _instanceScratch.Length;
    public int BatchScratchCapacity => _batchScratch.Length;

    /// <summary>
    /// Extracts all <c>(LocalToWorld, RenderMesh)</c> entities directly from 16 KiB chunks (0 B steady-state alloc)
    /// and submits them to the configured backend.
    /// </summary>
    public int ExtractAndSubmit()
    {
        int count = _renderMeshQuery.CalculateEntityCount();
        if (count == 0)
        {
            Submit(ReadOnlySpan<RenderInstance>.Empty);
            return 0;
        }

        EnsureInstanceCapacity(count);
        RenderInstance[] buffer = _instanceScratch;
        int index = 0;

        var ltwHandle = _entityManager.GetComponentTypeHandle<LocalToWorld>(isReadOnly: true);
        var meshHandle = _entityManager.GetComponentTypeHandle<RenderMesh>(isReadOnly: true);
        var boundsHandle = _entityManager.GetComponentTypeHandle<RenderBounds>(isReadOnly: true);

        foreach (Chunk chunk in _renderMeshQuery.Chunks)
        {
            ReadOnlySpan<Entity> entities = chunk.Entities;
            Span<LocalToWorld> transforms = chunk.GetComponentData(ref ltwHandle);
            Span<RenderMesh> meshes = chunk.GetComponentData(ref meshHandle);
            bool hasBounds = chunk.Has<RenderBounds>();
            Span<RenderBounds> bounds = hasBounds ? chunk.GetComponentData(ref boundsHandle) : Span<RenderBounds>.Empty;

            for (int i = 0; i < entities.Length; i++)
            {
                buffer[index++] = new RenderInstance
                {
                    Entity = entities[i],
                    Transform = transforms[i],
                    Mesh = meshes[i],
                    Bounds = hasBounds ? bounds[i] : default,
                };
            }
        }

        if (_backend is IEcsGraphicsBatchBackend)
            buffer.AsSpan(0, index).Sort(default(RenderInstanceComparer));
        Submit(buffer.AsSpan(0, index));
        return index;
    }

    /// <summary>
    /// Frustum-culls <c>(LocalToWorld, RenderMesh)</c> entities directly inside 16 KiB chunks using 2-level
    /// <see cref="ChunkWorldRenderBounds"/> + 8-wide AVX2 SIMD <see cref="RenderCulling.CullBoundsToBitset"/>
    /// and submits visible instances with 0 B steady-state allocation.
    /// </summary>
    public int ExtractAndSubmit(in RenderCullingVolume volume)
    {
        int totalCount = _renderMeshQuery.CalculateEntityCount();
        if (totalCount == 0)
        {
            Submit(ReadOnlySpan<RenderInstance>.Empty);
            return 0;
        }

        EnsureInstanceCapacity(totalCount);
        RenderInstance[] buffer = _instanceScratch;
        int visible = 0;

        var ltwHandle = _entityManager.GetComponentTypeHandle<LocalToWorld>(isReadOnly: true);
        var meshHandle = _entityManager.GetComponentTypeHandle<RenderMesh>(isReadOnly: true);
        var boundsHandle = _entityManager.GetComponentTypeHandle<RenderBounds>(isReadOnly: true);
        ulong* bitset = stackalloc ulong[BitsetWordsPerChunk];

        foreach (Chunk chunk in _renderMeshQuery.Chunks)
        {
            bool hasBounds = chunk.Has<RenderBounds>();
            FrustumContainment chunkState = FrustumContainment.Intersecting;
            if (chunk.Has<ChunkWorldRenderBounds>())
            {
                ref readonly ChunkWorldRenderBounds cb = ref chunk.GetChunkComponentData<ChunkWorldRenderBounds>();
                if (cb.IsValid != 0)
                {
                    chunkState = volume.TestBounds(in cb.Value);
                    if (chunkState == FrustumContainment.Outside) continue;
                }
            }

            ReadOnlySpan<Entity> entities = chunk.Entities;
            Span<LocalToWorld> transforms = chunk.GetComponentData(ref ltwHandle);
            Span<RenderMesh> meshes = chunk.GetComponentData(ref meshHandle);

            if (!hasBounds)
            {
                // Default zero bounds test (matches legacy behavior: bounds = default).
                RenderBounds zeroBounds = default;
                if (!volume.IsVisible(in zeroBounds)) continue;
                for (int i = 0; i < entities.Length; i++)
                {
                    buffer[visible++] = new RenderInstance
                    {
                        Entity = entities[i],
                        Transform = transforms[i],
                        Mesh = meshes[i],
                        Bounds = default,
                    };
                }
                continue;
            }

            Span<RenderBounds> bounds = chunk.GetComponentData(ref boundsHandle);
            if (chunkState == FrustumContainment.Inside)
            {
                for (int i = 0; i < entities.Length; i++)
                {
                    buffer[visible++] = new RenderInstance
                    {
                        Entity = entities[i],
                        Transform = transforms[i],
                        Mesh = meshes[i],
                        Bounds = bounds[i],
                    };
                }
                continue;
            }

            int words = (entities.Length + 63) >> 6;
            if (RenderCulling.CullBoundsToBitset(bounds, in volume, bitset, words) == 0) continue;

            for (int w = 0; w < words; w++)
            {
                ulong bits = bitset[w];
                int baseIdx = w << 6;
                while (bits != 0)
                {
                    int bit = BitOperations.TrailingZeroCount(bits);
                    int i = baseIdx + bit;
                    buffer[visible++] = new RenderInstance
                    {
                        Entity = entities[i],
                        Transform = transforms[i],
                        Mesh = meshes[i],
                        Bounds = bounds[i],
                    };
                    bits &= bits - 1;
                }
            }
        }

        if (_backend is IEcsGraphicsBatchBackend)
            buffer.AsSpan(0, visible).Sort(default(RenderInstanceComparer));
        Submit(buffer.AsSpan(0, visible));
        return visible;
    }

    /// <summary>
    /// Zero-sort O(N) Entities.Graphics fast path for archetypes bucketed by shared
    /// <see cref="RenderMeshDescription"/>. Uses 2-level <see cref="ChunkWorldRenderBounds"/> +
    /// 8-wide AVX2 SIMD culling and parallel multi-core <see cref="JobScheduler"/> execution when
    /// chunk count >= 4 (0 B steady-state GC allocation).
    /// </summary>
    public int ExtractAndSubmitShared(in RenderCullingVolume volume, bool useParallel = true)
    {
        ReadOnlySpan<Archetype> archs = _sharedMeshQuery.GetMatchingArchetypesSpan();
        int totalChunks = 0;
        int totalEntities = 0;
        for (int a = 0; a < archs.Length; a++)
        {
            int ec = archs[a].EntityCount;
            if (ec == 0) continue;
            totalEntities += ec;
            totalChunks += archs[a].ChunkCount;
        }

        if (totalEntities == 0)
        {
            SubmitBatchesDirect(ReadOnlySpan<RenderBatch>.Empty, ReadOnlySpan<RenderInstance>.Empty);
            return 0;
        }

        EnsureChunkScratchCapacity(totalChunks);
        EnsureBatchCapacity(archs.Length);

        // Build flat chunk schedule grouped by archetype (hence already grouped by RenderMeshDescription -> ZERO sort!).
        int chunkCursor = 0;
        int archCount = archs.Length;
        for (int a = 0; a < archCount; a++)
        {
            Archetype arch = archs[a];
            if (arch.EntityCount == 0) continue;
            RenderMesh meshMeta = _entityManager.GetSharedComponent<RenderMeshDescription>(arch).ToRenderMesh();
            int cc = arch.ChunkCount;
            for (int ci = 0; ci < cc; ci++)
            {
                Chunk c = arch.GetChunk(ci);
                if (c.Count == 0) continue;
                _chunkList[chunkCursor] = c;
                _chunkMeshMeta[chunkCursor] = meshMeta;
                chunkCursor++;
            }
        }

        int activeChunks = chunkCursor;
        var ltwHandle = _entityManager.GetComponentTypeHandle<LocalToWorld>(isReadOnly: true);
        var boundsHandle = _entityManager.GetComponentTypeHandle<RenderBounds>(isReadOnly: true);

        // Pass 1: Parallel 2-level + 8-wide AVX2 SIMD culling (fills visible count & bitset per chunk).
        var cullJob = new SharedChunkCullJob
        {
            Chunks = _chunkList,
            BoundsHandle = boundsHandle,
            Volume = volume,
            VisibleCounts = _chunkVisibleCounts,
            VisibleBitsets = _chunkVisibleBitsets,
            TriviallyInside = _chunkTriviallyInside,
        };

        bool runParallel = useParallel && activeChunks >= 4 && JobScheduler.WorkerCount > 0;
        if (runParallel)
        {
            int batchSize = Math.Max(1, activeChunks / (Math.Max(1, JobScheduler.WorkerCount) * 2));
            JobScheduler.ScheduleParallelFor(ref cullJob, activeChunks, batchSize).Complete();
        }
        else
        {
            for (int c = 0; c < activeChunks; c++) cullJob.Execute(c);
        }

        // Prefix sum across chunks -> exact output offsets & zero-sort RenderBatch ranges!
        int totalVisible = 0;
        int batchCount = 0;
        int chunkIdx = 0;
        for (int a = 0; a < archCount; a++)
        {
            Archetype arch = archs[a];
            if (arch.EntityCount == 0) continue;

            int batchFirst = totalVisible;
            int cc = arch.ChunkCount;
            for (int ci = 0; ci < cc; ci++)
            {
                if (arch.GetChunk(ci).Count == 0) continue;
                _chunkOutputOffsets[chunkIdx] = totalVisible;
                totalVisible += _chunkVisibleCounts[chunkIdx];
                chunkIdx++;
            }

            int batchInstanceCount = totalVisible - batchFirst;
            if (batchInstanceCount > 0)
            {
                RenderBatchKey key = _entityManager.GetSharedComponent<RenderMeshDescription>(arch).BatchKey;
                // Merge adjacent batches if multiple archetypes share the exact same (Mesh, Material, Layer)
                // (e.g., one archetype with RenderBounds and another with additional gameplay components).
                if (batchCount > 0 && _batchScratch[batchCount - 1].Key == key)
                {
                    RenderBatch prev = _batchScratch[batchCount - 1];
                    _batchScratch[batchCount - 1] = new RenderBatch(key, prev.FirstInstance, prev.InstanceCount + batchInstanceCount);
                }
                else
                {
                    EnsureBatchCapacity(batchCount + 1);
                    _batchScratch[batchCount++] = new RenderBatch(key, batchFirst, batchInstanceCount);
                }
            }
        }

        if (totalVisible == 0)
        {
            SubmitBatchesDirect(ReadOnlySpan<RenderBatch>.Empty, ReadOnlySpan<RenderInstance>.Empty);
            return 0;
        }

        EnsureInstanceCapacity(totalVisible);

        // Pass 2: Parallel scatter of visible RenderInstances directly into contiguous per-batch ranges.
        fixed (RenderInstance* outPtr = _instanceScratch)
        {
            var packJob = new SharedChunkPackJob
            {
                Chunks = _chunkList,
                ChunkMeshes = _chunkMeshMeta,
                LtwHandle = ltwHandle,
                BoundsHandle = boundsHandle,
                VisibleCounts = _chunkVisibleCounts,
                OutputOffsets = _chunkOutputOffsets,
                VisibleBitsets = _chunkVisibleBitsets,
                TriviallyInside = _chunkTriviallyInside,
                Output = outPtr,
            };

            if (runParallel)
            {
                int batchSize = Math.Max(1, activeChunks / (Math.Max(1, JobScheduler.WorkerCount) * 2));
                JobScheduler.ScheduleParallelFor(ref packJob, activeChunks, batchSize).Complete();
            }
            else
            {
                for (int c = 0; c < activeChunks; c++) packJob.Execute(c);
            }
        }

        SubmitBatchesDirect(_batchScratch.AsSpan(0, batchCount), _instanceScratch.AsSpan(0, totalVisible));
        return totalVisible;
    }

    private struct SharedChunkCullJob : IJobParallelFor
    {
        public Chunk* Chunks;
        public ComponentTypeHandle<RenderBounds> BoundsHandle;
        public RenderCullingVolume Volume;
        public int* VisibleCounts;
        public ulong* VisibleBitsets;
        public byte* TriviallyInside;

        public void Execute(int chunkIndex)
        {
            Chunk chunk = Chunks[chunkIndex];
            int count = chunk.Count;
            if (count == 0)
            {
                VisibleCounts[chunkIndex] = 0;
                TriviallyInside[chunkIndex] = 0;
                return;
            }

            if (chunk.Has<ChunkWorldRenderBounds>())
            {
                ref readonly ChunkWorldRenderBounds cb = ref chunk.GetChunkComponentData<ChunkWorldRenderBounds>();
                if (cb.IsValid != 0)
                {
                    FrustumContainment state = Volume.TestBounds(in cb.Value);
                    if (state == FrustumContainment.Outside)
                    {
                        VisibleCounts[chunkIndex] = 0;
                        TriviallyInside[chunkIndex] = 0;
                        return;
                    }
                    if (state == FrustumContainment.Inside)
                    {
                        VisibleCounts[chunkIndex] = count;
                        TriviallyInside[chunkIndex] = 1;
                        return;
                    }
                }
            }

            if (!chunk.Has<RenderBounds>())
            {
                RenderBounds zeroBounds = default;
                bool vis = Volume.IsVisible(in zeroBounds);
                VisibleCounts[chunkIndex] = vis ? count : 0;
                TriviallyInside[chunkIndex] = vis ? (byte)1 : (byte)0;
                return;
            }

            TriviallyInside[chunkIndex] = 0;
            var handle = BoundsHandle;
            Span<RenderBounds> bounds = chunk.GetComponentData(ref handle);
            ulong* bitset = VisibleBitsets + chunkIndex * BitsetWordsPerChunk;
            int words = (count + 63) >> 6;
            VisibleCounts[chunkIndex] = RenderCulling.CullBoundsToBitset(bounds, in Volume, bitset, words);
        }
    }

    private struct SharedChunkPackJob : IJobParallelFor
    {
        public Chunk* Chunks;
        public RenderMesh* ChunkMeshes;
        public ComponentTypeHandle<LocalToWorld> LtwHandle;
        public ComponentTypeHandle<RenderBounds> BoundsHandle;
        public int* VisibleCounts;
        public int* OutputOffsets;
        public ulong* VisibleBitsets;
        public byte* TriviallyInside;
        public RenderInstance* Output;

        public void Execute(int chunkIndex)
        {
            int visCount = VisibleCounts[chunkIndex];
            if (visCount == 0) return;

            Chunk chunk = Chunks[chunkIndex];
            RenderMesh mesh = ChunkMeshes[chunkIndex];
            ReadOnlySpan<Entity> entities = chunk.Entities;
            var ltwH = LtwHandle;
            Span<LocalToWorld> transforms = chunk.GetComponentData(ref ltwH);
            bool hasBounds = chunk.Has<RenderBounds>();
            var bndH = BoundsHandle;
            Span<RenderBounds> bounds = hasBounds ? chunk.GetComponentData(ref bndH) : Span<RenderBounds>.Empty;

            RenderInstance* dst = Output + OutputOffsets[chunkIndex];
            if (TriviallyInside[chunkIndex] != 0)
            {
                for (int i = 0; i < entities.Length; i++)
                {
                    dst[i] = new RenderInstance
                    {
                        Entity = entities[i],
                        Transform = transforms[i],
                        Mesh = mesh,
                        Bounds = hasBounds ? bounds[i] : default,
                    };
                }
                return;
            }

            ulong* bitset = VisibleBitsets + chunkIndex * BitsetWordsPerChunk;
            int words = (entities.Length + 63) >> 6;
            int outIdx = 0;
            for (int w = 0; w < words; w++)
            {
                ulong bits = bitset[w];
                int baseIdx = w << 6;
                while (bits != 0)
                {
                    int bit = BitOperations.TrailingZeroCount(bits);
                    int i = baseIdx + bit;
                    dst[outIdx++] = new RenderInstance
                    {
                        Entity = entities[i],
                        Transform = transforms[i],
                        Mesh = mesh,
                        Bounds = hasBounds ? bounds[i] : default,
                    };
                    bits &= bits - 1;
                }
            }
        }
    }

    private void Submit(ReadOnlySpan<RenderInstance> instances)
    {
        if (_backend is not IEcsGraphicsBatchBackend batches)
        {
            _backend.Submit(instances);
            return;
        }

        EnsureBatchCapacity(instances.Length);
        XEngineRhiGraphicsBackend.BuildBatches(instances, _batchScratch, out int batchCount);
        batches.SubmitBatches(_batchScratch.AsSpan(0, batchCount), instances);
    }

    private void SubmitBatchesDirect(ReadOnlySpan<RenderBatch> batches, ReadOnlySpan<RenderInstance> instances)
    {
        if (_backend is IEcsGraphicsBatchBackend batchBackend)
            batchBackend.SubmitBatches(batches, instances);
        else
            _backend.Submit(instances);
    }

    private void EnsureInstanceCapacity(int count)
    {
        if (_instanceScratch.Length >= count) return;
        int capacity = Math.Max(16, _instanceScratch.Length * 2);
        while (capacity < count) capacity *= 2;
        _instanceScratch = new RenderInstance[capacity];
    }

    private void EnsureBatchCapacity(int count)
    {
        if (_batchScratch.Length >= Math.Max(1, count)) return;
        int capacity = Math.Max(16, _batchScratch.Length * 2);
        while (capacity < count) capacity *= 2;
        _batchScratch = new RenderBatch[capacity];
    }

    private void EnsureChunkScratchCapacity(int requiredChunks)
    {
        if (_chunkScratchCapacity >= requiredChunks) return;
        FreeChunkScratch();
        int cap = Math.Max(64, requiredChunks * 2);
        _chunkList = (Chunk*)NativeMemory.AlignedAlloc((nuint)(cap * sizeof(Chunk)), 64);
        _chunkMeshMeta = (RenderMesh*)NativeMemory.AlignedAlloc((nuint)(cap * sizeof(RenderMesh)), 64);
        _chunkVisibleCounts = (int*)NativeMemory.AlignedAlloc((nuint)(cap * sizeof(int)), 64);
        _chunkOutputOffsets = (int*)NativeMemory.AlignedAlloc((nuint)(cap * sizeof(int)), 64);
        _chunkVisibleBitsets = (ulong*)NativeMemory.AlignedAlloc((nuint)(cap * BitsetWordsPerChunk * sizeof(ulong)), 64);
        _chunkTriviallyInside = (byte*)NativeMemory.AlignedAlloc((nuint)cap, 64);
        _chunkScratchCapacity = cap;
    }

    private void FreeChunkScratch()
    {
        if (_chunkList != null) { NativeMemory.AlignedFree(_chunkList); _chunkList = null; }
        if (_chunkMeshMeta != null) { NativeMemory.AlignedFree(_chunkMeshMeta); _chunkMeshMeta = null; }
        if (_chunkVisibleCounts != null) { NativeMemory.AlignedFree(_chunkVisibleCounts); _chunkVisibleCounts = null; }
        if (_chunkOutputOffsets != null) { NativeMemory.AlignedFree(_chunkOutputOffsets); _chunkOutputOffsets = null; }
        if (_chunkVisibleBitsets != null) { NativeMemory.AlignedFree(_chunkVisibleBitsets); _chunkVisibleBitsets = null; }
        if (_chunkTriviallyInside != null) { NativeMemory.AlignedFree(_chunkTriviallyInside); _chunkTriviallyInside = null; }
        _chunkScratchCapacity = 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        FreeChunkScratch();
    }
}
