using System;
using System.Collections;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using XEngine.Collections;

namespace XEngine.Ecs;

/// <summary>Required, optional, excluded, change-filter, and shared-component criteria for an ECS query.</summary>
public sealed class EntityQueryDesc
{
    internal readonly int[] AllIndices;
    internal readonly int[] AnyIndices;
    internal readonly int[] NoneIndices;
    internal readonly int[] ChangeFilterIndices;

    internal EntityQueryDesc(
        IEnumerable<Type> all,
        IEnumerable<Type> any,
        IEnumerable<Type> none,
        IEnumerable<Type> changeFilter)
    {
        All = Deduplicate(all, out AllIndices);
        Any = Deduplicate(any, out AnyIndices);
        None = Deduplicate(none, out NoneIndices);
        ChangeFilter = Deduplicate(changeFilter, out ChangeFilterIndices);
    }

    public IReadOnlyList<Type> All { get; }
    public IReadOnlyList<Type> Any { get; }
    public IReadOnlyList<Type> None { get; }
    public IReadOnlyList<Type> ChangeFilter { get; }

    private static Type[] Deduplicate(IEnumerable<Type> types, out int[] indices)
    {
        var seen = new HashSet<int>();
        var typeList = new List<Type>();
        var idxList = new List<int>();
        foreach (Type t in types)
        {
            int idx = TypeManager.GetTypeIndex(t);
            if (seen.Add(idx))
            {
                typeList.Add(t);
                idxList.Add(idx);
            }
        }
        indices = idxList.ToArray();
        return typeList.ToArray();
    }
}

public sealed class EntityQueryBuilder
{
    private readonly List<Type> _all = new();
    private readonly List<Type> _any = new();
    private readonly List<Type> _none = new();
    private readonly List<Type> _changeFilter = new();

    public EntityQueryBuilder WithAll<T>() where T : struct, IComponentData { TypeManager.GetTypeIndex<T>(); _all.Add(typeof(T)); return this; }
    public EntityQueryBuilder WithAny<T>() where T : struct, IComponentData { TypeManager.GetTypeIndex<T>(); _any.Add(typeof(T)); return this; }
    public EntityQueryBuilder WithNone<T>() where T : struct, IComponentData { TypeManager.GetTypeIndex<T>(); _none.Add(typeof(T)); return this; }
    public EntityQueryBuilder WithChangeFilter<T>() where T : struct, IComponentData { TypeManager.GetTypeIndex<T>(); _changeFilter.Add(typeof(T)); return this; }

    public EntityQueryDesc Build() => new(_all, _any, _none, _changeFilter);
}

/// <summary>
/// Archetype-cached high-performance ECS query. Matches archetypes incrementally via 512-bit
/// <see cref="ComponentBitset"/> signatures only when new archetypes are created, and iterates
/// 16 KiB unmanaged chunks directly with O(1) chunk-level change filters and bitmask enableable skips.
/// </summary>
public sealed unsafe class EntityQuery
{
    private readonly EntityManager _manager;
    private readonly int[] _all;
    private readonly int[] _any;
    private readonly int[] _none;
    private readonly int[] _changeFilter;

    private readonly ComponentBitset _allMask;
    private readonly ComponentBitset _anyMask;
    private readonly ComponentBitset _strictNoneMask; // Only non-enableable None types reject entire archetypes.

    private readonly int[] _enableableAll;
    private readonly int[] _enableableAny;
    private readonly int[] _enableableNone;
    internal readonly bool HasEnableableFilters;

    private SharedComponentEntry[] _sharedFilters = Array.Empty<SharedComponentEntry>();

    private readonly List<Archetype> _matchingArchetypes = new(8);
    private int _syncedArchetypeCount;

    internal EntityQuery(EntityManager manager, int[] all, int[] any, int[] none, int[] changeFilter)
    {
        _manager = manager ?? throw new ArgumentNullException(nameof(manager));
        _all = all;
        _any = any;
        _none = none;
        _changeFilter = changeFilter;

        var eAll = new List<int>();
        var eAny = new List<int>();
        var eNone = new List<int>();

        for (int i = 0; i < all.Length; i++)
        {
            _allMask.Set(all[i]);
            if (TypeManager.GetTypeInfo(all[i]).IsEnableable) eAll.Add(all[i]);
        }
        for (int i = 0; i < any.Length; i++)
        {
            _anyMask.Set(any[i]);
            if (TypeManager.GetTypeInfo(any[i]).IsEnableable) eAny.Add(any[i]);
        }
        for (int i = 0; i < none.Length; i++)
        {
            if (TypeManager.GetTypeInfo(none[i]).IsEnableable) eNone.Add(none[i]);
            else _strictNoneMask.Set(none[i]);
        }

        _enableableAll = eAll.ToArray();
        _enableableAny = eAny.ToArray();
        _enableableNone = eNone.ToArray();
        HasEnableableFilters = _enableableAll.Length > 0 || _enableableAny.Length > 0 || _enableableNone.Length > 0;
    }

    internal EntityQuery(EntityManager manager, EntityQueryDesc desc)
        : this(manager, desc.AllIndices, desc.AnyIndices, desc.NoneIndices, desc.ChangeFilterIndices)
    {
    }

    public EntityManager EntityManager => _manager;
    public bool HasChangeFilter => _changeFilter.Length > 0;

    /// <summary>Restricts this query to archetypes matching a specific <see cref="ISharedComponentData"/> value.</summary>
    public void SetSharedComponentFilter<T>(T value) where T : struct, ISharedComponentData
    {
        int typeIndex = TypeManager.GetTypeIndex<T>();
        int sharedVal = _manager.InternSharedComponent(value);
        _sharedFilters = [new SharedComponentEntry(typeIndex, sharedVal)];
        _matchingArchetypes.Clear();
        _syncedArchetypeCount = 0;
    }

    public void ResetFilter()
    {
        if (_sharedFilters.Length == 0) return;
        _sharedFilters = Array.Empty<SharedComponentEntry>();
        _matchingArchetypes.Clear();
        _syncedArchetypeCount = 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal List<Archetype> GetMatchingArchetypes()
    {
        IReadOnlyList<Archetype> allArchs = _manager.Archetypes;
        if (_syncedArchetypeCount < allArchs.Count)
            SyncMatchingArchetypes(allArchs);
        return _matchingArchetypes;
    }

    /// <summary>Zero-allocation span over all archetypes currently matched by this query.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ReadOnlySpan<Archetype> GetMatchingArchetypesSpan()
        => CollectionsMarshal.AsSpan(GetMatchingArchetypes());

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void SyncMatchingArchetypes(IReadOnlyList<Archetype> allArchs)
    {
        for (int i = _syncedArchetypeCount; i < allArchs.Count; i++)
        {
            Archetype arch = allArchs[i];
            if (MatchesArchetype(arch))
                _matchingArchetypes.Add(arch);
        }
        _syncedArchetypeCount = allArchs.Count;
    }

    private bool MatchesArchetype(Archetype arch)
    {
        ArchetypeLayout* layout = arch.Layout;
        if (_all.Length > 0 && !layout->Bitset.ContainsAll(in _allMask)) return false;
        if (_any.Length > 0 && !layout->Bitset.ContainsAny(in _anyMask)) return false;
        if (_none.Length > 0 && !layout->Bitset.ContainsNone(in _strictNoneMask)) return false;

        // Verify shared component value filters if active.
        for (int i = 0; i < _sharedFilters.Length; i++)
        {
            if (!arch.HasComponent(_sharedFilters[i].TypeIndex) ||
                arch.GetSharedValueIndex(_sharedFilters[i].TypeIndex) != _sharedFilters[i].SharedValueIndex)
                return false;
        }
        return true;
    }

    /// <summary>Returns true if this chunk has any component in the change filter modified after <paramref name="version"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool ChunkMatchesChangeFilter(Chunk chunk, uint version)
    {
        if (_changeFilter.Length == 0) return true;
        for (int i = 0; i < _changeFilter.Length; i++)
            if (chunk.DidChange(_changeFilter[i], version)) return true;
        return false;
    }

    /// <summary>Checks whether entity row <paramref name="row"/> inside a matched chunk satisfies enableable filters.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool RowMatchesEnableables(Chunk chunk, int row)
    {
        for (int i = 0; i < _enableableAll.Length; i++)
            if (!chunk.IsComponentEnabledByTypeIndex(_enableableAll[i], row)) return false;

        for (int i = 0; i < _enableableNone.Length; i++)
            if (chunk.IsComponentEnabledByTypeIndex(_enableableNone[i], row)) return false;

        if (_enableableAny.Length > 0)
        {
            // If archetype has a non-enableable Any component, row already passes Any.
            ArchetypeLayout* layout = chunk.Header->Layout;
            bool satisfied = false;
            for (int i = 0; i < _any.Length; i++)
            {
                int t = _any[i];
                if (!layout->Bitset.Contains(t)) continue;
                if (!TypeManager.GetTypeInfo(t).IsEnableable || chunk.IsComponentEnabledByTypeIndex(t, row))
                {
                    satisfied = true;
                    break;
                }
            }
            if (!satisfied) return false;
        }
        return true;
    }

    public int CalculateChunkCount()
    {
        List<Archetype> archs = GetMatchingArchetypes();
        int total = 0;
        for (int a = 0; a < archs.Count; a++)
        {
            Archetype arch = archs[a];
            for (int c = 0; c < arch._chunkCount; c++)
                if (arch._chunks[c]->Count > 0) total++;
        }
        return total;
    }

    /// <summary>O(matching archetypes) entity count when no enableable filters are active.</summary>
    public int CalculateEntityCount()
    {
        List<Archetype> archs = GetMatchingArchetypes();
        if (!HasEnableableFilters)
        {
            int sum = 0;
            for (int i = 0; i < archs.Count; i++) sum += archs[i].EntityCount;
            return sum;
        }

        int count = 0;
        for (int a = 0; a < archs.Count; a++)
        {
            Archetype arch = archs[a];
            if (arch.EntityCount == 0) continue;
            bool archHasEnableable = arch.Layout->EnableableColumnCount > 0;
            if (!archHasEnableable)
            {
                count += arch.EntityCount;
                continue;
            }
            for (int c = 0; c < arch._chunkCount; c++)
            {
                Chunk chunk = new(arch._chunks[c]);
                int n = chunk.Count;
                for (int r = 0; r < n; r++)
                    if (RowMatchesEnableables(chunk, r)) count++;
            }
        }
        return count;
    }

    public int CalculateEntityCount(uint sinceVersion, ReadOnlySpan<int> overrideChangeTypes = default)
    {
        ReadOnlySpan<int> filter = overrideChangeTypes.IsEmpty ? _changeFilter : overrideChangeTypes;
        List<Archetype> archs = GetMatchingArchetypes();
        int count = 0;
        for (int a = 0; a < archs.Count; a++)
        {
            Archetype arch = archs[a];
            if (arch.EntityCount == 0) continue;
            bool checkEnable = HasEnableableFilters && arch.Layout->EnableableColumnCount > 0;
            for (int c = 0; c < arch._chunkCount; c++)
            {
                Chunk chunk = new(arch._chunks[c]);
                if (chunk.Count == 0) continue;
                if (!MatchesAnyChange(chunk, filter, sinceVersion)) continue;
                if (!checkEnable)
                {
                    count += chunk.Count;
                }
                else
                {
                    int n = chunk.Count;
                    for (int r = 0; r < n; r++)
                        if (RowMatchesEnableables(chunk, r)) count++;
                }
            }
        }
        return count;
    }

    /// <summary>Collects all non-empty matching chunks into an unmanaged <see cref="NativeArray{Chunk}"/> (0 GC alloc).</summary>
    public NativeArray<Chunk> ToArchetypeChunkArray(Allocator allocator = Allocator.Temp)
    {
        int count = CalculateChunkCount();
        var result = new NativeArray<Chunk>(count, allocator, NativeArrayOptions.UninitializedMemory);
        if (count == 0) return result;
        Span<Chunk> dst = result.AsSpan();
        int cursor = 0;
        List<Archetype> archs = GetMatchingArchetypes();
        for (int a = 0; a < archs.Count; a++)
        {
            Archetype arch = archs[a];
            for (int c = 0; c < arch._chunkCount; c++)
            {
                ChunkHeader* h = arch._chunks[c];
                if (h->Count > 0) dst[cursor++] = new Chunk(h);
            }
        }
        return result;
    }

    public int CopyEntitiesTo(Span<Entity> destination)
    {
        List<Archetype> archs = GetMatchingArchetypes();
        int written = 0;
        for (int a = 0; a < archs.Count; a++)
        {
            Archetype arch = archs[a];
            if (arch.EntityCount == 0) continue;
            bool checkEnable = HasEnableableFilters && arch.Layout->EnableableColumnCount > 0;
            for (int c = 0; c < arch._chunkCount; c++)
            {
                Chunk chunk = new(arch._chunks[c]);
                int n = chunk.Count;
                if (n == 0) continue;
                ReadOnlySpan<Entity> entities = chunk.Entities;
                if (!checkEnable)
                {
                    if (written + n > destination.Length)
                        throw new ArgumentException("Destination is too small.", nameof(destination));
                    entities.CopyTo(destination.Slice(written));
                    written += n;
                }
                else
                {
                    for (int r = 0; r < n; r++)
                    {
                        if (!RowMatchesEnableables(chunk, r)) continue;
                        if (written == destination.Length)
                            throw new ArgumentException("Destination is too small.", nameof(destination));
                        destination[written++] = entities[r];
                    }
                }
            }
        }
        return written;
    }

    public Entity[] ToEntityArray()
    {
        int count = CalculateEntityCount();
        if (count == 0) return Array.Empty<Entity>();
        var result = new Entity[count];
        CopyEntitiesTo(result);
        return result;
    }

    public Entity[] ToEntityArray(uint sinceVersion, ReadOnlySpan<int> overrideChangeTypes = default)
    {
        ReadOnlySpan<int> filter = overrideChangeTypes.IsEmpty ? _changeFilter : overrideChangeTypes;
        int count = CalculateEntityCount(sinceVersion, filter);
        if (count == 0) return Array.Empty<Entity>();
        var result = new Entity[count];
        int written = 0;
        List<Archetype> archs = GetMatchingArchetypes();
        for (int a = 0; a < archs.Count; a++)
        {
            Archetype arch = archs[a];
            if (arch.EntityCount == 0) continue;
            bool checkEnable = HasEnableableFilters && arch.Layout->EnableableColumnCount > 0;
            for (int c = 0; c < arch._chunkCount; c++)
            {
                Chunk chunk = new(arch._chunks[c]);
                if (chunk.Count == 0 || !MatchesAnyChange(chunk, filter, sinceVersion)) continue;
                ReadOnlySpan<Entity> entities = chunk.Entities;
                if (!checkEnable)
                {
                    entities.CopyTo(result.AsSpan(written));
                    written += entities.Length;
                }
                else
                {
                    for (int r = 0; r < entities.Length; r++)
                        if (RowMatchesEnableables(chunk, r)) result[written++] = entities[r];
                }
            }
        }
        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool MatchesAnyChange(Chunk chunk, ReadOnlySpan<int> filter, uint sinceVersion)
    {
        if (filter.IsEmpty) return true;
        for (int i = 0; i < filter.Length; i++)
            if (chunk.DidChange(filter[i], sinceVersion)) return true;
        return false;
    }

    public ChunkEnumerable Chunks => new(this);

    public readonly struct ChunkEnumerable
    {
        private readonly EntityQuery _query;
        internal ChunkEnumerable(EntityQuery query) => _query = query;
        public ChunkEnumerator GetEnumerator() => new(_query.GetMatchingArchetypes());
    }

    public struct ChunkEnumerator
    {
        private readonly List<Archetype> _archetypes;
        private int _archIndex;
        private int _chunkIndex;
        private Chunk _current;

        internal ChunkEnumerator(List<Archetype> archetypes)
        {
            _archetypes = archetypes;
            _archIndex = 0;
            _chunkIndex = -1;
            _current = default;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool MoveNext()
        {
            while (_archIndex < _archetypes.Count)
            {
                Archetype arch = _archetypes[_archIndex];
                while (++_chunkIndex < arch._chunkCount)
                {
                    ChunkHeader* h = arch._chunks[_chunkIndex];
                    if (h->Count > 0)
                    {
                        _current = new Chunk(h);
                        return true;
                    }
                }
                _archIndex++;
                _chunkIndex = -1;
            }
            return false;
        }

        public readonly Chunk Current => _current;
    }
}

/// <summary>Dynamic query wrapper backed by Archetype-cached <see cref="EntityQuery"/>.</summary>
public sealed class DynamicEntityQuery : IEnumerable<Entity>
{
    private readonly EntityManager _manager;
    private readonly EntityQueryDesc _description;
    private readonly EntityQuery _inner;

    internal DynamicEntityQuery(EntityManager manager, EntityQueryDesc description)
    {
        _manager = manager;
        _description = description ?? throw new ArgumentNullException(nameof(description));
        _inner = new EntityQuery(manager, description);
    }

    public EntityQuery Inner => _inner;
    public int CalculateEntityCount() => _inner.CalculateEntityCount();
    public int CalculateEntityCount(uint version)
    {
        if (!_inner.HasChangeFilter)
            throw new InvalidOperationException("The query has no change-filter components.");
        return _inner.CalculateEntityCount(version);
    }
    public Entity[] ToEntityArray() => _inner.ToEntityArray();
    public Entity[] ToEntityArray(uint version)
    {
        if (!_inner.HasChangeFilter)
            throw new InvalidOperationException("The query has no change-filter components.");
        return _inner.ToEntityArray(version);
    }

    public bool Matches(Entity entity)
    {
        if (!_manager.Exists(entity)) return false;
        for (int i = 0; i < _description.AllIndices.Length; i++)
            if (!_manager.IsComponentEnabledByTypeIndex(entity, _description.AllIndices[i])) return false;
        if (_description.AnyIndices.Length > 0)
        {
            bool any = false;
            for (int i = 0; i < _description.AnyIndices.Length; i++)
                if (_manager.IsComponentEnabledByTypeIndex(entity, _description.AnyIndices[i])) { any = true; break; }
            if (!any) return false;
        }
        for (int i = 0; i < _description.NoneIndices.Length; i++)
            if (_manager.IsComponentEnabledByTypeIndex(entity, _description.NoneIndices[i])) return false;
        return true;
    }

    public bool Matches(Entity entity, uint version)
    {
        if (!Matches(entity)) return false;
        if (_description.ChangeFilterIndices.Length == 0) return true;
        for (int i = 0; i < _description.ChangeFilterIndices.Length; i++)
            if (ChangeVersionUtility.DidChange(_manager.GetComponentChangeVersionByTypeIndex(entity, _description.ChangeFilterIndices[i]), version))
                return true;
        return false;
    }

    public IEnumerable<Entity> ChangedSince(uint version)
    {
        if (!_inner.HasChangeFilter)
            throw new InvalidOperationException("The query has no change-filter components.");
        return _inner.ToEntityArray(version);
    }

    public void ForEach(Action<Entity> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        foreach (Chunk chunk in _inner.Chunks)
        {
            ReadOnlySpan<Entity> entities = chunk.Entities;
            if (!_inner.HasEnableableFilters)
            {
                for (int i = 0; i < entities.Length; i++) action(entities[i]);
            }
            else
            {
                for (int i = 0; i < entities.Length; i++)
                    if (_inner.RowMatchesEnableables(chunk, i)) action(entities[i]);
            }
        }
    }

    public IEnumerator<Entity> GetEnumerator() => ((IEnumerable<Entity>)_inner.ToEntityArray()).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>Zero-allocation ref callback for in-place chunk component mutation.</summary>
public delegate void ComponentRefAction<T1>(Entity entity, ref T1 c1) where T1 : struct, IComponentData;
public delegate void ComponentRefAction<T1, T2>(Entity entity, ref T1 c1, ref T2 c2)
    where T1 : struct, IComponentData
    where T2 : struct, IComponentData;

/// <summary>Cached single-component query backed directly by 16 KiB unmanaged chunks.</summary>
public sealed unsafe class EntityQuery<T> : IEnumerable<Entity> where T : struct, IComponentData
{
    private readonly EntityManager _manager;
    private readonly EntityQuery _inner;
    private readonly int _typeIndex;
    private readonly bool _isEnableable;

    internal EntityQuery(EntityManager manager)
    {
        _manager = manager;
        _typeIndex = TypeManager.GetTypeIndex<T>();
        _isEnableable = TypeManager.GetTypeInfo(_typeIndex).IsEnableable;
        _inner = new EntityQuery(manager, new[] { _typeIndex }, Array.Empty<int>(), Array.Empty<int>(), new[] { _typeIndex });
    }

    public EntityQuery Inner => _inner;
    public EntityQuery.ChunkEnumerable Chunks => _inner.Chunks;
    public int CalculateEntityCount() => _inner.CalculateEntityCount();
    public int CalculateEntityCount(uint version) => _inner.CalculateEntityCount(version);
    public Entity[] ToEntityArray() => _inner.ToEntityArray();
    public Entity[] ToEntityArray(uint version) => _inner.ToEntityArray(version);
    public int CopyTo(Span<Entity> destination) => _inner.CopyEntitiesTo(destination);
    public IEnumerable<Entity> ChangedSince(uint version) => _inner.ToEntityArray(version);

    public void ForEach(Action<Entity, T> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var handle = _manager.GetComponentTypeHandle<T>(isReadOnly: true);
        foreach (Chunk chunk in _inner.Chunks)
        {
            ReadOnlySpan<Entity> entities = chunk.Entities;
            Span<T> values = chunk.GetComponentData(ref handle);
            if (!_isEnableable)
            {
                for (int i = 0; i < entities.Length; i++)
                    action(entities[i], values.IsEmpty ? default : values[i]);
            }
            else
            {
                for (int i = 0; i < entities.Length; i++)
                    if (chunk.IsComponentEnabled(ref handle, i))
                        action(entities[i], values.IsEmpty ? default : values[i]);
            }
        }
    }

    /// <summary>Mutates component column directly in-place inside 16 KiB chunks with 0 B allocation.</summary>
    public void ForEachRef(ComponentRefAction<T> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        uint ver = _manager.NextVersion();
        var handle = new ComponentTypeHandle<T>(isReadOnly: false, ver);
        foreach (Chunk chunk in _inner.Chunks)
        {
            ReadOnlySpan<Entity> entities = chunk.Entities;
            Span<T> values = chunk.GetComponentData(ref handle);
            if (values.IsEmpty) continue;
            if (!_isEnableable)
            {
                for (int i = 0; i < entities.Length; i++)
                    action(entities[i], ref values[i]);
            }
            else
            {
                for (int i = 0; i < entities.Length; i++)
                    if (chunk.IsComponentEnabled(ref handle, i))
                        action(entities[i], ref values[i]);
            }
        }
    }

    public IEnumerator<Entity> GetEnumerator() => ((IEnumerable<Entity>)_inner.ToEntityArray()).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>Cached two-component intersection query backed directly by 16 KiB unmanaged chunks.</summary>
public sealed unsafe class EntityQuery<T1, T2> : IEnumerable<Entity>
    where T1 : struct, IComponentData
    where T2 : struct, IComponentData
{
    private readonly EntityManager _manager;
    private readonly EntityQuery _inner;
    private readonly int _t1;
    private readonly int _t2;
    private readonly bool _hasEnableable;

    internal EntityQuery(EntityManager manager)
    {
        _manager = manager;
        _t1 = TypeManager.GetTypeIndex<T1>();
        _t2 = TypeManager.GetTypeIndex<T2>();
        _hasEnableable = TypeManager.GetTypeInfo(_t1).IsEnableable || TypeManager.GetTypeInfo(_t2).IsEnableable;
        int[] both = _t1 == _t2 ? new[] { _t1 } : new[] { _t1, _t2 };
        _inner = new EntityQuery(manager, both, Array.Empty<int>(), Array.Empty<int>(), both);
    }

    public EntityQuery Inner => _inner;
    public EntityQuery.ChunkEnumerable Chunks => _inner.Chunks;
    public int CalculateEntityCount() => _inner.CalculateEntityCount();
    public int CalculateEntityCount(uint version) => _inner.CalculateEntityCount(version);
    public Entity[] ToEntityArray() => _inner.ToEntityArray();
    public Entity[] ToEntityArray(uint version) => _inner.ToEntityArray(version);
    public int CopyTo(Span<Entity> destination) => _inner.CopyEntitiesTo(destination);
    public IEnumerable<Entity> ChangedSince(uint version) => _inner.ToEntityArray(version);

    public void ForEach(Action<Entity, T1, T2> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var h1 = _manager.GetComponentTypeHandle<T1>(isReadOnly: true);
        var h2 = _manager.GetComponentTypeHandle<T2>(isReadOnly: true);
        foreach (Chunk chunk in _inner.Chunks)
        {
            ReadOnlySpan<Entity> entities = chunk.Entities;
            Span<T1> c1 = chunk.GetComponentData(ref h1);
            Span<T2> c2 = chunk.GetComponentData(ref h2);
            if (!_hasEnableable)
            {
                for (int i = 0; i < entities.Length; i++)
                    action(entities[i], c1.IsEmpty ? default : c1[i], c2.IsEmpty ? default : c2[i]);
            }
            else
            {
                for (int i = 0; i < entities.Length; i++)
                    if (chunk.IsComponentEnabled(ref h1, i) && chunk.IsComponentEnabled(ref h2, i))
                        action(entities[i], c1.IsEmpty ? default : c1[i], c2.IsEmpty ? default : c2[i]);
            }
        }
    }

    /// <summary>Mutates both component columns directly in-place inside 16 KiB chunks with 0 B allocation.</summary>
    public void ForEachRef(ComponentRefAction<T1, T2> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        uint ver = _manager.NextVersion();
        var h1 = new ComponentTypeHandle<T1>(isReadOnly: false, ver);
        var h2 = new ComponentTypeHandle<T2>(isReadOnly: false, ver);
        foreach (Chunk chunk in _inner.Chunks)
        {
            ReadOnlySpan<Entity> entities = chunk.Entities;
            Span<T1> c1 = chunk.GetComponentData(ref h1);
            Span<T2> c2 = chunk.GetComponentData(ref h2);
            if (c1.IsEmpty || c2.IsEmpty) continue;
            if (!_hasEnableable)
            {
                for (int i = 0; i < entities.Length; i++)
                    action(entities[i], ref c1[i], ref c2[i]);
            }
            else
            {
                for (int i = 0; i < entities.Length; i++)
                    if (chunk.IsComponentEnabled(ref h1, i) && chunk.IsComponentEnabled(ref h2, i))
                        action(entities[i], ref c1[i], ref c2[i]);
            }
        }
    }

    public IEnumerator<Entity> GetEnumerator() => ((IEnumerable<Entity>)_inner.ToEntityArray()).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
