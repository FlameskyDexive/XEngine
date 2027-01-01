using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace XEngine.Ecs;

/// <summary>Marker interface for source-generated entity jobs lowered directly to parallel <see cref="IJobChunk"/> loops.</summary>
public interface IJobEntity { }

/// <summary>Marker interface for source-generated zero-overhead multi-component aspect wrappers.</summary>
public interface IAspect { }

/// <summary>Zero-allocation read-write component reference into a 16 KiB unmanaged chunk slot.</summary>
public readonly unsafe struct RefRW<T> where T : struct, IComponentData
{
    private readonly byte* _ptr;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal RefRW(byte* ptr) => _ptr = ptr;

    public bool IsValid => _ptr != null;

    public ref T ValueRW
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => ref Unsafe.AsRef<T>(_ptr);
    }

    public ref readonly T ValueRO
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => ref Unsafe.AsRef<T>(_ptr);
    }
}

/// <summary>Zero-allocation read-only component reference into a 16 KiB unmanaged chunk slot.</summary>
public readonly unsafe struct RefRO<T> where T : struct, IComponentData
{
    private readonly byte* _ptr;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal RefRO(byte* ptr) => _ptr = ptr;

    public bool IsValid => _ptr != null;

    public ref readonly T ValueRO
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => ref Unsafe.AsRef<T>(_ptr);
    }
}

/// <summary>
/// Modern Unity-DOTS-aligned idiomatic ECS query and lookup facade.
/// Every <c>SystemAPI.Query</c> returns a zero-allocation stack-only <c>ref struct</c> enumerable
/// that walks 16 KiB unmanaged chunks directly using raw pointers with 0 B GC allocation.
/// </summary>
public static unsafe class SystemAPI
{
    public static ComponentLookup<T> GetComponentLookup<T>(ref SystemState state, bool isReadOnly = false)
        where T : struct, IComponentData
        => state.GetComponentLookup<T>(isReadOnly);

    public static BufferLookup<T> GetBufferLookup<T>(ref SystemState state, bool isReadOnly = false)
        where T : struct, IBufferElementData
        => state.GetBufferLookup<T>(isReadOnly);

    public static QueryEnumerableRW<T1> QueryRW<T1>(EntityManager manager)
        where T1 : struct, IComponentData
        => new(manager, manager.Query<T1>().Inner);

    public static QueryEnumerableRO<T1> QueryRO<T1>(EntityManager manager)
        where T1 : struct, IComponentData
        => new(manager, manager.Query<T1>().Inner);

    public static QueryEnumerableRW_RO<T1, T2> QueryRW_RO<T1, T2>(EntityManager manager)
        where T1 : struct, IComponentData
        where T2 : struct, IComponentData
        => new(manager, manager.Query<T1, T2>().Inner);

    public static QueryEnumerableRW_RW<T1, T2> QueryRW_RW<T1, T2>(EntityManager manager)
        where T1 : struct, IComponentData
        where T2 : struct, IComponentData
        => new(manager, manager.Query<T1, T2>().Inner);

    public static QueryEnumerableRO_RO<T1, T2> QueryRO_RO<T1, T2>(EntityManager manager)
        where T1 : struct, IComponentData
        where T2 : struct, IComponentData
        => new(manager, manager.Query<T1, T2>().Inner);

    public readonly ref struct QueryEnumerableRW<T1> where T1 : struct, IComponentData
    {
        private readonly EntityManager _manager;
        private readonly EntityQuery _query;
        internal QueryEnumerableRW(EntityManager manager, EntityQuery query) { _manager = manager; _query = query; }
        public Enumerator GetEnumerator() => new(_manager, _query);

        public ref struct Enumerator
        {
            private readonly List<Archetype> _archs;
            private ComponentTypeHandle<T1> _h1;
            private int _archIdx;
            private int _chunkIdx;
            private byte* _col1;
            private int _stride1;
            private Entity* _entities;
            private int _row;
            private int _count;

            internal Enumerator(EntityManager manager, EntityQuery query)
            {
                _archs = query.GetMatchingArchetypes();
                _h1 = new ComponentTypeHandle<T1>(isReadOnly: false, manager.NextVersion());
                _archIdx = 0;
                _chunkIdx = -1;
                _col1 = null;
                _stride1 = 0;
                _entities = null;
                _row = -1;
                _count = 0;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public bool MoveNext()
            {
                if (++_row < _count) return true;
                return AdvanceChunk();
            }

            private bool AdvanceChunk()
            {
                while (_archIdx < _archs.Count)
                {
                    Archetype arch = _archs[_archIdx];
                    while (++_chunkIdx < arch._chunkCount)
                    {
                        ChunkHeader* h = arch._chunks[_chunkIdx];
                        if (h->Count == 0) continue;
                        int c1 = h->Layout->FindColumnIndex(_h1.TypeIndex);
                        ChunkHeader.GetChangeVersions(h)[c1] = _h1.GlobalSystemVersion;
                        _col1 = ChunkHeader.GetColumnPtr(h, c1);
                        _stride1 = h->Layout->ColumnStorageSizes[c1];
                        _entities = ChunkHeader.GetEntitiesPtr(h);
                        _count = h->Count;
                        _row = 0;
                        return true;
                    }
                    _archIdx++;
                    _chunkIdx = -1;
                }
                return false;
            }

            public readonly (RefRW<T1> Value, Entity Entity) Current
            {
                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                get => (new RefRW<T1>(_col1 + _row * _stride1), _entities[_row]);
            }
        }
    }

    public readonly ref struct QueryEnumerableRO<T1> where T1 : struct, IComponentData
    {
        private readonly EntityManager _manager;
        private readonly EntityQuery _query;
        internal QueryEnumerableRO(EntityManager manager, EntityQuery query) { _manager = manager; _query = query; }
        public Enumerator GetEnumerator() => new(_manager, _query);

        public ref struct Enumerator
        {
            private readonly List<Archetype> _archs;
            private readonly int _t1;
            private int _archIdx;
            private int _chunkIdx;
            private byte* _col1;
            private int _stride1;
            private Entity* _entities;
            private int _row;
            private int _count;

            internal Enumerator(EntityManager manager, EntityQuery query)
            {
                _archs = query.GetMatchingArchetypes();
                _t1 = TypeManager.GetTypeIndex<T1>();
                _archIdx = 0;
                _chunkIdx = -1;
                _col1 = null;
                _stride1 = 0;
                _entities = null;
                _row = -1;
                _count = 0;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public bool MoveNext()
            {
                if (++_row < _count) return true;
                return AdvanceChunk();
            }

            private bool AdvanceChunk()
            {
                while (_archIdx < _archs.Count)
                {
                    Archetype arch = _archs[_archIdx];
                    while (++_chunkIdx < arch._chunkCount)
                    {
                        ChunkHeader* h = arch._chunks[_chunkIdx];
                        if (h->Count == 0) continue;
                        int c1 = h->Layout->FindColumnIndex(_t1);
                        _col1 = ChunkHeader.GetColumnPtr(h, c1);
                        _stride1 = h->Layout->ColumnStorageSizes[c1];
                        _entities = ChunkHeader.GetEntitiesPtr(h);
                        _count = h->Count;
                        _row = 0;
                        return true;
                    }
                    _archIdx++;
                    _chunkIdx = -1;
                }
                return false;
            }

            public readonly (RefRO<T1> Value, Entity Entity) Current
            {
                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                get => (new RefRO<T1>(_col1 + _row * _stride1), _entities[_row]);
            }
        }
    }

    public readonly ref struct QueryEnumerableRW_RO<T1, T2>
        where T1 : struct, IComponentData
        where T2 : struct, IComponentData
    {
        private readonly EntityManager _manager;
        private readonly EntityQuery _query;
        internal QueryEnumerableRW_RO(EntityManager manager, EntityQuery query) { _manager = manager; _query = query; }
        public Enumerator GetEnumerator() => new(_manager, _query);

        public ref struct Enumerator
        {
            private readonly List<Archetype> _archs;
            private readonly int _t1, _t2;
            private readonly uint _ver;
            private int _archIdx, _chunkIdx, _row, _count;
            private byte* _col1, _col2;
            private int _stride1, _stride2;
            private Entity* _entities;

            internal Enumerator(EntityManager manager, EntityQuery query)
            {
                _archs = query.GetMatchingArchetypes();
                _t1 = TypeManager.GetTypeIndex<T1>();
                _t2 = TypeManager.GetTypeIndex<T2>();
                _ver = manager.NextVersion();
                _archIdx = 0; _chunkIdx = -1; _row = -1; _count = 0;
                _col1 = null; _col2 = null; _stride1 = 0; _stride2 = 0; _entities = null;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public bool MoveNext()
            {
                if (++_row < _count) return true;
                return AdvanceChunk();
            }

            private bool AdvanceChunk()
            {
                while (_archIdx < _archs.Count)
                {
                    Archetype arch = _archs[_archIdx];
                    while (++_chunkIdx < arch._chunkCount)
                    {
                        ChunkHeader* h = arch._chunks[_chunkIdx];
                        if (h->Count == 0) continue;
                        int c1 = h->Layout->FindColumnIndex(_t1);
                        int c2 = h->Layout->FindColumnIndex(_t2);
                        ChunkHeader.GetChangeVersions(h)[c1] = _ver;
                        _col1 = ChunkHeader.GetColumnPtr(h, c1);
                        _col2 = ChunkHeader.GetColumnPtr(h, c2);
                        _stride1 = h->Layout->ColumnStorageSizes[c1];
                        _stride2 = h->Layout->ColumnStorageSizes[c2];
                        _entities = ChunkHeader.GetEntitiesPtr(h);
                        _count = h->Count;
                        _row = 0;
                        return true;
                    }
                    _archIdx++;
                    _chunkIdx = -1;
                }
                return false;
            }

            public readonly (RefRW<T1> First, RefRO<T2> Second, Entity Entity) Current
            {
                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                get => (new RefRW<T1>(_col1 + _row * _stride1), new RefRO<T2>(_col2 + _row * _stride2), _entities[_row]);
            }
        }
    }

    public readonly ref struct QueryEnumerableRW_RW<T1, T2>
        where T1 : struct, IComponentData
        where T2 : struct, IComponentData
    {
        private readonly EntityManager _manager;
        private readonly EntityQuery _query;
        internal QueryEnumerableRW_RW(EntityManager manager, EntityQuery query) { _manager = manager; _query = query; }
        public Enumerator GetEnumerator() => new(_manager, _query);

        public ref struct Enumerator
        {
            private readonly List<Archetype> _archs;
            private readonly int _t1, _t2;
            private readonly uint _ver;
            private int _archIdx, _chunkIdx, _row, _count;
            private byte* _col1, _col2;
            private int _stride1, _stride2;
            private Entity* _entities;

            internal Enumerator(EntityManager manager, EntityQuery query)
            {
                _archs = query.GetMatchingArchetypes();
                _t1 = TypeManager.GetTypeIndex<T1>();
                _t2 = TypeManager.GetTypeIndex<T2>();
                _ver = manager.NextVersion();
                _archIdx = 0; _chunkIdx = -1; _row = -1; _count = 0;
                _col1 = null; _col2 = null; _stride1 = 0; _stride2 = 0; _entities = null;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public bool MoveNext()
            {
                if (++_row < _count) return true;
                return AdvanceChunk();
            }

            private bool AdvanceChunk()
            {
                while (_archIdx < _archs.Count)
                {
                    Archetype arch = _archs[_archIdx];
                    while (++_chunkIdx < arch._chunkCount)
                    {
                        ChunkHeader* h = arch._chunks[_chunkIdx];
                        if (h->Count == 0) continue;
                        int c1 = h->Layout->FindColumnIndex(_t1);
                        int c2 = h->Layout->FindColumnIndex(_t2);
                        uint* vers = ChunkHeader.GetChangeVersions(h);
                        vers[c1] = _ver;
                        vers[c2] = _ver;
                        _col1 = ChunkHeader.GetColumnPtr(h, c1);
                        _col2 = ChunkHeader.GetColumnPtr(h, c2);
                        _stride1 = h->Layout->ColumnStorageSizes[c1];
                        _stride2 = h->Layout->ColumnStorageSizes[c2];
                        _entities = ChunkHeader.GetEntitiesPtr(h);
                        _count = h->Count;
                        _row = 0;
                        return true;
                    }
                    _archIdx++;
                    _chunkIdx = -1;
                }
                return false;
            }

            public readonly (RefRW<T1> First, RefRW<T2> Second, Entity Entity) Current
            {
                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                get => (new RefRW<T1>(_col1 + _row * _stride1), new RefRW<T2>(_col2 + _row * _stride2), _entities[_row]);
            }
        }
    }

    public readonly ref struct QueryEnumerableRO_RO<T1, T2>
        where T1 : struct, IComponentData
        where T2 : struct, IComponentData
    {
        private readonly EntityManager _manager;
        private readonly EntityQuery _query;
        internal QueryEnumerableRO_RO(EntityManager manager, EntityQuery query) { _manager = manager; _query = query; }
        public Enumerator GetEnumerator() => new(_manager, _query);

        public ref struct Enumerator
        {
            private readonly List<Archetype> _archs;
            private readonly int _t1, _t2;
            private int _archIdx, _chunkIdx, _row, _count;
            private byte* _col1, _col2;
            private int _stride1, _stride2;
            private Entity* _entities;

            internal Enumerator(EntityManager manager, EntityQuery query)
            {
                _archs = query.GetMatchingArchetypes();
                _t1 = TypeManager.GetTypeIndex<T1>();
                _t2 = TypeManager.GetTypeIndex<T2>();
                _archIdx = 0; _chunkIdx = -1; _row = -1; _count = 0;
                _col1 = null; _col2 = null; _stride1 = 0; _stride2 = 0; _entities = null;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public bool MoveNext()
            {
                if (++_row < _count) return true;
                return AdvanceChunk();
            }

            private bool AdvanceChunk()
            {
                while (_archIdx < _archs.Count)
                {
                    Archetype arch = _archs[_archIdx];
                    while (++_chunkIdx < arch._chunkCount)
                    {
                        ChunkHeader* h = arch._chunks[_chunkIdx];
                        if (h->Count == 0) continue;
                        int c1 = h->Layout->FindColumnIndex(_t1);
                        int c2 = h->Layout->FindColumnIndex(_t2);
                        _col1 = ChunkHeader.GetColumnPtr(h, c1);
                        _col2 = ChunkHeader.GetColumnPtr(h, c2);
                        _stride1 = h->Layout->ColumnStorageSizes[c1];
                        _stride2 = h->Layout->ColumnStorageSizes[c2];
                        _entities = ChunkHeader.GetEntitiesPtr(h);
                        _count = h->Count;
                        _row = 0;
                        return true;
                    }
                    _archIdx++;
                    _chunkIdx = -1;
                }
                return false;
            }

            public readonly (RefRO<T1> First, RefRO<T2> Second, Entity Entity) Current
            {
                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                get => (new RefRO<T1>(_col1 + _row * _stride1), new RefRO<T2>(_col2 + _row * _stride2), _entities[_row]);
            }
        }
    }
}
