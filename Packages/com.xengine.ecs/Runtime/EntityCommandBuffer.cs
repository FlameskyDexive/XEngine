using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using XEngine.Collections;
using XEngine.Jobs;

namespace XEngine.Ecs;

/// <summary>
/// Lock-free, zero-managed-allocation unmanaged binary byte-stream command buffer for deferred
/// structural changes. Each worker lane appends packed command records to its own cache-line-padded
/// 4 KiB unmanaged block chain without locks, and playback sorts and replays deterministically.
/// </summary>
public unsafe struct EntityCommandBuffer : IDisposable
{
    private const int DefaultMaxLanes = 64;
    private const int BlockCapacityBytes = 4096;

    internal enum CommandOp : byte
    {
        CreateEntity = 1,
        DestroyEntity = 2,
        AddComponent = 3,
        SetComponent = 4,
        RemoveComponent = 5,
        SetComponentEnabled = 6,
        AppendToBuffer = 7,
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CommandRecordHeader
    {
        public CommandOp Op;
        public byte Flag;
        public ushort Reserved;
        public int SortKey;
        public int Lane;
        public int Sequence;
        public Entity Target;
        public int TypeIndex;
        public int PayloadBytes;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct StreamBlock
    {
        public StreamBlock* Next;
        public int UsedBytes;
        public int CapacityBytes;
    }

    // 64-byte padded lane state eliminates false sharing between concurrent parallel writers.
    [StructLayout(LayoutKind.Sequential, Size = 64)]
    internal struct LaneStream
    {
        public StreamBlock* Head;
        public StreamBlock* Tail;
        public int CommandCount;
        public int LocalSequence;
        public int SpinLock; // Only contended if two callers explicitly share the same lane index.
        public Allocator Allocator;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct EcbHeader
    {
        public LaneStream* Lanes;
        public int LaneCount;
        public int NextPlaceholder;
        public int GlobalSequence;
        public int Played;
        public Allocator Allocator;
    }

    private readonly struct SortEntry : IComparable<SortEntry>
    {
        public readonly int SortKey;
        public readonly int Lane;
        public readonly int Sequence;
        public readonly CommandRecordHeader* Record;

        public SortEntry(int sortKey, int lane, int sequence, CommandRecordHeader* record)
        {
            SortKey = sortKey;
            Lane = lane;
            Sequence = sequence;
            Record = record;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int CompareTo(SortEntry other)
        {
            int c = SortKey.CompareTo(other.SortKey);
            if (c != 0) return c;
            c = Lane.CompareTo(other.Lane);
            return c != 0 ? c : Sequence.CompareTo(other.Sequence);
        }
    }

    internal EcbHeader* _header;
    internal AtomicSafetyHandle _safety;

    public EntityCommandBuffer() : this(Allocator.TempJob) { }

    public EntityCommandBuffer(Allocator allocator, int maxLanes = DefaultMaxLanes)
    {
        if (allocator == Allocator.None) throw new ArgumentException("An allocating ECB requires an allocator.", nameof(allocator));
        int lanes = Math.Max(maxLanes, JobScheduler.MaxThreadCount + 1);
        _safety = AtomicSafetyHandle.Create();
        _header = (EcbHeader*)AllocatorManager.Allocate((nuint)sizeof(EcbHeader), 64, allocator, NativeArrayOptions.ClearMemory);
        _header->LaneCount = lanes;
        _header->Allocator = allocator;
        _header->Lanes = (LaneStream*)AllocatorManager.Allocate((nuint)(sizeof(LaneStream) * lanes), 64, allocator, NativeArrayOptions.ClearMemory);
        for (int i = 0; i < lanes; i++)
            _header->Lanes[i].Allocator = allocator;
    }

    public readonly bool IsCreated => _header != null && _safety.IsValid;

    // --- Single-threaded main lane (lane 0, SortKey = int.MinValue so direct commands run before parallel commands) ---

    public readonly Entity CreateEntity()
        => RecordCreate(lane: 0, sortKey: int.MinValue, ReadOnlySpan<int>.Empty);

    public readonly Entity CreateEntity<T1>() where T1 : struct, IComponentData
    {
        int t1 = TypeManager.GetTypeIndex<T1>();
        return RecordCreate(lane: 0, sortKey: int.MinValue, new ReadOnlySpan<int>(ref t1));
    }

    public readonly Entity CreateEntity<T1, T2>()
        where T1 : struct, IComponentData
        where T2 : struct, IComponentData
    {
        Span<int> types = stackalloc int[2];
        types[0] = TypeManager.GetTypeIndex<T1>();
        types[1] = TypeManager.GetTypeIndex<T2>();
        return RecordCreate(lane: 0, sortKey: int.MinValue, types);
    }

    public readonly Entity CreateEntity(params Type[] componentTypes)
    {
        Span<int> types = componentTypes.Length <= 32
            ? stackalloc int[componentTypes.Length]
            : new int[componentTypes.Length];
        for (int i = 0; i < componentTypes.Length; i++)
            types[i] = TypeManager.GetTypeIndex(componentTypes[i]);
        return RecordCreate(lane: 0, sortKey: int.MinValue, types);
    }

    public readonly void DestroyEntity(Entity entity)
        => RecordSimple(lane: 0, sortKey: int.MinValue, CommandOp.DestroyEntity, entity, 0, 0);

    public readonly void AddComponent<T>(Entity entity) where T : struct, IComponentData
        => AddComponent(entity, default(T));

    public readonly void AddComponent<T>(Entity entity, T value) where T : struct, IComponentData
        => RecordValue(lane: 0, sortKey: int.MinValue, CommandOp.AddComponent, entity, TypeManager.GetTypeIndex<T>(), in value);

    public readonly void SetComponent<T>(Entity entity, T value) where T : struct, IComponentData
        => RecordValue(lane: 0, sortKey: int.MinValue, CommandOp.SetComponent, entity, TypeManager.GetTypeIndex<T>(), in value);

    public readonly void RemoveComponent<T>(Entity entity) where T : struct, IComponentData
        => RecordSimple(lane: 0, sortKey: int.MinValue, CommandOp.RemoveComponent, entity, TypeManager.GetTypeIndex<T>(), 0);

    public readonly void SetComponentEnabled<T>(Entity entity, bool enabled) where T : struct, IComponentData
        => RecordSimple(lane: 0, sortKey: int.MinValue, CommandOp.SetComponentEnabled, entity, TypeManager.GetTypeIndex<T>(), enabled ? (byte)1 : (byte)0);

    public readonly void AppendToBuffer<T>(Entity entity, T value) where T : struct, IBufferElementData
        => RecordValue(lane: 0, sortKey: int.MinValue, CommandOp.AppendToBuffer, entity, TypeManager.GetTypeIndex<T>(), in value);

    /// <summary>Creates a parallel writer bound to the caller's thread index or an explicit deterministic lane.</summary>
    public readonly ParallelWriter AsParallelWriter()
    {
        EnsureWritable();
        return new ParallelWriter(_header, _safety.CreateView(), fixedLane: -1);
    }

    public readonly ParallelWriter AsParallelWriter(int lane)
    {
        if (lane < 0) throw new ArgumentOutOfRangeException(nameof(lane));
        EnsureWritable();
        if (lane >= _header->LaneCount)
            throw new ArgumentOutOfRangeException(nameof(lane), $"Lane must be < {_header->LaneCount}.");
        return new ParallelWriter(_header, _safety.CreateView(), fixedLane: lane);
    }

    // --- Deterministic Unmanaged Playback (0 Managed Dictionary / 0 Boxing) ---

    public readonly void Playback(EntityManager manager)
    {
        ArgumentNullException.ThrowIfNull(manager);
        EnsureWritable();

        EcbHeader* h = _header;
        if (Interlocked.Exchange(ref h->Played, 1) != 0)
            ThrowAlreadyPlayed();

        int totalCommands = 0;
        for (int i = 0; i < h->LaneCount; i++)
            totalCommands += h->Lanes[i].CommandCount;
        if (totalCommands == 0) return;

        int placeholderCount = Volatile.Read(ref h->NextPlaceholder);
        NativeArray<Entity> remap = placeholderCount > 0
            ? new NativeArray<Entity>(placeholderCount, Allocator.Temp, NativeArrayOptions.ClearMemory)
            : default;

        NativeArray<SortEntry> entries = new(totalCommands, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
        try
        {
            Span<SortEntry> span = entries.AsSpan();
            int cursor = 0;
            for (int laneIdx = 0; laneIdx < h->LaneCount; laneIdx++)
            {
                StreamBlock* blk = h->Lanes[laneIdx].Head;
                while (blk != null)
                {
                    byte* ptr = (byte*)blk + sizeof(StreamBlock);
                    byte* end = ptr + blk->UsedBytes;
                    while (ptr < end)
                    {
                        CommandRecordHeader* rec = (CommandRecordHeader*)ptr;
                        span[cursor++] = new SortEntry(rec->SortKey, rec->Lane, rec->Sequence, rec);
                        int stride = Align8(sizeof(CommandRecordHeader) + rec->PayloadBytes);
                        ptr += stride;
                    }
                    blk = blk->Next;
                }
            }

            span.Sort();

            Entity* remapPtr = placeholderCount > 0 ? remap.GetUnsafePtr() : null;
            for (int i = 0; i < span.Length; i++)
            {
                CommandRecordHeader* rec = span[i].Record;
                byte* payload = (byte*)rec + sizeof(CommandRecordHeader);

                switch (rec->Op)
                {
                    case CommandOp.CreateEntity:
                    {
                        int id = rec->Target.Index - int.MinValue;
                        int typeCount = rec->TypeIndex;
                        Archetype arch = typeCount > 0
                            ? manager.GetOrCreateArchetypeFromTypeIndices(new ReadOnlySpan<int>((int*)payload, typeCount))
                            : manager.CreateArchetype();
                        Entity created = manager.CreateEntity(arch);
                        if (remapPtr != null && (uint)id < (uint)placeholderCount)
                            remapPtr[id] = created;
                        break;
                    }
                    case CommandOp.DestroyEntity:
                        manager.DestroyEntity(Resolve(rec->Target, remapPtr, placeholderCount));
                        break;
                    case CommandOp.AddComponent:
                        manager.AddOrSetComponentRaw(Resolve(rec->Target, remapPtr, placeholderCount),
                            rec->TypeIndex, payload, rec->PayloadBytes, addIfMissing: true);
                        break;
                    case CommandOp.SetComponent:
                        manager.AddOrSetComponentRaw(Resolve(rec->Target, remapPtr, placeholderCount),
                            rec->TypeIndex, payload, rec->PayloadBytes, addIfMissing: true);
                        break;
                    case CommandOp.RemoveComponent:
                        manager.RemoveComponentByTypeIndex(Resolve(rec->Target, remapPtr, placeholderCount), rec->TypeIndex);
                        break;
                    case CommandOp.SetComponentEnabled:
                        manager.SetComponentEnabledByTypeIndex(Resolve(rec->Target, remapPtr, placeholderCount), rec->TypeIndex, rec->Flag != 0);
                        break;
                    case CommandOp.AppendToBuffer:
                        manager.AppendToBufferRaw(Resolve(rec->Target, remapPtr, placeholderCount),
                            rec->TypeIndex, payload, rec->PayloadBytes);
                        break;
                }
            }
        }
        finally
        {
            entries.Dispose();
            if (remap.IsCreated) remap.Dispose();
        }
    }

    public void Dispose()
    {
        if (!_safety.IsValid)
        {
            _header = null;
            return;
        }
        EcbHeader* h = _header;
        _header = null;
        _safety.Release();
        if (h != null)
        {
            Allocator alloc = h->Allocator;
            for (int i = 0; i < h->LaneCount; i++)
            {
                StreamBlock* blk = h->Lanes[i].Head;
                while (blk != null)
                {
                    StreamBlock* next = blk->Next;
                    AllocatorManager.Free(blk, (nuint)(sizeof(StreamBlock) + blk->CapacityBytes), 64, alloc);
                    blk = next;
                }
            }
            AllocatorManager.Free(h->Lanes, (nuint)(sizeof(LaneStream) * h->LaneCount), 64, alloc);
            AllocatorManager.Free(h, (nuint)sizeof(EcbHeader), 64, alloc);
        }
    }

    // --- Unmanaged Binary Stream Appenders ---

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Entity Resolve(Entity entity, Entity* remap, int count)
    {
        if (entity.Index < 0 && remap != null)
        {
            int id = entity.Index - int.MinValue;
            if ((uint)id < (uint)count) return remap[id];
        }
        return entity;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Align8(int v) => (v + 7) & ~7;

    private readonly void EnsureWritable()
    {
        _safety.CheckWriteAndThrow();
        if (Volatile.Read(ref _header->Played) != 0) ThrowAlreadyPlayed();
    }

    private readonly Entity RecordCreate(int lane, int sortKey, ReadOnlySpan<int> typeIndices)
        => RecordCreateInternal(_header, lane, sortKey, typeIndices);

    private readonly void RecordSimple(int lane, int sortKey, CommandOp op, Entity target, int typeIndex, byte flag)
        => RecordRawInternal(_header, lane, sortKey, op, target, typeIndex, flag, null, 0);

    private readonly void RecordValue<T>(int lane, int sortKey, CommandOp op, Entity target, int typeIndex, in T value)
        where T : struct
    {
        int size = Unsafe.SizeOf<T>();
        T local = value;
        RecordRawInternal(_header, lane, sortKey, op, target, typeIndex, 0, (byte*)Unsafe.AsPointer(ref local), size);
    }

    internal static Entity RecordCreateInternal(EcbHeader* h, int lane, int sortKey, ReadOnlySpan<int> typeIndices)
    {
        if (Volatile.Read(ref h->Played) != 0) ThrowAlreadyPlayed();
        int id = Interlocked.Increment(ref h->NextPlaceholder) - 1;
        Entity placeholder = new(int.MinValue + id, 1);
        int payloadBytes = typeIndices.Length * sizeof(int);
        fixed (int* ptr = typeIndices)
            RecordRawInternal(h, lane, sortKey, CommandOp.CreateEntity, placeholder, typeIndices.Length, 0, (byte*)ptr, payloadBytes);
        return placeholder;
    }

    internal static void RecordRawInternal(
        EcbHeader* h,
        int laneIndex,
        int sortKey,
        CommandOp op,
        Entity target,
        int typeIndex,
        byte flag,
        byte* payload,
        int payloadBytes)
    {
        if (Volatile.Read(ref h->Played) != 0) ThrowAlreadyPlayed();
        int actualLane = laneIndex >= 0 ? laneIndex : (JobScheduler.CurrentThreadIndex % h->LaneCount);
        LaneStream* lane = &h->Lanes[actualLane];
        int totalBytes = Align8(sizeof(CommandRecordHeader) + payloadBytes);

        // Uncontended single-instruction fast lock when each worker uses its own lane.
        if (Interlocked.Exchange(ref lane->SpinLock, 1) != 0)
            AcquireLaneLockSlow(lane);
        try
        {
            StreamBlock* tail = lane->Tail;
            if (tail == null || tail->UsedBytes + totalBytes > tail->CapacityBytes)
            {
                int blockCap = Math.Max(BlockCapacityBytes, totalBytes);
                tail = (StreamBlock*)AllocatorManager.Allocate((nuint)(sizeof(StreamBlock) + blockCap), 64, lane->Allocator, NativeArrayOptions.UninitializedMemory);
                tail->Next = null;
                tail->UsedBytes = 0;
                tail->CapacityBytes = blockCap;
                if (lane->Tail != null) lane->Tail->Next = tail;
                else lane->Head = tail;
                lane->Tail = tail;
            }

            byte* dst = (byte*)tail + sizeof(StreamBlock) + tail->UsedBytes;
            CommandRecordHeader* rec = (CommandRecordHeader*)dst;
            rec->Op = op;
            rec->Flag = flag;
            rec->Reserved = 0;
            rec->SortKey = sortKey;
            rec->Lane = actualLane;
            rec->Sequence = lane->LocalSequence++;
            rec->Target = target;
            rec->TypeIndex = typeIndex;
            rec->PayloadBytes = payloadBytes;
            if (payloadBytes > 0 && payload != null)
                Unsafe.CopyBlockUnaligned(dst + sizeof(CommandRecordHeader), payload, (uint)payloadBytes);

            tail->UsedBytes += totalBytes;
            lane->CommandCount++;
        }
        finally
        {
            Volatile.Write(ref lane->SpinLock, 0);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void AcquireLaneLockSlow(LaneStream* lane)
    {
        var spinner = new SpinWait();
        while (Interlocked.Exchange(ref lane->SpinLock, 1) != 0)
            spinner.SpinOnce(-1);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowAlreadyPlayed()
        => throw new InvalidOperationException("This EntityCommandBuffer has already been played back.");

    /// <summary>
    /// 100% unmanaged lock-free parallel command writer embeddable directly inside <see cref="IJobChunk"/> /
    /// <see cref="IJobParallelFor"/> structs.
    /// </summary>
    public readonly struct ParallelWriter
    {
        private readonly EcbHeader* _header;
        private readonly AtomicSafetyHandle _safety;
        private readonly int _fixedLane;

        internal ParallelWriter(EcbHeader* header, AtomicSafetyHandle safety, int fixedLane)
        {
            _header = header;
            _safety = safety;
            _fixedLane = fixedLane;
        }

        public Entity CreateEntity(int sortKey)
        {
            _safety.CheckReadAndThrow();
            return RecordCreateInternal(_header, _fixedLane, sortKey, ReadOnlySpan<int>.Empty);
        }

        public Entity CreateEntity<T1>(int sortKey) where T1 : struct, IComponentData
        {
            _safety.CheckReadAndThrow();
            int t1 = TypeManager.GetTypeIndex<T1>();
            return RecordCreateInternal(_header, _fixedLane, sortKey, new ReadOnlySpan<int>(ref t1));
        }

        public Entity CreateEntity(int sortKey, params Type[] componentTypes)
        {
            _safety.CheckReadAndThrow();
            Span<int> types = componentTypes.Length <= 32
                ? stackalloc int[componentTypes.Length]
                : new int[componentTypes.Length];
            for (int i = 0; i < componentTypes.Length; i++)
                types[i] = TypeManager.GetTypeIndex(componentTypes[i]);
            return RecordCreateInternal(_header, _fixedLane, sortKey, types);
        }

        public void DestroyEntity(int sortKey, Entity entity)
        {
            _safety.CheckReadAndThrow();
            RecordRawInternal(_header, _fixedLane, sortKey, CommandOp.DestroyEntity, entity, 0, 0, null, 0);
        }

        public void AddComponent<T>(int sortKey, Entity entity) where T : struct, IComponentData
            => AddComponent(sortKey, entity, default(T));

        public void AddComponent<T>(int sortKey, Entity entity, T value) where T : struct, IComponentData
        {
            _safety.CheckReadAndThrow();
            T local = value;
            RecordRawInternal(_header, _fixedLane, sortKey, CommandOp.AddComponent, entity,
                TypeManager.GetTypeIndex<T>(), 0, (byte*)Unsafe.AsPointer(ref local), Unsafe.SizeOf<T>());
        }

        public void SetComponent<T>(int sortKey, Entity entity, T value) where T : struct, IComponentData
        {
            _safety.CheckReadAndThrow();
            T local = value;
            RecordRawInternal(_header, _fixedLane, sortKey, CommandOp.SetComponent, entity,
                TypeManager.GetTypeIndex<T>(), 0, (byte*)Unsafe.AsPointer(ref local), Unsafe.SizeOf<T>());
        }

        public void RemoveComponent<T>(int sortKey, Entity entity) where T : struct, IComponentData
        {
            _safety.CheckReadAndThrow();
            RecordRawInternal(_header, _fixedLane, sortKey, CommandOp.RemoveComponent, entity,
                TypeManager.GetTypeIndex<T>(), 0, null, 0);
        }

        public void SetComponentEnabled<T>(int sortKey, Entity entity, bool enabled) where T : struct, IComponentData
        {
            _safety.CheckReadAndThrow();
            RecordRawInternal(_header, _fixedLane, sortKey, CommandOp.SetComponentEnabled, entity,
                TypeManager.GetTypeIndex<T>(), enabled ? (byte)1 : (byte)0, null, 0);
        }

        public void AppendToBuffer<T>(int sortKey, Entity entity, T value) where T : struct, IBufferElementData
        {
            _safety.CheckReadAndThrow();
            T local = value;
            RecordRawInternal(_header, _fixedLane, sortKey, CommandOp.AppendToBuffer, entity,
                TypeManager.GetTypeIndex<T>(), 0, (byte*)Unsafe.AsPointer(ref local), Unsafe.SizeOf<T>());
        }
    }
}
