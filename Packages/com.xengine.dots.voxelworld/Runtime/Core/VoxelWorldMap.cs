using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using XEngine.Collections;

namespace XEngine.Dots.VoxelWorld;

/// <summary>Lifecycle state of a 16x128x16 voxel column.</summary>
public enum ColumnGenState : byte
{
    Empty = 0,
    QueuedGen = 1,
    Generated = 2,
    Lit = 3,
    Meshed = 4,
    Ready = 5,
}

/// <summary>
/// Unmanaged metadata for one 16x128x16 voxel column (8 vertical 16x16x16 sub-chunks).
/// Pure-air and pure-solid sub-chunks remain uniform (<see cref="BlockSlabIds"/> == -1) and allocate
/// 0 bytes from <see cref="VoxelSlabPool"/> until edited.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public unsafe struct VoxelColumnStorage
{
    public int ChunkX;
    public int ChunkZ;
    public byte PrimaryBiome;
    public ColumnGenState State;
    public byte DirtySubMask;     // Bit i = sub-chunk i needs meshing
    public byte LightDirty;       // 1 if skylight/blocklight pass needs re-run
    public byte LodLevel;         // 0 = full detail, 1 = 2x2x2 far LOD
    public byte HasWater;         // 1 if column contains at least one water voxel
    public byte FloraSpawned;     // 1 once dynamic flora/torch entities were spawned
    public byte Reserved0;
    public int ActiveFlag;        // 1 if slot is occupied, 0 if recycled

    public fixed byte UniformBlock[VoxelCoords.ColumnSubChunks];
    public fixed byte UniformLight[VoxelCoords.ColumnSubChunks];
    public fixed int BlockSlabIds[VoxelCoords.ColumnSubChunks];
    public fixed int LightSlabIds[VoxelCoords.ColumnSubChunks];
    public fixed byte SurfaceHeights[VoxelCoords.ChunkArea]; // 16x16 top solid Y for O(1) mob/flora queries
    public fixed byte BiomeMap[VoxelCoords.ChunkArea];       // 16x16 per-column biome ID

    public void Reset(int cx, int cz)
    {
        ChunkX = cx;
        ChunkZ = cz;
        PrimaryBiome = 0;
        State = ColumnGenState.QueuedGen;
        DirtySubMask = 0xFF;
        LightDirty = 1;
        LodLevel = 0;
        HasWater = 0;
        FloraSpawned = 0;
        Reserved0 = 0;
        ActiveFlag = 1;
        for (int s = 0; s < VoxelCoords.ColumnSubChunks; s++)
        {
            UniformBlock[s] = (byte)VoxelId.Air;
            UniformLight[s] = 0xF0; // Full skylight, zero blocklight
            BlockSlabIds[s] = -1;
            LightSlabIds[s] = -1;
        }
        fixed (byte* sh = SurfaceHeights)
            Unsafe.InitBlock(sh, 0, VoxelCoords.ChunkArea);
        fixed (byte* bm = BiomeMap)
            Unsafe.InitBlock(bm, 0, VoxelCoords.ChunkArea);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool IsSubChunkUniform(int sy) => BlockSlabIds[sy] < 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool IsSubChunkEmptyAir(int sy)
        => BlockSlabIds[sy] < 0 && UniformBlock[sy] == (byte)VoxelId.Air;
}

/// <summary>
/// Unmanaged spatial container mapping 2D column keys to pointer-stable <see cref="VoxelColumnStorage"/> slots.
/// Supports O(1) concurrent voxel, light, and ground-height lookups from any parallel job thread.
/// </summary>
public sealed unsafe class VoxelWorldMap : IDisposable
{
    private const int ColumnsPerPageShift = 8;
    private const int ColumnsPerPage = 1 << ColumnsPerPageShift; // 256 columns per page
    private const int ColumnsPerPageMask = ColumnsPerPage - 1;
    private const int MaxPages = 256;                            // Up to 65,536 columns (~400M+ voxels)

    private readonly VoxelSlabPool _slabPool;
    private VoxelColumnStorage** _pages;
    private int _pageCount;
    private NativeParallelHashMap<long, int> _coordToSlot;
    private NativeList<int> _freeSlots;
    private int _activeColumnCount;
    private bool _disposed;

    public VoxelWorldMap(VoxelSlabPool slabPool, int initialColumnCapacity = 4096)
    {
        _slabPool = slabPool ?? throw new ArgumentNullException(nameof(slabPool));
        _pages = (VoxelColumnStorage**)AllocatorManager.Allocate(
            (nuint)(MaxPages * sizeof(VoxelColumnStorage*)), 64, Allocator.Persistent, NativeArrayOptions.ClearMemory);
        _pageCount = 0;
        _coordToSlot = new NativeParallelHashMap<long, int>(Math.Max(256, initialColumnCapacity), Allocator.Persistent);
        _freeSlots = new NativeList<int>(Math.Max(256, initialColumnCapacity), Allocator.Persistent);
        _activeColumnCount = 0;
    }

    public VoxelSlabPool SlabPool => _slabPool;
    public int LoadedColumnCount => _activeColumnCount;
    public long ActiveVoxelCount => (long)_activeColumnCount * VoxelCoords.ColumnSubChunks * VoxelCoords.SubChunkVoxels;
    public Action<int, int, int, byte>? OnVoxelEdited { get; set; }

    public bool ContainsColumn(int cx, int cz)
        => _coordToSlot.TryGetValue(VoxelCoords.PackColumnKey(cx, cz), out _);

    public bool TryGetColumnSlot(int cx, int cz, out int slot)
        => _coordToSlot.TryGetValue(VoxelCoords.PackColumnKey(cx, cz), out slot);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public VoxelColumnStorage* GetColumnPtr(int slot)
        => _pages[slot >> ColumnsPerPageShift] + (slot & ColumnsPerPageMask);

    /// <summary>Allocates or returns the slot for column (cx, cz). Main-thread only.</summary>
    public int AllocateColumn(int cx, int cz)
    {
        long key = VoxelCoords.PackColumnKey(cx, cz);
        if (_coordToSlot.TryGetValue(key, out int existing))
            return existing;

        // Grow hash map proactively BEFORE marking the new column slot ActiveFlag=1.
        if (_activeColumnCount + 1 >= (_coordToSlot.Capacity * 7) / 10)
            GrowHashMap(_coordToSlot.Capacity * 2);

        if (_freeSlots.Length == 0)
            GrowColumnPage();

        int lastIdx = _freeSlots.Length - 1;
        int slot = _freeSlots[lastIdx];
        _freeSlots.RemoveAtSwapBack(lastIdx);

        VoxelColumnStorage* col = GetColumnPtr(slot);
        col->Reset(cx, cz);

        _coordToSlot.Add(key, slot);
        _activeColumnCount++;
        return slot;
    }

    /// <summary>Unloads column (cx, cz) and releases all of its block/light slabs back to <see cref="VoxelSlabPool"/>.</summary>
    public bool ReleaseColumn(int cx, int cz)
    {
        long key = VoxelCoords.PackColumnKey(cx, cz);
        if (!_coordToSlot.TryGetValue(key, out int slot))
            return false;

        VoxelColumnStorage* col = GetColumnPtr(slot);
        for (int sy = 0; sy < VoxelCoords.ColumnSubChunks; sy++)
        {
            if (col->BlockSlabIds[sy] >= 0)
            {
                _slabPool.ReleaseBlockSlab(col->BlockSlabIds[sy]);
                col->BlockSlabIds[sy] = -1;
            }
            if (col->LightSlabIds[sy] >= 0)
            {
                _slabPool.ReleaseLightSlab(col->LightSlabIds[sy]);
                col->LightSlabIds[sy] = -1;
            }
        }

        col->ActiveFlag = 0;
        col->State = ColumnGenState.Empty;
        _coordToSlot.Remove(key);
        _freeSlots.Add(slot);
        _activeColumnCount--;
        return true;
    }

    /// <summary>
    /// Ensures sub-chunk <paramref name="sy"/> in <paramref name="col"/> has an allocated 4 KiB block slab,
    /// promoting it from its uniform fill value if necessary.
    /// </summary>
    public byte* EnsureBlockSlab(VoxelColumnStorage* col, int sy)
    {
        int id = col->BlockSlabIds[sy];
        if (id >= 0)
            return _slabPool.GetBlockSlabPtr(id);

        id = _slabPool.AcquireBlockSlab(col->UniformBlock[sy]);
        col->BlockSlabIds[sy] = id;
        return _slabPool.GetBlockSlabPtr(id);
    }

    /// <summary>
    /// Ensures sub-chunk <paramref name="sy"/> in <paramref name="col"/> has an allocated 4 KiB light slab.
    /// </summary>
    public byte* EnsureLightSlab(VoxelColumnStorage* col, int sy)
    {
        int id = col->LightSlabIds[sy];
        if (id >= 0)
            return _slabPool.GetLightSlabPtr(id);

        id = _slabPool.AcquireLightSlab(col->UniformLight[sy]);
        col->LightSlabIds[sy] = id;
        return _slabPool.GetLightSlabPtr(id);
    }

    /// <summary>
    /// Compresses a sub-chunk back to uniform (0 B slab storage) if all 4096 voxels share one block ID.
    /// </summary>
    public bool TryCompressSubChunk(VoxelColumnStorage* col, int sy)
    {
        int id = col->BlockSlabIds[sy];
        if (id < 0) return true;

        byte* ptr = _slabPool.GetBlockSlabPtr(id);
        byte first = ptr[0];
        ulong pattern = first * 0x0101010101010101UL;
        ulong* u64 = (ulong*)ptr;
        const int ulongCount = VoxelCoords.SubChunkVoxels / sizeof(ulong);
        for (int i = 0; i < ulongCount; i++)
        {
            if (u64[i] != pattern)
                return false;
        }

        col->UniformBlock[sy] = first;
        col->BlockSlabIds[sy] = -1;
        _slabPool.ReleaseBlockSlab(id);
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte GetVoxel(int wx, int wy, int wz)
    {
        if ((uint)wy >= VoxelCoords.WorldHeight) return (byte)VoxelId.Air;
        int cx = VoxelCoords.FloorDiv16(wx);
        int cz = VoxelCoords.FloorDiv16(wz);
        if (!_coordToSlot.TryGetValue(VoxelCoords.PackColumnKey(cx, cz), out int slot))
            return (byte)VoxelId.Air;

        VoxelColumnStorage* col = GetColumnPtr(slot);
        int sy = wy >> VoxelCoords.ChunkShift;
        int slabId = col->BlockSlabIds[sy];
        if (slabId < 0) return col->UniformBlock[sy];
        int idx = VoxelCoords.VoxelIndex(wx & 15, wy & 15, wz & 15);
        return _slabPool.GetBlockSlabPtr(slabId)[idx];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte GetLight(int wx, int wy, int wz)
    {
        if (wy >= VoxelCoords.WorldHeight) return 0xF0;
        if (wy < 0) return 0x00;
        int cx = VoxelCoords.FloorDiv16(wx);
        int cz = VoxelCoords.FloorDiv16(wz);
        if (!_coordToSlot.TryGetValue(VoxelCoords.PackColumnKey(cx, cz), out int slot))
            return 0xF0;

        VoxelColumnStorage* col = GetColumnPtr(slot);
        int sy = wy >> VoxelCoords.ChunkShift;
        int slabId = col->LightSlabIds[sy];
        if (slabId < 0) return col->UniformLight[sy];
        int idx = VoxelCoords.VoxelIndex(wx & 15, wy & 15, wz & 15);
        return _slabPool.GetLightSlabPtr(slabId)[idx];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetSurfaceHeight(int wx, int wz)
    {
        int cx = VoxelCoords.FloorDiv16(wx);
        int cz = VoxelCoords.FloorDiv16(wz);
        if (!_coordToSlot.TryGetValue(VoxelCoords.PackColumnKey(cx, cz), out int slot))
            return VoxelCoords.SeaLevel;
        VoxelColumnStorage* col = GetColumnPtr(slot);
        return col->SurfaceHeights[VoxelCoords.ColumnIndex2D(wx & 15, wz & 15)];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsSolid(int wx, int wy, int wz) => VoxelCatalog.IsSolid(GetVoxel(wx, wy, wz));

    /// <summary>
    /// Mutates a single world voxel, promotes uniform sub-chunks as needed, maintains surface height,
    /// and flags dirty bits on both the local sub-chunk and any touched neighbor sub-chunks/columns.
    /// </summary>
    public bool TrySetVoxel(int wx, int wy, int wz, VoxelId block, bool recordEdit = true)
    {
        if ((uint)wy >= VoxelCoords.WorldHeight) return false;
        int cx = VoxelCoords.FloorDiv16(wx);
        int cz = VoxelCoords.FloorDiv16(wz);
        if (!_coordToSlot.TryGetValue(VoxelCoords.PackColumnKey(cx, cz), out int slot))
            return false;

        VoxelColumnStorage* col = GetColumnPtr(slot);
        int lx = wx & 15;
        int ly = wy & 15;
        int lz = wz & 15;
        int sy = wy >> VoxelCoords.ChunkShift;
        byte newVal = (byte)block;

        if (col->BlockSlabIds[sy] < 0 && col->UniformBlock[sy] == newVal)
            return false;

        byte* slab = EnsureBlockSlab(col, sy);
        int idx = VoxelCoords.VoxelIndex(lx, ly, lz);
        if (slab[idx] == newVal)
            return false;

        slab[idx] = newVal;
        if (recordEdit) OnVoxelEdited?.Invoke(wx, wy, wz, newVal);
        if (VoxelCatalog.IsLiquid(newVal)) col->HasWater = 1;

        // Update cached surface height for (lx, lz).
        int col2d = VoxelCoords.ColumnIndex2D(lx, lz);
        byte oldSurface = col->SurfaceHeights[col2d];
        if (VoxelCatalog.IsSolid(newVal))
        {
            if (wy > oldSurface) col->SurfaceHeights[col2d] = (byte)wy;
        }
        else if (wy == oldSurface)
        {
            byte h = 0;
            for (int y = wy - 1; y >= 0; y--)
            {
                int scanSy = y >> 4;
                int scanSlab = col->BlockSlabIds[scanSy];
                byte v = scanSlab < 0
                    ? col->UniformBlock[scanSy]
                    : _slabPool.GetBlockSlabPtr(scanSlab)[VoxelCoords.VoxelIndex(lx, y & 15, lz)];
                if (VoxelCatalog.IsSolid(v))
                {
                    h = (byte)y;
                    break;
                }
            }
            col->SurfaceHeights[col2d] = h;
        }

        // Flag local sub-chunk + vertical neighbors + horizontal border columns (+ 3x3 light relight for light emitters!).
        col->DirtySubMask |= (byte)(1 << sy);
        col->LightDirty = 1;
        if (ly == 0 && sy > 0) col->DirtySubMask |= (byte)(1 << (sy - 1));
        if (ly == 15 && sy + 1 < VoxelCoords.ColumnSubChunks) col->DirtySubMask |= (byte)(1 << (sy + 1));

        if (lx == 0) MarkNeighborDirty(cx - 1, cz, sy);
        else if (lx == 15) MarkNeighborDirty(cx + 1, cz, sy);
        if (lz == 0) MarkNeighborDirty(cx, cz - 1, sy);
        else if (lz == 15) MarkNeighborDirty(cx, cz + 1, sy);

        // When placing/breaking a bright light emitter (Torch/Lantern/Campfire/Glowstone/Lava),
        // relight the 3x3 column ring so cross-chunk torchlight updates immediately across seams.
        if (VoxelCatalog.GetLightEmission(newVal) >= 6 || lx <= 2 || lx >= 13 || lz <= 2 || lz >= 13)
            MarkLightingDirtyRadius(cx, cz, 1);

        return true;
    }

    public void MarkLightingDirtyRadius(int cx, int cz, int radius = 1)
    {
        for (int dz = -radius; dz <= radius; dz++)
            for (int dx = -radius; dx <= radius; dx++)
                if (_coordToSlot.TryGetValue(VoxelCoords.PackColumnKey(cx + dx, cz + dz), out int nSlot))
                    GetColumnPtr(nSlot)->LightDirty = 1;
    }

    private void MarkNeighborDirty(int ncx, int ncz, int sy)
    {
        if (!_coordToSlot.TryGetValue(VoxelCoords.PackColumnKey(ncx, ncz), out int nSlot))
            return;
        VoxelColumnStorage* neighbor = GetColumnPtr(nSlot);
        neighbor->DirtySubMask |= (byte)(1 << sy);
        neighbor->LightDirty = 1;
    }

    /// <summary>Creates a blittable read-only snapshot for parallel <c>IJobParallelFor</c> / <c>IJobChunk</c> kernels.</summary>
    public VoxelWorldMapReader AsReader()
        => new(_pages, _coordToSlot.AsReadOnly(), _slabPool.AsReader());

    private void GrowColumnPage()
    {
        if (_pageCount >= MaxPages)
            throw new InvalidOperationException("VoxelWorldMap exceeded maximum column page count.");

        int pageIdx = _pageCount++;
        VoxelColumnStorage* page = (VoxelColumnStorage*)AllocatorManager.Allocate(
            (nuint)(ColumnsPerPage * sizeof(VoxelColumnStorage)), 64, Allocator.Persistent, NativeArrayOptions.ClearMemory);
        _pages[pageIdx] = page;

        int baseSlot = pageIdx << ColumnsPerPageShift;
        for (int i = ColumnsPerPage - 1; i >= 0; i--)
            _freeSlots.Add(baseSlot + i);
    }

    private void GrowHashMap(int newCapacity)
    {
        var grown = new NativeParallelHashMap<long, int>(newCapacity, Allocator.Persistent);
        for (int p = 0; p < _pageCount; p++)
        {
            VoxelColumnStorage* page = _pages[p];
            for (int i = 0; i < ColumnsPerPage; i++)
            {
                if (page[i].ActiveFlag != 0)
                {
                    int slot = (p << ColumnsPerPageShift) | i;
                    grown.Add(VoxelCoords.PackColumnKey(page[i].ChunkX, page[i].ChunkZ), slot);
                }
            }
        }
        _coordToSlot.Dispose();
        _coordToSlot = grown;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_pages != null)
        {
            for (int p = 0; p < _pageCount; p++)
            {
                VoxelColumnStorage* page = _pages[p];
                if (page == null) continue;
                for (int i = 0; i < ColumnsPerPage; i++)
                {
                    if (page[i].ActiveFlag == 0) continue;
                    for (int sy = 0; sy < VoxelCoords.ColumnSubChunks; sy++)
                    {
                        if (page[i].BlockSlabIds[sy] >= 0)
                            _slabPool.ReleaseBlockSlab(page[i].BlockSlabIds[sy]);
                        if (page[i].LightSlabIds[sy] >= 0)
                            _slabPool.ReleaseLightSlab(page[i].LightSlabIds[sy]);
                    }
                }
                AllocatorManager.Free(page, (nuint)(ColumnsPerPage * sizeof(VoxelColumnStorage)), 64, Allocator.Persistent);
            }
            AllocatorManager.Free(_pages, (nuint)(MaxPages * sizeof(VoxelColumnStorage*)), 64, Allocator.Persistent);
            _pages = null;
        }

        if (_coordToSlot.IsCreated) _coordToSlot.Dispose();
        if (_freeSlots.IsCreated) _freeSlots.Dispose();
        _activeColumnCount = 0;
    }
}

/// <summary>
/// Unmanaged blittable read-only handle into <see cref="VoxelWorldMap"/> for zero-allocation parallel
/// terrain lighting, greedy meshing, DDA raycasting, and 4,000-mob terrain queries.
/// </summary>
public readonly unsafe struct VoxelWorldMapReader
{
    private const int ColumnsPerPageShift = 8;
    private const int ColumnsPerPageMask = (1 << ColumnsPerPageShift) - 1;

    private readonly VoxelColumnStorage** _pages;
    private readonly NativeParallelHashMapReadOnly<long, int> _coordToSlot;
    private readonly VoxelSlabPoolReader _slabs;

    public VoxelWorldMapReader(
        VoxelColumnStorage** pages,
        NativeParallelHashMapReadOnly<long, int> coordToSlot,
        VoxelSlabPoolReader slabs)
    {
        _pages = pages;
        _coordToSlot = coordToSlot;
        _slabs = slabs;
    }

    public bool IsValid => _pages != null && _slabs.IsValid;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public VoxelColumnStorage* GetColumnPtr(int slot)
        => _pages[slot >> ColumnsPerPageShift] + (slot & ColumnsPerPageMask);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetColumnPtr(int cx, int cz, out VoxelColumnStorage* col)
    {
        if (_coordToSlot.TryGetValue(VoxelCoords.PackColumnKey(cx, cz), out int slot))
        {
            col = GetColumnPtr(slot);
            return true;
        }
        col = null;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte GetVoxel(int wx, int wy, int wz)
    {
        if ((uint)wy >= VoxelCoords.WorldHeight) return (byte)VoxelId.Air;
        if (!TryGetColumnPtr(VoxelCoords.FloorDiv16(wx), VoxelCoords.FloorDiv16(wz), out VoxelColumnStorage* col))
            return (byte)VoxelId.Air;
        int sy = wy >> VoxelCoords.ChunkShift;
        int slabId = col->BlockSlabIds[sy];
        if (slabId < 0) return col->UniformBlock[sy];
        return _slabs.GetBlockSlabPtr(slabId)[VoxelCoords.VoxelIndex(wx & 15, wy & 15, wz & 15)];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte GetLight(int wx, int wy, int wz)
    {
        if (wy >= VoxelCoords.WorldHeight) return 0xF0;
        if (wy < 0) return 0x00;
        if (!TryGetColumnPtr(VoxelCoords.FloorDiv16(wx), VoxelCoords.FloorDiv16(wz), out VoxelColumnStorage* col))
            return 0xF0;
        int sy = wy >> VoxelCoords.ChunkShift;
        int slabId = col->LightSlabIds[sy];
        if (slabId < 0) return col->UniformLight[sy];
        return _slabs.GetLightSlabPtr(slabId)[VoxelCoords.VoxelIndex(wx & 15, wy & 15, wz & 15)];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetSurfaceHeight(int wx, int wz)
    {
        if (!TryGetColumnPtr(VoxelCoords.FloorDiv16(wx), VoxelCoords.FloorDiv16(wz), out VoxelColumnStorage* col))
            return VoxelCoords.SeaLevel;
        return col->SurfaceHeights[VoxelCoords.ColumnIndex2D(wx & 15, wz & 15)];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsSolid(int wx, int wy, int wz) => VoxelCatalog.IsSolid(GetVoxel(wx, wy, wz));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte* GetBlockSlabPtr(int slabId) => _slabs.GetBlockSlabPtr(slabId);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte* GetLightSlabPtr(int slabId) => _slabs.GetLightSlabPtr(slabId);
}
