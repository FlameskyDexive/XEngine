using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace XEngine.Ecs;

/// <summary>
/// Zero-allocation unmanaged handle to an entity's inline/overflow dynamic buffer stored directly
/// inside its 16 KiB <see cref="Chunk"/> column. Automatically invalidated by any structural change
/// or entity destruction via O(1) structural-version checks.
/// </summary>
public unsafe struct DynamicBuffer<T> where T : struct, IBufferElementData
{
    internal BufferHeader* _header;
    internal uint* _changeVersionPtr;
    internal EntityManagerData* _managerData;
    internal uint _expectedStructuralVersion;
    internal int _inlineCapacity;
    internal bool _isReadOnly;

    internal DynamicBuffer(
        BufferHeader* header,
        uint* changeVersionPtr,
        EntityManagerData* managerData,
        uint expectedStructuralVersion,
        int inlineCapacity,
        bool isReadOnly)
    {
        _header = header;
        _changeVersionPtr = changeVersionPtr;
        _managerData = managerData;
        _expectedStructuralVersion = expectedStructuralVersion;
        _inlineCapacity = inlineCapacity;
        _isReadOnly = isReadOnly;
    }

    public readonly bool IsCreated
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _header != null && _managerData != null
            && _managerData->IsAlive != 0
            && _managerData->StructuralVersion == _expectedStructuralVersion;
    }

    public readonly int Length
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            EnsureValid();
            return _header->Length;
        }
    }

    public readonly int Capacity
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            EnsureValid();
            return _header->Pointer != null ? _header->Capacity : _inlineCapacity;
        }
    }

    public readonly ref T this[int index]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            EnsureValid();
            if ((uint)index >= (uint)_header->Length) ThrowOutOfRange();
            if (!_isReadOnly) MarkChanged();
            return ref Unsafe.Add(ref Unsafe.AsRef<T>(BufferHeader.GetElementPointer(_header)), index);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly Span<T> AsSpan()
    {
        EnsureWritable();
        MarkChanged();
        return _header->Length > 0
            ? new Span<T>(BufferHeader.GetElementPointer(_header), _header->Length)
            : Span<T>.Empty;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly ReadOnlySpan<T> AsReadOnlySpan()
    {
        EnsureValid();
        return _header->Length > 0
            ? new ReadOnlySpan<T>(BufferHeader.GetElementPointer(_header), _header->Length)
            : ReadOnlySpan<T>.Empty;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly void Add(in T value)
    {
        EnsureWritable();
        BufferHeader* h = _header;
        int len = h->Length;
        BufferHeader.EnsureCapacity(h, len + 1, Unsafe.SizeOf<T>(), _inlineCapacity);
        Unsafe.Add(ref Unsafe.AsRef<T>(BufferHeader.GetElementPointer(h)), len) = value;
        h->Length = len + 1;
        MarkChanged();
    }

    public readonly void AddRange(ReadOnlySpan<T> values)
    {
        EnsureWritable();
        if (values.IsEmpty) return;
        BufferHeader* h = _header;
        int required = checked(h->Length + values.Length);
        BufferHeader.EnsureCapacity(h, required, Unsafe.SizeOf<T>(), _inlineCapacity);
        Span<T> dst = MemoryMarshal.CreateSpan(ref Unsafe.Add(ref Unsafe.AsRef<T>(BufferHeader.GetElementPointer(h)), h->Length), values.Length);
        values.CopyTo(dst);
        h->Length = required;
        MarkChanged();
    }

    public readonly void RemoveAt(int index)
    {
        EnsureWritable();
        BufferHeader* h = _header;
        if ((uint)index >= (uint)h->Length) ThrowOutOfRange();
        int elemSize = Unsafe.SizeOf<T>();
        byte* basePtr = BufferHeader.GetElementPointer(h);
        int tail = h->Length - index - 1;
        if (tail > 0)
        {
            nuint bytes = (nuint)tail * (nuint)elemSize;
            Buffer.MemoryCopy(basePtr + (index + 1) * elemSize, basePtr + index * elemSize, bytes, bytes);
        }
        h->Length--;
        Unsafe.Add(ref Unsafe.AsRef<T>(basePtr), h->Length) = default;
        MarkChanged();
    }

    public readonly void RemoveAtSwapBack(int index)
    {
        EnsureWritable();
        BufferHeader* h = _header;
        if ((uint)index >= (uint)h->Length) ThrowOutOfRange();
        ref T baseRef = ref Unsafe.AsRef<T>(BufferHeader.GetElementPointer(h));
        int last = --h->Length;
        if (index != last) Unsafe.Add(ref baseRef, index) = Unsafe.Add(ref baseRef, last);
        Unsafe.Add(ref baseRef, last) = default;
        MarkChanged();
    }

    public readonly void Clear()
    {
        EnsureWritable();
        if (_header->Length == 0) return;
        _header->Length = 0;
        MarkChanged();
    }

    public readonly T[] ToArray()
    {
        EnsureValid();
        return AsReadOnlySpan().ToArray();
    }

    public readonly void CopyTo(Span<T> destination)
    {
        EnsureValid();
        if (destination.Length < _header->Length)
            throw new ArgumentException("Destination is too small.", nameof(destination));
        AsReadOnlySpan().CopyTo(destination);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private readonly void MarkChanged()
    {
        uint ver = ++_managerData->GlobalSystemVersion;
        if (_changeVersionPtr != null) *_changeVersionPtr = ver;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private readonly void EnsureValid()
    {
        if (!IsCreated) ThrowInvalidated();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private readonly void EnsureWritable()
    {
        EnsureValid();
        if (_isReadOnly) ThrowReadOnly();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowInvalidated()
        => throw new InvalidOperationException("DynamicBuffer handle has been invalidated by a structural change or entity destruction.");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowReadOnly()
        => throw new InvalidOperationException($"DynamicBuffer<{typeof(T).Name}> is read-only.");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowOutOfRange() => throw new IndexOutOfRangeException();
}
