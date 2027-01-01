using System;
using System.Diagnostics;
using XEngine.Collections;
using XEngine.Ecs;
using XEngine.Ecs.Graphics;
using XEngine.Jobs;
using XEngine.Vector;

namespace XEngine.Dots.VoxelWorld;

/// <summary>
/// Ring-priority unmanaged ECS streaming system that manages column entities around the active camera
/// focus, dispatches parallel AVX2 <see cref="TerrainGenJob"/> batches, and recycles far columns back
/// into <see cref="VoxelSlabPool"/> with 0 B steady-state allocation when stationary.
/// </summary>
public sealed unsafe class ChunkStreamingSystem : ISystem, IDisposable
{
    private readonly VoxelWorldMap _worldMap;
    private readonly VoxelWorldGenConfig _genConfig;
    private VoxelStreamingSettings _settings;

    private EntityQuery? _columnQuery;
    private Archetype? _columnArchetype;
    private NativeList<ColumnCoord> _ringOffsets;
    private int _builtRingRadius = -1;
    private bool _builtRingCircular;

    private NativeList<int> _genSlotsScratch;
    private NativeList<Entity> _unloadEntitiesScratch;
    private NativeList<ColumnCoord> _unloadCoordsScratch;
    private NativeList<int> _unloadMeshSlotsScratch;
    private NativeArray<nint> _genPtrsScratch;

    private ColumnCoord _focusColumn;
    private bool _focusInitialized;
    private bool _ringSatisfied;
    private bool _disposed;

    /// <summary>Optional callback fired on the main thread when a column unloads (meshSlot, cx, cz).</summary>
    public Action<int, int, int>? OnColumnUnloaded;

    /// <summary>Optional callback fired after columns finish generating so downstream systems can react.</summary>
    public Action<ReadOnlySpan<int>>? OnColumnsGenerated;

    public ChunkStreamingSystem(
        VoxelWorldMap worldMap,
        VoxelWorldGenConfig genConfig,
        VoxelStreamingSettings settings)
    {
        _worldMap = worldMap ?? throw new ArgumentNullException(nameof(worldMap));
        _genConfig = genConfig;
        _settings = settings;

        _ringOffsets = new NativeList<ColumnCoord>(256, Allocator.Persistent);
        _genSlotsScratch = new NativeList<int>(128, Allocator.Persistent);
        _unloadEntitiesScratch = new NativeList<Entity>(128, Allocator.Persistent);
        _unloadCoordsScratch = new NativeList<ColumnCoord>(128, Allocator.Persistent);
        _unloadMeshSlotsScratch = new NativeList<int>(128, Allocator.Persistent);
        _genPtrsScratch = new NativeArray<nint>(256, Allocator.Persistent);
    }

    public VoxelStreamingSettings Settings
    {
        get => _settings;
        set
        {
            _settings = value;
            _ringSatisfied = false;
        }
    }

    public ColumnCoord FocusColumn => _focusColumn;
    public int LoadedColumnCount => _worldMap.LoadedColumnCount;
    public int LastGeneratedCount { get; private set; }
    public int LastUnloadedCount { get; private set; }
    public double LastGenMs { get; private set; }
    public long TotalColumnsGenerated { get; private set; }
    public long TotalColumnsUnloaded { get; private set; }

    public void SetFocusWorldPosition(Float3 worldPos)
    {
        ColumnCoord next = VoxelCoords.WorldToColumn(worldPos);
        if (!_focusInitialized || next != _focusColumn)
        {
            _focusColumn = next;
            _focusInitialized = true;
            _ringSatisfied = false;
        }
    }

    public void OnCreate(ref SystemState state)
    {
        EnsureQueryAndArchetype(state.EntityManager);
        EnsureRingOffsets();
    }

    private void EnsureQueryAndArchetype(EntityManager em)
    {
        _columnArchetype ??= em.CreateArchetype(
            ComponentType.ReadWrite<VoxelColumnComponent>(),
            ComponentType.ReadWrite<RenderBounds>(),
            ComponentType.ReadWrite<ChunkWorldRenderBounds>());
        _columnQuery ??= em.Query(new EntityQueryBuilder()
            .WithAll<VoxelColumnComponent>()
            .WithAll<RenderBounds>()
            .WithAll<ChunkWorldRenderBounds>()
            .Build()).Inner;
    }

    public void OnUpdate(ref SystemState state)
    {
        if (_disposed) return;
        if (!_focusInitialized)
        {
            _focusColumn = new ColumnCoord(0, 0);
            _focusInitialized = true;
        }

        LastGeneratedCount = 0;
        LastUnloadedCount = 0;
        LastGenMs = 0.0;

        // 0 B/frame steady-state fast path once the active ring is completely populated.
        if (_ringSatisfied)
            return;

        EnsureRingOffsets();
        EntityManager em = state.EntityManager;

        // 1. Unload columns beyond the hysteresis radius.
        UnloadFarColumns(em);

        // 2. Load nearest missing columns within budget and run parallel AVX2 TerrainGenJob.
        int generated = GenerateMissingColumns(em, _settings.MaxGenColumnsPerFrame);

        if (generated == 0 && LastUnloadedCount == 0)
            _ringSatisfied = true;
    }

    /// <summary>
    /// Synchronously generates every column inside the configured ring around <paramref name="center"/>
    /// in parallel batches — used for world bootstrap and deterministic large-world benchmarks.
    /// </summary>
    public int StreamRingImmediate(EntityManager em, ColumnCoord center, int radius, bool circular = true)
    {
        _focusColumn = center;
        _focusInitialized = true;
        _settings.ViewDistance = radius;
        _settings.CircularRing = circular;
        _ringSatisfied = false;
        EnsureRingOffsets();

        EnsureQueryAndArchetype(em);

        UnloadFarColumns(em);
        int generated = GenerateMissingColumns(em, int.MaxValue);
        _ringSatisfied = true;
        return generated;
    }

    private void UnloadFarColumns(EntityManager em)
    {
        if (_columnQuery == null || _columnQuery.CalculateEntityCount() == 0)
            return;

        int unloadR = _settings.ViewDistance + Math.Max(1, _settings.UnloadHysteresis);
        int unloadR2 = unloadR * unloadR;

        _unloadEntitiesScratch.Clear();
        _unloadCoordsScratch.Clear();
        _unloadMeshSlotsScratch.Clear();

        var colHandle = em.GetComponentTypeHandle<VoxelColumnComponent>(isReadOnly: true);
        foreach (Chunk chunk in _columnQuery.Chunks)
        {
            ReadOnlySpan<Entity> entities = chunk.Entities;
            Span<VoxelColumnComponent> cols = chunk.GetComponentData(ref colHandle);
            for (int i = 0; i < cols.Length; i++)
            {
                int dx = cols[i].ChunkX - _focusColumn.X;
                int dz = cols[i].ChunkZ - _focusColumn.Z;
                bool outside = _settings.CircularRing
                    ? (dx * dx + dz * dz > unloadR2)
                    : (Math.Abs(dx) > unloadR || Math.Abs(dz) > unloadR);
                if (outside)
                {
                    _unloadEntitiesScratch.Add(entities[i]);
                    _unloadCoordsScratch.Add(new ColumnCoord(cols[i].ChunkX, cols[i].ChunkZ));
                    _unloadMeshSlotsScratch.Add(cols[i].MeshSlot);
                }
            }
        }

        int count = _unloadEntitiesScratch.Length;
        if (count == 0) return;

        for (int i = 0; i < count; i++)
        {
            ColumnCoord cc = _unloadCoordsScratch[i];
            int meshSlot = _unloadMeshSlotsScratch[i];
            OnColumnUnloaded?.Invoke(meshSlot, cc.X, cc.Z);
            _worldMap.ReleaseColumn(cc.X, cc.Z);
            em.DestroyEntity(_unloadEntitiesScratch[i]);
        }

        LastUnloadedCount = count;
        TotalColumnsUnloaded += count;
    }

    private int GenerateMissingColumns(EntityManager em, int maxBudget)
    {
        _genSlotsScratch.Clear();
        EnsureQueryAndArchetype(em);
        int ringLen = _ringOffsets.Length;
        int lod1Dist2 = _settings.Lod1StartDistance * _settings.Lod1StartDistance;

        for (int i = 0; i < ringLen && _genSlotsScratch.Length < maxBudget; i++)
        {
            ColumnCoord off = _ringOffsets[i];
            int cx = _focusColumn.X + off.X;
            int cz = _focusColumn.Z + off.Z;
            if (_worldMap.ContainsColumn(cx, cz))
                continue;

            int slot = _worldMap.AllocateColumn(cx, cz);
            VoxelColumnStorage* col = _worldMap.GetColumnPtr(slot);
            byte lod = (off.X * off.X + off.Z * off.Z >= lod1Dist2) ? (byte)1 : (byte)0;
            col->LodLevel = lod;

            Entity entity = em.CreateEntity(_columnArchetype!);
            em.SetComponent(entity, new VoxelColumnComponent
            {
                ChunkX = cx,
                ChunkZ = cz,
                StorageSlot = slot,
                MeshSlot = -1,
                LodLevel = lod,
            });
            em.SetComponent(entity, new RenderBounds
            {
                Center = new Float3(cx * 16f + 8f, VoxelCoords.WorldHeight * 0.5f, cz * 16f + 8f),
                Extents = new Float3(8f, VoxelCoords.WorldHeight * 0.5f, 8f),
            });

            _genSlotsScratch.Add(slot);
        }

        int count = _genSlotsScratch.Length;
        if (count == 0)
            return 0;

        if (_genPtrsScratch.Length < count)
        {
            _genPtrsScratch.Dispose();
            int cap = Math.Max(count, _genPtrsScratch.Length * 2);
            _genPtrsScratch = new NativeArray<nint>(cap, Allocator.Persistent);
        }

        for (int i = 0; i < count; i++)
            _genPtrsScratch[i] = (nint)_worldMap.GetColumnPtr(_genSlotsScratch[i]);

        long t0 = Stopwatch.GetTimestamp();
        var job = new TerrainGenJob
        {
            ColumnSlots = (VoxelColumnStorage**)_genPtrsScratch.GetUnsafePtr(),
            Count = count,
            Slabs = _worldMap.SlabPool.AsHandle(),
            Config = _genConfig,
        };
        int batchSize = count >= 64 ? 4 : 1;
        JobHandle handle = JobScheduler.ScheduleParallelFor(ref job, count, batchSize);
        handle.Complete();
        LastGenMs = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;

        // Refresh 2-level chunk world bounds so AVX2 frustum culling stays exact.
        if (_columnQuery != null)
            RenderCulling.UpdateChunkWorldBounds(em, _columnQuery, force: false);

        // Notify neighbor columns to refresh border seams ONLY inside the inner streaming zone (skip outer horizon rim
        // in fog so continuous gliding doesn't redundantly re-mesh & re-upload 2x2 regions 180m+ away!).
        int rimThreshold = Math.Max(0, _settings.ViewDistance - 2);
        int rimThreshold2 = rimThreshold * rimThreshold;
        for (int i = 0; i < count; i++)
        {
            VoxelColumnStorage* col = _worldMap.GetColumnPtr(_genSlotsScratch[i]);
            int dx = col->ChunkX - _focusColumn.X;
            int dz = col->ChunkZ - _focusColumn.Z;
            if (dx * dx + dz * dz >= rimThreshold2) continue;
            MarkAdjacentBorderDirty(col->ChunkX - 1, col->ChunkZ);
            MarkAdjacentBorderDirty(col->ChunkX + 1, col->ChunkZ);
            MarkAdjacentBorderDirty(col->ChunkX, col->ChunkZ - 1);
            MarkAdjacentBorderDirty(col->ChunkX, col->ChunkZ + 1);
        }

        LastGeneratedCount = count;
        TotalColumnsGenerated += count;

        if (OnColumnsGenerated != null)
            OnColumnsGenerated(_genSlotsScratch.AsSpan());

        return count;
    }

    private void MarkAdjacentBorderDirty(int cx, int cz)
    {
        if (!_worldMap.TryGetColumnSlot(cx, cz, out int slot)) return;
        VoxelColumnStorage* col = _worldMap.GetColumnPtr(slot);
        if (col->State >= ColumnGenState.Meshed)
            col->DirtySubMask = 0xFF;
    }

    private void EnsureRingOffsets()
    {
        int r = Math.Max(0, _settings.ViewDistance);
        if (_builtRingRadius == r && _builtRingCircular == _settings.CircularRing)
            return;

        _ringOffsets.Clear();
        int r2 = r * r;
        for (int dz = -r; dz <= r; dz++)
        {
            for (int dx = -r; dx <= r; dx++)
            {
                if (_settings.CircularRing && dx * dx + dz * dz > r2)
                    continue;
                _ringOffsets.Add(new ColumnCoord(dx, dz));
            }
        }

        // In-place insertion/heapsort by distance squared so nearest chunks always stream first (0 B managed alloc).
        SortOffsetsByDistance(_ringOffsets.AsSpan());
        _builtRingRadius = r;
        _builtRingCircular = _settings.CircularRing;
    }

    private static void SortOffsetsByDistance(Span<ColumnCoord> span)
    {
        int n = span.Length;
        for (int i = n / 2 - 1; i >= 0; i--) SiftDown(span, i, n);
        for (int end = n - 1; end > 0; end--)
        {
            (span[0], span[end]) = (span[end], span[0]);
            SiftDown(span, 0, end);
        }
    }

    private static void SiftDown(Span<ColumnCoord> span, int root, int count)
    {
        while (true)
        {
            int left = (root << 1) + 1;
            if (left >= count) break;
            int swap = root;
            if (DistKey(span[swap]) < DistKey(span[left])) swap = left;
            int right = left + 1;
            if (right < count && DistKey(span[swap]) < DistKey(span[right])) swap = right;
            if (swap == root) break;
            (span[root], span[swap]) = (span[swap], span[root]);
            root = swap;
        }
    }

    private static int DistKey(ColumnCoord c) => c.X * c.X + c.Z * c.Z;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_ringOffsets.IsCreated) _ringOffsets.Dispose();
        if (_genSlotsScratch.IsCreated) _genSlotsScratch.Dispose();
        if (_unloadEntitiesScratch.IsCreated) _unloadEntitiesScratch.Dispose();
        if (_unloadCoordsScratch.IsCreated) _unloadCoordsScratch.Dispose();
        if (_unloadMeshSlotsScratch.IsCreated) _unloadMeshSlotsScratch.Dispose();
        if (_genPtrsScratch.IsCreated) _genPtrsScratch.Dispose();
    }
}
