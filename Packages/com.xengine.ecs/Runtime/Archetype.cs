using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using XEngine.Collections;

namespace XEngine.Ecs;

/// <summary>
/// 16-byte unmanaged buffer header embedded directly inside an <see cref="Archetype"/> chunk column.
/// When <see cref="Pointer"/> is null, elements reside inline immediately after this header inside the
/// 16 KiB chunk (zero extra allocations). When capacity exceeds <c>InlineCapacity</c>, elements spill
/// to a 64B-aligned unmanaged allocation freed automatically on destroy or component removal.
/// </summary>
[StructLayout(LayoutKind.Sequential, Size = 16)]
internal unsafe struct BufferHeader
{
    public byte* Pointer;
    public int Length;
    public int Capacity;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte* GetElementPointer(BufferHeader* header)
        => header->Pointer != null ? header->Pointer : (byte*)header + sizeof(BufferHeader);

    public static void EnsureCapacity(BufferHeader* header, int required, int elemSize, int inlineCapacity)
    {
        int currentCap = header->Pointer != null ? header->Capacity : inlineCapacity;
        if (required <= currentCap) return;

        int nextCap = Math.Max(required, Math.Max(4, currentCap * 2));
        nuint newBytes = checked((nuint)nextCap * (nuint)elemSize);
        byte* nextPtr = (byte*)AllocatorManager.Allocate(newBytes, 64, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);

        if (header->Length > 0)
        {
            byte* oldSrc = GetElementPointer(header);
            nuint copyBytes = (nuint)header->Length * (nuint)elemSize;
            Buffer.MemoryCopy(oldSrc, nextPtr, newBytes, copyBytes);
        }

        if (header->Pointer != null)
            AllocatorManager.Free(header->Pointer, (nuint)header->Capacity * (nuint)elemSize, 64, Allocator.Persistent);

        header->Pointer = nextPtr;
        header->Capacity = nextCap;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void FreeOverflow(BufferHeader* header, int elemSize)
    {
        if (header->Pointer != null)
        {
            AllocatorManager.Free(header->Pointer, (nuint)header->Capacity * (nuint)elemSize, 64, Allocator.Persistent);
            header->Pointer = null;
        }
        header->Length = 0;
        header->Capacity = 0;
    }
}

/// <summary>
/// 100% unmanaged Archetype column metadata pointed to directly by every 16 KiB <see cref="ChunkHeader"/>.
/// Allows unmanaged <see cref="Chunk"/> handles and <see cref="IJobChunk"/> jobs to access component
/// spans, change versions, enableable bitmasks, and inline buffers with zero managed references.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct ArchetypeLayout
{
    public int ArchetypeId;
    public int ColumnCount;
    public int EnableableColumnCount;
    public int BufferColumnCount;
    public int ChunkCapacity;
    public int MaskWordsPerColumn;
    public int ChangeVersionsOffset;
    public int EnableMasksOffset;
    public int EntitiesOffset;
    public ulong ChunkComponentMask; // bit i == 1 => column i is IChunkComponentData (1 slot per chunk)
    public int* TypeIndices;        // sorted TypeIndex[ColumnCount]
    public int* ColumnOffsets;      // 64B-aligned byte offset from ChunkHeader* (0 if zero-sized)
    public int* ColumnStorageSizes; // bytes per entity (0 for tag, 16+inline*elem for buffer)
    public int* ColumnEnableIndex;  // -1 if non-enableable, else [0..EnableableColumnCount)
    public int* BufferElemSizes;    // 0 if non-buffer, else sizeof(T)
    public int* BufferInlineCaps;   // 0 if non-buffer, else InlineCapacity
    public ComponentBitset Bitset;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool IsChunkColumn(int colIdx)
        => (uint)colIdx < 64u && ((ChunkComponentMask >> colIdx) & 1UL) != 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int FindColumnIndex(int typeIndex)
    {
        int lo = 0;
        int hi = ColumnCount - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >> 1;
            int midType = TypeIndices[mid];
            if (midType == typeIndex) return mid;
            if (midType < typeIndex) lo = mid + 1;
            else hi = mid - 1;
        }
        return -1;
    }
}

/// <summary>
/// 64-byte cache-line-aligned header at offset 0 of every 16 KiB unmanaged chunk page.
/// </summary>
[StructLayout(LayoutKind.Sequential, Size = 64)]
internal unsafe struct ChunkHeader
{
    public ArchetypeLayout* Layout;
    public int Sequence;
    public int Count;
    public int Capacity;
    public int ListIndex;
    public uint OrderVersion;
    public uint Flags;
    public ulong Reserved0;
    public ulong Reserved1;
    public ulong Reserved2;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint* GetChangeVersions(ChunkHeader* h)
        => (uint*)((byte*)h + h->Layout->ChangeVersionsOffset);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong* GetEnableMask(ChunkHeader* h, int enableColIdx)
        => (ulong*)((byte*)h + h->Layout->EnableMasksOffset) + enableColIdx * h->Layout->MaskWordsPerColumn;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Entity* GetEntitiesPtr(ChunkHeader* h)
        => (Entity*)((byte*)h + h->Layout->EntitiesOffset);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte* GetColumnPtr(ChunkHeader* h, int colIdx)
        => (byte*)h + h->Layout->ColumnOffsets[colIdx];
}

/// <summary>
/// 8-byte unmanaged handle referencing a contiguous 16 KiB 64-byte-aligned unmanaged chunk page.
/// Zero managed heap allocation; safely embeddable directly inside unmanaged <see cref="IJobChunk"/> structs.
/// </summary>
[StructLayout(LayoutKind.Sequential, Size = 8)]
public readonly unsafe struct Chunk : IEquatable<Chunk>
{
    internal readonly ChunkHeader* Header;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal Chunk(ChunkHeader* header) => Header = header;

    public bool IsValid => Header != null;
    public int Capacity => Header != null ? Header->Capacity : 0;
    public int Sequence => Header != null ? Header->Sequence : 0;
    public int Count => Header != null ? Header->Count : 0;
    public float Occupancy => Capacity == 0 ? 1f : (float)Count / Capacity;
    public bool IsFull => Header != null && Header->Count >= Header->Capacity;
    public int ArchetypeId => Header != null && Header->Layout != null ? Header->Layout->ArchetypeId : -1;

    public Entity this[int index]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            if ((uint)index >= (uint)Header->Count) ThrowOutOfRange();
            return ChunkHeader.GetEntitiesPtr(Header)[index];
        }
    }

    public ReadOnlySpan<Entity> Entities
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => Header != null && Header->Count > 0
            ? new ReadOnlySpan<Entity>(ChunkHeader.GetEntitiesPtr(Header), Header->Count)
            : ReadOnlySpan<Entity>.Empty;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ReadOnlySpan<Entity> GetEntities(in EntityTypeHandle _) => Entities;

    /// <summary>Returns true if this chunk's archetype contains component type <typeparamref name="T"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Has<T>() where T : struct, IComponentData
        => Header != null && Header->Layout->Bitset.Contains(TypeManager.GetTypeIndex<T>());

    /// <summary>Direct span access to a contiguous 64-byte-aligned component column in this chunk.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<T> GetComponentData<T>() where T : struct, IComponentData
    {
        int colIdx = Header->Layout->FindColumnIndex(TypeManager.GetTypeIndex<T>());
        if (colIdx < 0) ThrowMissingComponent(typeof(T));
        if (Header->Layout->ColumnStorageSizes[colIdx] == 0)
            return Span<T>.Empty;
        return new Span<T>(ChunkHeader.GetColumnPtr(Header, colIdx), Header->Count);
    }

    /// <summary>O(1) cached-offset span access via <see cref="ComponentTypeHandle{T}"/> (zero search in hot loops).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<T> GetComponentData<T>(ref ComponentTypeHandle<T> handle) where T : struct, IComponentData
    {
        int colIdx = ResolveColumn(ref handle);
        if (colIdx < 0) ThrowMissingComponent(typeof(T));
        if (!handle.IsReadOnly)
            ChunkHeader.GetChangeVersions(Header)[colIdx] = handle.GlobalSystemVersion;
        if (Header->Layout->ColumnStorageSizes[colIdx] == 0)
            return Span<T>.Empty;
        return new Span<T>(ChunkHeader.GetColumnPtr(Header, colIdx), Header->Count);
    }

    /// <summary>O(1) raw unmanaged pointer to a component column for direct SIMD / pointer loops.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public T* GetComponentDataPtr<T>(ref ComponentTypeHandle<T> handle) where T : unmanaged, IComponentData
    {
        int colIdx = ResolveColumn(ref handle);
        if (colIdx < 0) ThrowMissingComponent(typeof(T));
        if (!handle.IsReadOnly)
            ChunkHeader.GetChangeVersions(Header)[colIdx] = handle.GlobalSystemVersion;
        return (T*)ChunkHeader.GetColumnPtr(Header, colIdx);
    }

    /// <summary>Direct 1-slot-per-chunk access for an <see cref="IChunkComponentData"/> component.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref T GetChunkComponentData<T>() where T : struct, IChunkComponentData
    {
        int colIdx = Header->Layout->FindColumnIndex(TypeManager.GetTypeIndex<T>());
        if (colIdx < 0) ThrowMissingComponent(typeof(T));
        return ref Unsafe.AsRef<T>(ChunkHeader.GetColumnPtr(Header, colIdx));
    }

    /// <summary>Updates a chunk-level <see cref="IChunkComponentData"/> value and stamps its change version.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SetChunkComponentData<T>(in T value, uint systemVersion = 0) where T : struct, IChunkComponentData
    {
        int colIdx = Header->Layout->FindColumnIndex(TypeManager.GetTypeIndex<T>());
        if (colIdx < 0) ThrowMissingComponent(typeof(T));
        Unsafe.AsRef<T>(ChunkHeader.GetColumnPtr(Header, colIdx)) = value;
        if (systemVersion != 0) ChunkHeader.GetChangeVersions(Header)[colIdx] = systemVersion;
    }

    /// <summary>Returns a read-only span over an entity's inline/overflow dynamic buffer without allocations.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ReadOnlySpan<T> GetBufferData<T>(int index) where T : struct, IBufferElementData
    {
        if ((uint)index >= (uint)Header->Count) ThrowOutOfRange();
        int colIdx = Header->Layout->FindColumnIndex(TypeManager.GetTypeIndex<T>());
        if (colIdx < 0) ThrowMissingComponent(typeof(T));
        int stride = Header->Layout->ColumnStorageSizes[colIdx];
        BufferHeader* bh = (BufferHeader*)(ChunkHeader.GetColumnPtr(Header, colIdx) + index * stride);
        return bh->Length > 0 ? new ReadOnlySpan<T>(BufferHeader.GetElementPointer(bh), bh->Length) : ReadOnlySpan<T>.Empty;
    }

    /// <summary>O(1) chunk-level change filter: returns true iff this component column changed after <paramref name="lastSystemVersion"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool DidChange<T>(ref ComponentTypeHandle<T> handle, uint lastSystemVersion) where T : struct, IComponentData
    {
        int colIdx = ResolveColumn(ref handle);
        if (colIdx < 0) return false;
        uint ver = ChunkHeader.GetChangeVersions(Header)[colIdx];
        return ChangeVersionUtility.DidChange(ver, lastSystemVersion);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool DidChange(int typeIndex, uint lastSystemVersion)
    {
        int colIdx = Header->Layout->FindColumnIndex(typeIndex);
        if (colIdx < 0) return false;
        return ChangeVersionUtility.DidChange(ChunkHeader.GetChangeVersions(Header)[colIdx], lastSystemVersion);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint GetChangeVersion(int typeIndex)
    {
        int colIdx = Header->Layout->FindColumnIndex(typeIndex);
        return colIdx >= 0 ? ChunkHeader.GetChangeVersions(Header)[colIdx] : 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsComponentEnabled<T>(int indexInChunk) where T : struct, IComponentData
        => IsComponentEnabledByTypeIndex(TypeManager.GetTypeIndex<T>(), indexInChunk);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool IsComponentEnabledByTypeIndex(int typeIndex, int indexInChunk)
    {
        int colIdx = Header->Layout->FindColumnIndex(typeIndex);
        if (colIdx < 0) return false;
        int enableIdx = Header->Layout->ColumnEnableIndex[colIdx];
        if (enableIdx < 0) return true;
        ulong* mask = ChunkHeader.GetEnableMask(Header, enableIdx);
        return (mask[indexInChunk >> 6] & (1UL << (indexInChunk & 63))) != 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsComponentEnabled<T>(ref ComponentTypeHandle<T> handle, int indexInChunk) where T : struct, IComponentData
    {
        int colIdx = ResolveColumn(ref handle);
        if (colIdx < 0) return false;
        int enableIdx = Header->Layout->ColumnEnableIndex[colIdx];
        if (enableIdx < 0) return true;
        ulong* mask = ChunkHeader.GetEnableMask(Header, enableIdx);
        return (mask[indexInChunk >> 6] & (1UL << (indexInChunk & 63))) != 0;
    }

    /// <summary>Returns the raw 64-bit enableable bitmask words for fast <c>BitOperations.TrailingZeroCount</c> loops.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ReadOnlySpan<ulong> GetEnabledMaskWords<T>(ref ComponentTypeHandle<T> handle) where T : struct, IComponentData
    {
        int colIdx = ResolveColumn(ref handle);
        if (colIdx < 0) return ReadOnlySpan<ulong>.Empty;
        int enableIdx = Header->Layout->ColumnEnableIndex[colIdx];
        if (enableIdx < 0) return ReadOnlySpan<ulong>.Empty;
        return new ReadOnlySpan<ulong>(ChunkHeader.GetEnableMask(Header, enableIdx), Header->Layout->MaskWordsPerColumn);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int ResolveColumn<T>(ref ComponentTypeHandle<T> handle) where T : struct, IComponentData
    {
        ArchetypeLayout* layout = Header->Layout;
        if (handle.LastArchetypeId == layout->ArchetypeId)
            return handle.LastColumnIndex;
        int col = layout->FindColumnIndex(handle.TypeIndex);
        handle.LastArchetypeId = layout->ArchetypeId;
        handle.LastColumnIndex = col;
        return col;
    }

    public bool Equals(Chunk other) => Header == other.Header;
    public override bool Equals(object? obj) => obj is Chunk other && Header == other.Header;
    public override int GetHashCode() => ((nint)Header).GetHashCode();
    public static bool operator ==(Chunk left, Chunk right) => left.Header == right.Header;
    public static bool operator !=(Chunk left, Chunk right) => left.Header != right.Header;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowOutOfRange() => throw new IndexOutOfRangeException();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowMissingComponent(Type type)
        => throw new InvalidOperationException($"Chunk does not contain component {type}.");
}

/// <summary>Wrap-safe unsigned version comparison matching Unity DOTS <c>ChangeVersionUtility</c>.</summary>
public static class ChangeVersionUtility
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool DidChange(uint changeVersion, uint requiredVersion)
        => (int)(changeVersion - requiredVersion) > 0;
}

/// <summary>Precomputed raw-byte migration instructions between two Archetypes (zero boxing, 100% AOT).</summary>
internal readonly struct ColumnCopyInstruction
{
    public readonly int SrcOffset;
    public readonly int DstOffset;
    public readonly int StorageSize;
    public readonly int SrcColIndex;
    public readonly int DstColIndex;
    public readonly int SrcEnableIndex;
    public readonly int DstEnableIndex;
    public readonly bool IsBuffer;

    public ColumnCopyInstruction(int srcOffset, int dstOffset, int storageSize,
        int srcColIndex, int dstColIndex, int srcEnableIndex, int dstEnableIndex, bool isBuffer)
    {
        SrcOffset = srcOffset;
        DstOffset = dstOffset;
        StorageSize = storageSize;
        SrcColIndex = srcColIndex;
        DstColIndex = dstColIndex;
        SrcEnableIndex = srcEnableIndex;
        DstEnableIndex = dstEnableIndex;
        IsBuffer = isBuffer;
    }
}

internal readonly struct DroppedBufferColumn
{
    public readonly int SrcOffset;
    public readonly int StorageSize;
    public readonly int ElemSize;
    public DroppedBufferColumn(int srcOffset, int storageSize, int elemSize)
    {
        SrcOffset = srcOffset;
        StorageSize = storageSize;
        ElemSize = elemSize;
    }
}

internal sealed class ArchetypeMigrationPlan
{
    public readonly ColumnCopyInstruction[] Copies;
    public readonly DroppedBufferColumn[] DroppedBuffers;
    public readonly int[] AddedEnableIndices;

    public ArchetypeMigrationPlan(ColumnCopyInstruction[] copies, DroppedBufferColumn[] droppedBuffers, int[] addedEnableIndices)
    {
        Copies = copies;
        DroppedBuffers = droppedBuffers;
        AddedEnableIndices = addedEnableIndices;
    }
}

/// <summary>Canonical shared-component value binding for an Archetype bucket.</summary>
internal readonly struct SharedComponentEntry : IEquatable<SharedComponentEntry>, IComparable<SharedComponentEntry>
{
    public readonly int TypeIndex;
    public readonly int SharedValueIndex;

    public SharedComponentEntry(int typeIndex, int sharedValueIndex)
    {
        TypeIndex = typeIndex;
        SharedValueIndex = sharedValueIndex;
    }

    public bool Equals(SharedComponentEntry other) => TypeIndex == other.TypeIndex && SharedValueIndex == other.SharedValueIndex;
    public override bool Equals(object? obj) => obj is SharedComponentEntry other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(TypeIndex, SharedValueIndex);
    public int CompareTo(SharedComponentEntry other)
    {
        int cmp = TypeIndex.CompareTo(other.TypeIndex);
        return cmp != 0 ? cmp : SharedValueIndex.CompareTo(other.SharedValueIndex);
    }
}

/// <summary>
/// Structural table owning all 16 KiB unmanaged chunks for one unique sorted set of component types
/// (and optional <see cref="ISharedComponentData"/> values). Supports O(1) edge transitions,
/// O(1) writable chunk selection, and zero-allocation raw-memory structural migrations.
/// </summary>
public sealed unsafe class Archetype : IDisposable
{
    private readonly WorldArena _arena;
    private readonly ComponentType[] _components; // All components (regular + buffers + tags + shared)
    private readonly SharedComponentEntry[] _sharedEntries;
    internal readonly ArchetypeLayout* Layout;
    internal readonly int ArchetypeId;

    // Unmanaged list of active ChunkHeader* pointers owned by this Archetype.
    internal ChunkHeader** _chunks;
    internal int _chunkCount;
    internal int _chunkCapacity;
    internal int _entityCount;

    // Indices into _chunks that currently have Count < Capacity (O(1) writable chunk lookup).
    private int[] _nonFullIndices = new int[8];
    private int _nonFullCount;

    // O(1) structural transition edge caches.
    internal readonly Dictionary<int, Archetype> AddEdges = new();
    internal readonly Dictionary<int, Archetype> RemoveEdges = new();
    internal readonly Dictionary<(int TypeIndex, int SharedValueIndex), Archetype> SharedEdges = new();
    private readonly Dictionary<int, ArchetypeMigrationPlan> _migrationPlans = new();

    private bool _disposed;

    internal Archetype(int archetypeId, WorldArena arena, int[] sortedNonSharedTypes, SharedComponentEntry[] sharedEntries)
    {
        ArchetypeId = archetypeId;
        _arena = arena;
        _sharedEntries = sharedEntries;

        // Build full public ComponentType[] list (non-shared + shared).
        var allTypes = new ComponentType[sortedNonSharedTypes.Length + sharedEntries.Length];
        for (int i = 0; i < sortedNonSharedTypes.Length; i++)
            allTypes[i] = new ComponentType(sortedNonSharedTypes[i]);
        for (int i = 0; i < sharedEntries.Length; i++)
            allTypes[sortedNonSharedTypes.Length + i] = new ComponentType(sharedEntries[i].TypeIndex);
        Array.Sort(allTypes);
        _components = allTypes;

        Layout = BuildUnmanagedLayout(archetypeId, arena.ChunkSize, sortedNonSharedTypes, sharedEntries);
    }

    public IReadOnlyList<ComponentType> Components => _components;
    public int ChunkCapacity => Layout->ChunkCapacity;
    public int EntityCount => _entityCount;
    public int ChunkCount => _chunkCount;

    /// <summary>Snapshot list of chunks for diagnostics/compatibility; prefer <see cref="GetChunk"/> in hot paths.</summary>
    public IReadOnlyList<Chunk> Chunks
    {
        get
        {
            var result = new Chunk[_chunkCount];
            for (int i = 0; i < _chunkCount; i++) result[i] = new Chunk(_chunks[i]);
            return result;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Chunk GetChunk(int index) => new(_chunks[index]);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool HasComponent<T>() where T : struct, IComponentData
        => HasComponent(TypeManager.GetTypeIndex<T>());

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool HasComponent(Type type)
        => TypeManager.TryGetTypeIndex(type, out int idx) && HasComponent(idx);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool HasComponent(int typeIndex)
    {
        if ((uint)typeIndex < TypeManager.MaxInlineBitsetTypes)
            return Layout->Bitset.Contains(typeIndex);
        if (Layout->FindColumnIndex(typeIndex) >= 0) return true;
        for (int i = 0; i < _sharedEntries.Length; i++)
            if (_sharedEntries[i].TypeIndex == typeIndex) return true;
        return false;
    }

    internal int GetSharedValueIndex(int typeIndex)
    {
        for (int i = 0; i < _sharedEntries.Length; i++)
            if (_sharedEntries[i].TypeIndex == typeIndex) return _sharedEntries[i].SharedValueIndex;
        return 0;
    }

    internal ReadOnlySpan<SharedComponentEntry> SharedEntries => _sharedEntries;

    private static ArchetypeLayout* BuildUnmanagedLayout(
        int archetypeId,
        int chunkBytes,
        int[] sortedNonSharedTypes,
        SharedComponentEntry[] sharedEntries)
    {
        int colCount = sortedNonSharedTypes.Length;
        ArchetypeLayout* layout = (ArchetypeLayout*)NativeMemory.AlignedAlloc((nuint)sizeof(ArchetypeLayout), 64);
        NativeMemory.Clear(layout, (nuint)sizeof(ArchetypeLayout));

        layout->ArchetypeId = archetypeId;
        layout->ColumnCount = colCount;

        for (int i = 0; i < colCount; i++)
            layout->Bitset.Set(sortedNonSharedTypes[i]);
        for (int i = 0; i < sharedEntries.Length; i++)
            layout->Bitset.Set(sharedEntries[i].TypeIndex);

        if (colCount > 0)
        {
            layout->TypeIndices = (int*)NativeMemory.AlignedAlloc((nuint)(colCount * sizeof(int)), 64);
            layout->ColumnOffsets = (int*)NativeMemory.AlignedAlloc((nuint)(colCount * sizeof(int)), 64);
            layout->ColumnStorageSizes = (int*)NativeMemory.AlignedAlloc((nuint)(colCount * sizeof(int)), 64);
            layout->ColumnEnableIndex = (int*)NativeMemory.AlignedAlloc((nuint)(colCount * sizeof(int)), 64);
            layout->BufferElemSizes = (int*)NativeMemory.AlignedAlloc((nuint)(colCount * sizeof(int)), 64);
            layout->BufferInlineCaps = (int*)NativeMemory.AlignedAlloc((nuint)(colCount * sizeof(int)), 64);
        }

        int enableCount = 0;
        int bufferCount = 0;
        int bytesPerEntity = sizeof(Entity); // Column 0 is always 8-byte Entity.
        int nonZeroCols = 1; // Entity column.

        for (int i = 0; i < colCount; i++)
        {
            ref readonly ComponentTypeInfo info = ref TypeManager.GetTypeInfo(sortedNonSharedTypes[i]);
            layout->TypeIndices[i] = info.TypeIndex;
            layout->ColumnStorageSizes[i] = info.StorageSizeInChunk;
            if (info.IsChunkComponent)
            {
                if (i < 64) layout->ChunkComponentMask |= 1UL << i;
                nonZeroCols++;
            }
            else if (info.StorageSizeInChunk > 0)
            {
                bytesPerEntity += info.StorageSizeInChunk;
                nonZeroCols++;
            }
            if (info.IsEnableable)
            {
                layout->ColumnEnableIndex[i] = enableCount++;
            }
            else
            {
                layout->ColumnEnableIndex[i] = -1;
            }
            if (info.IsBuffer)
            {
                layout->BufferElemSizes[i] = Math.Max(1, info.ElementSize);
                layout->BufferInlineCaps[i] = info.BufferInlineCapacity;
                bufferCount++;
            }
            else
            {
                layout->BufferElemSizes[i] = 0;
                layout->BufferInlineCaps[i] = 0;
            }
        }

        layout->EnableableColumnCount = enableCount;
        layout->BufferColumnCount = bufferCount;

        // Solve exact maximum entity capacity fitting inside chunkBytes with 64-byte aligned columns.
        int headerAndVer = AlignUp(sizeof(ChunkHeader) + colCount * sizeof(uint), 8);
        int paddingBudget = nonZeroCols * 64 + 64;
        int available = Math.Max(bytesPerEntity, chunkBytes - headerAndVer - paddingBudget);
        int capacity = Math.Max(1, available / bytesPerEntity);

        // Iteratively refine exact layout fit so we never overflow chunkBytes.
        while (capacity > 1)
        {
            int total = ComputeTotalChunkBytes(layout, capacity, out _, out _, out _);
            if (total <= chunkBytes) break;
            capacity--;
        }

        ComputeTotalChunkBytes(layout, capacity, out int changeVerOffset, out int enableMasksOffset, out int entitiesOffset);
        layout->ChunkCapacity = capacity;
        layout->MaskWordsPerColumn = (capacity + 63) >> 6;
        layout->ChangeVersionsOffset = changeVerOffset;
        layout->EnableMasksOffset = enableMasksOffset;
        layout->EntitiesOffset = entitiesOffset;

        // Stamp final 64-byte-aligned column byte offsets.
        int cursor = AlignUp(entitiesOffset + capacity * sizeof(Entity), 64);
        for (int i = 0; i < colCount; i++)
        {
            int sz = layout->ColumnStorageSizes[i];
            if (sz == 0)
            {
                layout->ColumnOffsets[i] = 0;
                continue;
            }
            layout->ColumnOffsets[i] = cursor;
            cursor = layout->IsChunkColumn(i)
                ? AlignUp(cursor + sz, 64)
                : AlignUp(cursor + capacity * sz, 64);
        }

        return layout;
    }

    private static int ComputeTotalChunkBytes(
        ArchetypeLayout* layout,
        int capacity,
        out int changeVerOffset,
        out int enableMasksOffset,
        out int entitiesOffset)
    {
        changeVerOffset = sizeof(ChunkHeader); // 64
        int afterChangeVer = changeVerOffset + layout->ColumnCount * sizeof(uint);
        enableMasksOffset = AlignUp(afterChangeVer, 8);
        int maskWords = (capacity + 63) >> 6;
        int afterMasks = enableMasksOffset + layout->EnableableColumnCount * maskWords * sizeof(ulong);
        entitiesOffset = AlignUp(afterMasks, 64);
        int cursor = AlignUp(entitiesOffset + capacity * sizeof(Entity), 64);
        for (int i = 0; i < layout->ColumnCount; i++)
        {
            int sz = layout->ColumnStorageSizes[i];
            if (sz == 0) continue;
            cursor = layout->IsChunkColumn(i)
                ? AlignUp(cursor + sz, 64)
                : AlignUp(cursor + capacity * sz, 64);
        }
        return cursor;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int AlignUp(int value, int alignment) => (value + alignment - 1) & ~(alignment - 1);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal ChunkHeader* GetOrAllocateWritableChunk()
    {
        while (_nonFullCount > 0)
        {
            int idx = _nonFullIndices[_nonFullCount - 1];
            ChunkHeader* candidate = _chunks[idx];
            if (candidate->Count < candidate->Capacity)
                return candidate;
            _nonFullCount--;
        }
        return AllocateNewChunk();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private ChunkHeader* AllocateNewChunk()
    {
        if (_chunkCount == _chunkCapacity)
        {
            int nextCap = Math.Max(8, _chunkCapacity * 2);
            ChunkHeader** next = (ChunkHeader**)NativeMemory.AlignedAlloc((nuint)(nextCap * sizeof(ChunkHeader*)), 64);
            if (_chunks != null)
            {
                Buffer.MemoryCopy(_chunks, next, (nuint)(nextCap * sizeof(ChunkHeader*)), (nuint)(_chunkCount * sizeof(ChunkHeader*)));
                NativeMemory.AlignedFree(_chunks);
            }
            _chunks = next;
            _chunkCapacity = nextCap;
        }

        ChunkHeader* chunk = (ChunkHeader*)_arena.AllocateChunk();
        chunk->Layout = Layout;
        chunk->Sequence = _chunkCount;
        chunk->ListIndex = _chunkCount;
        chunk->Count = 0;
        chunk->Capacity = Layout->ChunkCapacity;
        chunk->OrderVersion = 1;

        int listIndex = _chunkCount++;
        _chunks[listIndex] = chunk;
        PushNonFull(listIndex);
        return chunk;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void PushNonFull(int chunkListIndex)
    {
        if (_nonFullCount == _nonFullIndices.Length)
            Array.Resize(ref _nonFullIndices, _nonFullIndices.Length * 2);
        _nonFullIndices[_nonFullCount++] = chunkListIndex;
    }

    /// <summary>Adds one entity to a writable chunk and initializes its enableable bits to enabled (1).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int AddEntity(Entity entity, uint systemVersion, out ChunkHeader* chunk)
    {
        chunk = GetOrAllocateWritableChunk();
        int idx = chunk->Count++;
        ChunkHeader.GetEntitiesPtr(chunk)[idx] = entity;

        // Default all enableable components on newly added entity to enabled.
        int enableCols = Layout->EnableableColumnCount;
        if (enableCols > 0)
        {
            int word = idx >> 6;
            ulong bit = 1UL << (idx & 63);
            for (int e = 0; e < enableCols; e++)
                ChunkHeader.GetEnableMask(chunk, e)[word] |= bit;
        }

        // Stamp change versions for all columns.
        uint* versions = ChunkHeader.GetChangeVersions(chunk);
        int colCount = Layout->ColumnCount;
        for (int c = 0; c < colCount; c++)
            versions[c] = systemVersion;

        chunk->OrderVersion++;
        _entityCount++;
        if (chunk->Count == chunk->Capacity && _nonFullCount > 0 && _nonFullIndices[_nonFullCount - 1] == chunk->ListIndex)
            _nonFullCount--;
        return idx;
    }

    /// <summary>
    /// Removes entity at <paramref name="index"/> via O(1) swap-back of all unmanaged columns,
    /// freeing overflow DynamicBuffers on the removed slot when <paramref name="freeOwnedBuffers"/> is true.
    /// </summary>
    internal Entity RemoveAtSwapBack(ChunkHeader* chunk, int index, bool freeOwnedBuffers, uint systemVersion)
    {
        bool wasFull = chunk->Count == chunk->Capacity;
        int last = --chunk->Count;
        _entityCount--;
        chunk->OrderVersion++;

        ArchetypeLayout* layout = Layout;
        int colCount = layout->ColumnCount;
        uint* versions = ChunkHeader.GetChangeVersions(chunk);

        if (freeOwnedBuffers && layout->BufferColumnCount > 0)
        {
            for (int c = 0; c < colCount; c++)
            {
                int elemSz = layout->BufferElemSizes[c];
                if (elemSz == 0) continue;
                int stride = layout->ColumnStorageSizes[c];
                BufferHeader* removedBuf = (BufferHeader*)(ChunkHeader.GetColumnPtr(chunk, c) + index * stride);
                BufferHeader.FreeOverflow(removedBuf, elemSz);
            }
        }

        Entity swapped = Entity.Null;
        if (index != last)
        {
            Entity* entities = ChunkHeader.GetEntitiesPtr(chunk);
            swapped = entities[last];
            entities[index] = swapped;
            entities[last] = Entity.Null;

            for (int c = 0; c < colCount; c++)
            {
                if (layout->IsChunkColumn(c)) continue;
                int stride = layout->ColumnStorageSizes[c];
                if (stride > 0)
                {
                    byte* colBase = ChunkHeader.GetColumnPtr(chunk, c);
                    byte* dst = colBase + index * stride;
                    byte* src = colBase + last * stride;
                    Unsafe.CopyBlockUnaligned(dst, src, (uint)stride);
                    Unsafe.InitBlockUnaligned(src, 0, (uint)stride);
                }

                int enableIdx = layout->ColumnEnableIndex[c];
                if (enableIdx >= 0)
                {
                    ulong* mask = ChunkHeader.GetEnableMask(chunk, enableIdx);
                    bool lastEnabled = (mask[last >> 6] & (1UL << (last & 63))) != 0;
                    if (lastEnabled) mask[index >> 6] |= 1UL << (index & 63);
                    else mask[index >> 6] &= ~(1UL << (index & 63));
                    mask[last >> 6] &= ~(1UL << (last & 63));
                }

                versions[c] = systemVersion;
            }
        }
        else
        {
            Entity* entities = ChunkHeader.GetEntitiesPtr(chunk);
            entities[last] = Entity.Null;

            for (int c = 0; c < colCount; c++)
            {
                if (layout->IsChunkColumn(c)) continue;
                int stride = layout->ColumnStorageSizes[c];
                if (stride > 0)
                {
                    byte* slot = ChunkHeader.GetColumnPtr(chunk, c) + last * stride;
                    Unsafe.InitBlockUnaligned(slot, 0, (uint)stride);
                }
                int enableIdx = layout->ColumnEnableIndex[c];
                if (enableIdx >= 0)
                {
                    ulong* mask = ChunkHeader.GetEnableMask(chunk, enableIdx);
                    mask[last >> 6] &= ~(1UL << (last & 63));
                }
            }
        }

        if (wasFull && chunk->Count < chunk->Capacity)
            PushNonFull(chunk->ListIndex);

        return swapped;
    }

    internal ArchetypeMigrationPlan GetOrBuildMigrationPlan(Archetype target)
    {
        if (_migrationPlans.TryGetValue(target.ArchetypeId, out ArchetypeMigrationPlan? plan))
            return plan;

        var copies = new List<ColumnCopyInstruction>(Layout->ColumnCount);
        var droppedBuffers = new List<DroppedBufferColumn>();
        var addedEnables = new List<int>();

        ArchetypeLayout* src = Layout;
        ArchetypeLayout* dst = target.Layout;

        for (int sc = 0; sc < src->ColumnCount; sc++)
        {
            if (src->IsChunkColumn(sc)) continue;
            int typeIdx = src->TypeIndices[sc];
            int dc = dst->FindColumnIndex(typeIdx);
            if (dc >= 0)
            {
                copies.Add(new ColumnCopyInstruction(
                    src->ColumnOffsets[sc],
                    dst->ColumnOffsets[dc],
                    src->ColumnStorageSizes[sc],
                    sc,
                    dc,
                    src->ColumnEnableIndex[sc],
                    dst->ColumnEnableIndex[dc],
                    src->BufferElemSizes[sc] > 0));
            }
            else if (src->BufferElemSizes[sc] > 0)
            {
                droppedBuffers.Add(new DroppedBufferColumn(
                    src->ColumnOffsets[sc],
                    src->ColumnStorageSizes[sc],
                    src->BufferElemSizes[sc]));
            }
        }

        for (int dc = 0; dc < dst->ColumnCount; dc++)
        {
            int enableIdx = dst->ColumnEnableIndex[dc];
            if (enableIdx >= 0 && src->FindColumnIndex(dst->TypeIndices[dc]) < 0)
                addedEnables.Add(enableIdx);
        }

        plan = new ArchetypeMigrationPlan(copies.ToArray(), droppedBuffers.ToArray(), addedEnables.ToArray());
        _migrationPlans[target.ArchetypeId] = plan;
        return plan;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        // Free any overflow dynamic buffers before releasing chunks.
        if (Layout != null && Layout->BufferColumnCount > 0 && _chunks != null)
        {
            for (int ci = 0; ci < _chunkCount; ci++)
            {
                ChunkHeader* chunk = _chunks[ci];
                int count = chunk->Count;
                for (int c = 0; c < Layout->ColumnCount; c++)
                {
                    int elemSz = Layout->BufferElemSizes[c];
                    if (elemSz == 0) continue;
                    int stride = Layout->ColumnStorageSizes[c];
                    byte* colBase = ChunkHeader.GetColumnPtr(chunk, c);
                    for (int e = 0; e < count; e++)
                        BufferHeader.FreeOverflow((BufferHeader*)(colBase + e * stride), elemSz);
                }
            }
        }

        if (_chunks != null)
        {
            NativeMemory.AlignedFree(_chunks);
            _chunks = null;
        }
        _chunkCount = 0;
        _chunkCapacity = 0;
        _entityCount = 0;

        if (Layout != null)
        {
            if (Layout->TypeIndices != null) NativeMemory.AlignedFree(Layout->TypeIndices);
            if (Layout->ColumnOffsets != null) NativeMemory.AlignedFree(Layout->ColumnOffsets);
            if (Layout->ColumnStorageSizes != null) NativeMemory.AlignedFree(Layout->ColumnStorageSizes);
            if (Layout->ColumnEnableIndex != null) NativeMemory.AlignedFree(Layout->ColumnEnableIndex);
            if (Layout->BufferElemSizes != null) NativeMemory.AlignedFree(Layout->BufferElemSizes);
            if (Layout->BufferInlineCaps != null) NativeMemory.AlignedFree(Layout->BufferInlineCaps);
            NativeMemory.AlignedFree(Layout);
        }
    }
}

/// <summary>Read-only cursor passed to chunk-oriented helpers.</summary>
public readonly ref struct ChunkCursor
{
    private readonly ReadOnlySpan<Entity> _entities;
    internal ChunkCursor(ReadOnlySpan<Entity> entities) => _entities = entities;
    public int Count => _entities.Length;
    public Entity this[int index] => _entities[index];
    public ReadOnlySpan<Entity> Entities => _entities;
}
