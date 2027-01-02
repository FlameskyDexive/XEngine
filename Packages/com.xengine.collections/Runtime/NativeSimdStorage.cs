using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace XEngine.Collections;

/// <summary>
/// 4-lane true AoSoA Float3 SIMD block (48 bytes: XXXX YYYY ZZZZ).
/// Enables zero-shuffle Vector128 loads across SSE, AdvSimd (ARM NEON), and Wasm SIMD.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public unsafe struct Float3x4
{
    public fixed float X[4];
    public fixed float Y[4];
    public fixed float Z[4];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector128<float> LoadX()
    {
        fixed (float* p = X) return Vector128.Load(p);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector128<float> LoadY()
    {
        fixed (float* p = Y) return Vector128.Load(p);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector128<float> LoadZ()
    {
        fixed (float* p = Z) return Vector128.Load(p);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void StoreX(Vector128<float> v)
    {
        fixed (float* p = X) v.Store(p);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void StoreY(Vector128<float> v)
    {
        fixed (float* p = Y) v.Store(p);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void StoreZ(Vector128<float> v)
    {
        fixed (float* p = Z) v.Store(p);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector3 GetLane(int lane) => new(X[lane], Y[lane], Z[lane]);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SetLane(int lane, Vector3 value)
    {
        X[lane] = value.X;
        Y[lane] = value.Y;
        Z[lane] = value.Z;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SetLane(int lane, float x, float y, float z)
    {
        X[lane] = x;
        Y[lane] = y;
        Z[lane] = z;
    }
}

/// <summary>
/// 8-lane true AoSoA Float3 SIMD block (96 bytes: XXXXXXXX YYYYYYYY ZZZZZZZZ).
/// Enables zero-shuffle Vector256 loads on AVX2 while keeping all 3 components within 1.5 cache lines.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public unsafe struct Float3x8
{
    public fixed float X[8];
    public fixed float Y[8];
    public fixed float Z[8];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector256<float> LoadX()
    {
        fixed (float* p = X) return Vector256.Load(p);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector256<float> LoadY()
    {
        fixed (float* p = Y) return Vector256.Load(p);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector256<float> LoadZ()
    {
        fixed (float* p = Z) return Vector256.Load(p);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void StoreX(Vector256<float> v)
    {
        fixed (float* p = X) v.Store(p);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void StoreY(Vector256<float> v)
    {
        fixed (float* p = Y) v.Store(p);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void StoreZ(Vector256<float> v)
    {
        fixed (float* p = Z) v.Store(p);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector3 GetLane(int lane) => new(X[lane], Y[lane], Z[lane]);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SetLane(int lane, Vector3 value)
    {
        X[lane] = value.X;
        Y[lane] = value.Y;
        Z[lane] = value.Z;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SetLane(int lane, float x, float y, float z)
    {
        X[lane] = x;
        Y[lane] = y;
        Z[lane] = z;
    }
}

/// <summary>
/// True Structure-of-Arrays (SoA) unmanaged storage for 3D vectors: three 64-byte-aligned
/// contiguous float streams (X[], Y[], Z[]) allocated inside a single unmanaged block.
/// Tail elements are padded to a multiple of 8 floats for branchless AVX2/SSE/NEON SIMD loops.
/// </summary>
public unsafe struct NativeSoA3 : IDisposable
{
    private float* _base;
    private int _length;
    private int _strideFloats; // 64-byte aligned (multiple of 16 floats) per plane
    private Allocator _allocator;
    private AtomicSafetyHandle _safety;

    public NativeSoA3(int length, Allocator allocator = Allocator.Persistent, NativeArrayOptions options = NativeArrayOptions.ClearMemory)
    {
        if (length < 0) throw new ArgumentOutOfRangeException(nameof(length));
        if (allocator == Allocator.None) throw new ArgumentException("An allocating container requires an allocator.", nameof(allocator));

        _length = length;
        _allocator = allocator;
        _strideFloats = length == 0 ? 0 : checked(((length + 15) / 16) * 16);
        _safety = AtomicSafetyHandle.Create();
        _base = _strideFloats > 0
            ? AllocatorManager.Allocate<float>(checked(_strideFloats * 3), allocator, options, 64)
            : null;
    }

    public readonly int Length => _length;
    public readonly int PaddedLength => _strideFloats;
    public readonly Allocator Allocator => _allocator;
    public readonly bool IsCreated => _safety.IsValid && (_length == 0 || _base != null);

    public readonly Span<float> X
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get { _safety.CheckReadAndThrow(); return _length > 0 ? new Span<float>(_base, _length) : Span<float>.Empty; }
    }

    public readonly Span<float> Y
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get { _safety.CheckReadAndThrow(); return _length > 0 ? new Span<float>(_base + _strideFloats, _length) : Span<float>.Empty; }
    }

    public readonly Span<float> Z
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get { _safety.CheckReadAndThrow(); return _length > 0 ? new Span<float>(_base + _strideFloats * 2, _length) : Span<float>.Empty; }
    }

    public readonly Span<float> PaddedX => _strideFloats > 0 ? new Span<float>(_base, _strideFloats) : Span<float>.Empty;
    public readonly Span<float> PaddedY => _strideFloats > 0 ? new Span<float>(_base + _strideFloats, _strideFloats) : Span<float>.Empty;
    public readonly Span<float> PaddedZ => _strideFloats > 0 ? new Span<float>(_base + _strideFloats * 2, _strideFloats) : Span<float>.Empty;

    public readonly Vector3 this[int index]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            _safety.CheckReadAndThrow();
            if ((uint)index >= (uint)_length) throw new IndexOutOfRangeException();
            return new Vector3(_base[index], _base[_strideFloats + index], _base[_strideFloats * 2 + index]);
        }
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set
        {
            _safety.CheckWriteAndThrow();
            if ((uint)index >= (uint)_length) throw new IndexOutOfRangeException();
            _base[index] = value.X;
            _base[_strideFloats + index] = value.Y;
            _base[_strideFloats * 2 + index] = value.Z;
        }
    }

    public readonly void CopyFrom(ReadOnlySpan<Vector3> source)
    {
        _safety.CheckWriteAndThrow();
        if (source.Length != _length) throw new ArgumentException("Source length must match SoA length.");
        float* x = _base;
        float* y = _base + _strideFloats;
        float* z = _base + _strideFloats * 2;
        for (int i = 0; i < source.Length; i++)
        {
            Vector3 v = source[i];
            x[i] = v.X;
            y[i] = v.Y;
            z[i] = v.Z;
        }
    }

    public readonly void CopyTo(Span<Vector3> destination)
    {
        _safety.CheckReadAndThrow();
        if (destination.Length < _length) throw new ArgumentException("Destination is too small.");
        float* x = _base;
        float* y = _base + _strideFloats;
        float* z = _base + _strideFloats * 2;
        for (int i = 0; i < _length; i++)
            destination[i] = new Vector3(x[i], y[i], z[i]);
    }

    public void Dispose()
    {
        if (!_safety.IsValid)
        {
            _base = null;
            _length = 0;
            _strideFloats = 0;
            return;
        }
        float* ptr = _base;
        int total = _strideFloats * 3;
        Allocator alloc = _allocator;
        _base = null;
        _length = 0;
        _strideFloats = 0;
        _safety.Release();
        if (ptr != null)
            AllocatorManager.Free(ptr, total, alloc, 64);
    }
}

/// <summary>
/// True cache-blocked 8-lane AoSoA storage for Float3 vectors (<c>Float3x8[]</c>).
/// Each block holds 8 X, 8 Y, and 8 Z floats contiguously for zero-shuffle AVX2/SSE/NEON SIMD processing.
/// </summary>
public unsafe struct NativeAoSoA3 : IDisposable
{
    private NativeArray<Float3x8> _blocks;
    private int _length;

    public NativeAoSoA3(int length, Allocator allocator = Allocator.Persistent, NativeArrayOptions options = NativeArrayOptions.ClearMemory)
    {
        if (length < 0) throw new ArgumentOutOfRangeException(nameof(length));
        _length = length;
        int blockCount = length == 0 ? 0 : (length + 7) >> 3;
        _blocks = new NativeArray<Float3x8>(blockCount, allocator, options);
    }

    public readonly int Length => _length;
    public readonly int BlockCount => _blocks.Length;
    public readonly int PaddedLength => _blocks.Length * 8;
    public readonly Allocator Allocator => _blocks.Allocator;
    public readonly bool IsCreated => _blocks.IsCreated;

    public readonly Span<Float3x8> Blocks => _blocks.AsSpan();

    public readonly Vector3 this[int index]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            if ((uint)index >= (uint)_length) throw new IndexOutOfRangeException();
            return _blocks[index >> 3].GetLane(index & 7);
        }
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set
        {
            if ((uint)index >= (uint)_length) throw new IndexOutOfRangeException();
            _blocks[index >> 3].SetLane(index & 7, value);
        }
    }

    public readonly void CopyFrom(ReadOnlySpan<Vector3> source)
    {
        if (source.Length != _length) throw new ArgumentException("Source length must match logical length.");
        Span<Float3x8> blocks = _blocks.AsSpan();
        int fullBlocks = _length >> 3;
        for (int b = 0; b < fullBlocks; b++)
        {
            ref Float3x8 blk = ref blocks[b];
            int baseIdx = b << 3;
            for (int lane = 0; lane < 8; lane++) blk.SetLane(lane, source[baseIdx + lane]);
        }
        int rem = _length & 7;
        if (rem > 0)
        {
            ref Float3x8 blk = ref blocks[fullBlocks];
            int baseIdx = fullBlocks << 3;
            for (int lane = 0; lane < rem; lane++) blk.SetLane(lane, source[baseIdx + lane]);
            for (int lane = rem; lane < 8; lane++) blk.SetLane(lane, Vector3.Zero);
        }
    }

    public readonly void CopyTo(Span<Vector3> destination)
    {
        if (destination.Length < _length) throw new ArgumentException("Destination is too small.");
        ReadOnlySpan<Float3x8> blocks = _blocks.AsReadOnlySpan();
        for (int i = 0; i < _length; i++)
            destination[i] = blocks[i >> 3].GetLane(i & 7);
    }

    public void Dispose()
    {
        _blocks.Dispose();
        _length = 0;
    }
}

/// <summary>
/// 64-byte-aligned SIMD-padded blocked unmanaged array for arbitrary blittable scalars/structs.
/// Each block contains <c>BlockWidth</c> adjacent values and the final block is zero-padded.
/// </summary>
public unsafe struct NativeAoSoA<T> : IDisposable where T : unmanaged
{
    private NativeArray<T> _storage;
    private int _length;
    private int _blockWidth;

    public NativeAoSoA(int length, int blockWidth = 4, Allocator allocator = Allocator.Persistent)
    {
        if (length < 0) throw new ArgumentOutOfRangeException(nameof(length));
        if (blockWidth <= 0 || blockWidth > 64 || (blockWidth & (blockWidth - 1)) != 0)
            throw new ArgumentOutOfRangeException(nameof(blockWidth), "Block width must be a power of two between 1 and 64.");
        _blockWidth = blockWidth;
        _length = length;
        int padded = length == 0 ? 0 : checked(((length + blockWidth - 1) / blockWidth) * blockWidth);
        _storage = new NativeArray<T>(padded, allocator);
    }

    public readonly int Length => _length;
    public readonly int PaddedLength => _storage.Length;
    public readonly int BlockWidth => _blockWidth;
    public readonly int BlockCount => _blockWidth == 0 ? 0 : _storage.Length / _blockWidth;
    public readonly Allocator Allocator => _storage.Allocator;
    public readonly bool IsCreated => _storage.IsCreated;

    public readonly ref T this[int index]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            if ((uint)index >= (uint)_length) throw new IndexOutOfRangeException();
            return ref _storage[index];
        }
    }

    public readonly Span<T> GetBlock(int blockIndex)
    {
        if ((uint)blockIndex >= (uint)BlockCount) throw new IndexOutOfRangeException();
        return _storage.AsSpan().Slice(blockIndex * _blockWidth, _blockWidth);
    }

    public readonly Span<T> AsSpan() => _storage.AsSpan()[.._length];

    public readonly void CopyFrom(ReadOnlySpan<T> source)
    {
        if (source.Length != _length) throw new ArgumentException("Source length must match the logical length.", nameof(source));
        source.CopyTo(AsSpan());
    }

    public readonly void CopyTo(Span<T> destination)
    {
        if (destination.Length < _length) throw new ArgumentException("Destination is too small.", nameof(destination));
        AsSpan().CopyTo(destination);
    }

    public readonly void Clear() => _storage.Clear();

    public void Dispose()
    {
        _storage.Dispose();
        _length = 0;
    }
}
