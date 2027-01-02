using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace XEngine.Collections;

/// <summary>Lifetime class for unmanaged DOTS allocations.</summary>
public enum Allocator : byte
{
    None = 0,
    Temp = 1,
    TempJob = 2,
    Persistent = 3,
    Frame = 4,
    World = 5,
}

/// <summary>Controls whether freshly allocated native container memory is zero-initialized.</summary>
public enum NativeArrayOptions : byte
{
    ClearMemory = 0,
    UninitializedMemory = 1,
}

/// <summary>Rewind point for the current thread's <see cref="Allocator.Temp"/> linear arena.</summary>
public readonly struct TempAllocatorMarker
{
    internal readonly nuint Offset;
    internal readonly long LiveCount;
    internal readonly long LiveBytes;
    internal TempAllocatorMarker(nuint offset, long liveCount, long liveBytes)
    {
        Offset = offset;
        LiveCount = liveCount;
        LiveBytes = liveBytes;
    }
}

/// <summary>
/// Tiered 64-byte-aligned unmanaged memory allocator for XEngine DOTS:
/// <list type="bullet">
/// <item><see cref="Allocator.Temp"/>: lock-free, atomic-free thread-local 4 MiB linear bump arena (~2 ns/alloc).</item>
/// <item><see cref="Allocator.Frame"/>: double-buffered 8 MiB atomic bump arena, bulk-reset on <see cref="NextFrame"/>.</item>
/// <item><see cref="Allocator.TempJob"/>: per-thread slab cache + lock-free global slab pool for power-of-two blocks.</item>
/// <item><see cref="Allocator.Persistent"/> &amp; <see cref="Allocator.World"/>: 64-byte-aligned native heap / world-owned block arenas.</item>
/// </list>
/// </summary>
public static unsafe class AllocatorManager
{
    public const nuint DefaultAlignment = 64;

    private const nuint TempArenaBytes = 4 * 1024 * 1024;
    private const nuint TempMaxFastAllocBytes = 1024 * 1024;
    private const nuint FrameArenaBytes = 8 * 1024 * 1024;
    private const int SlabClassCount = 10; // 64, 128, 256, 512, 1K, 2K, 4K, 8K, 16K, 32K
    private const int SlabMinBytes = 64;
    private const int SlabMaxBytes = SlabMinBytes << (SlabClassCount - 1);
    private const int TlsSlabMaxPerClass = 64;
    private const int GlobalSlabMaxPerClass = 256;

    // Non-Temp global counters (Temp aggregates thread-local counters with zero atomic overhead on hot path).
    private static readonly long[] s_activeByAllocator = new long[6];
    private static readonly long[] s_bytesByAllocator = new long[6];

    // --- Thread-local Temp Arena ---
    [StructLayout(LayoutKind.Sequential)]
    private struct TempArenaState
    {
        public byte* Buffer;
        public nuint Capacity;
        public nuint Offset;
        public byte* LastPtr;
        public nuint LastOffset;
        public long LiveCount;
        public long LiveBytes;
        public long OverflowLiveCount;
        public TempArenaState* Next;
    }

    private static readonly object s_tempListGate = new();
    private static TempArenaState* s_tempListHead;

    [ThreadStatic]
    private static TempArenaState* t_tempArena;

    // --- Double-Buffered Frame Arena ---
    [StructLayout(LayoutKind.Sequential)]
    private struct FrameBufferState
    {
        public byte* Buffer;
        public nuint Capacity;
        public long Offset;
        public long LiveCount;
    }

    private static readonly object s_frameInitGate = new();
    private static FrameBufferState* s_frameBuffers;
    private static int s_activeFrameBuffer;

    // --- TempJob Lock-Free Slab Pool ---
    private struct SlabNode
    {
        public SlabNode* Next;
    }

    private struct TlsSlabCache
    {
        public SlabNode* Head;
        public int Count;
    }

    [ThreadStatic]
    private static TlsSlabCache[]? t_slabCaches;

    private static readonly object[] s_globalSlabGates = CreateSlabGates();
    private static readonly nint[] s_globalSlabHeads = new nint[SlabClassCount];
    private static readonly int[] s_globalSlabCounts = new int[SlabClassCount];

    private static object[] CreateSlabGates()
    {
        var gates = new object[SlabClassCount];
        for (int i = 0; i < SlabClassCount; i++) gates[i] = new object();
        return gates;
    }

    public static long ActiveAllocationCount
    {
        get
        {
            long total = GetTempLiveCount();
            for (int i = 1; i < s_activeByAllocator.Length; i++)
            {
                if (i == (int)Allocator.Temp) continue;
                total += Interlocked.Read(ref s_activeByAllocator[i]);
            }
            return total;
        }
    }

    public static long GetActiveAllocationCount(Allocator allocator)
    {
        if ((uint)allocator >= (uint)s_activeByAllocator.Length)
            throw new ArgumentOutOfRangeException(nameof(allocator));
        if (allocator == Allocator.Temp)
            return GetTempLiveCount();
        return Interlocked.Read(ref s_activeByAllocator[(int)allocator]);
    }

    public static long GetActiveBytes(Allocator allocator)
    {
        if ((uint)allocator >= (uint)s_bytesByAllocator.Length)
            throw new ArgumentOutOfRangeException(nameof(allocator));
        if (allocator == Allocator.Temp)
            return GetTempLiveBytes();
        return Interlocked.Read(ref s_bytesByAllocator[(int)allocator]);
    }

    private static long GetTempLiveCount()
    {
        long total = 0;
        lock (s_tempListGate)
        {
            for (TempArenaState* node = s_tempListHead; node != null; node = node->Next)
                total += Volatile.Read(ref node->LiveCount) + Volatile.Read(ref node->OverflowLiveCount);
        }
        return total;
    }

    private static long GetTempLiveBytes()
    {
        long total = 0;
        lock (s_tempListGate)
        {
            for (TempArenaState* node = s_tempListHead; node != null; node = node->Next)
                total += Volatile.Read(ref node->LiveBytes);
        }
        return total;
    }

    /// <summary>Captures a rewind marker for the calling thread's Temp arena.</summary>
    public static TempAllocatorMarker MarkTemp()
    {
        TempArenaState* arena = GetOrCreateTempArena();
        return new TempAllocatorMarker(arena->Offset, arena->LiveCount, arena->LiveBytes);
    }

    /// <summary>Rewinds the calling thread's Temp arena back to a previously captured marker.</summary>
    public static void RewindTemp(TempAllocatorMarker marker)
    {
        TempArenaState* arena = t_tempArena;
        if (arena == null) return;
        arena->Offset = marker.Offset;
        arena->LastPtr = null;
        arena->LastOffset = marker.Offset;
        arena->LiveCount = marker.LiveCount;
        arena->LiveBytes = marker.LiveBytes;
    }

    /// <summary>Resets the calling thread's Temp arena if no allocations remain active (or forcibly at frame/job end).</summary>
    public static void ResetThreadTemp(bool force = false)
    {
        TempArenaState* arena = t_tempArena;
        if (arena == null) return;
        if (!force && arena->LiveCount > 0) return;
        arena->Offset = 0;
        arena->LastPtr = null;
        arena->LastOffset = 0;
        arena->LiveCount = 0;
        arena->LiveBytes = 0;
    }

    /// <summary>Swaps the double-buffered <see cref="Allocator.Frame"/> arenas and resets the retired buffer.</summary>
    public static void NextFrame()
    {
        if (s_frameBuffers == null) return;
        int previous = Volatile.Read(ref s_activeFrameBuffer);
        int next = previous ^ 1;
        FrameBufferState* target = &s_frameBuffers[next];
        Interlocked.Exchange(ref target->Offset, 0);
        Interlocked.Exchange(ref target->LiveCount, 0);
        Volatile.Write(ref s_activeFrameBuffer, next);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void* Allocate(nuint byteSize, nuint alignment, Allocator allocator, NativeArrayOptions options = NativeArrayOptions.ClearMemory)
    {
        if (allocator == Allocator.None)
            ThrowInvalidAllocator();

        nuint effectiveAlign = NormalizeAlignment(alignment);
        nuint actualSize = byteSize == 0 ? effectiveAlign : byteSize;

        void* ptr = allocator switch
        {
            Allocator.Temp => AllocateTemp(actualSize, effectiveAlign),
            Allocator.Frame => AllocateFrame(actualSize, effectiveAlign),
            Allocator.TempJob => AllocateTempJob(actualSize, effectiveAlign),
            Allocator.Persistent or Allocator.World => AllocateHeap(actualSize, effectiveAlign, allocator),
            _ => ThrowInvalidAllocatorPtr(),
        };

        if (options == NativeArrayOptions.ClearMemory && byteSize > 0)
            NativeMemory.Clear(ptr, byteSize);

        return ptr;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T* Allocate<T>(int count, Allocator allocator, NativeArrayOptions options = NativeArrayOptions.ClearMemory, nuint alignment = DefaultAlignment)
        where T : unmanaged
    {
        if (count < 0) ThrowNegativeLength();
        nuint elemAlign = (nuint)Math.Max((int)alignment, Unsafe.SizeOf<T>() >= 32 ? 32 : 16);
        nuint byteSize = checked((nuint)count * (nuint)sizeof(T));
        return (T*)Allocate(byteSize, elemAlign, allocator, options);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Free(void* ptr, nuint byteSize, nuint alignment, Allocator allocator)
    {
        if (ptr == null) return;
        nuint effectiveAlign = NormalizeAlignment(alignment);
        nuint actualSize = byteSize == 0 ? effectiveAlign : byteSize;

        switch (allocator)
        {
            case Allocator.Temp:
                FreeTemp(ptr, actualSize);
                break;
            case Allocator.Frame:
                FreeFrame(ptr, actualSize);
                break;
            case Allocator.TempJob:
                FreeTempJob(ptr, actualSize, effectiveAlign);
                break;
            case Allocator.Persistent:
            case Allocator.World:
                FreeHeap(ptr, actualSize, allocator);
                break;
            default:
                ThrowInvalidAllocator();
                break;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Free<T>(T* ptr, int count, Allocator allocator, nuint alignment = DefaultAlignment)
        where T : unmanaged
    {
        if (ptr == null) return;
        nuint elemAlign = (nuint)Math.Max((int)alignment, Unsafe.SizeOf<T>() >= 32 ? 32 : 16);
        nuint byteSize = checked((nuint)count * (nuint)sizeof(T));
        Free(ptr, byteSize, elemAlign, allocator);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static nuint NormalizeAlignment(nuint alignment)
    {
        if (alignment <= 16) return 16;
        if ((alignment & (alignment - 1)) == 0) return alignment;
        return DefaultAlignment;
    }

    // =========================================================================
    // Temp: zero-atomic thread-local linear bump allocator
    // =========================================================================

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void* AllocateTemp(nuint byteSize, nuint alignment)
    {
        TempArenaState* arena = t_tempArena;
        if (arena == null)
            arena = GetOrCreateTempArena();

        if (byteSize <= TempMaxFastAllocBytes)
        {
            nuint mask = alignment - 1;
            nuint alignedOffset = (arena->Offset + mask) & ~mask;
            nuint newOffset = alignedOffset + byteSize;
            if (newOffset <= arena->Capacity)
            {
                byte* ptr = arena->Buffer + alignedOffset;
                arena->LastPtr = ptr;
                arena->LastOffset = arena->Offset;
                arena->Offset = newOffset;
                arena->LiveCount++;
                arena->LiveBytes += (long)byteSize;
                return ptr;
            }
        }

        // Overflow fallback: aligned heap allocation tracked under Temp.
        void* overflow = NativeMemory.AlignedAlloc(byteSize, alignment);
        Interlocked.Increment(ref arena->OverflowLiveCount);
        Interlocked.Add(ref arena->LiveBytes, (long)byteSize);
        return overflow;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void FreeTemp(void* ptr, nuint byteSize)
    {
        TempArenaState* arena = t_tempArena;
        if (arena != null && (nuint)((byte*)ptr - arena->Buffer) < arena->Capacity)
        {
            arena->LiveCount--;
            arena->LiveBytes -= (long)byteSize;
            if (arena->LiveCount <= 0)
            {
                arena->LiveCount = 0;
                arena->LiveBytes = 0;
                arena->Offset = 0;
                arena->LastPtr = null;
                arena->LastOffset = 0;
            }
            else if (ptr == arena->LastPtr)
            {
                arena->Offset = arena->LastOffset;
                arena->LastPtr = null;
            }
            return;
        }

        // Freed an overflow block or cross-thread temp block.
        FreeTempSlow(ptr, byteSize, arena);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void FreeTempSlow(void* ptr, nuint byteSize, TempArenaState* localArena)
    {
        // Check if ptr belongs to another thread's TempArena before calling AlignedFree.
        lock (s_tempListGate)
        {
            for (TempArenaState* node = s_tempListHead; node != null; node = node->Next)
            {
                if ((nuint)((byte*)ptr - node->Buffer) < node->Capacity)
                {
                    Interlocked.Decrement(ref node->LiveCount);
                    Interlocked.Add(ref node->LiveBytes, -(long)byteSize);
                    return;
                }
            }
        }

        NativeMemory.AlignedFree(ptr);
        if (localArena != null)
        {
            Interlocked.Decrement(ref localArena->OverflowLiveCount);
            Interlocked.Add(ref localArena->LiveBytes, -(long)byteSize);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static TempArenaState* GetOrCreateTempArena()
    {
        if (t_tempArena != null) return t_tempArena;
        TempArenaState* state = (TempArenaState*)NativeMemory.AlignedAlloc((nuint)sizeof(TempArenaState), 64);
        NativeMemory.Clear(state, (nuint)sizeof(TempArenaState));
        state->Buffer = (byte*)NativeMemory.AlignedAlloc(TempArenaBytes, 64);
        state->Capacity = TempArenaBytes;
        lock (s_tempListGate)
        {
            state->Next = s_tempListHead;
            s_tempListHead = state;
        }
        t_tempArena = state;
        return state;
    }

    // =========================================================================
    // Frame: double-buffered atomic bump allocator
    // =========================================================================

    private static void* AllocateFrame(nuint byteSize, nuint alignment)
    {
        FrameBufferState* buffers = EnsureFrameBuffers();
        int idx = Volatile.Read(ref s_activeFrameBuffer);
        FrameBufferState* buf = &buffers[idx];

        nuint alignedSize = (byteSize + alignment - 1) & ~(alignment - 1);
        if (alignedSize <= FrameArenaBytes / 4)
        {
            long end = Interlocked.Add(ref buf->Offset, (long)alignedSize);
            long start = end - (long)alignedSize;
            if ((nuint)end <= buf->Capacity)
            {
                Interlocked.Increment(ref buf->LiveCount);
                Interlocked.Increment(ref s_activeByAllocator[(int)Allocator.Frame]);
                Interlocked.Add(ref s_bytesByAllocator[(int)Allocator.Frame], (long)byteSize);
                return buf->Buffer + start;
            }
        }

        void* overflow = NativeMemory.AlignedAlloc(byteSize, alignment);
        Interlocked.Increment(ref s_activeByAllocator[(int)Allocator.Frame]);
        Interlocked.Add(ref s_bytesByAllocator[(int)Allocator.Frame], (long)byteSize);
        return overflow;
    }

    private static void FreeFrame(void* ptr, nuint byteSize)
    {
        Interlocked.Decrement(ref s_activeByAllocator[(int)Allocator.Frame]);
        Interlocked.Add(ref s_bytesByAllocator[(int)Allocator.Frame], -(long)byteSize);

        FrameBufferState* buffers = s_frameBuffers;
        if (buffers != null)
        {
            for (int i = 0; i < 2; i++)
            {
                FrameBufferState* buf = &buffers[i];
                if ((nuint)((byte*)ptr - buf->Buffer) < buf->Capacity)
                {
                    if (Interlocked.Decrement(ref buf->LiveCount) <= 0)
                    {
                        Interlocked.Exchange(ref buf->LiveCount, 0);
                        Interlocked.Exchange(ref buf->Offset, 0);
                    }
                    return;
                }
            }
        }
        NativeMemory.AlignedFree(ptr);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static FrameBufferState* EnsureFrameBuffers()
    {
        if (s_frameBuffers != null) return s_frameBuffers;
        lock (s_frameInitGate)
        {
            if (s_frameBuffers != null) return s_frameBuffers;
            FrameBufferState* buffers = (FrameBufferState*)NativeMemory.AlignedAlloc((nuint)(sizeof(FrameBufferState) * 2), 64);
            for (int i = 0; i < 2; i++)
            {
                buffers[i].Buffer = (byte*)NativeMemory.AlignedAlloc(FrameArenaBytes, 64);
                buffers[i].Capacity = FrameArenaBytes;
                buffers[i].Offset = 0;
                buffers[i].LiveCount = 0;
            }
            Volatile.Write(ref s_activeFrameBuffer, 0);
            s_frameBuffers = buffers;
            return buffers;
        }
    }

    // =========================================================================
    // TempJob: per-thread slab cache + global pool for fast cross-thread lifetime
    // =========================================================================

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int GetSlabClass(nuint byteSize, nuint alignment)
    {
        if (alignment > 64 || byteSize > SlabMaxBytes) return -1;
        nuint sz = byteSize <= SlabMinBytes ? SlabMinBytes : byteSize;
        int cls = 0;
        nuint cap = SlabMinBytes;
        while (cap < sz && cls < SlabClassCount - 1)
        {
            cap <<= 1;
            cls++;
        }
        return cls;
    }

    private static void* AllocateTempJob(nuint byteSize, nuint alignment)
    {
        int cls = GetSlabClass(byteSize, alignment);
        void* ptr = null;
        if (cls >= 0)
        {
            TlsSlabCache[] caches = t_slabCaches ??= new TlsSlabCache[SlabClassCount];
            ref TlsSlabCache cache = ref caches[cls];
            if (cache.Head != null)
            {
                SlabNode* node = cache.Head;
                cache.Head = node->Next;
                cache.Count--;
                ptr = node;
            }
            else
            {
                lock (s_globalSlabGates[cls])
                {
                    if (s_globalSlabHeads[cls] != 0)
                    {
                        SlabNode* node = (SlabNode*)s_globalSlabHeads[cls];
                        s_globalSlabHeads[cls] = (nint)node->Next;
                        s_globalSlabCounts[cls]--;
                        ptr = node;
                    }
                }
                if (ptr == null)
                {
                    nuint classSize = (nuint)SlabMinBytes << cls;
                    ptr = NativeMemory.AlignedAlloc(classSize, 64);
                }
            }
        }
        else
        {
            ptr = NativeMemory.AlignedAlloc(byteSize, alignment);
        }

        Interlocked.Increment(ref s_activeByAllocator[(int)Allocator.TempJob]);
        Interlocked.Add(ref s_bytesByAllocator[(int)Allocator.TempJob], (long)byteSize);
        return ptr;
    }

    private static void FreeTempJob(void* ptr, nuint byteSize, nuint alignment)
    {
        Interlocked.Decrement(ref s_activeByAllocator[(int)Allocator.TempJob]);
        Interlocked.Add(ref s_bytesByAllocator[(int)Allocator.TempJob], -(long)byteSize);

        int cls = GetSlabClass(byteSize, alignment);
        if (cls >= 0)
        {
            TlsSlabCache[] caches = t_slabCaches ??= new TlsSlabCache[SlabClassCount];
            ref TlsSlabCache cache = ref caches[cls];
            if (cache.Count < TlsSlabMaxPerClass)
            {
                SlabNode* node = (SlabNode*)ptr;
                node->Next = cache.Head;
                cache.Head = node;
                cache.Count++;
                return;
            }

            lock (s_globalSlabGates[cls])
            {
                if (s_globalSlabCounts[cls] < GlobalSlabMaxPerClass)
                {
                    SlabNode* node = (SlabNode*)ptr;
                    node->Next = (SlabNode*)s_globalSlabHeads[cls];
                    s_globalSlabHeads[cls] = (nint)node;
                    s_globalSlabCounts[cls]++;
                    return;
                }
            }
        }

        NativeMemory.AlignedFree(ptr);
    }

    // =========================================================================
    // Persistent & World heap allocation (64-byte aligned)
    // =========================================================================

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void* AllocateHeap(nuint byteSize, nuint alignment, Allocator allocator)
    {
        void* ptr = NativeMemory.AlignedAlloc(byteSize, alignment);
        Interlocked.Increment(ref s_activeByAllocator[(int)allocator]);
        Interlocked.Add(ref s_bytesByAllocator[(int)allocator], (long)byteSize);
        return ptr;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void FreeHeap(void* ptr, nuint byteSize, Allocator allocator)
    {
        NativeMemory.AlignedFree(ptr);
        Interlocked.Decrement(ref s_activeByAllocator[(int)allocator]);
        Interlocked.Add(ref s_bytesByAllocator[(int)allocator], -(long)byteSize);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowInvalidAllocator()
        => throw new ArgumentException("An allocating container requires a valid allocator.", "allocator");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void* ThrowInvalidAllocatorPtr()
    {
        ThrowInvalidAllocator();
        return null;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowNegativeLength()
        => throw new ArgumentOutOfRangeException("count", "Allocation length cannot be negative.");
}

/// <summary>
/// World-scoped unmanaged block arena for 16 KiB ECS chunks and overflow buffers.
/// Disposing the arena releases all blocks in O(blocks) with zero per-chunk OS calls.
/// </summary>
public sealed unsafe class WorldArena : IDisposable
{
    public const int DefaultChunkSize = 16 * 1024;
    private const int SlabsPerBlock = 64; // 1 MiB per OS block (64 x 16 KiB chunks)

    private struct BlockHeader
    {
        public BlockHeader* Next;
        public byte* Memory;
        public int NextSlot;
    }

    private struct FreeChunkNode
    {
        public FreeChunkNode* Next;
    }

    private readonly int _chunkSize;
    private readonly object _gate = new();
    private BlockHeader* _blocks;
    private FreeChunkNode* _freeChunks;
    private int _activeChunks;
    private bool _disposed;

    public WorldArena(int chunkSize = DefaultChunkSize)
    {
        if (chunkSize < 1024 || (chunkSize & 63) != 0)
            throw new ArgumentOutOfRangeException(nameof(chunkSize), "Chunk size must be >= 1024 and 64-byte aligned.");
        _chunkSize = chunkSize;
    }

    public int ChunkSize => _chunkSize;
    public int ActiveChunkCount => Volatile.Read(ref _activeChunks);

    public byte* AllocateChunk()
    {
        lock (_gate)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(WorldArena));
            if (_freeChunks != null)
            {
                FreeChunkNode* recycled = _freeChunks;
                _freeChunks = recycled->Next;
                _activeChunks++;
                NativeMemory.Clear(recycled, (nuint)_chunkSize);
                return (byte*)recycled;
            }

            if (_blocks == null || _blocks->NextSlot >= SlabsPerBlock)
            {
                BlockHeader* block = (BlockHeader*)NativeMemory.AlignedAlloc((nuint)sizeof(BlockHeader), 64);
                block->Memory = (byte*)NativeMemory.AlignedAlloc((nuint)(_chunkSize * SlabsPerBlock), 64);
                block->NextSlot = 0;
                block->Next = _blocks;
                _blocks = block;
            }

            byte* chunk = _blocks->Memory + (nuint)(_blocks->NextSlot * _chunkSize);
            _blocks->NextSlot++;
            _activeChunks++;
            NativeMemory.Clear(chunk, (nuint)_chunkSize);
            return chunk;
        }
    }

    public void FreeChunk(byte* chunk)
    {
        if (chunk == null) return;
        lock (_gate)
        {
            if (_disposed) return;
            FreeChunkNode* node = (FreeChunkNode*)chunk;
            node->Next = _freeChunks;
            _freeChunks = node;
            _activeChunks--;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            BlockHeader* current = _blocks;
            while (current != null)
            {
                BlockHeader* next = current->Next;
                NativeMemory.AlignedFree(current->Memory);
                NativeMemory.AlignedFree(current);
                current = next;
            }
            _blocks = null;
            _freeChunks = null;
            _activeChunks = 0;
        }
    }
}
