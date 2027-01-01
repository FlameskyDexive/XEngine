using System;
using System.Runtime.CompilerServices;

namespace XEngine.Ecs;

/// <summary>
/// 100% unmanaged O(1) random-access component lookup backed directly by <see cref="EntityManagerData"/>.
/// Embeddable inside unmanaged parallel <see cref="IJobChunk"/> and <see cref="XEngine.Jobs.IJobParallelFor"/>
/// structs with zero managed references, zero dictionaries, and ~5-instruction dereferences.
/// </summary>
public readonly unsafe struct ComponentLookup<T> where T : struct, IComponentData
{
    private readonly EntityManagerData* _data;
    private readonly int _typeIndex;
    private readonly bool _isReadOnly;

    internal ComponentLookup(EntityManagerData* data, bool isReadOnly)
    {
        if (data == null) throw new ArgumentNullException(nameof(data));
        _data = data;
        _typeIndex = TypeManager.GetTypeIndex<T>();
        _isReadOnly = isReadOnly;
    }

    public bool IsReadOnly => _isReadOnly;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool TryResolve(Entity entity, out ChunkHeader* chunk, out int row, out int colIdx)
    {
        if (_data == null || _data->IsAlive == 0 || entity.VersionAndWorld == 0)
        {
            chunk = null; row = 0; colIdx = -1; return false;
        }
        uint idx = (uint)entity.Index;
        if (idx == 0 || idx >= (uint)_data->MetaCapacity)
        {
            chunk = null; row = 0; colIdx = -1; return false;
        }
        ref EntityMeta meta = ref _data->Meta[idx];
        if (meta.VersionAndWorld != entity.VersionAndWorld || meta.Chunk == null)
        {
            chunk = null; row = 0; colIdx = -1; return false;
        }
        chunk = meta.Chunk;
        row = meta.IndexInChunk;
        colIdx = chunk->Layout->FindColumnIndex(_typeIndex);
        return colIdx >= 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool HasComponent(Entity entity) => TryResolve(entity, out _, out _, out _);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetComponent(Entity entity, out T value)
    {
        if (!TryResolve(entity, out ChunkHeader* chunk, out int row, out int colIdx))
        {
            value = default;
            return false;
        }
        value = chunk->Layout->ColumnStorageSizes[colIdx] == 0
            ? default
            : Unsafe.Add(ref Unsafe.AsRef<T>(ChunkHeader.GetColumnPtr(chunk, colIdx)), row);
        return true;
    }

    public T this[Entity entity]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            if (!TryResolve(entity, out ChunkHeader* chunk, out int row, out int colIdx))
                ThrowMissing(entity);
            return chunk->Layout->ColumnStorageSizes[colIdx] == 0
                ? default
                : Unsafe.Add(ref Unsafe.AsRef<T>(ChunkHeader.GetColumnPtr(chunk, colIdx)), row);
        }
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set
        {
            if (_isReadOnly) ThrowReadOnly();
            if (!TryResolve(entity, out ChunkHeader* chunk, out int row, out int colIdx))
                ThrowMissing(entity);
            if (chunk->Layout->ColumnStorageSizes[colIdx] > 0)
                Unsafe.Add(ref Unsafe.AsRef<T>(ChunkHeader.GetColumnPtr(chunk, colIdx)), row) = value;
            ChunkHeader.GetChangeVersions(chunk)[colIdx] = ++_data->GlobalSystemVersion;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref T GetRefRW(Entity entity)
    {
        if (_isReadOnly) ThrowReadOnly();
        if (!TryResolve(entity, out ChunkHeader* chunk, out int row, out int colIdx))
            ThrowMissing(entity);
        ChunkHeader.GetChangeVersions(chunk)[colIdx] = ++_data->GlobalSystemVersion;
        return ref Unsafe.Add(ref Unsafe.AsRef<T>(ChunkHeader.GetColumnPtr(chunk, colIdx)), row);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref readonly T GetRefRO(Entity entity)
    {
        if (!TryResolve(entity, out ChunkHeader* chunk, out int row, out int colIdx))
            ThrowMissing(entity);
        return ref Unsafe.Add(ref Unsafe.AsRef<T>(ChunkHeader.GetColumnPtr(chunk, colIdx)), row);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowMissing(Entity entity)
        => throw new InvalidOperationException($"ComponentLookup<{typeof(T).Name}> has no component on {entity}.");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowReadOnly()
        => throw new InvalidOperationException($"ComponentLookup<{typeof(T).Name}> is read-only.");
}

/// <summary>
/// 100% unmanaged O(1) random-access dynamic-buffer lookup backed directly by <see cref="EntityManagerData"/>.
/// Embeddable inside unmanaged parallel jobs.
/// </summary>
public readonly unsafe struct BufferLookup<T> where T : struct, IBufferElementData
{
    private readonly EntityManagerData* _data;
    private readonly int _typeIndex;
    private readonly bool _isReadOnly;

    internal BufferLookup(EntityManagerData* data, bool isReadOnly)
    {
        if (data == null) throw new ArgumentNullException(nameof(data));
        _data = data;
        _typeIndex = TypeManager.GetTypeIndex<T>();
        _isReadOnly = isReadOnly;
    }

    public bool IsReadOnly => _isReadOnly;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool TryResolve(Entity entity, out ChunkHeader* chunk, out int row, out int colIdx)
    {
        if (_data == null || _data->IsAlive == 0 || entity.VersionAndWorld == 0)
        {
            chunk = null; row = 0; colIdx = -1; return false;
        }
        uint idx = (uint)entity.Index;
        if (idx == 0 || idx >= (uint)_data->MetaCapacity)
        {
            chunk = null; row = 0; colIdx = -1; return false;
        }
        ref EntityMeta meta = ref _data->Meta[idx];
        if (meta.VersionAndWorld != entity.VersionAndWorld || meta.Chunk == null)
        {
            chunk = null; row = 0; colIdx = -1; return false;
        }
        chunk = meta.Chunk;
        row = meta.IndexInChunk;
        colIdx = chunk->Layout->FindColumnIndex(_typeIndex);
        return colIdx >= 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool HasBuffer(Entity entity) => TryResolve(entity, out _, out _, out _);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetBuffer(Entity entity, out DynamicBuffer<T> buffer)
    {
        if (!TryResolve(entity, out ChunkHeader* chunk, out int row, out int colIdx))
        {
            buffer = default;
            return false;
        }
        ArchetypeLayout* layout = chunk->Layout;
        int stride = layout->ColumnStorageSizes[colIdx];
        BufferHeader* bh = (BufferHeader*)(ChunkHeader.GetColumnPtr(chunk, colIdx) + row * stride);
        uint* verPtr = &ChunkHeader.GetChangeVersions(chunk)[colIdx];
        buffer = new DynamicBuffer<T>(bh, verPtr, _data, _data->StructuralVersion, layout->BufferInlineCaps[colIdx], _isReadOnly);
        return true;
    }

    public DynamicBuffer<T> this[Entity entity] => GetBuffer(entity);

    public DynamicBuffer<T> GetBuffer(Entity entity)
    {
        if (!TryGetBuffer(entity, out DynamicBuffer<T> buffer))
            ThrowMissing(entity);
        return buffer;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowMissing(Entity entity)
        => throw new InvalidOperationException($"BufferLookup<{typeof(T).Name}> has no buffer on {entity}.");
}
