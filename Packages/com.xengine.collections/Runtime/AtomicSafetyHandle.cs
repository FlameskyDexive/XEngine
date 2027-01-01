using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace XEngine.Collections;

/// <summary>
/// Zero-GC-allocation unmanaged lifetime and concurrent read/write safety guard.
/// Uses a thread-local slab pool of unmanaged <c>SafetyNode</c> structs so creating,
/// validating, and releasing handles allocates 0 bytes on the managed heap.
/// </summary>
public unsafe struct AtomicSafetyHandle : IDisposable
{
    private const int NodesPerSlab = 4096;

    [StructLayout(LayoutKind.Sequential)]
    internal struct SafetyNode
    {
        public int Version;
        public int Readers;
        public int Writers;
        public int Padding;
        public SafetyNode* NextFree;
    }

    private struct TlsPool
    {
        public SafetyNode* FreeHead;
        public int FreeCount;
    }

    private static readonly object s_globalGate = new();
    private static SafetyNode* s_globalFreeHead;
    private static int s_globalFreeCount;

    [ThreadStatic]
    private static TlsPool t_pool;

    internal SafetyNode* _node;
    internal int _version;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AtomicSafetyHandle Create()
    {
        SafetyNode* node = t_pool.FreeHead;
        if (node != null)
        {
            t_pool.FreeHead = node->NextFree;
            t_pool.FreeCount--;
        }
        else
        {
            node = AllocateNodeSlow();
        }

        int version = node->Version;
        if (version == 0)
        {
            version = 1;
            node->Version = 1;
        }
        node->Readers = 0;
        node->Writers = 0;
        return new AtomicSafetyHandle { _node = node, _version = version };
    }

    /// <summary>Creates a non-owning view handle pointing at the same lifetime sentinel.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly AtomicSafetyHandle CreateView() => this;

    public readonly bool IsValid
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _node != null && Volatile.Read(ref _node->Version) == _version;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly void CheckReadAndThrow()
    {
        SafetyNode* node = _node;
        if (node == null || Volatile.Read(ref node->Version) != _version)
            ThrowDisposed();
        if (Volatile.Read(ref node->Writers) > 0)
            ThrowWriteConflict();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly void CheckWriteAndThrow()
    {
        SafetyNode* node = _node;
        if (node == null || Volatile.Read(ref node->Version) != _version)
            ThrowDisposed();
        if (Volatile.Read(ref node->Readers) > 0 || Volatile.Read(ref node->Writers) > 0)
            ThrowReadWriteConflict();
    }

    /// <summary>Marks this handle as actively read-locked by a scheduled job.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly void BeginRead()
    {
        CheckReadAndThrow();
        Interlocked.Increment(ref _node->Readers);
    }

    /// <summary>Releases a previously acquired job read lock.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly void EndRead()
    {
        if (_node != null) Interlocked.Decrement(ref _node->Readers);
    }

    /// <summary>Marks this handle as exclusively write-locked by a scheduled job.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly void BeginWrite()
    {
        CheckWriteAndThrow();
        if (Interlocked.CompareExchange(ref _node->Writers, 1, 0) != 0)
            ThrowReadWriteConflict();
    }

    /// <summary>Releases a previously acquired job write lock.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly void EndWrite()
    {
        if (_node != null) Interlocked.Exchange(ref _node->Writers, 0);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Release()
    {
        SafetyNode* node = _node;
        if (node == null) return;
        _node = null;

        int expected = _version;
        int next = expected + 1;
        if (next == 0) next = 1;
        if (Interlocked.CompareExchange(ref node->Version, next, expected) != expected)
            return; // Already released via another handle copy.

        node->Readers = 0;
        node->Writers = 0;

        if (t_pool.FreeCount < NodesPerSlab)
        {
            node->NextFree = t_pool.FreeHead;
            t_pool.FreeHead = node;
            t_pool.FreeCount++;
            return;
        }

        ReturnNodeSlow(node);
    }

    public void Dispose() => Release();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static SafetyNode* AllocateNodeSlow()
    {
        lock (s_globalGate)
        {
            if (s_globalFreeHead != null)
            {
                SafetyNode* reused = s_globalFreeHead;
                s_globalFreeHead = reused->NextFree;
                s_globalFreeCount--;
                return reused;
            }
        }

        // Allocate a fresh unmanaged slab of SafetyNodes and populate TLS pool.
        SafetyNode* slab = (SafetyNode*)NativeMemory.AlignedAlloc((nuint)(sizeof(SafetyNode) * NodesPerSlab), 64);
        NativeMemory.Clear(slab, (nuint)(sizeof(SafetyNode) * NodesPerSlab));
        for (int i = 1; i < NodesPerSlab; i++)
        {
            slab[i].Version = 1;
            slab[i].NextFree = (i + 1 < NodesPerSlab) ? &slab[i + 1] : t_pool.FreeHead;
        }
        t_pool.FreeHead = &slab[1];
        t_pool.FreeCount += NodesPerSlab - 1;
        slab[0].Version = 1;
        return &slab[0];
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ReturnNodeSlow(SafetyNode* node)
    {
        lock (s_globalGate)
        {
            node->NextFree = s_globalFreeHead;
            s_globalFreeHead = node;
            s_globalFreeCount++;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowDisposed()
        => throw new ObjectDisposedException("Native container");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowWriteConflict()
        => throw new InvalidOperationException("Cannot read from native container while a scheduled job has exclusive write access.");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowReadWriteConflict()
        => throw new InvalidOperationException("Cannot write to native container while another scheduled job is reading or writing it.");
}
