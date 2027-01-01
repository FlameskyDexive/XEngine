using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace XEngine.Collections;

/// <summary>
/// Unmanaged, thread-safe FIFO queue backed by 4 KiB unmanaged block chains.
/// Value type (struct): zero managed heap allocations.
/// </summary>
public unsafe struct NativeQueue<T> : IDisposable where T : unmanaged
{
    private const int BlockBytes = 4096;

    [StructLayout(LayoutKind.Sequential)]
    internal struct QueueBlock
    {
        public QueueBlock* Next;
        public int ReadIndex;
        public int WriteIndex;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct QueueHeader
    {
        public QueueBlock* Head;
        public QueueBlock* Tail;
        public QueueBlock* FreePool;
        public int Count;
        public int CapacityPerBlock;
        public int SpinLock;
        public Allocator Allocator;
    }

    private QueueHeader* _header;
    private AtomicSafetyHandle _safety;

    public NativeQueue() : this(Allocator.Persistent) { }

    public NativeQueue(Allocator allocator)
    {
        if (allocator == Allocator.None) throw new ArgumentException("An allocating container requires an allocator.", nameof(allocator));
        _safety = AtomicSafetyHandle.Create();
        _header = (QueueHeader*)AllocatorManager.Allocate((nuint)sizeof(QueueHeader), 64, allocator, NativeArrayOptions.ClearMemory);
        _header->Allocator = allocator;
        _header->CapacityPerBlock = Math.Max(4, (BlockBytes - sizeof(QueueBlock)) / sizeof(T));
    }

    public readonly int Count
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            _safety.CheckReadAndThrow();
            return Volatile.Read(ref _header->Count);
        }
    }

    public readonly bool IsCreated => _header != null && _safety.IsValid;
    public readonly Allocator Allocator => _header != null ? _header->Allocator : Allocator.None;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AcquireLock(QueueHeader* h)
    {
        if (Interlocked.Exchange(ref h->SpinLock, 1) == 0) return;
        AcquireLockSlow(h);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void AcquireLockSlow(QueueHeader* h)
    {
        var spinner = new SpinWait();
        while (Interlocked.Exchange(ref h->SpinLock, 1) != 0)
            spinner.SpinOnce();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ReleaseLock(QueueHeader* h) => Volatile.Write(ref h->SpinLock, 0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static T* BlockData(QueueBlock* block) => (T*)((byte*)block + sizeof(QueueBlock));

    private static QueueBlock* RentBlock(QueueHeader* h)
    {
        QueueBlock* blk = h->FreePool;
        if (blk != null)
        {
            h->FreePool = blk->Next;
            blk->Next = null;
            blk->ReadIndex = 0;
            blk->WriteIndex = 0;
            return blk;
        }
        nuint bytes = (nuint)(sizeof(QueueBlock) + h->CapacityPerBlock * sizeof(T));
        blk = (QueueBlock*)AllocatorManager.Allocate(bytes, 64, h->Allocator, NativeArrayOptions.UninitializedMemory);
        blk->Next = null;
        blk->ReadIndex = 0;
        blk->WriteIndex = 0;
        return blk;
    }

    public readonly void Enqueue(T value)
    {
        _safety.CheckWriteAndThrow();
        QueueHeader* h = _header;
        AcquireLock(h);
        try
        {
            QueueBlock* tail = h->Tail;
            if (tail == null || tail->WriteIndex >= h->CapacityPerBlock)
            {
                QueueBlock* next = RentBlock(h);
                if (tail != null) tail->Next = next;
                else h->Head = next;
                h->Tail = next;
                tail = next;
            }
            BlockData(tail)[tail->WriteIndex++] = value;
            h->Count++;
        }
        finally
        {
            ReleaseLock(h);
        }
    }

    public readonly bool TryDequeue(out T value)
    {
        _safety.CheckWriteAndThrow();
        QueueHeader* h = _header;
        AcquireLock(h);
        try
        {
            QueueBlock* head = h->Head;
            if (head == null || head->ReadIndex >= head->WriteIndex)
            {
                value = default;
                return false;
            }
            value = BlockData(head)[head->ReadIndex++];
            h->Count--;
            if (head->ReadIndex >= head->WriteIndex)
            {
                h->Head = head->Next;
                if (h->Head == null) h->Tail = null;
                head->Next = h->FreePool;
                h->FreePool = head;
            }
            return true;
        }
        finally
        {
            ReleaseLock(h);
        }
    }

    public readonly void Clear()
    {
        _safety.CheckWriteAndThrow();
        QueueHeader* h = _header;
        AcquireLock(h);
        try
        {
            QueueBlock* curr = h->Head;
            while (curr != null)
            {
                QueueBlock* next = curr->Next;
                curr->Next = h->FreePool;
                h->FreePool = curr;
                curr = next;
            }
            h->Head = null;
            h->Tail = null;
            h->Count = 0;
        }
        finally
        {
            ReleaseLock(h);
        }
    }

    public readonly ParallelWriter AsParallelWriter()
    {
        _safety.CheckReadAndThrow();
        return new ParallelWriter(_header, _safety.CreateView());
    }

    public void Dispose()
    {
        if (!_safety.IsValid)
        {
            _header = null;
            return;
        }
        QueueHeader* h = _header;
        _header = null;
        _safety.Release();
        if (h != null)
        {
            nuint bytes = (nuint)(sizeof(QueueBlock) + h->CapacityPerBlock * sizeof(T));
            Allocator alloc = h->Allocator;
            FreeChain(h->Head, bytes, alloc);
            FreeChain(h->FreePool, bytes, alloc);
            AllocatorManager.Free(h, (nuint)sizeof(QueueHeader), 64, alloc);
        }
    }

    private static void FreeChain(QueueBlock* curr, nuint bytes, Allocator alloc)
    {
        while (curr != null)
        {
            QueueBlock* next = curr->Next;
            AllocatorManager.Free(curr, bytes, 64, alloc);
            curr = next;
        }
    }

    public readonly struct ParallelWriter
    {
        private readonly QueueHeader* _header;
        private readonly AtomicSafetyHandle _safety;

        internal ParallelWriter(QueueHeader* header, AtomicSafetyHandle safety)
        {
            _header = header;
            _safety = safety;
        }

        public void Enqueue(T value)
        {
            _safety.CheckReadAndThrow();
            var q = new NativeQueue<T> { _header = _header, _safety = _safety };
            q.Enqueue(value);
        }
    }
}

/// <summary>
/// Lock-free append-only unmanaged stream with cache-line-padded independent writer lanes.
/// Each worker thread writes to its own lane with 0 locks, 0 atomics, and 0 managed allocations.
/// </summary>
public unsafe struct NativeStream<T> : IDisposable where T : unmanaged
{
    private const int BlockBytes = 4096;

    [StructLayout(LayoutKind.Sequential)]
    internal struct StreamBlock
    {
        public StreamBlock* Next;
        public int Count;
    }

    // Padded to 64 bytes so concurrent writers on different lanes never share a cache line.
    [StructLayout(LayoutKind.Sequential, Size = 64)]
    internal struct LaneState
    {
        public StreamBlock* Head;
        public StreamBlock* Tail;
        public int TotalCount;
        public int CapacityPerBlock;
        public Allocator Allocator;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct StreamHeader
    {
        public LaneState* Lanes;
        public int LaneCount;
        public int CapacityPerBlock;
        public Allocator Allocator;
    }

    private StreamHeader* _header;
    private AtomicSafetyHandle _safety;

    public NativeStream(int laneCount, Allocator allocator = Allocator.Persistent)
    {
        if (laneCount <= 0) throw new ArgumentOutOfRangeException(nameof(laneCount));
        if (allocator == Allocator.None) throw new ArgumentException("An allocating container requires an allocator.", nameof(allocator));

        _safety = AtomicSafetyHandle.Create();
        _header = (StreamHeader*)AllocatorManager.Allocate((nuint)sizeof(StreamHeader), 64, allocator, NativeArrayOptions.ClearMemory);
        _header->LaneCount = laneCount;
        _header->Allocator = allocator;
        int cap = Math.Max(4, (BlockBytes - sizeof(StreamBlock)) / sizeof(T));
        _header->CapacityPerBlock = cap;
        _header->Lanes = (LaneState*)AllocatorManager.Allocate((nuint)(sizeof(LaneState) * laneCount), 64, allocator, NativeArrayOptions.ClearMemory);
        for (int i = 0; i < laneCount; i++)
        {
            _header->Lanes[i].CapacityPerBlock = cap;
            _header->Lanes[i].Allocator = allocator;
        }
    }

    public readonly int LaneCount => _header != null ? _header->LaneCount : 0;
    public readonly bool IsCreated => _header != null && _safety.IsValid;

    public readonly int Count()
    {
        _safety.CheckReadAndThrow();
        int sum = 0;
        for (int i = 0; i < _header->LaneCount; i++) sum += _header->Lanes[i].TotalCount;
        return sum;
    }

    public readonly NativeStreamWriter<T> AsWriter(int lane)
    {
        _safety.CheckReadAndThrow();
        if ((uint)lane >= (uint)_header->LaneCount) throw new ArgumentOutOfRangeException(nameof(lane));
        return new NativeStreamWriter<T>(&_header->Lanes[lane], _safety.CreateView());
    }

    public readonly Reader AsReader()
    {
        _safety.CheckReadAndThrow();
        return new Reader(_header, _safety.CreateView());
    }

    public readonly int CopyTo(Span<T> destination)
    {
        _safety.CheckReadAndThrow();
        int written = 0;
        for (int lane = 0; lane < _header->LaneCount; lane++)
        {
            StreamBlock* blk = _header->Lanes[lane].Head;
            while (blk != null)
            {
                if (written + blk->Count > destination.Length)
                    throw new ArgumentException("Destination is too small.", nameof(destination));
                new ReadOnlySpan<T>((T*)((byte*)blk + sizeof(StreamBlock)), blk->Count).CopyTo(destination.Slice(written));
                written += blk->Count;
                blk = blk->Next;
            }
        }
        return written;
    }

    /// <summary>Zero-allocation struct enumerable over all written items in deterministic lane order.</summary>
    public readonly ReadAllEnumerable ReadAll()
    {
        _safety.CheckReadAndThrow();
        return new ReadAllEnumerable(_header);
    }

    public void Dispose()
    {
        if (!_safety.IsValid)
        {
            _header = null;
            return;
        }
        StreamHeader* h = _header;
        _header = null;
        _safety.Release();
        if (h != null)
        {
            nuint blkBytes = (nuint)(sizeof(StreamBlock) + h->CapacityPerBlock * sizeof(T));
            Allocator alloc = h->Allocator;
            for (int i = 0; i < h->LaneCount; i++)
            {
                StreamBlock* curr = h->Lanes[i].Head;
                while (curr != null)
                {
                    StreamBlock* next = curr->Next;
                    AllocatorManager.Free(curr, blkBytes, 64, alloc);
                    curr = next;
                }
            }
            AllocatorManager.Free(h->Lanes, (nuint)(sizeof(LaneState) * h->LaneCount), 64, alloc);
            AllocatorManager.Free(h, (nuint)sizeof(StreamHeader), 64, alloc);
        }
    }

    public readonly struct Reader
    {
        private readonly StreamHeader* _header;
        private readonly AtomicSafetyHandle _safety;

        internal Reader(StreamHeader* header, AtomicSafetyHandle safety)
        {
            _header = header;
            _safety = safety;
        }

        public int LaneCount => _header->LaneCount;
        public int GetLaneCount(int lane)
        {
            _safety.CheckReadAndThrow();
            if ((uint)lane >= (uint)_header->LaneCount) throw new ArgumentOutOfRangeException(nameof(lane));
            return _header->Lanes[lane].TotalCount;
        }

        public LaneEnumerator GetLaneEnumerator(int lane)
        {
            _safety.CheckReadAndThrow();
            if ((uint)lane >= (uint)_header->LaneCount) throw new ArgumentOutOfRangeException(nameof(lane));
            return new LaneEnumerator(_header->Lanes[lane].Head);
        }
    }

    public struct LaneEnumerator
    {
        private StreamBlock* _block;
        private int _index;

        internal LaneEnumerator(StreamBlock* head)
        {
            _block = head;
            _index = -1;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool MoveNext()
        {
            while (_block != null)
            {
                if (++_index < _block->Count) return true;
                _block = _block->Next;
                _index = -1;
            }
            return false;
        }

        public readonly ref readonly T Current
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => ref ((T*)((byte*)_block + sizeof(StreamBlock)))[_index];
        }
    }

    public readonly struct ReadAllEnumerable
    {
        private readonly StreamHeader* _header;
        internal ReadAllEnumerable(StreamHeader* header) => _header = header;

        public Enumerator GetEnumerator() => new(_header);

        public T[] ToArray()
        {
            int count = 0;
            for (int i = 0; i < _header->LaneCount; i++) count += _header->Lanes[i].TotalCount;
            if (count == 0) return Array.Empty<T>();
            var result = new T[count];
            int offset = 0;
            for (int lane = 0; lane < _header->LaneCount; lane++)
            {
                StreamBlock* blk = _header->Lanes[lane].Head;
                while (blk != null)
                {
                    new ReadOnlySpan<T>((T*)((byte*)blk + sizeof(StreamBlock)), blk->Count).CopyTo(result.AsSpan(offset));
                    offset += blk->Count;
                    blk = blk->Next;
                }
            }
            return result;
        }

        public struct Enumerator
        {
            private readonly StreamHeader* _header;
            private int _lane;
            private StreamBlock* _block;
            private int _index;

            internal Enumerator(StreamHeader* header)
            {
                _header = header;
                _lane = 0;
                _block = header->LaneCount > 0 ? header->Lanes[0].Head : null;
                _index = -1;
            }

            public bool MoveNext()
            {
                while (true)
                {
                    if (_block != null)
                    {
                        if (++_index < _block->Count) return true;
                        _block = _block->Next;
                        _index = -1;
                        continue;
                    }
                    if (++_lane >= _header->LaneCount) return false;
                    _block = _header->Lanes[_lane].Head;
                    _index = -1;
                }
            }

            public readonly T Current => ((T*)((byte*)_block + sizeof(StreamBlock)))[_index];
        }
    }
}

/// <summary>Zero-lock writer bound to one lane of a <see cref="NativeStream{T}"/>.</summary>
public unsafe readonly struct NativeStreamWriter<T> where T : unmanaged
{
    private readonly NativeStream<T>.LaneState* _lane;
    private readonly AtomicSafetyHandle _safety;

    internal NativeStreamWriter(NativeStream<T>.LaneState* lane, AtomicSafetyHandle safety)
    {
        _lane = lane;
        _safety = safety;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Write(in T value)
    {
        _safety.CheckReadAndThrow();
        NativeStream<T>.LaneState* lane = _lane;
        NativeStream<T>.StreamBlock* tail = lane->Tail;
        if (tail == null || tail->Count >= lane->CapacityPerBlock)
            tail = AppendBlock(lane);
        ((T*)((byte*)tail + sizeof(NativeStream<T>.StreamBlock)))[tail->Count++] = value;
        lane->TotalCount++;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static NativeStream<T>.StreamBlock* AppendBlock(NativeStream<T>.LaneState* lane)
    {
        nuint bytes = (nuint)(sizeof(NativeStream<T>.StreamBlock) + lane->CapacityPerBlock * sizeof(T));
        var blk = (NativeStream<T>.StreamBlock*)AllocatorManager.Allocate(bytes, 64, lane->Allocator, NativeArrayOptions.UninitializedMemory);
        blk->Next = null;
        blk->Count = 0;
        if (lane->Tail != null) lane->Tail->Next = blk;
        else lane->Head = blk;
        lane->Tail = blk;
        return blk;
    }
}

// =============================================================================
// Shared unmanaged hash helpers for NativeParallelHashMap / MultiHashMap
// =============================================================================
internal static class UnmanagedKeyHelper<TKey> where TKey : unmanaged
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int GetHash(in TKey key)
    {
        if (typeof(TKey) == typeof(int))
        {
            uint x = (uint)Unsafe.As<TKey, int>(ref Unsafe.AsRef(in key));
            x = ((x >> 16) ^ x) * 0x45d9f3bu;
            x = ((x >> 16) ^ x) * 0x45d9f3bu;
            return (int)((x >> 16) ^ x);
        }
        if (typeof(TKey) == typeof(uint))
        {
            uint x = Unsafe.As<TKey, uint>(ref Unsafe.AsRef(in key));
            x = ((x >> 16) ^ x) * 0x45d9f3bu;
            x = ((x >> 16) ^ x) * 0x45d9f3bu;
            return (int)((x >> 16) ^ x);
        }
        if (typeof(TKey) == typeof(long))
        {
            ulong z = (ulong)Unsafe.As<TKey, long>(ref Unsafe.AsRef(in key));
            z = (z ^ (z >> 30)) * 0xbf58476d1ce4e5b9ul;
            z = (z ^ (z >> 27)) * 0x94d049bb133111ebul;
            return (int)(z ^ (z >> 31));
        }
        if (typeof(TKey) == typeof(ulong))
        {
            ulong z = Unsafe.As<TKey, ulong>(ref Unsafe.AsRef(in key));
            z = (z ^ (z >> 30)) * 0xbf58476d1ce4e5b9ul;
            z = (z ^ (z >> 27)) * 0x94d049bb133111ebul;
            return (int)(z ^ (z >> 31));
        }
        return EqualityComparer<TKey>.Default.GetHashCode(key);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool Equals(in TKey left, in TKey right)
    {
        if (typeof(TKey) == typeof(int))
            return Unsafe.As<TKey, int>(ref Unsafe.AsRef(in left)) == Unsafe.As<TKey, int>(ref Unsafe.AsRef(in right));
        if (typeof(TKey) == typeof(uint))
            return Unsafe.As<TKey, uint>(ref Unsafe.AsRef(in left)) == Unsafe.As<TKey, uint>(ref Unsafe.AsRef(in right));
        if (typeof(TKey) == typeof(long))
            return Unsafe.As<TKey, long>(ref Unsafe.AsRef(in left)) == Unsafe.As<TKey, long>(ref Unsafe.AsRef(in right));
        if (typeof(TKey) == typeof(ulong))
            return Unsafe.As<TKey, ulong>(ref Unsafe.AsRef(in left)) == Unsafe.As<TKey, ulong>(ref Unsafe.AsRef(in right));
        return EqualityComparer<TKey>.Default.Equals(left, right);
    }
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct UnsafeHashMapHeader<TKey, TValue>
    where TKey : unmanaged
    where TValue : unmanaged
{
    public TKey* Keys;
    public TValue* Values;
    public int* Next;
    public int* Buckets;
    public int Capacity;
    public int BucketMask;
    public int AllocatedIndex;
    public int FirstFree;
    public int Count;
    public Allocator Allocator;

    public int BucketCapacity
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => BucketMask + 1;
    }
}

internal static unsafe class UnsafeHashMapOps<TKey, TValue>
    where TKey : unmanaged
    where TValue : unmanaged
{
    public static UnsafeHashMapHeader<TKey, TValue>* Create(int capacity, Allocator allocator)
    {
        if (capacity < 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        if (allocator == Allocator.None) throw new ArgumentException("An allocating container requires an allocator.", nameof(allocator));

        int actualCap = Math.Max(4, capacity);
        int bucketCap = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(8, actualCap * 2));

        var h = (UnsafeHashMapHeader<TKey, TValue>*)AllocatorManager.Allocate(
            (nuint)sizeof(UnsafeHashMapHeader<TKey, TValue>), 64, allocator, NativeArrayOptions.ClearMemory);
        h->Allocator = allocator;
        h->Capacity = actualCap;
        h->BucketMask = bucketCap - 1;
        h->FirstFree = -1;
        AllocateBuffers(h, actualCap, bucketCap);
        return h;
    }

    private static void AllocateBuffers(UnsafeHashMapHeader<TKey, TValue>* h, int capacity, int bucketCap)
    {
        h->Keys = AllocatorManager.Allocate<TKey>(capacity, h->Allocator, NativeArrayOptions.UninitializedMemory);
        h->Values = AllocatorManager.Allocate<TValue>(capacity, h->Allocator, NativeArrayOptions.UninitializedMemory);
        h->Next = AllocatorManager.Allocate<int>(capacity, h->Allocator, NativeArrayOptions.UninitializedMemory);
        h->Buckets = AllocatorManager.Allocate<int>(bucketCap, h->Allocator, NativeArrayOptions.UninitializedMemory);
        NativeMemory.Fill(h->Buckets, (nuint)(bucketCap * sizeof(int)), 0xFF); // -1
    }

    public static void Free(UnsafeHashMapHeader<TKey, TValue>* h)
    {
        Allocator alloc = h->Allocator;
        AllocatorManager.Free(h->Keys, h->Capacity, alloc);
        AllocatorManager.Free(h->Values, h->Capacity, alloc);
        AllocatorManager.Free(h->Next, h->Capacity, alloc);
        AllocatorManager.Free(h->Buckets, h->BucketCapacity, alloc);
        AllocatorManager.Free(h, (nuint)sizeof(UnsafeHashMapHeader<TKey, TValue>), 64, alloc);
    }

    public static void Clear(UnsafeHashMapHeader<TKey, TValue>* h)
    {
        NativeMemory.Fill(h->Buckets, (nuint)(h->BucketCapacity * sizeof(int)), 0xFF);
        h->AllocatedIndex = 0;
        h->FirstFree = -1;
        h->Count = 0;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Rehash(UnsafeHashMapHeader<TKey, TValue>* h, int newCapacity)
    {
        int oldCap = h->Capacity;
        int oldBucketCap = h->BucketCapacity;
        TKey* oldKeys = h->Keys;
        TValue* oldValues = h->Values;
        int* oldNext = h->Next;
        int* oldBuckets = h->Buckets;

        int bucketCap = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(8, newCapacity * 2));
        h->Capacity = newCapacity;
        h->BucketMask = bucketCap - 1;
        AllocateBuffers(h, newCapacity, bucketCap);

        int newIdx = 0;
        for (int b = 0; b < oldBucketCap; b++)
        {
            int entry = oldBuckets[b];
            while (entry != -1)
            {
                TKey key = oldKeys[entry];
                TValue val = oldValues[entry];
                int newBucket = UnmanagedKeyHelper<TKey>.GetHash(in key) & h->BucketMask;
                h->Keys[newIdx] = key;
                h->Values[newIdx] = val;
                h->Next[newIdx] = h->Buckets[newBucket];
                h->Buckets[newBucket] = newIdx;
                newIdx++;
                entry = oldNext[entry];
            }
        }
        h->AllocatedIndex = newIdx;
        h->FirstFree = -1;

        Allocator alloc = h->Allocator;
        AllocatorManager.Free(oldKeys, oldCap, alloc);
        AllocatorManager.Free(oldValues, oldCap, alloc);
        AllocatorManager.Free(oldNext, oldCap, alloc);
        AllocatorManager.Free(oldBuckets, oldBucketCap, alloc);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryGetValue(UnsafeHashMapHeader<TKey, TValue>* h, in TKey key, out TValue value)
    {
        int bucket = UnmanagedKeyHelper<TKey>.GetHash(in key) & h->BucketMask;
        int entry = Volatile.Read(ref h->Buckets[bucket]);
        while (entry != -1)
        {
            if (UnmanagedKeyHelper<TKey>.Equals(in h->Keys[entry], in key))
            {
                value = h->Values[entry];
                return true;
            }
            entry = h->Next[entry];
        }
        value = default;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int AllocateEntrySingleThread(UnsafeHashMapHeader<TKey, TValue>* h)
    {
        if (h->FirstFree != -1)
        {
            int reused = h->FirstFree;
            h->FirstFree = h->Next[reused];
            return reused;
        }
        if (h->AllocatedIndex >= h->Capacity)
            Rehash(h, Math.Max(4, h->Capacity * 2));
        return h->AllocatedIndex++;
    }

    public static bool TryAddSingleThread(UnsafeHashMapHeader<TKey, TValue>* h, in TKey key, in TValue value, bool allowDuplicate)
    {
        int hash = UnmanagedKeyHelper<TKey>.GetHash(in key);
        int bucket = hash & h->BucketMask;
        if (!allowDuplicate)
        {
            int scan = h->Buckets[bucket];
            while (scan != -1)
            {
                if (UnmanagedKeyHelper<TKey>.Equals(in h->Keys[scan], in key))
                    return false;
                scan = h->Next[scan];
            }
        }

        int entry = AllocateEntrySingleThread(h);
        bucket = hash & h->BucketMask; // Recompute after potential rehash.
        h->Keys[entry] = key;
        h->Values[entry] = value;
        if (allowDuplicate && h->Buckets[bucket] != -1)
        {
            // Preserve deterministic insertion order for single-threaded multi-map adds.
            int tail = h->Buckets[bucket];
            while (h->Next[tail] != -1) tail = h->Next[tail];
            h->Next[entry] = -1;
            h->Next[tail] = entry;
        }
        else
        {
            h->Next[entry] = h->Buckets[bucket];
            h->Buckets[bucket] = entry;
        }
        h->Count++;
        return true;
    }

    /// <summary>Lock-free CAS insertion used by ParallelWriter (fixed capacity).</summary>
    public static bool TryAddParallel(UnsafeHashMapHeader<TKey, TValue>* h, in TKey key, in TValue value, bool allowDuplicate)
    {
        int hash = UnmanagedKeyHelper<TKey>.GetHash(in key);
        int bucket = hash & h->BucketMask;

        int entry = Interlocked.Increment(ref h->AllocatedIndex) - 1;
        if (entry >= h->Capacity)
        {
            Interlocked.Decrement(ref h->AllocatedIndex);
            throw new InvalidOperationException("NativeParallelHashMap capacity exceeded during parallel writes. Reserve sufficient capacity first.");
        }

        h->Keys[entry] = key;
        h->Values[entry] = value;

        while (true)
        {
            int head = Volatile.Read(ref h->Buckets[bucket]);
            if (!allowDuplicate)
            {
                int scan = head;
                while (scan != -1)
                {
                    if (UnmanagedKeyHelper<TKey>.Equals(in h->Keys[scan], in key))
                        return false; // Entry slot left unlinked until Clear/Dispose.
                    scan = h->Next[scan];
                }
            }
            h->Next[entry] = head;
            if (Interlocked.CompareExchange(ref h->Buckets[bucket], entry, head) == head)
            {
                Interlocked.Increment(ref h->Count);
                return true;
            }
        }
    }

    public static bool RemoveSingleThread(UnsafeHashMapHeader<TKey, TValue>* h, in TKey key)
    {
        int bucket = UnmanagedKeyHelper<TKey>.GetHash(in key) & h->BucketMask;
        int prev = -1;
        int curr = h->Buckets[bucket];
        while (curr != -1)
        {
            if (UnmanagedKeyHelper<TKey>.Equals(in h->Keys[curr], in key))
            {
                int next = h->Next[curr];
                if (prev == -1) h->Buckets[bucket] = next;
                else h->Next[prev] = next;

                h->Next[curr] = h->FirstFree;
                h->FirstFree = curr;
                h->Count--;
                return true;
            }
            prev = curr;
            curr = h->Next[curr];
        }
        return false;
    }
}

/// <summary>
/// Unmanaged bucket-chained hash map with lock-free parallel writer and zero-lock concurrent read-only views.
/// Value type (struct): zero managed heap allocations.
/// </summary>
public unsafe struct NativeParallelHashMap<TKey, TValue> : IDisposable
    where TKey : unmanaged
    where TValue : unmanaged
{
    private UnsafeHashMapHeader<TKey, TValue>* _header;
    private AtomicSafetyHandle _safety;

    public NativeParallelHashMap() : this(0, Allocator.Persistent) { }

    public NativeParallelHashMap(int capacity, Allocator allocator = Allocator.Persistent)
    {
        _safety = AtomicSafetyHandle.Create();
        _header = UnsafeHashMapOps<TKey, TValue>.Create(capacity, allocator);
    }

    public readonly int Count
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get { _safety.CheckReadAndThrow(); return Volatile.Read(ref _header->Count); }
    }

    public readonly int Capacity
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get { _safety.CheckReadAndThrow(); return _header->Capacity; }
    }

    public readonly bool IsCreated => _header != null && _safety.IsValid;

    public readonly bool TryAdd(TKey key, TValue value)
    {
        _safety.CheckWriteAndThrow();
        return UnsafeHashMapOps<TKey, TValue>.TryAddSingleThread(_header, in key, in value, allowDuplicate: false);
    }

    public readonly void Add(TKey key, TValue value)
    {
        if (!TryAdd(key, value))
            throw new ArgumentException($"An entry with the same key already exists: {key}.");
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool TryGetValue(TKey key, out TValue value)
    {
        _safety.CheckReadAndThrow();
        return UnsafeHashMapOps<TKey, TValue>.TryGetValue(_header, in key, out value);
    }

    public readonly bool Remove(TKey key)
    {
        _safety.CheckWriteAndThrow();
        return UnsafeHashMapOps<TKey, TValue>.RemoveSingleThread(_header, in key);
    }

    public readonly void Clear()
    {
        _safety.CheckWriteAndThrow();
        UnsafeHashMapOps<TKey, TValue>.Clear(_header);
    }

    public readonly ParallelWriter AsParallelWriter()
    {
        _safety.CheckReadAndThrow();
        return new ParallelWriter(_header, _safety.CreateView());
    }

    public readonly NativeParallelHashMapReadOnly<TKey, TValue> AsReadOnly()
    {
        _safety.CheckReadAndThrow();
        return new NativeParallelHashMapReadOnly<TKey, TValue>(_header, _safety.CreateView());
    }

    public void Dispose()
    {
        if (!_safety.IsValid)
        {
            _header = null;
            return;
        }
        var h = _header;
        _header = null;
        _safety.Release();
        if (h != null) UnsafeHashMapOps<TKey, TValue>.Free(h);
    }

    public readonly struct ParallelWriter
    {
        private readonly UnsafeHashMapHeader<TKey, TValue>* _header;
        private readonly AtomicSafetyHandle _safety;

        internal ParallelWriter(UnsafeHashMapHeader<TKey, TValue>* header, AtomicSafetyHandle safety)
        {
            _header = header;
            _safety = safety;
        }

        public bool TryAdd(TKey key, TValue value)
        {
            _safety.CheckReadAndThrow();
            return UnsafeHashMapOps<TKey, TValue>.TryAddParallel(_header, in key, in value, allowDuplicate: false);
        }
    }
}

/// <summary>Zero-lock, non-owning read-only view over a <see cref="NativeParallelHashMap{TKey, TValue}"/>.</summary>
public unsafe readonly struct NativeParallelHashMapReadOnly<TKey, TValue>
    where TKey : unmanaged
    where TValue : unmanaged
{
    private readonly UnsafeHashMapHeader<TKey, TValue>* _header;
    private readonly AtomicSafetyHandle _safety;

    internal NativeParallelHashMapReadOnly(UnsafeHashMapHeader<TKey, TValue>* header, AtomicSafetyHandle safety)
    {
        _header = header;
        _safety = safety;
    }

    public bool IsCreated => _header != null && _safety.IsValid;
    public int Count => IsCreated ? Volatile.Read(ref _header->Count) : 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetValue(TKey key, out TValue value)
    {
        if (_header == null)
        {
            value = default;
            return false;
        }
        _safety.CheckReadAndThrow();
        return UnsafeHashMapOps<TKey, TValue>.TryGetValue(_header, in key, out value);
    }
}

/// <summary>
/// Unmanaged multi-value hash map storing duplicate keys directly inside the unmanaged bucket chain.
/// Zero managed List allocations, lock-free parallel writer, and zero-lock concurrent reads.
/// </summary>
public unsafe struct NativeParallelMultiHashMap<TKey, TValue> : IDisposable
    where TKey : unmanaged
    where TValue : unmanaged
{
    private UnsafeHashMapHeader<TKey, TValue>* _header;
    private AtomicSafetyHandle _safety;

    public NativeParallelMultiHashMap() : this(0, Allocator.Persistent) { }

    public NativeParallelMultiHashMap(int capacity, Allocator allocator = Allocator.Persistent)
    {
        _safety = AtomicSafetyHandle.Create();
        _header = UnsafeHashMapOps<TKey, TValue>.Create(capacity, allocator);
    }

    public readonly int Count
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get { _safety.CheckReadAndThrow(); return Volatile.Read(ref _header->Count); }
    }

    public readonly int Capacity
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get { _safety.CheckReadAndThrow(); return _header->Capacity; }
    }

    public readonly bool IsCreated => _header != null && _safety.IsValid;

    public readonly void Add(TKey key, TValue value)
    {
        _safety.CheckWriteAndThrow();
        UnsafeHashMapOps<TKey, TValue>.TryAddSingleThread(_header, in key, in value, allowDuplicate: true);
    }

    public readonly bool TryGetFirstValue(TKey key, out TValue value, out Enumerator iterator)
    {
        _safety.CheckReadAndThrow();
        return TryGetFirstInternal(_header, in key, out value, out iterator);
    }

    public readonly bool TryGetNextValue(out TValue value, ref Enumerator iterator)
    {
        _safety.CheckReadAndThrow();
        return TryGetNextInternal(_header, out value, ref iterator);
    }

    public readonly void Clear()
    {
        _safety.CheckWriteAndThrow();
        UnsafeHashMapOps<TKey, TValue>.Clear(_header);
    }

    public readonly ParallelWriter AsParallelWriter()
    {
        _safety.CheckReadAndThrow();
        return new ParallelWriter(_header, _safety.CreateView());
    }

    public readonly NativeParallelMultiHashMapReadOnly<TKey, TValue> AsReadOnly()
    {
        _safety.CheckReadAndThrow();
        return new NativeParallelMultiHashMapReadOnly<TKey, TValue>(_header, _safety.CreateView());
    }

    public void Dispose()
    {
        if (!_safety.IsValid)
        {
            _header = null;
            return;
        }
        var h = _header;
        _header = null;
        _safety.Release();
        if (h != null) UnsafeHashMapOps<TKey, TValue>.Free(h);
    }

    internal static bool TryGetFirstInternal(UnsafeHashMapHeader<TKey, TValue>* h, in TKey key, out TValue value, out Enumerator iterator)
    {
        int bucket = UnmanagedKeyHelper<TKey>.GetHash(in key) & h->BucketMask;
        int entry = Volatile.Read(ref h->Buckets[bucket]);
        while (entry != -1)
        {
            if (UnmanagedKeyHelper<TKey>.Equals(in h->Keys[entry], in key))
            {
                value = h->Values[entry];
                iterator = new Enumerator(key, h->Next[entry]);
                return true;
            }
            entry = h->Next[entry];
        }
        value = default;
        iterator = new Enumerator(default, -1);
        return false;
    }

    internal static bool TryGetNextInternal(UnsafeHashMapHeader<TKey, TValue>* h, out TValue value, ref Enumerator iterator)
    {
        int entry = iterator._nextEntry;
        while (entry != -1)
        {
            if (UnmanagedKeyHelper<TKey>.Equals(in h->Keys[entry], in iterator._key))
            {
                value = h->Values[entry];
                iterator._nextEntry = h->Next[entry];
                return true;
            }
            entry = h->Next[entry];
        }
        value = default;
        iterator._nextEntry = -1;
        return false;
    }

    public struct Enumerator
    {
        internal TKey _key;
        internal int _nextEntry;
        internal Enumerator(TKey key, int nextEntry)
        {
            _key = key;
            _nextEntry = nextEntry;
        }
    }

    public readonly struct ParallelWriter
    {
        private readonly UnsafeHashMapHeader<TKey, TValue>* _header;
        private readonly AtomicSafetyHandle _safety;

        internal ParallelWriter(UnsafeHashMapHeader<TKey, TValue>* header, AtomicSafetyHandle safety)
        {
            _header = header;
            _safety = safety;
        }

        public void Add(TKey key, TValue value)
        {
            _safety.CheckReadAndThrow();
            UnsafeHashMapOps<TKey, TValue>.TryAddParallel(_header, in key, in value, allowDuplicate: true);
        }
    }
}

/// <summary>Zero-lock, non-owning read-only view over a <see cref="NativeParallelMultiHashMap{TKey, TValue}"/>.</summary>
public unsafe readonly struct NativeParallelMultiHashMapReadOnly<TKey, TValue>
    where TKey : unmanaged
    where TValue : unmanaged
{
    private readonly UnsafeHashMapHeader<TKey, TValue>* _header;
    private readonly AtomicSafetyHandle _safety;

    internal NativeParallelMultiHashMapReadOnly(UnsafeHashMapHeader<TKey, TValue>* header, AtomicSafetyHandle safety)
    {
        _header = header;
        _safety = safety;
    }

    public bool IsCreated => _header != null && _safety.IsValid;
    public int Count => IsCreated ? Volatile.Read(ref _header->Count) : 0;

    public bool TryGetFirstValue(TKey key, out TValue value, out NativeParallelMultiHashMap<TKey, TValue>.Enumerator iterator)
    {
        if (_header == null)
        {
            value = default;
            iterator = default;
            return false;
        }
        _safety.CheckReadAndThrow();
        return NativeParallelMultiHashMap<TKey, TValue>.TryGetFirstInternal(_header, in key, out value, out iterator);
    }

    public bool TryGetNextValue(out TValue value, ref NativeParallelMultiHashMap<TKey, TValue>.Enumerator iterator)
    {
        if (_header == null)
        {
            value = default;
            return false;
        }
        _safety.CheckReadAndThrow();
        return NativeParallelMultiHashMap<TKey, TValue>.TryGetNextInternal(_header, out value, ref iterator);
    }
}
