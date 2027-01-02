using System;
using System.Runtime.CompilerServices;
using System.Threading;
using XEngine.Collections;

namespace XEngine.Dots.VoxelWorld;

/// <summary>
/// Unmanaged slab bank stored in <see cref="Allocator.Persistent"/> memory so parallel
/// <c>IJobParallelFor</c> workers can acquire/release 4 KiB slabs directly with zero managed references.
/// </summary>
public unsafe struct UnmanagedSlabBank
{
    public const int SlabBytes = VoxelCoords.SubChunkVoxels; // 4096 bytes per 16x16x16 sub-chunk
    private const int SlabsPerPageShift = 8;
    private const int SlabsPerPage = 1 << SlabsPerPageShift; // 256 slabs = 1 MiB per page
    private const int SlabsPerPageMask = SlabsPerPage - 1;
    private const int MaxPages = 1024;                       // Up to 262,144 slabs (1 GiB per bank)

    public byte** Pages;
    public int PageCount;
    public int* FreeStack;
    public int FreeCount;
    public int FreeCapacity;
    public int ActiveCount;
    public long TotalAcquisitions;
    public long ReusedAcquisitions;
    public int LockWord;

    public void Initialize()
    {
        Pages = (byte**)AllocatorManager.Allocate(
            (nuint)(MaxPages * sizeof(byte*)), 64, Allocator.Persistent, NativeArrayOptions.ClearMemory);
        PageCount = 0;
        FreeCapacity = SlabsPerPage * 4;
        FreeStack = (int*)AllocatorManager.Allocate(
            (nuint)(FreeCapacity * sizeof(int)), 64, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
        FreeCount = 0;
        ActiveCount = 0;
        TotalAcquisitions = 0;
        ReusedAcquisitions = 0;
        LockWord = 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void EnterLock()
    {
        if (Interlocked.Exchange(ref LockWord, 1) == 0)
            return;
        EnterLockSlow();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void EnterLockSlow()
    {
        var spinner = new SpinWait();
        while (Interlocked.Exchange(ref LockWord, 1) != 0)
            spinner.SpinOnce();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ExitLock() => Volatile.Write(ref LockWord, 0);

    public int Acquire(byte clearValue, bool initializeMemory = true)
    {
        EnterLock();
        int id;
        try
        {
            TotalAcquisitions++;
            if (FreeCount > 0)
            {
                id = FreeStack[--FreeCount];
                ReusedAcquisitions++;
            }
            else
            {
                GrowPageLocked();
                id = FreeStack[--FreeCount];
            }
            ActiveCount++;
        }
        finally
        {
            ExitLock();
        }

        if (initializeMemory)
        {
            byte* ptr = GetPointer(id);
            Unsafe.InitBlock(ptr, clearValue, SlabBytes);
        }
        return id;
    }

    public void Release(int slabId)
    {
        if (slabId < 0) return;
        EnterLock();
        try
        {
            if (FreeCount == FreeCapacity)
            {
                int newCap = FreeCapacity * 2;
                int* next = (int*)AllocatorManager.Allocate(
                    (nuint)(newCap * sizeof(int)), 64, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
                Buffer.MemoryCopy(FreeStack, next, (long)newCap * sizeof(int), (long)FreeCount * sizeof(int));
                AllocatorManager.Free(FreeStack, (nuint)(FreeCapacity * sizeof(int)), 64, Allocator.Persistent);
                FreeStack = next;
                FreeCapacity = newCap;
            }
            FreeStack[FreeCount++] = slabId;
            ActiveCount--;
        }
        finally
        {
            ExitLock();
        }
    }

    private void GrowPageLocked()
    {
        if (PageCount >= MaxPages)
            throw new InvalidOperationException("VoxelSlabPool exceeded maximum page count (1024 pages / 1 GiB).");

        int pageIdx = PageCount++;
        byte* page = (byte*)AllocatorManager.Allocate(
            (nuint)(SlabsPerPage * SlabBytes), 64, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
        Pages[pageIdx] = page;

        int needed = FreeCount + SlabsPerPage;
        if (needed > FreeCapacity)
        {
            int newCap = Math.Max(FreeCapacity * 2, needed);
            int* next = (int*)AllocatorManager.Allocate(
                (nuint)(newCap * sizeof(int)), 64, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
            if (FreeCount > 0)
                Buffer.MemoryCopy(FreeStack, next, (long)newCap * sizeof(int), (long)FreeCount * sizeof(int));
            AllocatorManager.Free(FreeStack, (nuint)(FreeCapacity * sizeof(int)), 64, Allocator.Persistent);
            FreeStack = next;
            FreeCapacity = newCap;
        }

        int baseId = pageIdx << SlabsPerPageShift;
        for (int i = SlabsPerPage - 1; i >= 0; i--)
            FreeStack[FreeCount++] = baseId + i;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly byte* GetPointer(int slabId)
        => Pages[slabId >> SlabsPerPageShift] + ((slabId & SlabsPerPageMask) * SlabBytes);

    public readonly int CapacitySlabs => PageCount * SlabsPerPage;
    public readonly long AllocatedBytes => (long)PageCount * SlabsPerPage * SlabBytes;

    public void Dispose()
    {
        if (Pages != null)
        {
            for (int i = 0; i < PageCount; i++)
            {
                if (Pages[i] != null)
                    AllocatorManager.Free(Pages[i], (nuint)(SlabsPerPage * SlabBytes), 64, Allocator.Persistent);
            }
            AllocatorManager.Free(Pages, (nuint)(MaxPages * sizeof(byte*)), 64, Allocator.Persistent);
            Pages = null;
        }
        if (FreeStack != null)
        {
            AllocatorManager.Free(FreeStack, (nuint)(FreeCapacity * sizeof(int)), 64, Allocator.Persistent);
            FreeStack = null;
        }
        PageCount = 0;
        FreeCount = 0;
        FreeCapacity = 0;
        ActiveCount = 0;
    }
}

/// <summary>
/// Unmanaged, pointer-stable 4 KiB slab allocator backed by <see cref="Allocator.Persistent"/>.
/// Pages are allocated in 1 MiB (256-slab) 64-byte-aligned blocks so existing slab pointers remain
/// permanently valid while the pool grows, enabling lock-free concurrent reads and unmanaged job writes.
/// </summary>
public sealed unsafe class VoxelSlabPool : IDisposable
{
    public const int SlabBytes = UnmanagedSlabBank.SlabBytes;

    private UnmanagedSlabBank* _blocks;
    private UnmanagedSlabBank* _lights;
    private bool _disposed;

    public VoxelSlabPool()
    {
        _blocks = (UnmanagedSlabBank*)AllocatorManager.Allocate(
            (nuint)sizeof(UnmanagedSlabBank), 64, Allocator.Persistent, NativeArrayOptions.ClearMemory);
        _lights = (UnmanagedSlabBank*)AllocatorManager.Allocate(
            (nuint)sizeof(UnmanagedSlabBank), 64, Allocator.Persistent, NativeArrayOptions.ClearMemory);
        _blocks->Initialize();
        _lights->Initialize();
    }

    public int ActiveBlockSlabs => _blocks != null ? Volatile.Read(ref _blocks->ActiveCount) : 0;
    public int ActiveLightSlabs => _lights != null ? Volatile.Read(ref _lights->ActiveCount) : 0;
    public int TotalCapacitySlabs => (_blocks != null ? _blocks->CapacitySlabs : 0) + (_lights != null ? _lights->CapacitySlabs : 0);
    public long TotalAcquisitions => (_blocks != null ? _blocks->TotalAcquisitions : 0) + (_lights != null ? _lights->TotalAcquisitions : 0);
    public long ReusedAcquisitions => (_blocks != null ? _blocks->ReusedAcquisitions : 0) + (_lights != null ? _lights->ReusedAcquisitions : 0);
    public long UnmanagedBytesAllocated => (_blocks != null ? _blocks->AllocatedBytes : 0) + (_lights != null ? _lights->AllocatedBytes : 0);

    public double ReuseRatio
    {
        get
        {
            long total = TotalAcquisitions;
            return total == 0 ? 0.0 : (double)ReusedAcquisitions / total;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int AcquireBlockSlab(byte fillValue = 0, bool initializeMemory = true)
        => _blocks->Acquire(fillValue, initializeMemory);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int AcquireLightSlab(byte fillValue = 0xF0, bool initializeMemory = true)
        => _lights->Acquire(fillValue, initializeMemory);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void ReleaseBlockSlab(int slabId) => _blocks->Release(slabId);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void ReleaseLightSlab(int slabId) => _lights->Release(slabId);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte* GetBlockSlabPtr(int slabId) => _blocks->GetPointer(slabId);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte* GetLightSlabPtr(int slabId) => _lights->GetPointer(slabId);

    /// <summary>Returns a blittable read/write handle safe to pass into unmanaged <c>IJobParallelFor</c> structs.</summary>
    public VoxelSlabPoolHandle AsHandle() => new(_blocks, _lights);

    /// <summary>Returns a lightweight read-only pointer view for concurrent readers.</summary>
    public VoxelSlabPoolReader AsReader() => new(_blocks->Pages, _lights->Pages);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_blocks != null)
        {
            _blocks->Dispose();
            AllocatorManager.Free(_blocks, (nuint)sizeof(UnmanagedSlabBank), 64, Allocator.Persistent);
            _blocks = null;
        }
        if (_lights != null)
        {
            _lights->Dispose();
            AllocatorManager.Free(_lights, (nuint)sizeof(UnmanagedSlabBank), 64, Allocator.Persistent);
            _lights = null;
        }
    }
}

/// <summary>
/// 100% unmanaged thread-safe slab pool handle usable directly inside Burst/unmanaged <c>IJobParallelFor</c> kernels.
/// </summary>
public readonly unsafe struct VoxelSlabPoolHandle
{
    private readonly UnmanagedSlabBank* _blocks;
    private readonly UnmanagedSlabBank* _lights;

    public VoxelSlabPoolHandle(UnmanagedSlabBank* blocks, UnmanagedSlabBank* lights)
    {
        _blocks = blocks;
        _lights = lights;
    }

    public bool IsValid => _blocks != null && _lights != null;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int AcquireBlockSlab(byte fillValue = 0, bool initializeMemory = true)
        => _blocks->Acquire(fillValue, initializeMemory);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int AcquireLightSlab(byte fillValue = 0xF0, bool initializeMemory = true)
        => _lights->Acquire(fillValue, initializeMemory);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void ReleaseBlockSlab(int slabId) => _blocks->Release(slabId);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void ReleaseLightSlab(int slabId) => _lights->Release(slabId);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte* GetBlockSlabPtr(int slabId) => _blocks->GetPointer(slabId);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte* GetLightSlabPtr(int slabId) => _lights->GetPointer(slabId);
}

/// <summary>
/// Unmanaged blittable handle for lock-free concurrent reads of pre-acquired slab pointers inside
/// <c>IJobParallelFor</c> and <c>IJobChunk</c> kernels.
/// </summary>
public readonly unsafe struct VoxelSlabPoolReader
{
    private const int SlabsPerPageShift = 8;
    private const int SlabsPerPageMask = (1 << SlabsPerPageShift) - 1;

    private readonly byte** _blockPages;
    private readonly byte** _lightPages;

    public VoxelSlabPoolReader(byte** blockPages, byte** lightPages)
    {
        _blockPages = blockPages;
        _lightPages = lightPages;
    }

    public bool IsValid => _blockPages != null && _lightPages != null;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte* GetBlockSlabPtr(int slabId)
        => _blockPages[slabId >> SlabsPerPageShift] + ((slabId & SlabsPerPageMask) * VoxelSlabPool.SlabBytes);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte* GetLightSlabPtr(int slabId)
        => _lightPages[slabId >> SlabsPerPageShift] + ((slabId & SlabsPerPageMask) * VoxelSlabPool.SlabBytes);
}
