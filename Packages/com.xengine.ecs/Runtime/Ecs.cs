using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using XEngine.Collections;

namespace XEngine.Ecs;

/// <summary>16-byte unmanaged slot mapping Entity.Index -> (ChunkHeader*, IndexInChunk, VersionAndWorld).</summary>
[StructLayout(LayoutKind.Sequential, Size = 16)]
internal unsafe struct EntityMeta
{
    public ChunkHeader* Chunk;
    public int IndexInChunk;
    public uint VersionAndWorld;
}

/// <summary>
/// Unmanaged core state block of <see cref="EntityManager"/>. Pointed to directly by unmanaged
/// <see cref="ComponentLookup{T}"/>, <see cref="BufferLookup{T}"/>, and <see cref="DynamicBuffer{T}"/>
/// handles so parallel jobs can access world data with zero managed references.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct EntityManagerData
{
    public EntityMeta* Meta;
    public int MetaCapacity;
    public int NextIndex;
    public int EntityCount;
    public uint GlobalSystemVersion;
    public uint StructuralVersion;
    public int IsAlive;
    public byte WorldIdByte;
}

/// <summary>An isolated entity world. Worlds are opt-in and only appear in the diagnostic live-world registry.</summary>
public sealed class World : IDisposable
{
    private static readonly object s_worldGate = new();
    private static readonly List<World> s_worlds = new();
    private static IReadOnlyList<World> s_worldSnapshot = Array.Empty<World>();
    private static int s_nextWorldId;

    private readonly List<ISystem> _systems = new();
    private readonly List<SystemGroup> _systemGroups = new();

    public World(string name = "Default World", int chunkSize = WorldArena.DefaultChunkSize)
    {
        Name = name;
        int worldId = Interlocked.Increment(ref s_nextWorldId);
        // Pack into 1..255 non-zero 8-bit world tag inside 8-byte Entity (wrap past 255 skipping 0).
        ushort tag = (ushort)(((worldId - 1) % 255) + 1);
        WorldId = tag;
        EntityManager = new EntityManager(this, chunkSize);
        lock (s_worldGate)
        {
            s_worlds.Add(this);
            s_worldSnapshot = Array.AsReadOnly(s_worlds.ToArray());
        }
    }

    public string Name { get; }
    public ushort WorldId { get; }
    public EntityManager EntityManager { get; }
    public bool IsCreated { get; private set; } = true;
    public IReadOnlyList<SystemGroup> SystemGroups => _systemGroups.ToArray();

    public static IReadOnlyList<World> All
    {
        get
        {
            lock (s_worldGate) return s_worldSnapshot;
        }
    }

    public static World? Find(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        lock (s_worldGate)
        {
            for (int i = 0; i < s_worlds.Count; i++)
                if (string.Equals(s_worlds[i].Name, name, StringComparison.Ordinal)) return s_worlds[i];
        }
        return null;
    }

    public static World? FindById(ushort worldId)
    {
        lock (s_worldGate)
        {
            for (int i = 0; i < s_worlds.Count; i++)
                if (s_worlds[i].WorldId == worldId) return s_worlds[i];
        }
        return null;
    }

    /// <summary>Updates every live world in deterministic creation order. Never auto-creates a world.</summary>
    public static int UpdateAll()
    {
        IReadOnlyList<World> worlds = All;
        int updated = 0;
        for (int i = 0; i < worlds.Count; i++)
        {
            World world = worlds[i];
            if (!world.IsCreated) continue;
            world.Update();
            updated++;
        }
        return updated;
    }

    public void AddSystem<T>() where T : ISystem, new() => AddSystem(new T());

    public void AddSystem(ISystem system)
    {
        ArgumentNullException.ThrowIfNull(system);
        if (!IsCreated) throw new ObjectDisposedException(Name);
        var state = new SystemState(this);
        system.OnCreate(ref state);
        _systems.Add(system);
    }

    public void Update()
    {
        if (!IsCreated) throw new ObjectDisposedException(Name);
        XEngine.Jobs.JobHandle dependency = XEngine.Jobs.JobHandle.Completed;
        for (int i = 0; i < _systems.Count; i++)
        {
            var state = new SystemState(this) { Dependency = dependency };
            _systems[i].OnUpdate(ref state);
            dependency = state.Dependency;
        }
        for (int i = 0; i < _systemGroups.Count; i++)
            _systemGroups[i].Update();
    }

    internal void RegisterSystemGroup(SystemGroup group)
    {
        ArgumentNullException.ThrowIfNull(group);
        if (!IsCreated) throw new ObjectDisposedException(Name);
        _systemGroups.Add(group);
    }

    internal void UnregisterSystemGroup(SystemGroup group) => _systemGroups.Remove(group);

    public void Dispose()
    {
        if (!IsCreated) return;
        while (_systemGroups.Count > 0) _systemGroups[^1].Dispose();
        var state = new SystemState(this);
        for (int i = _systems.Count - 1; i >= 0; i--) _systems[i].OnDestroy(ref state);
        _systems.Clear();
        IsCreated = false;
        EntityManager.Dispose();
        lock (s_worldGate)
        {
            if (s_worlds.Remove(this)) s_worldSnapshot = Array.AsReadOnly(s_worlds.ToArray());
        }
    }
}

public interface ISystem
{
    void OnCreate(ref SystemState state);
    void OnUpdate(ref SystemState state);
    void OnDestroy(ref SystemState state) { }
}

/// <summary>Opt-in marker for systems safe to invoke concurrently in a conflict-free execution batch.</summary>
public interface IParallelSystem : ISystem { }

public struct SystemState
{
    internal SystemState(World world)
    {
        World = world;
        Dependency = XEngine.Jobs.JobHandle.Completed;
        LastSystemVersion = 0;
    }

    public World World { get; }
    public EntityManager EntityManager => World.EntityManager;
    public XEngine.Jobs.JobHandle Dependency { get; set; }
    public uint LastSystemVersion { get; internal set; }
    public uint GlobalSystemVersion => World.EntityManager.GlobalSystemVersion;

    public ComponentLookup<T> GetComponentLookup<T>(bool isReadOnly = false) where T : struct, IComponentData
        => EntityManager.GetComponentLookup<T>(isReadOnly);

    public BufferLookup<T> GetBufferLookup<T>(bool isReadOnly = false) where T : struct, IBufferElementData
        => EntityManager.GetBufferLookup<T>(isReadOnly);

    public ComponentTypeHandle<T> GetComponentTypeHandle<T>(bool isReadOnly = false) where T : struct, IComponentData
        => EntityManager.GetComponentTypeHandle<T>(isReadOnly);

    public BufferTypeHandle<T> GetBufferTypeHandle<T>(bool isReadOnly = false) where T : struct, IBufferElementData
        => EntityManager.GetBufferTypeHandle<T>(isReadOnly);

    public EntityTypeHandle GetEntityTypeHandle() => default;
}

/// <summary>Zero-string key identifying a unique sorted component-set + shared-component archetype.</summary>
internal readonly struct ArchetypeKey : IEquatable<ArchetypeKey>
{
    private readonly int[] _nonShared;
    private readonly SharedComponentEntry[] _shared;
    private readonly int _hash;

    public ArchetypeKey(int[] sortedNonShared, SharedComponentEntry[] sortedShared)
    {
        _nonShared = sortedNonShared;
        _shared = sortedShared;
        unchecked
        {
            int h = 17;
            for (int i = 0; i < sortedNonShared.Length; i++) h = h * 31 + sortedNonShared[i];
            h = h * 31 + 0x5A5A;
            for (int i = 0; i < sortedShared.Length; i++) h = h * 31 + sortedShared[i].GetHashCode();
            _hash = h;
        }
    }

    public bool Equals(ArchetypeKey other)
    {
        if (_hash != other._hash || _nonShared.Length != other._nonShared.Length || _shared.Length != other._shared.Length)
            return false;
        for (int i = 0; i < _nonShared.Length; i++)
            if (_nonShared[i] != other._nonShared[i]) return false;
        for (int i = 0; i < _shared.Length; i++)
            if (!_shared[i].Equals(other._shared[i])) return false;
        return true;
    }

    public override bool Equals(object? obj) => obj is ArchetypeKey other && Equals(other);
    public override int GetHashCode() => _hash;
}

/// <summary>
/// Single-source-of-truth unmanaged Archetype-Chunk ECS manager.
/// Every component lives exclusively inside 64-byte-aligned 16 KiB unmanaged chunks allocated
/// from <see cref="WorldArena"/>; entities map to chunks in O(1) via flat unmanaged <see cref="EntityMeta"/>.
/// </summary>
public sealed unsafe class EntityManager : IDisposable
{
    private const int InitialMetaCapacity = 1024;

    private readonly World _world;
    private readonly WorldArena _arena;
    private readonly SharedComponentStore _sharedStore = new();
    internal EntityManagerData* _data;

    // Unmanaged free-index stack (0-alloc entity index recycling).
    private int* _freeIndices;
    private int _freeCount;
    private int _freeCapacity;

    // Archetype registry (indexed densely by ArchetypeId).
    private readonly List<Archetype> _archetypes = new(32);
    private readonly Dictionary<ArchetypeKey, Archetype> _archetypesByKey = new();
    private readonly Archetype _emptyArchetype;
    internal int ArchetypeVersion;

    // Cached typed queries.
    private readonly Dictionary<int, object> _typedQueryCache = new();
    private readonly Dictionary<(int, int), object> _pairQueryCache = new();
    private bool _disposed;

    internal EntityManager(World world, int chunkSize = WorldArena.DefaultChunkSize)
    {
        _world = world;
        _arena = new WorldArena(chunkSize);

        _data = (EntityManagerData*)NativeMemory.AlignedAlloc((nuint)sizeof(EntityManagerData), 64);
        NativeMemory.Clear(_data, (nuint)sizeof(EntityManagerData));
        _data->MetaCapacity = InitialMetaCapacity;
        _data->Meta = (EntityMeta*)NativeMemory.AlignedAlloc((nuint)(InitialMetaCapacity * sizeof(EntityMeta)), 64);
        NativeMemory.Clear(_data->Meta, (nuint)(InitialMetaCapacity * sizeof(EntityMeta)));
        _data->NextIndex = 1; // Index 0 is permanently reserved for Entity.Null.
        _data->GlobalSystemVersion = 1;
        _data->StructuralVersion = 1;
        _data->IsAlive = 1;
        _data->WorldIdByte = (byte)(world.WorldId & 0xFF);

        _freeCapacity = 256;
        _freeIndices = (int*)NativeMemory.AlignedAlloc((nuint)(_freeCapacity * sizeof(int)), 64);

        _emptyArchetype = GetOrCreateArchetype(Array.Empty<int>(), Array.Empty<SharedComponentEntry>());
    }

    public int EntityCount => _data != null ? _data->EntityCount : 0;
    public int ArchetypeCount => _archetypes.Count;
    public int ChunkCount
    {
        get
        {
            int total = 0;
            for (int i = 0; i < _archetypes.Count; i++) total += _archetypes[i].ChunkCount;
            return total;
        }
    }
    public IReadOnlyList<Archetype> Archetypes => _archetypes;
    public uint GlobalSystemVersion => _data != null ? _data->GlobalSystemVersion : 0;
    public uint StructuralVersion => _data != null ? _data->StructuralVersion : 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal uint NextVersion() => ++_data->GlobalSystemVersion;

    public ComponentLookup<T> GetComponentLookup<T>(bool isReadOnly = false) where T : struct, IComponentData
        => new(_data, isReadOnly);

    public BufferLookup<T> GetBufferLookup<T>(bool isReadOnly = false) where T : struct, IBufferElementData
        => new(_data, isReadOnly);

    public ComponentTypeHandle<T> GetComponentTypeHandle<T>(bool isReadOnly = false) where T : struct, IComponentData
        => new(isReadOnly, isReadOnly ? GlobalSystemVersion : NextVersion());

    public BufferTypeHandle<T> GetBufferTypeHandle<T>(bool isReadOnly = false) where T : struct, IBufferElementData
        => new(isReadOnly, isReadOnly ? GlobalSystemVersion : NextVersion());

    public EntityTypeHandle GetEntityTypeHandle() => default;

    /// <summary>Pre-registers a component type for NativeAOT-safe startup.</summary>
    public void RegisterComponent<T>() where T : struct, IComponentData
        => _ = TypeManager.GetTypeIndex<T>();

    // =========================================================================
    // Archetype Creation & O(1) Edge Graph
    // =========================================================================

    public Archetype CreateArchetype(params ComponentType[] componentTypes)
    {
        ArgumentNullException.ThrowIfNull(componentTypes);
        Span<int> indices = componentTypes.Length <= 32
            ? stackalloc int[componentTypes.Length]
            : new int[componentTypes.Length];
        for (int i = 0; i < componentTypes.Length; i++) indices[i] = componentTypes[i].TypeIndex;
        return GetOrCreateArchetypeFromTypeIndices(indices);
    }

    public Archetype CreateArchetype<T1>() where T1 : struct, IComponentData
        => GetAddEdge(_emptyArchetype, TypeManager.GetTypeIndex<T1>());

    public Archetype CreateArchetype<T1, T2>()
        where T1 : struct, IComponentData
        where T2 : struct, IComponentData
    {
        Archetype a1 = GetAddEdge(_emptyArchetype, TypeManager.GetTypeIndex<T1>());
        return GetAddEdge(a1, TypeManager.GetTypeIndex<T2>());
    }

    public Archetype CreateArchetype<T1, T2, T3>()
        where T1 : struct, IComponentData
        where T2 : struct, IComponentData
        where T3 : struct, IComponentData
    {
        Archetype a1 = GetAddEdge(_emptyArchetype, TypeManager.GetTypeIndex<T1>());
        Archetype a2 = GetAddEdge(a1, TypeManager.GetTypeIndex<T2>());
        return GetAddEdge(a2, TypeManager.GetTypeIndex<T3>());
    }

    internal Archetype GetOrCreateArchetypeFromTypeIndices(ReadOnlySpan<int> rawIndices)
    {
        if (rawIndices.IsEmpty) return _emptyArchetype;
        // Fast sequential walk along cached AddEdges avoids allocating temporary arrays on steady state!
        Archetype current = _emptyArchetype;
        for (int i = 0; i < rawIndices.Length; i++)
            current = GetAddEdge(current, rawIndices[i]);
        return current;
    }

    internal Archetype GetAddEdge(Archetype source, int typeIndex)
    {
        if (source.HasComponent(typeIndex)) return source;
        if (source.AddEdges.TryGetValue(typeIndex, out Archetype? cached)) return cached;

        ref readonly ComponentTypeInfo info = ref TypeManager.GetTypeInfo(typeIndex);
        Archetype target;
        if (info.IsShared)
        {
            target = GetSharedEdge(source, typeIndex, sharedValueIndex: 0);
        }
        else
        {
            ArchetypeLayout* srcLayout = source.Layout;
            int oldCount = srcLayout->ColumnCount;
            var nextTypes = new int[oldCount + 1];
            int pos = 0;
            bool inserted = false;
            for (int i = 0; i < oldCount; i++)
            {
                int t = srcLayout->TypeIndices[i];
                if (!inserted && typeIndex < t)
                {
                    nextTypes[pos++] = typeIndex;
                    inserted = true;
                }
                nextTypes[pos++] = t;
            }
            if (!inserted) nextTypes[pos] = typeIndex;

            target = GetOrCreateArchetype(nextTypes, source.SharedEntries.ToArray());
        }

        source.AddEdges[typeIndex] = target;
        return target;
    }

    internal Archetype GetRemoveEdge(Archetype source, int typeIndex)
    {
        if (!source.HasComponent(typeIndex)) return source;
        if (source.RemoveEdges.TryGetValue(typeIndex, out Archetype? cached)) return cached;

        ref readonly ComponentTypeInfo info = ref TypeManager.GetTypeInfo(typeIndex);
        Archetype target;
        if (info.IsShared)
        {
            ReadOnlySpan<SharedComponentEntry> oldShared = source.SharedEntries;
            var nextShared = new List<SharedComponentEntry>(oldShared.Length);
            for (int i = 0; i < oldShared.Length; i++)
                if (oldShared[i].TypeIndex != typeIndex) nextShared.Add(oldShared[i]);
            int[] nonShared = CopyTypeIndices(source.Layout);
            target = GetOrCreateArchetype(nonShared, nextShared.ToArray());
        }
        else
        {
            ArchetypeLayout* srcLayout = source.Layout;
            int oldCount = srcLayout->ColumnCount;
            var nextTypes = new int[oldCount - 1];
            int pos = 0;
            for (int i = 0; i < oldCount; i++)
            {
                int t = srcLayout->TypeIndices[i];
                if (t != typeIndex) nextTypes[pos++] = t;
            }
            target = GetOrCreateArchetype(nextTypes, source.SharedEntries.ToArray());
        }

        source.RemoveEdges[typeIndex] = target;
        return target;
    }

    internal Archetype GetSharedEdge(Archetype source, int typeIndex, int sharedValueIndex)
    {
        var edgeKey = (typeIndex, sharedValueIndex);
        if (source.SharedEdges.TryGetValue(edgeKey, out Archetype? cached)) return cached;

        ReadOnlySpan<SharedComponentEntry> oldShared = source.SharedEntries;
        var list = new List<SharedComponentEntry>(oldShared.Length + 1);
        bool replaced = false;
        for (int i = 0; i < oldShared.Length; i++)
        {
            if (oldShared[i].TypeIndex == typeIndex)
            {
                list.Add(new SharedComponentEntry(typeIndex, sharedValueIndex));
                replaced = true;
            }
            else
            {
                list.Add(oldShared[i]);
            }
        }
        if (!replaced) list.Add(new SharedComponentEntry(typeIndex, sharedValueIndex));
        list.Sort();

        int[] nonShared = CopyTypeIndices(source.Layout);
        Archetype target = GetOrCreateArchetype(nonShared, list.ToArray());
        source.SharedEdges[edgeKey] = target;
        return target;
    }

    private static int[] CopyTypeIndices(ArchetypeLayout* layout)
    {
        if (layout->ColumnCount == 0) return Array.Empty<int>();
        var result = new int[layout->ColumnCount];
        for (int i = 0; i < result.Length; i++) result[i] = layout->TypeIndices[i];
        return result;
    }

    private Archetype GetOrCreateArchetype(int[] sortedNonShared, SharedComponentEntry[] sortedShared)
    {
        var key = new ArchetypeKey(sortedNonShared, sortedShared);
        if (_archetypesByKey.TryGetValue(key, out Archetype? existing))
            return existing;

        var created = new Archetype(_archetypes.Count, _arena, sortedNonShared, sortedShared);
        _archetypes.Add(created);
        _archetypesByKey.Add(key, created);
        ArchetypeVersion++;
        return created;
    }

    // =========================================================================
    // Entity Creation & Destruction (Single & High-Throughput Batch)
    // =========================================================================

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private Entity AllocateEntitySlot(out int slotIndex)
    {
        if (_freeCount > 0)
        {
            slotIndex = _freeIndices[--_freeCount];
        }
        else
        {
            slotIndex = _data->NextIndex++;
            if (slotIndex >= _data->MetaCapacity) GrowMetaTable(slotIndex + 1);
        }

        ref EntityMeta meta = ref _data->Meta[slotIndex];
        uint prevVer = meta.VersionAndWorld & Entity.VersionMask;
        uint nextVer = prevVer == 0 ? 1u : prevVer; // DestroyEntity already bumped version.
        uint versionAndWorld = ((uint)_data->WorldIdByte << Entity.WorldShift) | nextVer;
        meta.VersionAndWorld = versionAndWorld;
        _data->EntityCount++;
        return new Entity(slotIndex, versionAndWorld);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void GrowMetaTable(int required)
    {
        int nextCap = Math.Max(required, _data->MetaCapacity * 2);
        EntityMeta* next = (EntityMeta*)NativeMemory.AlignedAlloc((nuint)(nextCap * sizeof(EntityMeta)), 64);
        Buffer.MemoryCopy(_data->Meta, next, (nuint)(nextCap * sizeof(EntityMeta)), (nuint)(_data->MetaCapacity * sizeof(EntityMeta)));
        NativeMemory.Clear(next + _data->MetaCapacity, (nuint)((nextCap - _data->MetaCapacity) * sizeof(EntityMeta)));
        NativeMemory.AlignedFree(_data->Meta);
        _data->Meta = next;
        _data->MetaCapacity = nextCap;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void PushFreeIndex(int index)
    {
        if (_freeCount == _freeCapacity)
        {
            int nextCap = _freeCapacity * 2;
            int* next = (int*)NativeMemory.AlignedAlloc((nuint)(nextCap * sizeof(int)), 64);
            Buffer.MemoryCopy(_freeIndices, next, (nuint)(nextCap * sizeof(int)), (nuint)(_freeCapacity * sizeof(int)));
            NativeMemory.AlignedFree(_freeIndices);
            _freeIndices = next;
            _freeCapacity = nextCap;
        }
        _freeIndices[_freeCount++] = index;
    }

    public Entity CreateEntity() => CreateEntity(_emptyArchetype);

    public Entity CreateEntity(Archetype archetype)
    {
        ArgumentNullException.ThrowIfNull(archetype);
        uint ver = NextVersion();
        _data->StructuralVersion++;
        Entity entity = AllocateEntitySlot(out int slot);
        int indexInChunk = archetype.AddEntity(entity, ver, out ChunkHeader* chunk);
        ref EntityMeta meta = ref _data->Meta[slot];
        meta.Chunk = chunk;
        meta.IndexInChunk = indexInChunk;
        return entity;
    }

    /// <summary>
    /// High-throughput batch creation: fills 16 KiB chunks directly in bulk with zero managed allocations
    /// and a single structural-version bump.
    /// </summary>
    public void CreateEntity(Archetype archetype, int count, Span<Entity> outEntities = default)
    {
        ArgumentNullException.ThrowIfNull(archetype);
        if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
        if (count == 0) return;
        if (!outEntities.IsEmpty && outEntities.Length < count)
            throw new ArgumentException("Output entity span is smaller than count.", nameof(outEntities));

        uint ver = NextVersion();
        _data->StructuralVersion++;

        // Pre-reserve meta table for contiguous allocation without repeated grows.
        int neededNewSlots = Math.Max(0, count - _freeCount);
        if (_data->NextIndex + neededNewSlots > _data->MetaCapacity)
            GrowMetaTable(_data->NextIndex + neededNewSlots);

        ArchetypeLayout* layout = archetype.Layout;
        int colCount = layout->ColumnCount;
        int enableCols = layout->EnableableColumnCount;
        int remaining = count;
        int written = 0;

        while (remaining > 0)
        {
            ChunkHeader* chunk = archetype.GetOrAllocateWritableChunk();
            int startIdx = chunk->Count;
            int space = chunk->Capacity - startIdx;
            int batch = Math.Min(remaining, space);

            Entity* chunkEntities = ChunkHeader.GetEntitiesPtr(chunk);
            for (int i = 0; i < batch; i++)
            {
                Entity e = AllocateEntitySlot(out int slot);
                int row = startIdx + i;
                chunkEntities[row] = e;
                ref EntityMeta meta = ref _data->Meta[slot];
                meta.Chunk = chunk;
                meta.IndexInChunk = row;
                if (!outEntities.IsEmpty) outEntities[written] = e;
                written++;
            }

            if (enableCols > 0)
            {
                for (int e = 0; e < enableCols; e++)
                {
                    ulong* mask = ChunkHeader.GetEnableMask(chunk, e);
                    for (int i = 0; i < batch; i++)
                    {
                        int row = startIdx + i;
                        mask[row >> 6] |= 1UL << (row & 63);
                    }
                }
            }

            uint* versions = ChunkHeader.GetChangeVersions(chunk);
            for (int c = 0; c < colCount; c++) versions[c] = ver;

            chunk->Count = startIdx + batch;
            chunk->OrderVersion++;
            archetype._entityCount += batch;
            remaining -= batch;
        }
    }

    public Entity CreateEntity<T1>() where T1 : struct, IComponentData
        => CreateEntity(CreateArchetype<T1>());

    public Entity CreateEntity<T1, T2>()
        where T1 : struct, IComponentData
        where T2 : struct, IComponentData
        => CreateEntity(CreateArchetype<T1, T2>());

    public Entity CreateEntity<T1, T2, T3>()
        where T1 : struct, IComponentData
        where T2 : struct, IComponentData
        where T3 : struct, IComponentData
        => CreateEntity(CreateArchetype<T1, T2, T3>());

    public Entity CreateEntity(params Type[] componentTypes)
    {
        ArgumentNullException.ThrowIfNull(componentTypes);
        if (componentTypes.Length == 0) return CreateEntity();
        Span<int> indices = componentTypes.Length <= 32
            ? stackalloc int[componentTypes.Length]
            : new int[componentTypes.Length];
        for (int i = 0; i < componentTypes.Length; i++)
            indices[i] = TypeManager.GetTypeIndex(componentTypes[i]);
        Archetype arch = GetOrCreateArchetypeFromTypeIndices(indices);
        return CreateEntity(arch);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Exists(Entity entity)
    {
        if (_data == null || _data->IsAlive == 0 || entity.VersionAndWorld == 0) return false;
        uint idx = (uint)entity.Index;
        return idx > 0 && idx < (uint)_data->MetaCapacity
            && _data->Meta[idx].VersionAndWorld == entity.VersionAndWorld
            && _data->Meta[idx].Chunk != null;
    }

    public void DestroyEntity(Entity entity)
    {
        if (!Exists(entity)) return;

        uint ver = NextVersion();
        _data->StructuralVersion++;

        ref EntityMeta meta = ref _data->Meta[entity.Index];
        ChunkHeader* chunk = meta.Chunk;
        int row = meta.IndexInChunk;
        Archetype arch = _archetypes[chunk->Layout->ArchetypeId];

        Entity swapped = arch.RemoveAtSwapBack(chunk, row, freeOwnedBuffers: true, ver);
        if (!swapped.IsNull)
            _data->Meta[swapped.Index].IndexInChunk = row;

        // Bump 24-bit generation version (skip 0) and clear Chunk pointer.
        uint nextGen = (meta.VersionAndWorld & Entity.VersionMask) + 1u;
        if (nextGen > Entity.VersionMask || nextGen == 0) nextGen = 1u;
        meta.VersionAndWorld = ((uint)_data->WorldIdByte << Entity.WorldShift) | nextGen;
        meta.Chunk = null;
        meta.IndexInChunk = -1;
        _data->EntityCount--;
        PushFreeIndex(entity.Index);
    }

    // =========================================================================
    // Zero-Allocation Component Read / Write / Structural Transitions
    // =========================================================================

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool HasComponent<T>(Entity entity) where T : struct, IComponentData
    {
        if (!Exists(entity)) return false;
        ChunkHeader* chunk = _data->Meta[entity.Index].Chunk;
        int typeIndex = TypeManager.GetTypeIndex<T>();
        return _archetypes[chunk->Layout->ArchetypeId].HasComponent(typeIndex);
    }

    public bool HasComponent(Entity entity, Type componentType)
    {
        ArgumentNullException.ThrowIfNull(componentType);
        if (!Exists(entity) || !TypeManager.TryGetTypeIndex(componentType, out int typeIndex)) return false;
        ChunkHeader* chunk = _data->Meta[entity.Index].Chunk;
        return _archetypes[chunk->Layout->ArchetypeId].HasComponent(typeIndex);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref T GetComponent<T>(Entity entity) where T : struct, IComponentData
    {
        EnsureEntity(entity);
        ref EntityMeta meta = ref _data->Meta[entity.Index];
        int colIdx = meta.Chunk->Layout->FindColumnIndex(TypeManager.GetTypeIndex<T>());
        if (colIdx < 0) ThrowMissingComponent(entity, typeof(T));
        if (meta.Chunk->Layout->ColumnStorageSizes[colIdx] == 0)
            return ref ZeroSizedScratch<T>.Value;
        return ref Unsafe.Add(ref Unsafe.AsRef<T>(ChunkHeader.GetColumnPtr(meta.Chunk, colIdx)), meta.IndexInChunk);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetComponent<T>(Entity entity, out T value) where T : struct, IComponentData
    {
        if (!Exists(entity))
        {
            value = default;
            return false;
        }
        ref EntityMeta meta = ref _data->Meta[entity.Index];
        int colIdx = meta.Chunk->Layout->FindColumnIndex(TypeManager.GetTypeIndex<T>());
        if (colIdx < 0)
        {
            value = default;
            return false;
        }
        value = meta.Chunk->Layout->ColumnStorageSizes[colIdx] == 0
            ? default
            : Unsafe.Add(ref Unsafe.AsRef<T>(ChunkHeader.GetColumnPtr(meta.Chunk, colIdx)), meta.IndexInChunk);
        return true;
    }

    /// <summary>
    /// Writes component data directly into the entity's unmanaged chunk slot in O(1) (~5 ns, 0 B alloc).
    /// If the component is not yet present on the entity, performs an O(1) cached-edge migration.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SetComponent<T>(Entity entity, T value) where T : struct, IComponentData
    {
        EnsureEntity(entity);
        ref EntityMeta meta = ref _data->Meta[entity.Index];
        int typeIndex = TypeManager.GetTypeIndex<T>();
        int colIdx = meta.Chunk->Layout->FindColumnIndex(typeIndex);
        if (colIdx < 0)
        {
            AddComponent(entity, value);
            return;
        }

        if (meta.Chunk->Layout->ColumnStorageSizes[colIdx] > 0)
            Unsafe.Add(ref Unsafe.AsRef<T>(ChunkHeader.GetColumnPtr(meta.Chunk, colIdx)), meta.IndexInChunk) = value;

        ChunkHeader.GetChangeVersions(meta.Chunk)[colIdx] = NextVersion();
    }

    public void AddComponent<T>(Entity entity) where T : struct, IComponentData
        => AddComponent(entity, default(T));

    public void AddComponent<T>(Entity entity, T value) where T : struct, IComponentData
    {
        EnsureEntity(entity);
        int typeIndex = TypeManager.GetTypeIndex<T>();
        ref EntityMeta meta = ref _data->Meta[entity.Index];
        Archetype currentArch = _archetypes[meta.Chunk->Layout->ArchetypeId];

        if (!currentArch.HasComponent(typeIndex))
        {
            Archetype targetArch = GetAddEdge(currentArch, typeIndex);
            MigrateEntity(entity, currentArch, targetArch);
        }

        ref EntityMeta updated = ref _data->Meta[entity.Index];
        int colIdx = updated.Chunk->Layout->FindColumnIndex(typeIndex);
        if (colIdx >= 0)
        {
            if (updated.Chunk->Layout->ColumnStorageSizes[colIdx] > 0)
                Unsafe.Add(ref Unsafe.AsRef<T>(ChunkHeader.GetColumnPtr(updated.Chunk, colIdx)), updated.IndexInChunk) = value;
            ChunkHeader.GetChangeVersions(updated.Chunk)[colIdx] = NextVersion();
        }
    }

    public void RemoveComponent<T>(Entity entity) where T : struct, IComponentData
    {
        EnsureEntity(entity);
        int typeIndex = TypeManager.GetTypeIndex<T>();
        RemoveComponentByTypeIndex(entity, typeIndex);
    }

    internal void RemoveComponentByTypeIndex(Entity entity, int typeIndex)
    {
        if (!Exists(entity)) return;
        ref EntityMeta meta = ref _data->Meta[entity.Index];
        Archetype currentArch = _archetypes[meta.Chunk->Layout->ArchetypeId];
        if (!currentArch.HasComponent(typeIndex)) return;
        Archetype targetArch = GetRemoveEdge(currentArch, typeIndex);
        MigrateEntity(entity, currentArch, targetArch);
    }

    // --- Shared Component APIs (Zero-Sort Render/Spatial Batching) ---

    public void SetSharedComponent<T>(Entity entity, T value) where T : struct, ISharedComponentData
    {
        EnsureEntity(entity);
        int typeIndex = TypeManager.GetTypeIndex<T>();
        int sharedIdx = _sharedStore.Intern(value);
        ref EntityMeta meta = ref _data->Meta[entity.Index];
        Archetype currentArch = _archetypes[meta.Chunk->Layout->ArchetypeId];
        if (currentArch.HasComponent(typeIndex) && currentArch.GetSharedValueIndex(typeIndex) == sharedIdx)
            return;

        Archetype targetArch = GetSharedEdge(currentArch, typeIndex, sharedIdx);
        MigrateEntity(entity, currentArch, targetArch);
    }

    public T GetSharedComponent<T>(Entity entity) where T : struct, ISharedComponentData
    {
        EnsureEntity(entity);
        int typeIndex = TypeManager.GetTypeIndex<T>();
        Archetype arch = _archetypes[_data->Meta[entity.Index].Chunk->Layout->ArchetypeId];
        if (!arch.HasComponent(typeIndex)) ThrowMissingComponent(entity, typeof(T));
        return _sharedStore.Get<T>(arch.GetSharedValueIndex(typeIndex));
    }

    public T GetSharedComponent<T>(Archetype archetype) where T : struct, ISharedComponentData
    {
        ArgumentNullException.ThrowIfNull(archetype);
        int typeIndex = TypeManager.GetTypeIndex<T>();
        return _sharedStore.Get<T>(archetype.GetSharedValueIndex(typeIndex));
    }

    internal int InternSharedComponent<T>(T value) where T : struct, ISharedComponentData
        => _sharedStore.Intern(value);

    // --- Enableable Components (O(1) 1-Bit Chunk Masks, Zero Structural Changes) ---

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsComponentEnabled<T>(Entity entity) where T : struct, IComponentData
        => IsComponentEnabledByTypeIndex(entity, TypeManager.GetTypeIndex<T>());

    internal bool IsComponentEnabled(Entity entity, Type componentType)
        => TypeManager.TryGetTypeIndex(componentType, out int typeIndex) && IsComponentEnabledByTypeIndex(entity, typeIndex);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool IsComponentEnabledByTypeIndex(Entity entity, int typeIndex)
    {
        if (!Exists(entity)) return false;
        ref EntityMeta meta = ref _data->Meta[entity.Index];
        ArchetypeLayout* layout = meta.Chunk->Layout;
        int colIdx = layout->FindColumnIndex(typeIndex);
        if (colIdx < 0)
            return _archetypes[layout->ArchetypeId].HasComponent(typeIndex);
        int enableIdx = layout->ColumnEnableIndex[colIdx];
        if (enableIdx < 0) return true;
        ulong* mask = ChunkHeader.GetEnableMask(meta.Chunk, enableIdx);
        return (mask[meta.IndexInChunk >> 6] & (1UL << (meta.IndexInChunk & 63))) != 0;
    }

    public void SetComponentEnabled<T>(Entity entity, bool enabled) where T : struct, IComponentData
        => SetComponentEnabledByTypeIndex(entity, TypeManager.GetTypeIndex<T>(), enabled);

    internal void SetComponentEnabledByTypeIndex(Entity entity, int typeIndex, bool enabled)
    {
        EnsureEntity(entity);
        ref readonly ComponentTypeInfo info = ref TypeManager.GetTypeInfo(typeIndex);
        if (!info.IsEnableable)
            throw new InvalidOperationException($"{info.Type.Name} does not implement {nameof(IEnableableComponent)}.");

        ref EntityMeta meta = ref _data->Meta[entity.Index];
        ArchetypeLayout* layout = meta.Chunk->Layout;
        int colIdx = layout->FindColumnIndex(typeIndex);
        if (colIdx < 0)
            throw new InvalidOperationException($"{info.Type.Name} is not present on {entity}.");

        int enableIdx = layout->ColumnEnableIndex[colIdx];
        ulong* mask = ChunkHeader.GetEnableMask(meta.Chunk, enableIdx);
        int row = meta.IndexInChunk;
        if (enabled) mask[row >> 6] |= 1UL << (row & 63);
        else mask[row >> 6] &= ~(1UL << (row & 63));
        ChunkHeader.GetChangeVersions(meta.Chunk)[colIdx] = NextVersion();
    }

    // --- Inline / Overflow Unmanaged DynamicBuffers ---

    public bool HasBuffer<T>(Entity entity) where T : struct, IBufferElementData
        => HasComponent<T>(entity);

    public DynamicBuffer<T> GetBuffer<T>(Entity entity, bool isReadOnly = false) where T : struct, IBufferElementData
    {
        EnsureEntity(entity);
        int typeIndex = TypeManager.GetTypeIndex<T>();
        ref EntityMeta meta = ref _data->Meta[entity.Index];
        int colIdx = meta.Chunk->Layout->FindColumnIndex(typeIndex);
        if (colIdx < 0)
        {
            if (isReadOnly)
                throw new InvalidOperationException($"Buffer {typeof(T).Name} is not present on {entity}.");
            Archetype current = _archetypes[meta.Chunk->Layout->ArchetypeId];
            MigrateEntity(entity, current, GetAddEdge(current, typeIndex));
            meta = ref _data->Meta[entity.Index];
            colIdx = meta.Chunk->Layout->FindColumnIndex(typeIndex);
        }

        ArchetypeLayout* layout = meta.Chunk->Layout;
        int stride = layout->ColumnStorageSizes[colIdx];
        BufferHeader* bh = (BufferHeader*)(ChunkHeader.GetColumnPtr(meta.Chunk, colIdx) + meta.IndexInChunk * stride);
        uint* verPtr = &ChunkHeader.GetChangeVersions(meta.Chunk)[colIdx];
        return new DynamicBuffer<T>(bh, verPtr, _data, _data->StructuralVersion, layout->BufferInlineCaps[colIdx], isReadOnly);
    }

    public bool TryGetBuffer<T>(Entity entity, out DynamicBuffer<T> buffer, bool isReadOnly = false) where T : struct, IBufferElementData
    {
        if (!HasComponent<T>(entity))
        {
            buffer = default;
            return false;
        }
        buffer = GetBuffer<T>(entity, isReadOnly);
        return true;
    }

    // --- Raw Unmanaged Helpers Used by Zero-Alloc Binary ECB Playback (100% NativeAOT Safe) ---

    internal void AddOrSetComponentRaw(Entity entity, int typeIndex, byte* payload, int payloadSize, bool addIfMissing)
    {
        if (!Exists(entity)) return;
        ref EntityMeta meta = ref _data->Meta[entity.Index];
        Archetype current = _archetypes[meta.Chunk->Layout->ArchetypeId];
        int colIdx = meta.Chunk->Layout->FindColumnIndex(typeIndex);
        if (colIdx < 0)
        {
            if (!addIfMissing) return;
            Archetype target = GetAddEdge(current, typeIndex);
            MigrateEntity(entity, current, target);
            meta = ref _data->Meta[entity.Index];
            colIdx = meta.Chunk->Layout->FindColumnIndex(typeIndex);
        }
        if (colIdx < 0) return;

        int storageSize = meta.Chunk->Layout->ColumnStorageSizes[colIdx];
        if (storageSize > 0 && payload != null && payloadSize > 0)
        {
            byte* dst = ChunkHeader.GetColumnPtr(meta.Chunk, colIdx) + meta.IndexInChunk * storageSize;
            Unsafe.CopyBlockUnaligned(dst, payload, (uint)Math.Min(storageSize, payloadSize));
        }
        ChunkHeader.GetChangeVersions(meta.Chunk)[colIdx] = NextVersion();
    }

    internal void AppendToBufferRaw(Entity entity, int typeIndex, byte* elemPayload, int elemSize)
    {
        if (!Exists(entity)) return;
        ref EntityMeta meta = ref _data->Meta[entity.Index];
        int colIdx = meta.Chunk->Layout->FindColumnIndex(typeIndex);
        if (colIdx < 0)
        {
            Archetype current = _archetypes[meta.Chunk->Layout->ArchetypeId];
            MigrateEntity(entity, current, GetAddEdge(current, typeIndex));
            meta = ref _data->Meta[entity.Index];
            colIdx = meta.Chunk->Layout->FindColumnIndex(typeIndex);
        }
        if (colIdx < 0) return;

        ArchetypeLayout* layout = meta.Chunk->Layout;
        int stride = layout->ColumnStorageSizes[colIdx];
        int actualElem = layout->BufferElemSizes[colIdx];
        int inlineCap = layout->BufferInlineCaps[colIdx];
        BufferHeader* bh = (BufferHeader*)(ChunkHeader.GetColumnPtr(meta.Chunk, colIdx) + meta.IndexInChunk * stride);
        int len = bh->Length;
        BufferHeader.EnsureCapacity(bh, len + 1, actualElem, inlineCap);
        byte* dst = BufferHeader.GetElementPointer(bh) + len * actualElem;
        Unsafe.CopyBlockUnaligned(dst, elemPayload, (uint)Math.Min(actualElem, elemSize));
        bh->Length = len + 1;
        ChunkHeader.GetChangeVersions(meta.Chunk)[colIdx] = NextVersion();
    }

    // --- Change Version & Archetype Inspection ---

    public uint GetComponentChangeVersion<T>(Entity entity) where T : struct, IComponentData
        => GetComponentChangeVersionByTypeIndex(entity, TypeManager.GetTypeIndex<T>());

    internal uint GetComponentChangeVersion(Entity entity, Type componentType)
        => TypeManager.TryGetTypeIndex(componentType, out int typeIndex)
            ? GetComponentChangeVersionByTypeIndex(entity, typeIndex)
            : 0;

    internal uint GetComponentChangeVersionByTypeIndex(Entity entity, int typeIndex)
    {
        EnsureEntity(entity);
        ref EntityMeta meta = ref _data->Meta[entity.Index];
        int colIdx = meta.Chunk->Layout->FindColumnIndex(typeIndex);
        return colIdx >= 0 ? ChunkHeader.GetChangeVersions(meta.Chunk)[colIdx] : 0;
    }

    public Archetype GetArchetype(Entity entity)
    {
        EnsureEntity(entity);
        return _archetypes[_data->Meta[entity.Index].Chunk->Layout->ArchetypeId];
    }

    public Chunk GetChunk(Entity entity)
    {
        EnsureEntity(entity);
        return new Chunk(_data->Meta[entity.Index].Chunk);
    }

    // --- Core O(1) Unmanaged Raw-Memory Archetype Migration ---

    private void MigrateEntity(Entity entity, Archetype sourceArch, Archetype targetArch)
    {
        if (ReferenceEquals(sourceArch, targetArch)) return;

        uint ver = NextVersion();
        _data->StructuralVersion++;

        ref EntityMeta meta = ref _data->Meta[entity.Index];
        ChunkHeader* srcChunk = meta.Chunk;
        int srcRow = meta.IndexInChunk;

        ArchetypeMigrationPlan plan = sourceArch.GetOrBuildMigrationPlan(targetArch);

        int dstRow = targetArch.AddEntity(entity, ver, out ChunkHeader* dstChunk);
        uint* srcVersions = ChunkHeader.GetChangeVersions(srcChunk);
        uint* dstVersions = ChunkHeader.GetChangeVersions(dstChunk);

        // Copy overlapping columns via precomputed raw-byte plan (zero boxing, zero reflection).
        ColumnCopyInstruction[] copies = plan.Copies;
        for (int i = 0; i < copies.Length; i++)
        {
            ref readonly ColumnCopyInstruction copy = ref copies[i];
            if (copy.StorageSize > 0)
            {
                byte* srcPtr = (byte*)srcChunk + copy.SrcOffset + srcRow * copy.StorageSize;
                byte* dstPtr = (byte*)dstChunk + copy.DstOffset + dstRow * copy.StorageSize;
                Unsafe.CopyBlockUnaligned(dstPtr, srcPtr, (uint)copy.StorageSize);
                if (copy.IsBuffer)
                {
                    // Ownership of any overflow BufferHeader.Pointer transferred to dstPtr; clear src header.
                    ((BufferHeader*)srcPtr)->Pointer = null;
                    ((BufferHeader*)srcPtr)->Length = 0;
                    ((BufferHeader*)srcPtr)->Capacity = 0;
                }
            }

            if (copy.SrcEnableIndex >= 0 && copy.DstEnableIndex >= 0)
            {
                ulong* srcMask = ChunkHeader.GetEnableMask(srcChunk, copy.SrcEnableIndex);
                ulong* dstMask = ChunkHeader.GetEnableMask(dstChunk, copy.DstEnableIndex);
                bool enabled = (srcMask[srcRow >> 6] & (1UL << (srcRow & 63))) != 0;
                if (enabled) dstMask[dstRow >> 6] |= 1UL << (dstRow & 63);
                else dstMask[dstRow >> 6] &= ~(1UL << (dstRow & 63));
            }

            dstVersions[copy.DstColIndex] = srcVersions[copy.SrcColIndex];
        }

        // Free any overflow buffers belonging to columns dropped during migration.
        DroppedBufferColumn[] dropped = plan.DroppedBuffers;
        for (int i = 0; i < dropped.Length; i++)
        {
            ref readonly DroppedBufferColumn drop = ref dropped[i];
            BufferHeader* bh = (BufferHeader*)((byte*)srcChunk + drop.SrcOffset + srcRow * drop.StorageSize);
            BufferHeader.FreeOverflow(bh, drop.ElemSize);
        }

        // Remove entity from source chunk via swap-back (do NOT free buffers: transferred or freed above).
        Entity swapped = sourceArch.RemoveAtSwapBack(srcChunk, srcRow, freeOwnedBuffers: false, ver);
        if (!swapped.IsNull)
            _data->Meta[swapped.Index].IndexInChunk = srcRow;

        // Point entity meta to its new chunk slot.
        meta.Chunk = dstChunk;
        meta.IndexInChunk = dstRow;
    }

    // --- Queries ---

    public EntityQuery CreateEntityQuery(EntityQueryDesc description) => new(this, description);

    public DynamicEntityQuery Query(EntityQueryDesc description) => new(this, description);

    public EntityQuery<T> Query<T>() where T : struct, IComponentData
    {
        int key = TypeManager.GetTypeIndex<T>();
        if (_typedQueryCache.TryGetValue(key, out object? cached)) return (EntityQuery<T>)cached;
        var query = new EntityQuery<T>(this);
        _typedQueryCache.Add(key, query);
        return query;
    }

    public EntityQuery<T1, T2> Query<T1, T2>()
        where T1 : struct, IComponentData
        where T2 : struct, IComponentData
    {
        var key = (TypeManager.GetTypeIndex<T1>(), TypeManager.GetTypeIndex<T2>());
        if (_pairQueryCache.TryGetValue(key, out object? cached)) return (EntityQuery<T1, T2>)cached;
        var query = new EntityQuery<T1, T2>(this);
        _pairQueryCache.Add(key, query);
        return query;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void EnsureEntity(Entity entity)
    {
        if (!Exists(entity)) ThrowMissingEntity(entity);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ThrowMissingEntity(Entity entity)
        => throw new InvalidOperationException($"{entity} does not exist in world {_world.Name}.");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowMissingComponent(Entity entity, Type type)
        => throw new InvalidOperationException($"Component {type.Name} is not present on {entity}.");

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_data != null)
        {
            _data->IsAlive = 0;
            _data->StructuralVersion++;
        }

        for (int i = 0; i < _archetypes.Count; i++)
            _archetypes[i].Dispose();
        _archetypes.Clear();
        _archetypesByKey.Clear();
        _sharedStore.Clear();
        _typedQueryCache.Clear();
        _pairQueryCache.Clear();

        _arena.Dispose();

        if (_freeIndices != null)
        {
            NativeMemory.AlignedFree(_freeIndices);
            _freeIndices = null;
        }
        if (_data != null)
        {
            if (_data->Meta != null) NativeMemory.AlignedFree(_data->Meta);
            NativeMemory.AlignedFree(_data);
            _data = null;
        }
    }

    private static class ZeroSizedScratch<T> where T : struct
    {
        public static T Value;
    }
}
