using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace XEngine.Collections;

/// <summary>
/// Contiguous 64-byte-aligned unmanaged array for blittable values.
/// Value type (struct): 0 managed heap allocations, safely embeddable inside unmanaged IJob structs.
/// </summary>
public unsafe struct NativeArray<T> : IDisposable where T : unmanaged
{
    internal T* _pointer;
    internal int _length;
    internal Allocator _allocator;
    internal AtomicSafetyHandle _safety;

    public NativeArray(int length, Allocator allocator = Allocator.Persistent, NativeArrayOptions options = NativeArrayOptions.ClearMemory)
    {
        if (length < 0) ThrowNegativeLength();
        if (allocator == Allocator.None) ThrowInvalidAllocator();

        _allocator = allocator;
        _length = length;
        _safety = AtomicSafetyHandle.Create();
        _pointer = length > 0
            ? AllocatorManager.Allocate<T>(length, allocator, options)
            : null;
    }

    public readonly int Length => _length;
    public readonly Allocator Allocator => _allocator;
    public readonly bool IsCreated => _safety.IsValid && (_length == 0 || _pointer != null);

    public readonly ref T this[int index]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            _safety.CheckReadAndThrow();
            if ((uint)index >= (uint)_length) ThrowOutOfRange();
            return ref _pointer[index];
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly T* GetUnsafePtr()
    {
        _safety.CheckWriteAndThrow();
        return _pointer;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly T* GetUnsafeReadOnlyPtr()
    {
        _safety.CheckReadAndThrow();
        return _pointer;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly Span<T> AsSpan()
    {
        _safety.CheckReadAndThrow();
        return _length > 0 && _pointer != null ? new Span<T>(_pointer, _length) : Span<T>.Empty;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly ReadOnlySpan<T> AsReadOnlySpan()
    {
        _safety.CheckReadAndThrow();
        return _length > 0 && _pointer != null ? new ReadOnlySpan<T>(_pointer, _length) : ReadOnlySpan<T>.Empty;
    }

    public readonly ReadOnly AsReadOnly()
    {
        _safety.CheckReadAndThrow();
        return new ReadOnly(_pointer, _length, _safety.CreateView());
    }

    public readonly NativeSlice<T> Slice(int start, int length)
        => new(this, start, length, 1);

    public readonly void CopyFrom(ReadOnlySpan<T> source)
    {
        _safety.CheckWriteAndThrow();
        if (source.Length != _length) ThrowLengthMismatch("Source length must match the array length.");
        source.CopyTo(AsSpan());
    }

    public readonly void CopyTo(Span<T> destination)
    {
        _safety.CheckReadAndThrow();
        if (destination.Length < _length) ThrowLengthMismatch("Destination is too small.");
        AsReadOnlySpan().CopyTo(destination);
    }

    public readonly void Clear()
    {
        _safety.CheckWriteAndThrow();
        if (_length > 0 && _pointer != null)
            NativeMemory.Clear(_pointer, (nuint)_length * (nuint)sizeof(T));
    }

    public readonly T[] ToArray()
    {
        _safety.CheckReadAndThrow();
        return AsReadOnlySpan().ToArray();
    }

    public void Dispose()
    {
        if (!_safety.IsValid)
        {
            _pointer = null;
            _length = 0;
            return;
        }
        T* ptr = _pointer;
        int len = _length;
        Allocator alloc = _allocator;
        _pointer = null;
        _length = 0;
        _safety.Release();
        if (ptr != null)
            AllocatorManager.Free(ptr, len, alloc);
    }

    public readonly Enumerator GetEnumerator()
    {
        _safety.CheckReadAndThrow();
        return new Enumerator(_pointer, _length);
    }

    public override readonly string ToString() => $"NativeArray<{typeof(T).Name}>[{_length}] ({_allocator})";

    public readonly struct ReadOnly
    {
        private readonly T* _pointer;
        private readonly int _length;
        private readonly AtomicSafetyHandle _safety;

        internal ReadOnly(T* pointer, int length, AtomicSafetyHandle safety)
        {
            _pointer = pointer;
            _length = length;
            _safety = safety;
        }

        public int Length => _length;
        public bool IsCreated => _safety.IsValid && (_length == 0 || _pointer != null);

        public ref readonly T this[int index]
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                _safety.CheckReadAndThrow();
                if ((uint)index >= (uint)_length) ThrowOutOfRange();
                return ref _pointer[index];
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ReadOnlySpan<T> AsReadOnlySpan()
        {
            _safety.CheckReadAndThrow();
            return _length > 0 && _pointer != null ? new ReadOnlySpan<T>(_pointer, _length) : ReadOnlySpan<T>.Empty;
        }
    }

    public struct Enumerator
    {
        private readonly T* _pointer;
        private readonly int _length;
        private int _index;

        internal Enumerator(T* pointer, int length)
        {
            _pointer = pointer;
            _length = length;
            _index = -1;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool MoveNext() => ++_index < _length;

        public readonly ref T Current
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => ref _pointer[_index];
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowNegativeLength() => throw new ArgumentOutOfRangeException("length");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowInvalidAllocator() => throw new ArgumentException("An allocating container requires an allocator.", "allocator");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowOutOfRange() => throw new IndexOutOfRangeException();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowLengthMismatch(string msg) => throw new ArgumentException(msg);
}

/// <summary>
/// Growable unmanaged list for blittable values.
/// Value type (struct) pointing to an unmanaged header so mutations inside jobs remain visible to the caller.
/// </summary>
public unsafe struct NativeList<T> : IDisposable where T : unmanaged
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct ListHeader
    {
        public T* Pointer;
        public int Length;
        public int Capacity;
        public Allocator Allocator;
    }

    internal ListHeader* _header;
    internal AtomicSafetyHandle _safety;

    public NativeList() : this(0, Allocator.Persistent) { }

    public NativeList(int capacity, Allocator allocator = Allocator.Persistent)
    {
        if (capacity < 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        if (allocator == Allocator.None) throw new ArgumentException("An allocating container requires an allocator.", nameof(allocator));

        _safety = AtomicSafetyHandle.Create();
        _header = (ListHeader*)AllocatorManager.Allocate((nuint)sizeof(ListHeader), 16, allocator, NativeArrayOptions.ClearMemory);
        _header->Allocator = allocator;
        _header->Length = 0;
        _header->Capacity = capacity;
        _header->Pointer = capacity > 0
            ? AllocatorManager.Allocate<T>(capacity, allocator, NativeArrayOptions.ClearMemory)
            : null;
    }

    public readonly int Length
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            _safety.CheckReadAndThrow();
            return _header->Length;
        }
    }

    public readonly int Capacity
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            _safety.CheckReadAndThrow();
            return _header->Capacity;
        }
    }

    public readonly Allocator Allocator => _header != null ? _header->Allocator : Allocator.None;
    public readonly bool IsCreated => _header != null && _safety.IsValid;

    public readonly ref T this[int index]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            _safety.CheckReadAndThrow();
            if ((uint)index >= (uint)_header->Length) ThrowOutOfRange();
            return ref _header->Pointer[index];
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly void Add(in T value)
    {
        _safety.CheckWriteAndThrow();
        ListHeader* h = _header;
        int len = h->Length;
        if (len == h->Capacity) Grow(h, len + 1);
        h->Pointer[len] = value;
        h->Length = len + 1;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly void AddRange(ReadOnlySpan<T> values)
    {
        _safety.CheckWriteAndThrow();
        if (values.IsEmpty) return;
        ListHeader* h = _header;
        int required = checked(h->Length + values.Length);
        if (required > h->Capacity) Grow(h, required);
        values.CopyTo(new Span<T>(h->Pointer + h->Length, values.Length));
        h->Length = required;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly Span<T> AsSpan()
    {
        _safety.CheckReadAndThrow();
        ListHeader* h = _header;
        return h->Length > 0 && h->Pointer != null ? new Span<T>(h->Pointer, h->Length) : Span<T>.Empty;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly ReadOnlySpan<T> AsReadOnlySpan()
    {
        _safety.CheckReadAndThrow();
        ListHeader* h = _header;
        return h->Length > 0 && h->Pointer != null ? new ReadOnlySpan<T>(h->Pointer, h->Length) : ReadOnlySpan<T>.Empty;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly T* GetUnsafePtr()
    {
        _safety.CheckWriteAndThrow();
        return _header->Pointer;
    }

    public readonly void Clear()
    {
        _safety.CheckWriteAndThrow();
        _header->Length = 0;
    }

    public readonly void RemoveAt(int index)
    {
        _safety.CheckWriteAndThrow();
        ListHeader* h = _header;
        if ((uint)index >= (uint)h->Length) ThrowOutOfRange();
        int tailCount = h->Length - index - 1;
        if (tailCount > 0)
        {
            nuint bytes = (nuint)tailCount * (nuint)sizeof(T);
            Buffer.MemoryCopy(h->Pointer + index + 1, h->Pointer + index, bytes, bytes);
        }
        h->Length--;
        h->Pointer[h->Length] = default;
    }

    public readonly void RemoveAtSwapBack(int index)
    {
        _safety.CheckWriteAndThrow();
        ListHeader* h = _header;
        if ((uint)index >= (uint)h->Length) ThrowOutOfRange();
        int last = --h->Length;
        if (index != last) h->Pointer[index] = h->Pointer[last];
        h->Pointer[last] = default;
    }

    public readonly void Resize(int length, bool clearNewValues = true)
    {
        _safety.CheckWriteAndThrow();
        if (length < 0) throw new ArgumentOutOfRangeException(nameof(length));
        ListHeader* h = _header;
        int previous = h->Length;
        if (length > h->Capacity) Grow(h, length);
        h->Length = length;
        if (clearNewValues && length > previous)
            NativeMemory.Clear(h->Pointer + previous, (nuint)(length - previous) * (nuint)sizeof(T));
        else if (length < previous)
            NativeMemory.Clear(h->Pointer + length, (nuint)(previous - length) * (nuint)sizeof(T));
    }

    public readonly void Reserve(int capacity)
    {
        _safety.CheckWriteAndThrow();
        if (capacity > _header->Capacity) Grow(_header, capacity);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Grow(ListHeader* h, int required)
    {
        int nextCap = Math.Max(required, Math.Max(4, h->Capacity * 2));
        T* nextPtr = AllocatorManager.Allocate<T>(nextCap, h->Allocator, NativeArrayOptions.UninitializedMemory);
        if (h->Length > 0 && h->Pointer != null)
        {
            nuint copyBytes = (nuint)h->Length * (nuint)sizeof(T);
            Buffer.MemoryCopy(h->Pointer, nextPtr, copyBytes, copyBytes);
        }
        if (h->Pointer != null)
            AllocatorManager.Free(h->Pointer, h->Capacity, h->Allocator);
        h->Pointer = nextPtr;
        h->Capacity = nextCap;
    }

    public void Dispose()
    {
        if (!_safety.IsValid)
        {
            _header = null;
            return;
        }
        ListHeader* h = _header;
        _header = null;
        _safety.Release();
        if (h != null)
        {
            Allocator alloc = h->Allocator;
            if (h->Pointer != null)
                AllocatorManager.Free(h->Pointer, h->Capacity, alloc);
            AllocatorManager.Free(h, (nuint)sizeof(ListHeader), 16, alloc);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowOutOfRange() => throw new IndexOutOfRangeException();
}

/// <summary>A single unmanaged value with explicit lifetime. Embeddable inside IJob structs.</summary>
public unsafe struct NativeReference<T> : IDisposable where T : unmanaged
{
    private T* _pointer;
    private Allocator _allocator;
    private AtomicSafetyHandle _safety;

    public NativeReference() : this(Allocator.Persistent, NativeArrayOptions.ClearMemory) { }

    public NativeReference(Allocator allocator, NativeArrayOptions options = NativeArrayOptions.ClearMemory)
    {
        if (allocator == Allocator.None) throw new ArgumentException("An allocating container requires an allocator.", nameof(allocator));
        _allocator = allocator;
        _safety = AtomicSafetyHandle.Create();
        _pointer = AllocatorManager.Allocate<T>(1, allocator, options);
    }

    public NativeReference(T initialValue, Allocator allocator = Allocator.Persistent)
        : this(allocator, NativeArrayOptions.UninitializedMemory)
    {
        *_pointer = initialValue;
    }

    public readonly Allocator Allocator => _allocator;
    public readonly bool IsCreated => _pointer != null && _safety.IsValid;

    public readonly ref T Value
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            _safety.CheckReadAndThrow();
            return ref *_pointer;
        }
    }

    public void Dispose()
    {
        if (!_safety.IsValid)
        {
            _pointer = null;
            return;
        }
        T* ptr = _pointer;
        Allocator alloc = _allocator;
        _pointer = null;
        _safety.Release();
        if (ptr != null)
            AllocatorManager.Free(ptr, 1, alloc);
    }
}

/// <summary>
/// Borrowed strided view over a <see cref="NativeArray{T}"/>.
/// Value type (struct): zero allocations on construction or sub-slicing. Disposing the view never frees its source.
/// </summary>
public unsafe struct NativeSlice<T> : IDisposable where T : unmanaged
{
    private T* _pointer;
    private int _length;
    private int _stride;
    private AtomicSafetyHandle _safety;

    public NativeSlice(NativeArray<T> source, int start, int length, int stride = 1)
    {
        if (!source.IsCreated) throw new ObjectDisposedException(nameof(NativeArray<T>));
        if (start < 0 || length < 0 || stride <= 0 || (length > 0 && start + (length - 1) * stride >= source.Length))
            throw new ArgumentOutOfRangeException(nameof(start));

        _pointer = source._pointer != null ? source._pointer + start : null;
        _length = length;
        _stride = stride;
        _safety = source._safety.CreateView();
    }

    private NativeSlice(T* pointer, int length, int stride, AtomicSafetyHandle safety)
    {
        _pointer = pointer;
        _length = length;
        _stride = stride;
        _safety = safety;
    }

    public readonly int Length => _length;
    public readonly int Stride => _stride;
    public readonly bool IsCreated => _safety.IsValid && (_length == 0 || _pointer != null);

    public readonly ref T this[int index]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            _safety.CheckReadAndThrow();
            if ((uint)index >= (uint)_length) ThrowOutOfRange();
            return ref _pointer[index * _stride];
        }
    }

    public readonly NativeSlice<T> Slice(int start, int length)
    {
        _safety.CheckReadAndThrow();
        if (start < 0 || length < 0 || start + length > _length)
            throw new ArgumentOutOfRangeException(nameof(start));
        return new NativeSlice<T>(_pointer + start * _stride, length, _stride, _safety);
    }

    public readonly void CopyTo(Span<T> destination)
    {
        _safety.CheckReadAndThrow();
        if (destination.Length < _length)
            throw new ArgumentException("Destination is too small.", nameof(destination));
        if (_stride == 1 && _length > 0)
        {
            new ReadOnlySpan<T>(_pointer, _length).CopyTo(destination);
            return;
        }
        for (int i = 0; i < _length; i++)
            destination[i] = _pointer[i * _stride];
    }

    /// <summary>Detaches this borrowed view without releasing the owning container.</summary>
    public void Dispose()
    {
        _pointer = null;
        _length = 0;
        _safety = default;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowOutOfRange() => throw new IndexOutOfRangeException();
}
