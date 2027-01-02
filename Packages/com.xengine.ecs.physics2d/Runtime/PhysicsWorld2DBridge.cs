using System;
using System.Collections.Generic;
using XEngine.Ecs;
using XEngine.Vector;

namespace XEngine.Ecs.Physics2D;

public struct PhysicsBody2D : IComponentData
{
    public Float2 Position;
    public Float2 LinearVelocity;
    public float Rotation;
    public float AngularVelocity;
    public float Mass;
    public bool IsStatic;
}

public enum PhysicsShapeType2D : byte
{
    Circle,
    Box,
    Capsule,
    Polygon,
    Edge,
}

public struct PhysicsCollider2D : IComponentData
{
    public PhysicsShapeType2D Shape;
    public Float2 Size;
    public float Radius;
    public float Height;
    public int GeometryId;
    public bool IsTrigger;
}

public struct PhysicsMaterial2D : IComponentData
{
    public float Friction;
    public float Restitution;
    public float RollingResistance;
}

public struct PhysicsLayerFilter2D : IComponentData
{
    public ushort BelongsTo;
    public ushort CollidesWith;
    public short GroupIndex;
}

public readonly record struct PhysicsPose2D(Float2 Position, Float2 LinearVelocity, float Rotation, float AngularVelocity = 0f);
public readonly record struct PhysicsContactEvent2D(Entity EntityA, Entity EntityB, Float2 Position, Float2 Normal, float Impulse, bool IsTrigger);
public readonly record struct PhysicsBackendContactEvent2D(int BackendIdA, int BackendIdB, Float2 Position, Float2 Normal, float Impulse, bool IsTrigger);

public struct PhysicsContactEventElement2D : IBufferElementData
{
    public Entity OtherEntity;
    public Float2 Position;
    public Float2 Normal;
    public float Impulse;
}

public struct PhysicsTriggerEventElement2D : IBufferElementData
{
    public Entity OtherEntity;
    public Float2 Position;
    public Float2 Normal;
    public PhysicsTriggerEventPhase2D Phase;
}

public readonly record struct PhysicsRay2D(Float2 Origin, Float2 Direction, float MaxDistance);
public readonly record struct PhysicsRaycastHit2D(Entity Entity, Float2 Point, Float2 Normal, float Distance);
public readonly record struct PhysicsRaycastHit2DBackend(int BackendId, Float2 Point, Float2 Normal, float Distance);
public readonly record struct PhysicsBoxQuery2D(Float2 Center, Float2 HalfExtents, float Rotation);
public enum PhysicsTriggerEventPhase2D : byte { Begin, Stay, End }

public interface IEcsPhysics2DBackend
{
    int CreateBody(in PhysicsBody2D body);
    void DestroyBody(int backendId);
    void WriteBody(int backendId, in PhysicsBody2D body);
    void Step(float fixedDeltaTime);
    bool TryReadBody(int backendId, out PhysicsPose2D pose);
}

public interface IEcsPhysics2DBatchBackend
{
    void WriteBodies(ReadOnlySpan<int> backendIds, ReadOnlySpan<PhysicsBody2D> bodies);
}

public interface IEcsPhysics2DBatchReadBackend
{
    void ReadBodies(ReadOnlySpan<int> backendIds, Span<PhysicsPose2D> poses);
}

public interface IEcsPhysics2DMetadataBackend
{
    void SetCollider(int backendId, in PhysicsCollider2D collider);
    void SetMaterial(int backendId, in PhysicsMaterial2D material);
    void SetLayerFilter(int backendId, in PhysicsLayerFilter2D filter);
}

public interface IEcsPhysics2DEventBackend
{
    int BackendEventCount { get; }
    void CopyBackendEvents(Span<PhysicsBackendContactEvent2D> destination);
}

public interface IEcsPhysics2DQueryBackend
{
    int Raycast(in PhysicsRay2D ray, Span<PhysicsRaycastHit2DBackend> hits);
    int OverlapCircle(Float2 center, float radius, Span<int> backendIds);
}

/// <summary>
/// Optional shape-query extension. It keeps box and point queries out of the base
/// contract so existing backends can adopt them incrementally without a breaking change.
/// </summary>
public interface IEcsPhysics2DShapeQueryBackend
{
    int OverlapBox(in PhysicsBoxQuery2D box, Span<int> backendIds);
    bool OverlapPoint(Float2 point, out int backendId);
}

/// <summary>
/// Chunk-direct incremental synchronization adapter for 2D physics backends (e.g. Box2D.NET).
/// Uses chunk-level <see cref="ChangeVersionUtility"/> filtering, skips untouched static bodies on upload
/// and readback, avoids per-frame structural scans when unchanged, and allocates 0 B in steady state.
/// </summary>
public sealed class PhysicsWorld2DBridge : IDisposable
{
    private readonly EntityManager _entityManager;
    private readonly IEcsPhysics2DBackend _backend;
    private readonly Dictionary<Entity, int> _backendIds = new();
    private readonly Dictionary<int, Entity> _entitiesByBackendId = new();
    private readonly Dictionary<Entity, bool> _isStaticByEntity = new();
    private readonly List<Entity> _dynamicEntities = new();
    private readonly List<int> _dynamicBackendIds = new();
    private readonly HashSet<Entity> _liveEntities = new();
    private readonly List<KeyValuePair<Entity, int>> _staleMappings = new();

    private readonly EntityQuery<PhysicsBody2D> _bodyQuery;
    private readonly EntityQuery<PhysicsCollider2D> _colliderQuery;
    private readonly EntityQuery<PhysicsMaterial2D> _materialQuery;
    private readonly EntityQuery<PhysicsLayerFilter2D> _layerFilterQuery;
    private readonly EntityQuery<PhysicsContactEventElement2D> _contactBufferQuery;
    private readonly EntityQuery<PhysicsTriggerEventElement2D> _triggerBufferQuery;

    private uint _lastSyncSystemVersion;
    private uint _lastStructuralVersion;
    private bool _hasCompletedInitialSync;
    private bool _hadContactBuffersPopulated;
    private bool _hadTriggerBuffersPopulated;

    private PhysicsBackendContactEvent2D[] _backendEvents = Array.Empty<PhysicsBackendContactEvent2D>();
    private PhysicsContactEvent2D[] _events = Array.Empty<PhysicsContactEvent2D>();
    private PhysicsRaycastHit2DBackend[] _queryHits = Array.Empty<PhysicsRaycastHit2DBackend>();
    private int[] _queryBackendIds = Array.Empty<int>();
    private Entity[] _contactBufferEntities = Array.Empty<Entity>();
    private Entity[] _triggerBufferEntities = Array.Empty<Entity>();
    private int[] _syncBackendIds = Array.Empty<int>();
    private PhysicsBody2D[] _syncBodies = Array.Empty<PhysicsBody2D>();
    private int _syncCount;
    private Entity[] _readEntities = Array.Empty<Entity>();
    private int[] _readBackendIds = Array.Empty<int>();
    private PhysicsPose2D[] _readPoses = Array.Empty<PhysicsPose2D>();
    private HashSet<(Entity A, Entity B)> _previousTriggerPairs = new();
    private HashSet<(Entity A, Entity B)> _currentTriggerPairs = new();
    private int _eventCount;
    private bool _disposed;

    public PhysicsWorld2DBridge(EntityManager entityManager, IEcsPhysics2DBackend backend)
    {
        _entityManager = entityManager ?? throw new ArgumentNullException(nameof(entityManager));
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _bodyQuery = entityManager.Query<PhysicsBody2D>();
        _colliderQuery = entityManager.Query<PhysicsCollider2D>();
        _materialQuery = entityManager.Query<PhysicsMaterial2D>();
        _layerFilterQuery = entityManager.Query<PhysicsLayerFilter2D>();
        _contactBufferQuery = entityManager.Query<PhysicsContactEventElement2D>();
        _triggerBufferQuery = entityManager.Query<PhysicsTriggerEventElement2D>();
    }

    public int BodyCount => _backendIds.Count;
    public int DynamicBodyCount => _dynamicEntities.Count;
    public ReadOnlyMemory<PhysicsContactEvent2D> Events => _events.AsMemory(0, _eventCount);

    public void Step(float fixedDeltaTime)
    {
        ThrowIfDisposed();
        SyncToBackend();
        _backend.Step(fixedDeltaTime);
        CollectEvents();
        PublishEvents();
        SyncFromBackend();
        _lastSyncSystemVersion = _entityManager.GlobalSystemVersion;
        _lastStructuralVersion = _entityManager.StructuralVersion;
        _hasCompletedInitialSync = true;
    }

    public void SyncToBackend()
    {
        ThrowIfDisposed();
        bool structuralChanged = !_hasCompletedInitialSync || _entityManager.StructuralVersion != _lastStructuralVersion;
        uint lastVersion = _lastSyncSystemVersion;

        _syncCount = 0;
        if (structuralChanged) _liveEntities.Clear();

        var bodyHandle = _entityManager.GetComponentTypeHandle<PhysicsBody2D>(isReadOnly: true);
        foreach (Chunk chunk in _bodyQuery.Chunks)
        {
            bool bodyDirty = !_hasCompletedInitialSync || chunk.DidChange(ref bodyHandle, lastVersion);
            if (!structuralChanged && !bodyDirty)
                continue;

            ReadOnlySpan<Entity> entities = chunk.Entities;
            Span<PhysicsBody2D> bodies = chunk.GetComponentData(ref bodyHandle);
            for (int i = 0; i < entities.Length; i++)
            {
                Entity entity = entities[i];
                if (structuralChanged) _liveEntities.Add(entity);

                ref readonly PhysicsBody2D body = ref bodies[i];
                bool newlyCreated = false;
                if (!_backendIds.TryGetValue(entity, out int id))
                {
                    id = _backend.CreateBody(in body);
                    _backendIds.Add(entity, id);
                    _entitiesByBackendId[id] = entity;
                    _isStaticByEntity[entity] = body.IsStatic;
                    if (!body.IsStatic)
                    {
                        _dynamicEntities.Add(entity);
                        _dynamicBackendIds.Add(id);
                    }
                    newlyCreated = true;
                }

                if (bodyDirty && (!newlyCreated || !body.IsStatic))
                {
                    EnsureSyncCapacity(_syncCount + 1);
                    _syncBackendIds[_syncCount] = id;
                    _syncBodies[_syncCount] = body;
                    _syncCount++;
                }
            }
        }

        if (_syncCount > 0)
        {
            if (_backend is IEcsPhysics2DBatchBackend batch)
                batch.WriteBodies(_syncBackendIds.AsSpan(0, _syncCount), _syncBodies.AsSpan(0, _syncCount));
            else
                for (int i = 0; i < _syncCount; i++) _backend.WriteBody(_syncBackendIds[i], _syncBodies[i]);
        }

        if (_backend is IEcsPhysics2DMetadataBackend metadata)
        {
            SyncMetadataChunks(metadata, lastVersion);
        }

        if (structuralChanged)
        {
            _staleMappings.Clear();
            foreach (var pair in _backendIds)
                if (!_liveEntities.Contains(pair.Key)) _staleMappings.Add(pair);

            if (_staleMappings.Count > 0)
            {
                for (int i = 0; i < _staleMappings.Count; i++)
                {
                    var pair = _staleMappings[i];
                    _backend.DestroyBody(pair.Value);
                    _backendIds.Remove(pair.Key);
                    _entitiesByBackendId.Remove(pair.Value);
                    _isStaticByEntity.Remove(pair.Key);
                }
                RebuildDynamicList();
            }
        }
    }

    private void SyncMetadataChunks(IEcsPhysics2DMetadataBackend metadata, uint lastVersion)
    {
        var colliderHandle = _entityManager.GetComponentTypeHandle<PhysicsCollider2D>(isReadOnly: true);
        foreach (Chunk chunk in _colliderQuery.Chunks)
        {
            if (_hasCompletedInitialSync && !chunk.DidChange(ref colliderHandle, lastVersion)) continue;
            ReadOnlySpan<Entity> entities = chunk.Entities;
            Span<PhysicsCollider2D> colliders = chunk.GetComponentData(ref colliderHandle);
            for (int i = 0; i < entities.Length; i++)
                if (_backendIds.TryGetValue(entities[i], out int id))
                    metadata.SetCollider(id, in colliders[i]);
        }

        var materialHandle = _entityManager.GetComponentTypeHandle<PhysicsMaterial2D>(isReadOnly: true);
        foreach (Chunk chunk in _materialQuery.Chunks)
        {
            if (_hasCompletedInitialSync && !chunk.DidChange(ref materialHandle, lastVersion)) continue;
            ReadOnlySpan<Entity> entities = chunk.Entities;
            Span<PhysicsMaterial2D> materials = chunk.GetComponentData(ref materialHandle);
            for (int i = 0; i < entities.Length; i++)
                if (_backendIds.TryGetValue(entities[i], out int id))
                    metadata.SetMaterial(id, in materials[i]);
        }

        var filterHandle = _entityManager.GetComponentTypeHandle<PhysicsLayerFilter2D>(isReadOnly: true);
        foreach (Chunk chunk in _layerFilterQuery.Chunks)
        {
            if (_hasCompletedInitialSync && !chunk.DidChange(ref filterHandle, lastVersion)) continue;
            ReadOnlySpan<Entity> entities = chunk.Entities;
            Span<PhysicsLayerFilter2D> filters = chunk.GetComponentData(ref filterHandle);
            for (int i = 0; i < entities.Length; i++)
                if (_backendIds.TryGetValue(entities[i], out int id))
                    metadata.SetLayerFilter(id, in filters[i]);
        }
    }

    private void RebuildDynamicList()
    {
        _dynamicEntities.Clear();
        _dynamicBackendIds.Clear();
        foreach (var pair in _backendIds)
        {
            if (_isStaticByEntity.TryGetValue(pair.Key, out bool isStatic) && isStatic) continue;
            _dynamicEntities.Add(pair.Key);
            _dynamicBackendIds.Add(pair.Value);
        }
    }

    public void SyncFromBackend()
    {
        ThrowIfDisposed();
        int dynCount = _dynamicEntities.Count;
        if (dynCount == 0) return;

        if (_backend is IEcsPhysics2DBatchReadBackend batch)
        {
            EnsureReadCapacity(dynCount);
            for (int i = 0; i < dynCount; i++)
            {
                _readEntities[i] = _dynamicEntities[i];
                _readBackendIds[i] = _dynamicBackendIds[i];
            }
            batch.ReadBodies(_readBackendIds.AsSpan(0, dynCount), _readPoses.AsSpan(0, dynCount));
            for (int i = 0; i < dynCount; i++)
            {
                Entity entity = _readEntities[i];
                if (!_entityManager.Exists(entity)) continue;
                ref readonly PhysicsPose2D pose = ref _readPoses[i];
                ref PhysicsBody2D body = ref _entityManager.GetComponent<PhysicsBody2D>(entity);
                body.Position = pose.Position;
                body.LinearVelocity = pose.LinearVelocity;
                body.Rotation = pose.Rotation;
                body.AngularVelocity = pose.AngularVelocity;
            }
            return;
        }

        for (int i = 0; i < dynCount; i++)
        {
            Entity entity = _dynamicEntities[i];
            if (_entityManager.Exists(entity) && _backend.TryReadBody(_dynamicBackendIds[i], out PhysicsPose2D pose))
            {
                ref PhysicsBody2D body = ref _entityManager.GetComponent<PhysicsBody2D>(entity);
                body.Position = pose.Position;
                body.LinearVelocity = pose.LinearVelocity;
                body.Rotation = pose.Rotation;
                body.AngularVelocity = pose.AngularVelocity;
            }
        }
    }

    public int Raycast(in PhysicsRay2D ray, Span<PhysicsRaycastHit2D> hits)
    {
        ThrowIfDisposed();
        if (_backend is not IEcsPhysics2DQueryBackend query || hits.Length == 0) return 0;
        if (_queryHits.Length < hits.Length) _queryHits = new PhysicsRaycastHit2DBackend[hits.Length];
        int count = query.Raycast(ray, _queryHits.AsSpan(0, hits.Length));
        if ((uint)count > (uint)hits.Length) throw new InvalidOperationException("Physics backend returned too many raycast hits.");
        for (int i = 0; i < count; i++)
        {
            PhysicsRaycastHit2DBackend hit = _queryHits[i];
            hits[i] = new PhysicsRaycastHit2D(_entitiesByBackendId.TryGetValue(hit.BackendId, out Entity entity) ? entity : Entity.Null, hit.Point, hit.Normal, hit.Distance);
        }
        return count;
    }

    public int OverlapCircle(Float2 center, float radius, Span<Entity> entities)
    {
        ThrowIfDisposed();
        if (_backend is not IEcsPhysics2DQueryBackend query || entities.Length == 0) return 0;
        if (_queryBackendIds.Length < entities.Length) _queryBackendIds = new int[entities.Length];
        int count = query.OverlapCircle(center, radius, _queryBackendIds.AsSpan(0, entities.Length));
        if ((uint)count > (uint)entities.Length) throw new InvalidOperationException("Physics backend returned too many overlap hits.");
        for (int i = 0; i < count; i++) entities[i] = _entitiesByBackendId.TryGetValue(_queryBackendIds[i], out Entity entity) ? entity : Entity.Null;
        return count;
    }

    /// <summary>Copies entities overlapping an oriented box into caller-owned storage.</summary>
    public int OverlapBox(Float2 center, Float2 halfExtents, float rotation, Span<Entity> entities)
    {
        ThrowIfDisposed();
        if (_backend is not IEcsPhysics2DShapeQueryBackend query || entities.Length == 0) return 0;
        if (_queryBackendIds.Length < entities.Length) _queryBackendIds = new int[entities.Length];
        PhysicsBoxQuery2D box = new(center, halfExtents, rotation);
        int count = query.OverlapBox(in box, _queryBackendIds.AsSpan(0, entities.Length));
        if ((uint)count > (uint)entities.Length) throw new InvalidOperationException("Physics backend returned too many box overlap hits.");
        for (int i = 0; i < count; i++)
            entities[i] = _entitiesByBackendId.TryGetValue(_queryBackendIds[i], out Entity entity) ? entity : Entity.Null;
        return count;
    }

    /// <summary>Returns the entity containing a point, when the optional backend supports it.</summary>
    public bool OverlapPoint(Float2 point, out Entity entity)
    {
        ThrowIfDisposed();
        entity = Entity.Null;
        if (_backend is not IEcsPhysics2DShapeQueryBackend query || !query.OverlapPoint(point, out int backendId)) return false;
        return _entitiesByBackendId.TryGetValue(backendId, out entity);
    }

    public void Dispose()
    {
        if (_disposed) return;
        foreach (int id in _backendIds.Values) _backend.DestroyBody(id);
        _backendIds.Clear();
        _entitiesByBackendId.Clear();
        _isStaticByEntity.Clear();
        _dynamicEntities.Clear();
        _dynamicBackendIds.Clear();
        _backendEvents = Array.Empty<PhysicsBackendContactEvent2D>();
        _events = Array.Empty<PhysicsContactEvent2D>();
        _eventCount = 0;
        _previousTriggerPairs.Clear();
        _currentTriggerPairs.Clear();
        _disposed = true;
    }

    private void CollectEvents()
    {
        if (_backend is not IEcsPhysics2DEventBackend source) { _eventCount = 0; return; }
        int count = source.BackendEventCount;
        if (count < 0) throw new InvalidOperationException("Physics backend returned a negative event count.");
        _eventCount = count;
        if (count == 0) return;
        if (_backendEvents.Length < count) _backendEvents = new PhysicsBackendContactEvent2D[count];
        if (_events.Length < count) _events = new PhysicsContactEvent2D[count];
        source.CopyBackendEvents(_backendEvents.AsSpan(0, count));
        for (int i = 0; i < count; i++)
        {
            PhysicsBackendContactEvent2D value = _backendEvents[i];
            _events[i] = new PhysicsContactEvent2D(
                _entitiesByBackendId.TryGetValue(value.BackendIdA, out Entity entityA) ? entityA : Entity.Null,
                _entitiesByBackendId.TryGetValue(value.BackendIdB, out Entity entityB) ? entityB : Entity.Null,
                value.Position, value.Normal, value.Impulse, value.IsTrigger);
        }
    }

    private void PublishEvents()
    {
        if (_hadContactBuffersPopulated)
        {
            int contactCount = _contactBufferQuery.CalculateEntityCount();
            if (contactCount > 0)
            {
                if (_contactBufferEntities.Length < contactCount) _contactBufferEntities = new Entity[contactCount];
                _contactBufferQuery.CopyTo(_contactBufferEntities.AsSpan(0, contactCount));
                for (int i = 0; i < contactCount; i++)
                    _entityManager.GetBuffer<PhysicsContactEventElement2D>(_contactBufferEntities[i]).Clear();
            }
            _hadContactBuffersPopulated = false;
        }
        if (_hadTriggerBuffersPopulated)
        {
            int triggerCount = _triggerBufferQuery.CalculateEntityCount();
            if (triggerCount > 0)
            {
                if (_triggerBufferEntities.Length < triggerCount) _triggerBufferEntities = new Entity[triggerCount];
                _triggerBufferQuery.CopyTo(_triggerBufferEntities.AsSpan(0, triggerCount));
                for (int i = 0; i < triggerCount; i++)
                    _entityManager.GetBuffer<PhysicsTriggerEventElement2D>(_triggerBufferEntities[i]).Clear();
            }
            _hadTriggerBuffersPopulated = false;
        }

        if (_eventCount == 0 && _previousTriggerPairs.Count == 0) return;

        _currentTriggerPairs.Clear();
        for (int i = 0; i < _eventCount; i++)
        {
            PhysicsContactEvent2D value = _events[i];
            if (!_entityManager.Exists(value.EntityA) || !_entityManager.Exists(value.EntityB)) continue;
            if (value.IsTrigger)
            {
                (Entity A, Entity B) pair = MakePair(value.EntityA, value.EntityB);
                if (!_currentTriggerPairs.Add(pair)) continue;
                PhysicsTriggerEventPhase2D phase = _previousTriggerPairs.Contains(pair)
                    ? PhysicsTriggerEventPhase2D.Stay : PhysicsTriggerEventPhase2D.Begin;
                AddTrigger(value.EntityA, value.EntityB, value, phase);
                AddTrigger(value.EntityB, value.EntityA, value, phase);
                _hadTriggerBuffersPopulated = true;
            }
            else
            {
                AddContact(value.EntityA, value.EntityB, value);
                AddContact(value.EntityB, value.EntityA, value);
                _hadContactBuffersPopulated = true;
            }
        }
        foreach ((Entity A, Entity B) pair in _previousTriggerPairs)
        {
            if (_currentTriggerPairs.Contains(pair)) continue;
            var ended = new PhysicsContactEvent2D(pair.A, pair.B, Float2.Zero, Float2.Zero, 0, true);
            if (_entityManager.Exists(pair.A) && _entityManager.Exists(pair.B))
            {
                AddTrigger(pair.A, pair.B, ended, PhysicsTriggerEventPhase2D.End);
                AddTrigger(pair.B, pair.A, ended, PhysicsTriggerEventPhase2D.End);
                _hadTriggerBuffersPopulated = true;
            }
        }
        HashSet<(Entity A, Entity B)> swap = _previousTriggerPairs;
        _previousTriggerPairs = _currentTriggerPairs;
        _currentTriggerPairs = swap;
    }

    private void AddContact(Entity entity, Entity other, in PhysicsContactEvent2D value) => _entityManager.GetBuffer<PhysicsContactEventElement2D>(entity).Add(new PhysicsContactEventElement2D { OtherEntity = other, Position = value.Position, Normal = value.Normal, Impulse = value.Impulse });
    private void AddTrigger(Entity entity, Entity other, in PhysicsContactEvent2D value, PhysicsTriggerEventPhase2D phase)
        => _entityManager.GetBuffer<PhysicsTriggerEventElement2D>(entity).Add(new PhysicsTriggerEventElement2D { OtherEntity = other, Position = value.Position, Normal = value.Normal, Phase = phase });
    private void EnsureSyncCapacity(int required)
    {
        if (_syncBackendIds.Length >= required) return;
        int capacity = _syncBackendIds.Length == 0 ? 16 : _syncBackendIds.Length;
        while (capacity < required) capacity = checked(capacity * 2);
        Array.Resize(ref _syncBackendIds, capacity);
        Array.Resize(ref _syncBodies, capacity);
    }
    private void EnsureReadCapacity(int required)
    {
        if (_readEntities.Length >= required) return;
        int capacity = _readEntities.Length == 0 ? 16 : _readEntities.Length;
        while (capacity < required) capacity = checked(capacity * 2);
        Array.Resize(ref _readEntities, capacity);
        Array.Resize(ref _readBackendIds, capacity);
        Array.Resize(ref _readPoses, capacity);
    }
    private static (Entity A, Entity B) MakePair(Entity first, Entity second)
        => Compare(first, second) <= 0 ? (first, second) : (second, first);
    private static int Compare(Entity left, Entity right)
    {
        int result = left.WorldId.CompareTo(right.WorldId);
        if (result != 0) return result;
        result = left.Index.CompareTo(right.Index);
        return result != 0 ? result : left.Version.CompareTo(right.Version);
    }
    private void ThrowIfDisposed() { if (_disposed) throw new ObjectDisposedException(nameof(PhysicsWorld2DBridge)); }
}
