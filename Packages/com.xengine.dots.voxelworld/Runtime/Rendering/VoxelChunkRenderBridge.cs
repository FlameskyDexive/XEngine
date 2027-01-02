using System;
using System.Collections.Generic;
using System.Diagnostics;
using XEngine.Collections;
using XEngine.Ecs;
using XEngine.Ecs.Graphics;
using XEngine.Jobs;
using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Dots.VoxelWorld;

/// <summary>
/// Zero-GameObject 3-pass DOTS voxel rendering bridge (Opaque + Alpha-Cutout + Translucent Water/Lava)
/// with 2x2 Column Region GPU Mesh Batching (32x128x32 super-chunks -> 75% fewer Color &amp; Shadow draw calls),
/// quantized static shadow-ring invariance (unlocking XEngine's native whole-atlas static shadow cache),
/// 2-stage cross-chunk lighting, parallel smooth-lit <see cref="GreedyMeshingJob"/>, and time-budgeted GPU uploads
/// with 0 B/frame steady-state allocation.
/// </summary>
public sealed unsafe class VoxelChunkRenderBridge : IDisposable
{
    private readonly VoxelWorldMap _worldMap;
    private readonly VoxelMeshBufferPool _meshPool;
    private Material? _terrainMaterial;
    private Material? _cutoutMaterial;
    private Material? _waterMaterial;

    // Per-column mesh buffer slots (16x128x16, meshed in parallel by GreedyMeshingJob)
    private readonly List<ColumnGpuSlot> _colSlots = new(1024);
    private readonly Stack<int> _freeColSlots = new(1024);

    // 2x2 Column Region GPU Mesh slots (32x128x32 super-chunks submitted to RenderPipeline -> 4x fewer draw calls!)
    private readonly List<RegionGpuSlot> _regionSlots = new(512);
    private readonly Stack<int> _freeRegionSlots = new(256);
    private readonly Dictionary<long, int> _regionLookup = new(512);

    private readonly List<ChunkMeshRenderable> _shadowRingCasters = new(128);
    private readonly List<ChunkMeshRenderable> _visibleOpaque = new(512);
    private readonly List<ChunkMeshRenderable> _visibleCutout = new(512);
    private readonly List<ChunkMeshRenderable> _visibleWater = new(256);

    private int _shadowRingBx = int.MinValue;
    private int _shadowRingBz = int.MinValue;
    private float _shadowRingDist = -1f;
    private ulong _gpuTopologyVersion = 1;
    private ulong _shadowRingBuiltVersion;
    private ulong _nextShadowCasterVersion = 1;

    private NativeList<nint> _lightBatchScratch;
    private NativeList<nint> _crossLightBatchScratch;
    private NativeList<nint> _crossPass2Scratch;
    private NativeList<byte> _crossChangedScratch;
    private NativeList<int> _visitStamps;
    private int _visitEpoch = 1;
    private NativeList<ColumnMeshTask> _meshTaskScratch;
    private readonly List<(int Priority, int Dist2, int Slot, int EntityChunk, int EntityIdx)> _meshCandidates = new(256);
    private readonly List<(int Priority, int Dist2, int RegionSlot)> _uploadRegionCandidates = new(256);

    private bool _attached;
    private bool _disposed;

    public VoxelChunkRenderBridge(VoxelWorldMap worldMap, VoxelMeshBufferPool meshPool)
    {
        _worldMap = worldMap ?? throw new ArgumentNullException(nameof(worldMap));
        _meshPool = meshPool ?? throw new ArgumentNullException(nameof(meshPool));
        _lightBatchScratch = new NativeList<nint>(256, Allocator.Persistent);
        _crossLightBatchScratch = new NativeList<nint>(512, Allocator.Persistent);
        _crossPass2Scratch = new NativeList<nint>(512, Allocator.Persistent);
        _crossChangedScratch = new NativeList<byte>(512, Allocator.Persistent);
        _visitStamps = new NativeList<int>(4096, Allocator.Persistent);
        _meshTaskScratch = new NativeList<ColumnMeshTask>(256, Allocator.Persistent);
    }

    public int UploadedColumnCount { get; private set; }
    public int VisibleColumnCount { get; private set; }
    public int CulledColumnCount { get; private set; }
    public int ActiveRegionCount => _regionLookup.Count;
    public int VisibleOpaqueDraws => _visibleOpaque.Count;
    public int VisibleCutoutDraws => _visibleCutout.Count;
    public int VisibleWaterDraws => _visibleWater.Count;
    public long TotalOpaqueTriangles { get; private set; }
    public long TotalCutoutTriangles { get; private set; }
    public long TotalWaterTriangles { get; private set; }
    public double LastLightMs { get; private set; }
    public double LastMeshMs { get; private set; }
    public double LastUploadMs { get; private set; }
    public double LastCullMs { get; private set; }
    public int LastMeshedColumns { get; private set; }
    public int LastUploadedColumns { get; private set; }

    public void SetMaterials(Material terrainMaterial, Material cutoutMaterial, Material waterMaterial)
    {
        _terrainMaterial = terrainMaterial ?? throw new ArgumentNullException(nameof(terrainMaterial));
        _cutoutMaterial = cutoutMaterial ?? throw new ArgumentNullException(nameof(cutoutMaterial));
        _waterMaterial = waterMaterial ?? throw new ArgumentNullException(nameof(waterMaterial));
        for (int i = 0; i < _regionSlots.Count; i++)
        {
            _regionSlots[i].OpaqueRenderable.SetMaterial(terrainMaterial);
            _regionSlots[i].CutoutRenderable.SetMaterial(cutoutMaterial);
            _regionSlots[i].WaterRenderable.SetMaterial(waterMaterial);
        }
    }

    public void AttachToRenderPipeline()
    {
        if (_attached || _disposed) return;
        RenderPipeline.OnCollectAdditionalRenderables += CollectIntoPipeline;
        _attached = true;
    }

    public void DetachFromRenderPipeline()
    {
        if (!_attached) return;
        RenderPipeline.OnCollectAdditionalRenderables -= CollectIntoPipeline;
        _attached = false;
    }

    public void ReleaseColumnMesh(int colSlotIndex)
    {
        if (colSlotIndex < 0 || colSlotIndex >= _colSlots.Count) return;
        ColumnGpuSlot col = _colSlots[colSlotIndex];
        if (!col.InUse) return;

        if (col.MeshBufferSlot >= 0)
        {
            _meshPool.ReleaseSlot(col.MeshBufferSlot);
            col.MeshBufferSlot = -1;
        }

        int regIdx = col.RegionSlotIndex;
        if (regIdx >= 0 && regIdx < _regionSlots.Count)
        {
            RegionGpuSlot reg = _regionSlots[regIdx];
            if (reg.InUse && reg.ChildColSlots[col.ChildSlot] == colSlotIndex)
            {
                reg.ChildColSlots[col.ChildSlot] = -1;
                reg.ActiveChildCount = Math.Max(0, reg.ActiveChildCount - 1);
                if (reg.ActiveChildCount == 0)
                {
                    ReleaseRegionSlot(regIdx);
                }
                else
                {
                    reg.NeedsUpload = true;
                }
            }
        }

        col.RegionSlotIndex = -1;
        col.InUse = false;
        UploadedColumnCount = Math.Max(0, UploadedColumnCount - 1);
        _freeColSlots.Push(colSlotIndex);
    }

    private void ReleaseRegionSlot(int regIdx)
    {
        RegionGpuSlot reg = _regionSlots[regIdx];
        if (!reg.InUse) return;

        TotalOpaqueTriangles -= reg.OpaqueTriangles;
        TotalCutoutTriangles -= reg.CutoutTriangles;
        TotalWaterTriangles -= reg.WaterTriangles;
        reg.OpaqueTriangles = 0;
        reg.CutoutTriangles = 0;
        reg.WaterTriangles = 0;

        reg.HasOpaque = false;
        reg.HasCutout = false;
        reg.HasWater = false;
        reg.OpaqueSig = 0;
        reg.CutoutSig = 0;
        reg.WaterSig = 0;
        reg.OpaqueInShadowRing = false;
        reg.CutoutInShadowRing = false;
        reg.OpaqueRenderable.SetShadowCasting(false);
        reg.CutoutRenderable.SetShadowCasting(false);
        reg.NeedsUpload = false;
        reg.ActiveChildCount = 0;
        reg.InUse = false;

        _regionLookup.Remove(VoxelCoords.PackColumnKey(reg.RegionX, reg.RegionZ));
        _freeRegionSlots.Push(regIdx);
        _gpuTopologyVersion++;
    }

    public int ProcessDirtyColumns(
        EntityManager em,
        EntityQuery columnQuery,
        ColumnCoord focus,
        int lod1StartDist,
        int maxMeshPerFrame,
        int maxUploadPerFrame,
        bool uploadToGpu = true,
        double maxUploadMs = double.PositiveInfinity)
    {
        _lightBatchScratch.Clear();
        _crossLightBatchScratch.Clear();
        _crossPass2Scratch.Clear();
        _meshTaskScratch.Clear();
        LastLightMs = 0;
        LastMeshMs = 0;
        LastUploadMs = 0;
        LastMeshedColumns = 0;
        LastUploadedColumns = 0;

        int lod1Dist2 = lod1StartDist * lod1StartDist;
        var colHandle = em.GetComponentTypeHandle<VoxelColumnComponent>(isReadOnly: false);

        foreach (Chunk chunk in columnQuery.Chunks)
        {
            Span<VoxelColumnComponent> cols = chunk.GetComponentData(ref colHandle);
            for (int i = 0; i < cols.Length; i++)
            {
                ref VoxelColumnComponent c = ref cols[i];
                VoxelColumnStorage* storage = _worldMap.GetColumnPtr(c.StorageSlot);
                if (storage == null || storage->ActiveFlag == 0) continue;

                int dx = c.ChunkX - focus.X;
                int dz = c.ChunkZ - focus.Z;
                byte desiredLod = (dx * dx + dz * dz >= lod1Dist2) ? (byte)1 : (byte)0;
                if (storage->LodLevel != desiredLod)
                {
                    storage->LodLevel = desiredLod;
                    storage->DirtySubMask = 0xFF;
                    c.LodLevel = desiredLod;
                }

                if (storage->LightDirty != 0 && _lightBatchScratch.Length < maxMeshPerFrame)
                    _lightBatchScratch.Add((nint)storage);
            }
        }

        // 1. Two-stage O(N) parallel Cross-Chunk Lighting (0 B GC)
        if (_lightBatchScratch.Length > 0)
        {
            long t0 = Stopwatch.GetTimestamp();
            int lightN = _lightBatchScratch.Length;
            var lightJob = new ChunkLightJob
            {
                ColumnSlots = (VoxelColumnStorage**)_lightBatchScratch.GetUnsafePtr(),
                Count = lightN,
                Slabs = _worldMap.SlabPool.AsHandle(),
            };
            JobScheduler.ScheduleParallelFor(ref lightJob, lightN, lightN >= 64 ? 8 : 1).Complete();

            int epoch = ++_visitEpoch;
            for (int i = 0; i < lightN; i++)
            {
                VoxelColumnStorage* st = (VoxelColumnStorage*)_lightBatchScratch[i];
                TryAddStampedColumn(st->ChunkX, st->ChunkZ, epoch, ref _crossLightBatchScratch);
                TryAddStampedColumn(st->ChunkX - 1, st->ChunkZ, epoch, ref _crossLightBatchScratch);
                TryAddStampedColumn(st->ChunkX + 1, st->ChunkZ, epoch, ref _crossLightBatchScratch);
                TryAddStampedColumn(st->ChunkX, st->ChunkZ - 1, epoch, ref _crossLightBatchScratch);
                TryAddStampedColumn(st->ChunkX, st->ChunkZ + 1, epoch, ref _crossLightBatchScratch);
            }

            int crossN = _crossLightBatchScratch.Length;
            if (crossN > 0)
            {
                _crossChangedScratch.Resize(crossN, true);
                VoxelWorldMapReader reader = _worldMap.AsReader();
                VoxelSlabPoolHandle slabHandle = _worldMap.SlabPool.AsHandle();
                int pass1Changed = 0;
                var crossJob1 = new CrossChunkLightJob
                {
                    ColumnSlots = (VoxelColumnStorage**)_crossLightBatchScratch.GetUnsafePtr(),
                    Count = crossN,
                    WorldMap = reader,
                    Slabs = slabHandle,
                    ChangedFlags = (byte*)_crossChangedScratch.GetUnsafePtr(),
                    TotalChanged = &pass1Changed,
                };
                JobScheduler.ScheduleParallelFor(ref crossJob1, crossN, crossN >= 64 ? 8 : 1).Complete();

                if (pass1Changed > 0)
                {
                    int epoch2 = ++_visitEpoch;
                    byte* flags = (byte*)_crossChangedScratch.GetUnsafePtr();
                    for (int i = 0; i < crossN; i++)
                    {
                        if (flags[i] == 0) continue;
                        VoxelColumnStorage* st = (VoxelColumnStorage*)_crossLightBatchScratch[i];
                        TryAddStampedColumn(st->ChunkX - 1, st->ChunkZ, epoch2, ref _crossPass2Scratch);
                        TryAddStampedColumn(st->ChunkX + 1, st->ChunkZ, epoch2, ref _crossPass2Scratch);
                        TryAddStampedColumn(st->ChunkX, st->ChunkZ - 1, epoch2, ref _crossPass2Scratch);
                        TryAddStampedColumn(st->ChunkX, st->ChunkZ + 1, epoch2, ref _crossPass2Scratch);
                    }

                    int p2N = _crossPass2Scratch.Length;
                    if (p2N > 0)
                    {
                        var crossJob2 = new CrossChunkLightJob
                        {
                            ColumnSlots = (VoxelColumnStorage**)_crossPass2Scratch.GetUnsafePtr(),
                            Count = p2N,
                            WorldMap = reader,
                            Slabs = slabHandle,
                        };
                        JobScheduler.ScheduleParallelFor(ref crossJob2, p2N, p2N >= 64 ? 8 : 1).Complete();
                    }
                }
            }

            LastLightMs = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
        }

        // Collect dirty columns for parallel meshing (brand-new closest columns first!)
        _meshCandidates.Clear();
        int chunkOrdinal = 0;
        foreach (Chunk chunk in columnQuery.Chunks)
        {
            Span<VoxelColumnComponent> cols = chunk.GetComponentData(ref colHandle);
            for (int i = 0; i < cols.Length; i++)
            {
                ref VoxelColumnComponent c = ref cols[i];
                VoxelColumnStorage* storage = _worldMap.GetColumnPtr(c.StorageSlot);
                if (storage == null || storage->ActiveFlag == 0) continue;

                bool needsMesh = (storage->DirtySubMask != 0 || storage->State < ColumnGenState.Meshed);
                if (needsMesh)
                {
                    int dx = c.ChunkX - focus.X;
                    int dz = c.ChunkZ - focus.Z;
                    int dist2 = dx * dx + dz * dz;
                    bool brandNew = c.MeshSlot < 0 || !_colSlots[c.MeshSlot].HasEverMeshed;
                    _meshCandidates.Add((brandNew ? 0 : 1, dist2, c.StorageSlot, chunkOrdinal, i));
                }
            }
            chunkOrdinal++;
        }

        if (_meshCandidates.Count > 0)
        {
            if (_meshCandidates.Count > maxMeshPerFrame)
            {
                _meshCandidates.Sort(static (a, b) =>
                {
                    int p = a.Priority.CompareTo(b.Priority);
                    return p != 0 ? p : a.Dist2.CompareTo(b.Dist2);
                });
            }

            int takeMesh = Math.Min(_meshCandidates.Count, maxMeshPerFrame);
            int meshEpoch = ++_visitEpoch;
            for (int m = 0; m < takeMesh; m++)
            {
                int stSlot = _meshCandidates[m].Slot;
                if (stSlot >= _visitStamps.Length)
                    _visitStamps.Resize(Math.Max(stSlot + 256, _visitStamps.Length * 2), true);
                _visitStamps[stSlot] = meshEpoch;
            }

            foreach (Chunk chunk in columnQuery.Chunks)
            {
                Span<VoxelColumnComponent> cols = chunk.GetComponentData(ref colHandle);
                for (int i = 0; i < cols.Length && _meshTaskScratch.Length < takeMesh; i++)
                {
                    ref VoxelColumnComponent c = ref cols[i];
                    if (c.StorageSlot >= _visitStamps.Length || _visitStamps[c.StorageSlot] != meshEpoch)
                        continue;

                    VoxelColumnStorage* storage = _worldMap.GetColumnPtr(c.StorageSlot);
                    if (c.MeshSlot < 0)
                        c.MeshSlot = AcquireColumnSlot(c.ChunkX, c.ChunkZ);

                    ColumnGpuSlot colSlot = _colSlots[c.MeshSlot];
                    colSlot.HasEverMeshed = true;
                    ColumnMeshBuffers* buf = _meshPool.GetBufferPtr(colSlot.MeshBufferSlot);
                    _meshTaskScratch.Add(new ColumnMeshTask
                    {
                        Column = storage,
                        Output = buf,
                        SubMask = storage->DirtySubMask == 0 ? (byte)0xFF : storage->DirtySubMask,
                        LodLevel = storage->LodLevel,
                    });

                    if (colSlot.RegionSlotIndex >= 0)
                        _regionSlots[colSlot.RegionSlotIndex].NeedsUpload = true;
                }
            }
        }

        // 2. Parallel 3-Pass Smooth-Lit Greedy + Non-Cube Meshing (0 B GC)
        if (_meshTaskScratch.Length > 0)
        {
            long t0 = Stopwatch.GetTimestamp();
            var meshJob = new GreedyMeshingJob
            {
                Tasks = (ColumnMeshTask*)_meshTaskScratch.GetUnsafePtr(),
                Count = _meshTaskScratch.Length,
                WorldMap = _worldMap.AsReader(),
            };
            JobScheduler.ScheduleParallelFor(ref meshJob, _meshTaskScratch.Length, _meshTaskScratch.Length >= 64 ? 8 : 1).Complete();
            LastMeshMs = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
            LastMeshedColumns = _meshTaskScratch.Length;
        }

        // 3. Coalesced 2x2 Region Budgeted GPU Upload Pass (time-sliced to eliminate frame hitches!)
        if (uploadToGpu && maxUploadPerFrame > 0)
        {
            _uploadRegionCandidates.Clear();
            int focusRx = focus.X >> 1;
            int focusRz = focus.Z >> 1;
            for (int r = 0; r < _regionSlots.Count; r++)
            {
                RegionGpuSlot reg = _regionSlots[r];
                if (!reg.InUse || !reg.NeedsUpload) continue;
                int drx = reg.RegionX - focusRx;
                int drz = reg.RegionZ - focusRz;
                bool brandNew = !reg.HasOpaque && !reg.HasCutout && !reg.HasWater;
                _uploadRegionCandidates.Add((brandNew ? 0 : 1, drx * drx + drz * drz, r));
            }

            if (_uploadRegionCandidates.Count > 0)
            {
                if (_uploadRegionCandidates.Count > maxUploadPerFrame)
                {
                    _uploadRegionCandidates.Sort(static (a, b) =>
                    {
                        int p = a.Priority.CompareTo(b.Priority);
                        return p != 0 ? p : a.Dist2.CompareTo(b.Dist2);
                    });
                }

                long t0 = Stopwatch.GetTimestamp();
                double invFreqMs = 1000.0 / Stopwatch.Frequency;
                int uploadedRegions = 0;
                int limit = Math.Min(_uploadRegionCandidates.Count, maxUploadPerFrame);
                for (int i = 0; i < limit; i++)
                {
                    UploadRegionSlot(_uploadRegionCandidates[i].RegionSlot);
                    uploadedRegions++;
                    if (uploadedRegions >= 1 && !double.IsPositiveInfinity(maxUploadMs)
                        && (Stopwatch.GetTimestamp() - t0) * invFreqMs >= maxUploadMs)
                    {
                        break;
                    }
                }
                LastUploadMs = (Stopwatch.GetTimestamp() - t0) * invFreqMs;
                LastUploadedColumns = uploadedRegions;
            }
        }

        return LastMeshedColumns;
    }

    private void TryAddStampedColumn(int cx, int cz, int epoch, ref NativeList<nint> dst)
    {
        if (!_worldMap.TryGetColumnSlot(cx, cz, out int slot)) return;
        if (slot >= _visitStamps.Length)
            _visitStamps.Resize(Math.Max(slot + 256, _visitStamps.Length * 2), true);
        if (_visitStamps[slot] == epoch) return;
        _visitStamps[slot] = epoch;
        dst.Add((nint)_worldMap.GetColumnPtr(slot));
    }

    public void CullVisibleColumns(
        EntityManager em,
        EntityQuery columnQuery,
        in RenderCullingVolume frustum,
        Float3? shadowCameraPos = null,
        float shadowDistance = 96f)
    {
        long t0 = Stopwatch.GetTimestamp();
        RefreshShadowRingIfNeeded(shadowCameraPos, shadowDistance);

        _visibleOpaque.Clear();
        _visibleCutout.Clear();
        _visibleWater.Clear();
        int visible = 0;
        int culled = 0;

        // 0 B/frame direct frustum culling across 2x2 Region super-chunks (~4x fewer AABB tests than per-column!)
        int regCount = _regionSlots.Count;
        for (int i = 0; i < regCount; i++)
        {
            RegionGpuSlot reg = _regionSlots[i];
            if (!reg.InUse) continue;

            FrustumContainment test = frustum.TestBounds(in reg.CullBounds);
            if (test == FrustumContainment.Outside)
            {
                culled += reg.ActiveChildCount;
                continue;
            }

            visible += reg.ActiveChildCount;
            if (reg.HasOpaque && !reg.OpaqueInShadowRing) _visibleOpaque.Add(reg.OpaqueRenderable);
            if (reg.HasCutout && !reg.CutoutInShadowRing) _visibleCutout.Add(reg.CutoutRenderable);
            if (reg.HasWater) _visibleWater.Add(reg.WaterRenderable);
        }

        VisibleColumnCount = visible;
        CulledColumnCount = culled;
        LastCullMs = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
    }

    private void RefreshShadowRingIfNeeded(Float3? shadowCameraPos, float shadowDistance)
    {
        if (!shadowCameraPos.HasValue || shadowDistance <= 0f)
        {
            if (_shadowRingCasters.Count > 0)
            {
                for (int i = 0; i < _regionSlots.Count; i++)
                {
                    RegionGpuSlot r = _regionSlots[i];
                    r.OpaqueInShadowRing = false;
                    r.CutoutInShadowRing = false;
                    r.OpaqueRenderable.SetShadowCasting(r.HasOpaque);
                    r.CutoutRenderable.SetShadowCasting(r.HasCutout);
                }
                _shadowRingCasters.Clear();
                _shadowRingBx = int.MinValue;
                _shadowRingBz = int.MinValue;
                _shadowRingDist = -1f;
            }
            return;
        }

        // Quantize camera position to the exact same bucket size as StandardRenderPipeline.ComputeShadowCacheKey
        // so rotating the camera 360 deg or moving within a bucket produces a 100% invariant static shadow key!
        Float3 cam = shadowCameraPos.Value;
        float bucket = MathF.Max(0.5f, shadowDistance / 16f);
        int bx = (int)MathF.Floor(cam.X / bucket);
        int bz = (int)MathF.Floor(cam.Z / bucket);
        if (bx == _shadowRingBx && bz == _shadowRingBz
            && MathF.Abs(shadowDistance - _shadowRingDist) < 0.1f
            && _shadowRingBuiltVersion == _gpuTopologyVersion)
        {
            return;
        }

        _shadowRingBx = bx;
        _shadowRingBz = bz;
        _shadowRingDist = shadowDistance;
        _shadowRingBuiltVersion = _gpuTopologyVersion;
        _shadowRingCasters.Clear();

        float bcx = (bx + 0.5f) * bucket;
        float bcz = (bz + 0.5f) * bucket;
        float opRad = shadowDistance + 24f;
        float opRad2 = opRad * opRad;
        float cutRad = MathF.Min(shadowDistance, 56f) + 18f;
        float cutRad2 = cutRad * cutRad;

        for (int i = 0; i < _regionSlots.Count; i++)
        {
            RegionGpuSlot reg = _regionSlots[i];
            if (!reg.InUse)
            {
                reg.OpaqueInShadowRing = false;
                reg.CutoutInShadowRing = false;
                continue;
            }

            float dx = (reg.RegionX * 32f + 16f) - bcx;
            float dz = (reg.RegionZ * 32f + 16f) - bcz;
            float d2 = dx * dx + dz * dz;

            bool opIn = reg.HasOpaque && d2 <= opRad2;
            bool cutIn = reg.HasCutout && d2 <= cutRad2;

            reg.OpaqueInShadowRing = opIn;
            reg.CutoutInShadowRing = cutIn;
            reg.OpaqueRenderable.SetShadowCasting(opIn);
            reg.CutoutRenderable.SetShadowCasting(cutIn);

            if (opIn) _shadowRingCasters.Add(reg.OpaqueRenderable);
            if (cutIn) _shadowRingCasters.Add(reg.CutoutRenderable);
        }
    }

    public static RenderCullingVolume ExtractFrustum(Camera cam, float aspect = 16f / 9f)
    {
        Float3 pos = cam.Transform.Position;
        Float3 fwd = Float3.Normalize(cam.Transform.Forward);
        Float3 right = Float3.Normalize(cam.Transform.Right);
        Float3 up = Float3.Normalize(cam.Transform.Up);
        float near = MathF.Max(0.1f, cam.NearClipPlane);
        float far = MathF.Max(near + 1f, cam.FarClipPlane);
        float halfV = MathF.Tan(cam.FieldOfView * 0.5f * (MathF.PI / 180f));
        float halfH = halfV * aspect;

        Float3 probePoint = pos + fwd * (near + 10f);

        RenderPlane MakeInwardPlane(Float3 pointOnPlane, Float3 rawNormal)
        {
            Float3 n = Float3.Normalize(rawNormal);
            float d = -Float3.Dot(n, pointOnPlane);
            if (Float3.Dot(n, probePoint) + d < 0f)
            {
                n = -n;
                d = -d;
            }
            return new RenderPlane(n, d);
        }

        return new RenderCullingVolume(
            MakeInwardPlane(pos, Float3.Cross(up, fwd - right * halfH)),
            MakeInwardPlane(pos, Float3.Cross(fwd + right * halfH, up)),
            MakeInwardPlane(pos, Float3.Cross(fwd - up * halfV, right)),
            MakeInwardPlane(pos, Float3.Cross(right, fwd + up * halfV)),
            MakeInwardPlane(pos + fwd * near, fwd),
            MakeInwardPlane(pos + fwd * far, -fwd));
    }

    private int AcquireColumnSlot(int cx, int cz)
    {
        int colIdx;
        ColumnGpuSlot col;
        if (_freeColSlots.Count > 0)
        {
            colIdx = _freeColSlots.Pop();
            col = _colSlots[colIdx];
        }
        else
        {
            colIdx = _colSlots.Count;
            col = new ColumnGpuSlot();
            _colSlots.Add(col);
        }

        int rx = cx >> 1;
        int rz = cz >> 1;
        int childSlot = (cx & 1) | ((cz & 1) << 1);
        int regIdx = AcquireOrGetRegionSlot(rx, rz);
        RegionGpuSlot reg = _regionSlots[regIdx];
        if (reg.ChildColSlots[childSlot] < 0)
            reg.ActiveChildCount++;
        reg.ChildColSlots[childSlot] = colIdx;

        col.ChunkX = cx;
        col.ChunkZ = cz;
        col.MeshBufferSlot = _meshPool.AcquireSlot(cx, cz);
        col.RegionSlotIndex = regIdx;
        col.ChildSlot = childSlot;
        col.HasEverMeshed = false;
        col.InUse = true;

        UploadedColumnCount++;
        return colIdx;
    }

    private int AcquireOrGetRegionSlot(int rx, int rz)
    {
        long key = VoxelCoords.PackColumnKey(rx, rz);
        if (_regionLookup.TryGetValue(key, out int existing))
            return existing;

        int regIdx;
        RegionGpuSlot reg;
        if (_freeRegionSlots.Count > 0)
        {
            regIdx = _freeRegionSlots.Pop();
            reg = _regionSlots[regIdx];
        }
        else
        {
            regIdx = _regionSlots.Count;
            reg = new RegionGpuSlot(_terrainMaterial, _cutoutMaterial, _waterMaterial);
            _regionSlots.Add(reg);
        }

        reg.RegionX = rx;
        reg.RegionZ = rz;
        reg.ChildColSlots[0] = -1;
        reg.ChildColSlots[1] = -1;
        reg.ChildColSlots[2] = -1;
        reg.ChildColSlots[3] = -1;
        reg.ActiveChildCount = 0;
        reg.HasOpaque = false;
        reg.HasCutout = false;
        reg.HasWater = false;
        reg.OpaqueSig = 0;
        reg.CutoutSig = 0;
        reg.WaterSig = 0;
        reg.OpaqueInShadowRing = false;
        reg.CutoutInShadowRing = false;
        reg.OpaqueRenderable.SetShadowCasting(false);
        reg.CutoutRenderable.SetShadowCasting(false);
        reg.OpaqueTriangles = 0;
        reg.CutoutTriangles = 0;
        reg.WaterTriangles = 0;
        reg.NeedsUpload = false;
        reg.InUse = true;

        Float3 origin = new(rx * 32f, 0f, rz * 32f);
        Float4x4 model = Float4x4.CreateTranslation(origin);
        AABB bounds = new(origin, origin + new Float3(32f, VoxelCoords.WorldHeight, 32f));
        reg.CullBounds = new RenderBounds
        {
            Center = origin + new Float3(16f, VoxelCoords.WorldHeight * 0.5f, 16f),
            Extents = new Float3(16f, VoxelCoords.WorldHeight * 0.5f, 16f),
        };
        reg.OpaqueRenderable.SetTransform(origin, model, bounds);
        reg.CutoutRenderable.SetTransform(origin, model, bounds);
        reg.WaterRenderable.SetTransform(origin, model, bounds);

        _regionLookup[key] = regIdx;
        return regIdx;
    }

    private void UploadRegionSlot(int regIdx)
    {
        RegionGpuSlot reg = _regionSlots[regIdx];
        if (!reg.InUse) return;
        reg.NeedsUpload = false;

        int opV = 0, opI = 0, cutV = 0, cutI = 0, waV = 0, waI = 0;
        for (int c = 0; c < 4; c++)
        {
            int colIdx = reg.ChildColSlots[c];
            if (colIdx < 0) continue;
            ColumnGpuSlot col = _colSlots[colIdx];
            if (!col.InUse || col.MeshBufferSlot < 0) continue;
            ColumnMeshBuffers* buf = _meshPool.GetBufferPtr(col.MeshBufferSlot);
            buf->NeedsUpload = 0;
            buf->GetTotals(out int cv, out int ci, out int kv, out int ki, out int wv, out int wi);
            opV += cv; opI += ci;
            cutV += kv; cutI += ki;
            waV += wv; waI += wi;
        }

        TotalOpaqueTriangles -= reg.OpaqueTriangles;
        TotalCutoutTriangles -= reg.CutoutTriangles;
        TotalWaterTriangles -= reg.WaterTriangles;

        bool shadowTopologyChanged = false;

        if (opV > 0 && opI > 0)
        {
            ulong sig = ComputeRegionPassSignature(reg, MeshPassKind.Opaque, opV, opI);
            if (!reg.HasOpaque || sig != reg.OpaqueSig)
            {
                reg.OpaqueMesh ??= CreateVoxelMesh("VoxelRegOpaque");
                StitchAndUploadRegion(reg, MeshPassKind.Opaque, opV, opI, reg.OpaqueMesh);
                reg.OpaqueRenderable.SetMesh(reg.OpaqueMesh, ++_nextShadowCasterVersion);
                reg.OpaqueSig = sig;
                if (!reg.HasOpaque || reg.OpaqueInShadowRing) shadowTopologyChanged = true;
            }
            reg.HasOpaque = true;
            reg.OpaqueTriangles = opI / 3;
            TotalOpaqueTriangles += reg.OpaqueTriangles;
        }
        else
        {
            if (reg.HasOpaque) shadowTopologyChanged = true;
            reg.HasOpaque = false;
            reg.OpaqueSig = 0;
            reg.OpaqueTriangles = 0;
        }

        if (cutV > 0 && cutI > 0)
        {
            ulong sig = ComputeRegionPassSignature(reg, MeshPassKind.Cutout, cutV, cutI);
            if (!reg.HasCutout || sig != reg.CutoutSig)
            {
                reg.CutoutMesh ??= CreateVoxelMesh("VoxelRegCutout");
                StitchAndUploadRegion(reg, MeshPassKind.Cutout, cutV, cutI, reg.CutoutMesh);
                reg.CutoutRenderable.SetMesh(reg.CutoutMesh, ++_nextShadowCasterVersion);
                reg.CutoutSig = sig;
                if (!reg.HasCutout || reg.CutoutInShadowRing) shadowTopologyChanged = true;
            }
            reg.HasCutout = true;
            reg.CutoutTriangles = cutI / 3;
            TotalCutoutTriangles += reg.CutoutTriangles;
        }
        else
        {
            if (reg.HasCutout) shadowTopologyChanged = true;
            reg.HasCutout = false;
            reg.CutoutSig = 0;
            reg.CutoutTriangles = 0;
        }

        if (waV > 0 && waI > 0)
        {
            ulong sig = ComputeRegionPassSignature(reg, MeshPassKind.Water, waV, waI);
            if (!reg.HasWater || sig != reg.WaterSig)
            {
                reg.WaterMesh ??= CreateVoxelMesh("VoxelRegWater");
                StitchAndUploadRegion(reg, MeshPassKind.Water, waV, waI, reg.WaterMesh);
                reg.WaterRenderable.SetMesh(reg.WaterMesh, ++_nextShadowCasterVersion);
                reg.WaterSig = sig;
            }
            reg.HasWater = true;
            reg.WaterTriangles = waI / 3;
            TotalWaterTriangles += reg.WaterTriangles;
        }
        else
        {
            reg.HasWater = false;
            reg.WaterSig = 0;
            reg.WaterTriangles = 0;
        }

        if (shadowTopologyChanged)
            _gpuTopologyVersion++;
    }

    private ulong ComputeRegionPassSignature(RegionGpuSlot reg, MeshPassKind pass, int totalVerts, int totalIdx)
    {
        ulong h = 14695981039346656037UL;
        const ulong p = 1099511628211UL;
        h = (h ^ (ulong)(uint)totalVerts) * p;
        h = (h ^ (ulong)(uint)totalIdx) * p;
        for (int c = 0; c < 4; c++)
        {
            int colIdx = reg.ChildColSlots[c];
            h = (h ^ (ulong)(uint)(colIdx + 2)) * p;
            if (colIdx < 0) continue;
            ColumnGpuSlot col = _colSlots[colIdx];
            if (!col.InUse || col.MeshBufferSlot < 0) continue;
            ColumnMeshBuffers* buf = _meshPool.GetBufferPtr(col.MeshBufferSlot);
            for (int sy = 0; sy < VoxelCoords.ColumnSubChunks; sy++)
            {
                SubChunkMeshBuffers* sub = buf->GetSub(sy);
                UnmanagedMeshList<VoxelVertex>* vList = pass == MeshPassKind.Opaque
                    ? &sub->OpaqueVertices
                    : (pass == MeshPassKind.Cutout ? &sub->CutoutVertices : &sub->WaterVertices);
                int vc = vList->Length;
                h = (h ^ (ulong)(uint)vc) * p;
                if (vc > 0)
                {
                    ref readonly VoxelVertex v0 = ref vList->Data[0];
                    ref readonly VoxelVertex vMid = ref vList->Data[vc >> 1];
                    ref readonly VoxelVertex vEnd = ref vList->Data[vc - 1];
                    h = (h ^ (ulong)(uint)BitConverter.SingleToInt32Bits(v0.Position.X + v0.Position.Y * 3f + v0.Position.Z * 7f)) * p;
                    h = (h ^ PackColor32(v0.Color)) * p;
                    h = (h ^ (ulong)(uint)BitConverter.SingleToInt32Bits(vMid.Position.X + vMid.Position.Y * 5f + vMid.UV2.X * 11f)) * p;
                    h = (h ^ PackColor32(vMid.Color)) * p;
                    h = (h ^ (ulong)(uint)BitConverter.SingleToInt32Bits(vEnd.Position.X + vEnd.Position.Y * 3f + vEnd.Position.Z * 7f)) * p;
                    h = (h ^ PackColor32(vEnd.Color)) * p;
                }
            }
        }
        return h == 0 ? 1UL : h;
    }

    private static ulong PackColor32(Color32 c)
        => (ulong)c.R | ((ulong)c.G << 8) | ((ulong)c.B << 16) | ((ulong)c.A << 24);

    private enum MeshPassKind : byte { Opaque, Cutout, Water }

    private static Mesh CreateVoxelMesh(string name)
        => new() { Name = name, IndexFormat = IndexFormat.UInt32, CompressVertexData = true };

    private void StitchAndUploadRegion(RegionGpuSlot reg, MeshPassKind pass, int totalVerts, int totalIdx, Mesh mesh)
    {
        var verts = new Float3[totalVerts];
        var norms = new Float3[totalVerts];
        var uvs = new Float2[totalVerts];
        var uv2s = new Float2[totalVerts];
        var cols = new Color32[totalVerts];
        var idxs = new uint[totalIdx];

        int vOff = 0;
        int iOff = 0;

        for (int c = 0; c < 4; c++)
        {
            int colIdx = reg.ChildColSlots[c];
            if (colIdx < 0) continue;
            ColumnGpuSlot col = _colSlots[colIdx];
            if (!col.InUse || col.MeshBufferSlot < 0) continue;

            ColumnMeshBuffers* buf = _meshPool.GetBufferPtr(col.MeshBufferSlot);
            float ox = (c & 1) * 16f;
            float oz = ((c >> 1) & 1) * 16f;

            for (int sy = 0; sy < VoxelCoords.ColumnSubChunks; sy++)
            {
                SubChunkMeshBuffers* sub = buf->GetSub(sy);
                UnmanagedMeshList<VoxelVertex>* vList = pass == MeshPassKind.Opaque
                    ? &sub->OpaqueVertices
                    : (pass == MeshPassKind.Cutout ? &sub->CutoutVertices : &sub->WaterVertices);
                UnmanagedMeshList<uint>* iList = pass == MeshPassKind.Opaque
                    ? &sub->OpaqueIndices
                    : (pass == MeshPassKind.Cutout ? &sub->CutoutIndices : &sub->WaterIndices);

                int vc = vList->Length;
                int ic = iList->Length;
                if (vc == 0 || ic == 0) continue;

                uint vertexBase = (uint)vOff;
                VoxelVertex* srcV = vList->Data;
                for (int k = 0; k < vc; k++)
                {
                    Float3 p = srcV[k].Position;
                    verts[vOff] = new Float3(p.X + ox, p.Y, p.Z + oz);
                    norms[vOff] = srcV[k].Normal;
                    uvs[vOff] = srcV[k].UV;
                    uv2s[vOff] = srcV[k].UV2;
                    cols[vOff] = srcV[k].Color;
                    vOff++;
                }

                uint* srcI = iList->Data;
                for (int k = 0; k < ic; k++)
                    idxs[iOff++] = srcI[k] + vertexBase;
            }
        }

        mesh.Clear();
        mesh.IndexFormat = IndexFormat.UInt32;
        mesh.CompressVertexData = true;
        mesh.Vertices = verts;
        mesh.Normals = norms;
        mesh.UV = uvs;
        mesh.UV2 = uv2s;
        mesh.Colors32 = cols;
        mesh.Indices = idxs;
        mesh.Upload();
    }

    private void CollectIntoPipeline(Scene scene, Camera camera, List<IRenderable> destination)
    {
        // Emit deterministic shadow-ring casters first (StandardRenderPipeline frustum-culls behind-camera regions
        // out of the Color Pass automatically while keeping static shadow keys 100% invariant across 360 deg rotation!).
        for (int i = 0; i < _shadowRingCasters.Count; i++) destination.Add(_shadowRingCasters[i]);
        for (int i = 0; i < _visibleOpaque.Count; i++) destination.Add(_visibleOpaque[i]);
        for (int i = 0; i < _visibleCutout.Count; i++) destination.Add(_visibleCutout[i]);
        for (int i = 0; i < _visibleWater.Count; i++) destination.Add(_visibleWater[i]);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DetachFromRenderPipeline();
        _shadowRingCasters.Clear();
        _visibleOpaque.Clear();
        _visibleCutout.Clear();
        _visibleWater.Clear();

        for (int i = 0; i < _colSlots.Count; i++)
        {
            ColumnGpuSlot col = _colSlots[i];
            if (col.MeshBufferSlot >= 0)
            {
                _meshPool.ReleaseSlot(col.MeshBufferSlot);
                col.MeshBufferSlot = -1;
            }
        }
        _colSlots.Clear();
        _freeColSlots.Clear();

        bool deviceAlive = Graphics.BackendDevice != null && Graphics.BackendDevice.IsInitialized;
        for (int i = 0; i < _regionSlots.Count; i++)
        {
            RegionGpuSlot reg = _regionSlots[i];
            if (deviceAlive)
            {
                reg.OpaqueMesh?.Dispose();
                reg.CutoutMesh?.Dispose();
                reg.WaterMesh?.Dispose();
            }
            else
            {
                if (reg.OpaqueMesh is not null) GC.SuppressFinalize(reg.OpaqueMesh);
                if (reg.CutoutMesh is not null) GC.SuppressFinalize(reg.CutoutMesh);
                if (reg.WaterMesh is not null) GC.SuppressFinalize(reg.WaterMesh);
            }
        }
        _regionSlots.Clear();
        _freeRegionSlots.Clear();
        _regionLookup.Clear();

        if (_lightBatchScratch.IsCreated) _lightBatchScratch.Dispose();
        if (_crossLightBatchScratch.IsCreated) _crossLightBatchScratch.Dispose();
        if (_crossPass2Scratch.IsCreated) _crossPass2Scratch.Dispose();
        if (_crossChangedScratch.IsCreated) _crossChangedScratch.Dispose();
        if (_visitStamps.IsCreated) _visitStamps.Dispose();
        if (_meshTaskScratch.IsCreated) _meshTaskScratch.Dispose();
    }

    private sealed class ColumnGpuSlot
    {
        public int ChunkX;
        public int ChunkZ;
        public int MeshBufferSlot = -1;
        public int RegionSlotIndex = -1;
        public int ChildSlot;
        public bool HasEverMeshed;
        public bool InUse;
    }

    private sealed class RegionGpuSlot
    {
        public int RegionX;
        public int RegionZ;
        public readonly int[] ChildColSlots = [-1, -1, -1, -1];
        public int ActiveChildCount;
        public RenderBounds CullBounds;
        public Mesh? OpaqueMesh;
        public Mesh? CutoutMesh;
        public Mesh? WaterMesh;
        public bool HasOpaque;
        public bool HasCutout;
        public bool HasWater;
        public ulong OpaqueSig;
        public ulong CutoutSig;
        public ulong WaterSig;
        public bool OpaqueInShadowRing;
        public bool CutoutInShadowRing;
        public int OpaqueTriangles;
        public int CutoutTriangles;
        public int WaterTriangles;
        public bool NeedsUpload;
        public bool InUse;
        public readonly ChunkMeshRenderable OpaqueRenderable;
        public readonly ChunkMeshRenderable CutoutRenderable;
        public readonly ChunkMeshRenderable WaterRenderable;

        public RegionGpuSlot(Material? terrainMat, Material? cutoutMat, Material? waterMat)
        {
            OpaqueRenderable = new ChunkMeshRenderable(terrainMat, castShadows: true);
            CutoutRenderable = new ChunkMeshRenderable(cutoutMat, castShadows: true);
            WaterRenderable = new ChunkMeshRenderable(waterMat, castShadows: false);
        }
    }

    private sealed class ChunkMeshRenderable : IRenderable
    {
        private readonly PropertyState _properties = new();
        private readonly bool _canCastShadows;
        private ShadowCastingMode _shadowCastingMode;
        private ulong _shadowCasterVersion;
        private Material? _material;
        private Mesh? _mesh;
        private Float3 _position;
        private Float4x4 _model = Float4x4.Identity;
        private Float4x4 _worldToObject = Float4x4.Identity;
        private AABB _bounds;

        public ChunkMeshRenderable(Material? material, bool castShadows)
        {
            _material = material;
            _canCastShadows = castShadows;
            _shadowCastingMode = castShadows ? ShadowCastingMode.On : ShadowCastingMode.Off;
        }

        public ShadowCastingMode ShadowCastingMode => _shadowCastingMode;
        public bool ReceiveShadows => true;
        public bool UseMeshSkinning => false;
        public bool UseMeshBlendShapes => false;
        public bool IsStaticForShadows => true;
        public ulong ShadowCasterVersion => _shadowCasterVersion;
        public Float4x4 GetWorldToObjectMatrix(in Float4x4 model) => _worldToObject;

        public void SetShadowCasting(bool enabled)
            => _shadowCastingMode = (_canCastShadows && enabled) ? ShadowCastingMode.On : ShadowCastingMode.Off;

        public void SetMaterial(Material material) => _material = material;
        public void SetMesh(Mesh mesh, ulong version)
        {
            _mesh = mesh;
            _shadowCasterVersion = version;
        }

        public void SetTransform(Float3 origin, Float4x4 model, AABB bounds)
        {
            _position = origin + new Float3(16f, VoxelCoords.WorldHeight * 0.5f, 16f);
            _model = model;
            _worldToObject = Float4x4.CreateTranslation(-origin);
            _bounds = bounds;
        }

        public Material GetMaterial() => _material!;
        public int GetLayer() => 0;
        public Float3 GetPosition() => _position;

        public void GetRenderingData(ViewerData viewer, out PropertyState properties, out Mesh mesh,
            out Float4x4 model, out InstanceData[]? instanceData)
        {
            properties = _properties;
            mesh = _mesh!;
            model = _model;
            instanceData = null;
        }

        public void GetCullingData(out bool isRenderable, out AABB bounds)
        {
            isRenderable = _mesh is not null && _material is not null;
            bounds = _bounds;
        }
    }
}
