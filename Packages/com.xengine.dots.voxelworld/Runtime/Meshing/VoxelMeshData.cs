using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using XEngine.Collections;
using XEngine.Vector;

namespace XEngine.Dots.VoxelWorld;

/// <summary>
/// Compact unmanaged vertex written by <see cref="GreedyMeshingJob"/>.
/// Color encodes: R = 4-corner AO [0..255], G = 4-corner smooth skylight [0..255],
/// B = 4-corner smooth blocklight/torch [0..255], A = biome tint code.
/// UV2 encodes: X = Texture2DArray slice index, Y = emissive/lava flag [0..1].
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct VoxelVertex
{
    public Float3 Position;
    public Float3 Normal;
    public Float2 UV;
    public Float2 UV2;
    public Color32 Color;
}

/// <summary>
/// Unmanaged growable dynamic array stored directly in <see cref="Allocator.Persistent"/> without safety-handle
/// overhead, used inside per-sub-chunk mesh buffers written by parallel <see cref="GreedyMeshingJob"/> workers.
/// </summary>
public unsafe struct UnmanagedMeshList<T> where T : unmanaged
{
    public T* Data;
    public int Length;
    public int Capacity;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Clear() => Length = 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void EnsureAdditional(int additional)
    {
        int needed = Length + additional;
        if (needed <= Capacity) return;
        Grow(needed);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Grow(int minCapacity)
    {
        int newCap = Capacity == 0 ? 256 : Capacity * 2;
        while (newCap < minCapacity) newCap *= 2;
        T* next = (T*)AllocatorManager.Allocate(
            (nuint)(newCap * sizeof(T)), 64, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
        if (Data != null && Length > 0)
            Buffer.MemoryCopy(Data, next, (long)newCap * sizeof(T), (long)Length * sizeof(T));
        if (Data != null)
            AllocatorManager.Free(Data, (nuint)(Capacity * sizeof(T)), 64, Allocator.Persistent);
        Data = next;
        Capacity = newCap;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Add(in T value)
    {
        if (Length == Capacity) Grow(Length + 1);
        Data[Length++] = value;
    }

    public void Dispose()
    {
        if (Data != null)
        {
            AllocatorManager.Free(Data, (nuint)(Capacity * sizeof(T)), 64, Allocator.Persistent);
            Data = null;
        }
        Length = 0;
        Capacity = 0;
    }
}

/// <summary>
/// Unmanaged 3-pass geometry buffers for one 16x16x16 sub-chunk:
/// Opaque (cubes, torches, lanterns, fences, stairs, slabs, campfires),
/// Cutout (fancy leaves, transparent glass, X-cross wildflowers/tall-grass/mushrooms/reeds),
/// and Liquid (sloped flowing water, waterfalls, and glowing molten lava).
/// </summary>
public struct SubChunkMeshBuffers
{
    public UnmanagedMeshList<VoxelVertex> OpaqueVertices;
    public UnmanagedMeshList<uint> OpaqueIndices;
    public UnmanagedMeshList<VoxelVertex> CutoutVertices;
    public UnmanagedMeshList<uint> CutoutIndices;
    public UnmanagedMeshList<VoxelVertex> WaterVertices;
    public UnmanagedMeshList<uint> WaterIndices;

    public void Clear()
    {
        OpaqueVertices.Clear();
        OpaqueIndices.Clear();
        CutoutVertices.Clear();
        CutoutIndices.Clear();
        WaterVertices.Clear();
        WaterIndices.Clear();
    }

    public void Dispose()
    {
        OpaqueVertices.Dispose();
        OpaqueIndices.Dispose();
        CutoutVertices.Dispose();
        CutoutIndices.Dispose();
        WaterVertices.Dispose();
        WaterIndices.Dispose();
    }
}

/// <summary>
/// Unmanaged geometry container for one 16x128x16 column (8 independent sub-chunk buffers so editing a single
/// block only re-meshes 1 sub-chunk and stitches the 1-4 non-empty sub-chunk buffers cleanly).
/// </summary>
public unsafe struct ColumnMeshBuffers
{
    public int ChunkX;
    public int ChunkZ;
    public byte BuiltLodLevel;
    public byte NeedsUpload;
    public byte Active;
    public byte Reserved;

    public SubChunkMeshBuffers Sub0;
    public SubChunkMeshBuffers Sub1;
    public SubChunkMeshBuffers Sub2;
    public SubChunkMeshBuffers Sub3;
    public SubChunkMeshBuffers Sub4;
    public SubChunkMeshBuffers Sub5;
    public SubChunkMeshBuffers Sub6;
    public SubChunkMeshBuffers Sub7;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public SubChunkMeshBuffers* GetSub(int sy)
    {
        fixed (SubChunkMeshBuffers* first = &Sub0)
            return first + sy;
    }

    public void ClearAll()
    {
        for (int s = 0; s < VoxelCoords.ColumnSubChunks; s++)
            GetSub(s)->Clear();
    }

    public void GetTotals(out int opaqueVerts, out int opaqueIdx, out int waterVerts, out int waterIdx)
        => GetTotals(out opaqueVerts, out opaqueIdx, out _, out _, out waterVerts, out waterIdx);

    public void GetTotals(
        out int opaqueVerts, out int opaqueIdx,
        out int cutoutVerts, out int cutoutIdx,
        out int waterVerts, out int waterIdx)
    {
        opaqueVerts = opaqueIdx = cutoutVerts = cutoutIdx = waterVerts = waterIdx = 0;
        for (int s = 0; s < VoxelCoords.ColumnSubChunks; s++)
        {
            SubChunkMeshBuffers* sub = GetSub(s);
            opaqueVerts += sub->OpaqueVertices.Length;
            opaqueIdx += sub->OpaqueIndices.Length;
            cutoutVerts += sub->CutoutVertices.Length;
            cutoutIdx += sub->CutoutIndices.Length;
            waterVerts += sub->WaterVertices.Length;
            waterIdx += sub->WaterIndices.Length;
        }
    }

    public void Dispose()
    {
        for (int s = 0; s < VoxelCoords.ColumnSubChunks; s++)
            GetSub(s)->Dispose();
        Active = 0;
    }
}

/// <summary>
/// Pointer-stable unmanaged pool of <see cref="ColumnMeshBuffers"/> backed by <see cref="Allocator.Persistent"/>.
/// </summary>
public sealed unsafe class VoxelMeshBufferPool : IDisposable
{
    private const int PageShift = 7;
    private const int PerPage = 1 << PageShift;
    private const int PageMask = PerPage - 1;
    private const int MaxPages = 256;

    private ColumnMeshBuffers** _pages;
    private int _pageCount;
    private NativeList<int> _freeSlots;
    private int _activeCount;
    private bool _disposed;

    public VoxelMeshBufferPool(int initialCapacity = 512)
    {
        _pages = (ColumnMeshBuffers**)AllocatorManager.Allocate(
            (nuint)(MaxPages * sizeof(ColumnMeshBuffers*)), 64, Allocator.Persistent, NativeArrayOptions.ClearMemory);
        _freeSlots = new NativeList<int>(Math.Max(128, initialCapacity), Allocator.Persistent);
    }

    public int ActiveMeshSlots => _activeCount;

    public int AcquireSlot(int cx, int cz)
    {
        if (_freeSlots.Length == 0)
            GrowPage();

        int last = _freeSlots.Length - 1;
        int slot = _freeSlots[last];
        _freeSlots.RemoveAtSwapBack(last);

        ColumnMeshBuffers* buf = GetBufferPtr(slot);
        buf->ChunkX = cx;
        buf->ChunkZ = cz;
        buf->BuiltLodLevel = 0;
        buf->NeedsUpload = 0;
        buf->Active = 1;
        buf->ClearAll();
        _activeCount++;
        return slot;
    }

    public void ReleaseSlot(int slot)
    {
        if (slot < 0) return;
        ColumnMeshBuffers* buf = GetBufferPtr(slot);
        if (buf->Active == 0) return;
        buf->ClearAll();
        buf->Active = 0;
        buf->NeedsUpload = 0;
        _freeSlots.Add(slot);
        _activeCount--;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ColumnMeshBuffers* GetBufferPtr(int slot)
        => _pages[slot >> PageShift] + (slot & PageMask);

    private void GrowPage()
    {
        if (_pageCount >= MaxPages)
            throw new InvalidOperationException("VoxelMeshBufferPool exceeded maximum page count.");

        int p = _pageCount++;
        ColumnMeshBuffers* page = (ColumnMeshBuffers*)AllocatorManager.Allocate(
            (nuint)(PerPage * sizeof(ColumnMeshBuffers)), 64, Allocator.Persistent, NativeArrayOptions.ClearMemory);
        _pages[p] = page;
        int baseId = p << PageShift;
        for (int i = PerPage - 1; i >= 0; i--)
            _freeSlots.Add(baseId + i);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_pages != null)
        {
            for (int p = 0; p < _pageCount; p++)
            {
                ColumnMeshBuffers* page = _pages[p];
                if (page == null) continue;
                for (int i = 0; i < PerPage; i++)
                    page[i].Dispose();
                AllocatorManager.Free(page, (nuint)(PerPage * sizeof(ColumnMeshBuffers)), 64, Allocator.Persistent);
            }
            AllocatorManager.Free(_pages, (nuint)(MaxPages * sizeof(ColumnMeshBuffers*)), 64, Allocator.Persistent);
            _pages = null;
        }
        if (_freeSlots.IsCreated) _freeSlots.Dispose();
        _activeCount = 0;
    }
}
