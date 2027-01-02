using System;
using System.Collections.Generic;
using XEngine.Ecs;
using XEngine.Vector;

namespace XEngine.Ecs.Physics;

/// <summary>Data copied between an ECS entity and the selected physics backend.</summary>
public struct PhysicsBody : IComponentData
{
    public Float3 Position;
    public Float3 LinearVelocity;
    public Float4 Rotation;
    public Float3 AngularVelocity;
    public float Mass;
    public bool IsStatic;
}

public enum PhysicsShapeType : byte
{
    Sphere,
    Box,
    Capsule,
    Convex,
    Mesh,
}

public struct PhysicsCollider : IComponentData
{
    public PhysicsShapeType Shape;
    public Float3 Size;
    public float Radius;
    public float Height;
    /// <summary>Backend-local geometry handle for Convex and Mesh colliders.</summary>
    public int GeometryId;
    /// <summary>When true, the shape reports overlaps without generating solver contacts.</summary>
    public bool IsTrigger;
}

public struct PhysicsMaterial : IComponentData
{
    public float Friction;
    public float Restitution;
    public float RollingFriction;
}

public struct PhysicsLayerFilter : IComponentData
{
    public uint BelongsTo;
    public uint CollidesWith;
    public int GroupIndex;
}

/// <summary>Backend-neutral pose returned after a physics step.</summary>
public readonly record struct PhysicsPose(Float3 Position, Float3 LinearVelocity,
    Float4 Rotation = default, Float3 AngularVelocity = default);
public readonly record struct PhysicsContactEvent(Entity EntityA, Entity EntityB, Float3 Position, Float3 Normal, float Impulse);
public readonly record struct PhysicsBackendContactEvent(int BackendIdA, int BackendIdB, Float3 Position, Float3 Normal, float Impulse);
public readonly record struct PhysicsTriggerEvent(Entity EntityA, Entity EntityB, Float3 Position, Float3 Normal);
public readonly record struct PhysicsBackendTriggerEvent(int BackendIdA, int BackendIdB, Float3 Position, Float3 Normal);
public enum PhysicsTriggerEventPhase : byte { Begin, Stay, End }
public readonly record struct PhysicsRay(Float3 Origin, Float3 Direction, float MaxDistance);
public readonly record struct PhysicsRaycastHit(Entity Entity, Float3 Point, Float3 Normal, float Distance);
public readonly record struct PhysicsRaycastHitBackend(int BackendId, Float3 Point, Float3 Normal, float Distance);
public readonly record struct PhysicsBoxQuery(Float3 Center, Float3 HalfExtents, Float4 Rotation);
public readonly record struct PhysicsCapsuleQuery(Float3 PointA, Float3 PointB, float Radius);

public struct PhysicsContactEventElement : IBufferElementData
{
    public Entity OtherEntity;
    public Float3 Position;
    public Float3 Normal;
    public float Impulse;
}

public struct PhysicsTriggerEventElement : IBufferElementData
{
    public Entity OtherEntity;
    public Float3 Position;
    public Float3 Normal;
    public PhysicsTriggerEventPhase Phase;
}

/// <summary>Contract implemented by the Jitter2-backed XEngine physics world.</summary>
public interface IEcsPhysicsBackend
{
    int CreateBody(in PhysicsBody body);
    void DestroyBody(int backendId);
    void WriteBody(int backendId, in PhysicsBody body);
    void Step(float fixedDeltaTime);
    bool TryReadBody(int backendId, out PhysicsPose pose);
}

public interface IEcsPhysicsBatchBackend
{
    void WriteBodies(ReadOnlySpan<int> backendIds, ReadOnlySpan<PhysicsBody> bodies);
}

public interface IEcsPhysicsBatchReadBackend
{
    void ReadBodies(ReadOnlySpan<int> backendIds, Span<PhysicsPose> poses);
}

public interface IEcsPhysicsMetadataBackend
{
    void SetCollider(int backendId, in PhysicsCollider collider);
    void SetMaterial(int backendId, in PhysicsMaterial material);
    void SetLayerFilter(int backendId, in PhysicsLayerFilter filter);
}

public interface IEcsPhysicsEventBackend
{
    int EventCount { get; }
    void CopyEvents(Span<PhysicsContactEvent> destination);
}

public interface IEcsPhysicsBackendEventSource
{
    int BackendEventCount { get; }
    void CopyBackendEvents(Span<PhysicsBackendContactEvent> destination);
}

public interface IEcsPhysicsBackendTriggerEventSource
{
    int BackendTriggerEventCount { get; }
    void CopyBackendTriggerEvents(Span<PhysicsBackendTriggerEvent> destination);
}

public interface IEcsPhysicsQueryBackend
{
    int Raycast(in PhysicsRay ray, Span<PhysicsRaycastHitBackend> hits);
    int OverlapSphere(Float3 center, float radius, Span<int> backendIds);
}

public interface IEcsPhysicsShapeQueryBackend
{
    int OverlapBox(in PhysicsBoxQuery query, Span<int> backendIds);
    int OverlapCapsule(in PhysicsCapsuleQuery query, Span<int> backendIds);
}

/// <summary>
/// High-performance chunk-direct synchronization adapter between <see cref="EntityManager"/> and a physics backend.
/// Uses chunk-level <see cref="ChangeVersionUtility"/> filtering, skips untouched static bodies on upload and
/// readback, avoids per-frame structural scans when no entities changed, and allocates 0 B in steady state.
/// </summary>
public sealed class PhysicsWorldBridge : IDisposable
{
    private readonly EntityManager _entityManager;
    private readonly IEcsPhysicsBackend _backend;

    // Dense mapping tables (updated only on creation/destruction).
    private readonly Dictionary<Entity, int> _backendIds = new();
    private readonly Dictionary<int, Entity> _entitiesByBackendId = new();
    private readonly Dictionary<Entity, bool> _isStaticByEntity = new();
    private readonly List<Entity> _dynamicEntities = new();
    private readonly List<int> _dynamicBackendIds = new();
    private readonly HashSet<Entity> _liveEntities = new();
    private readonly List<KeyValuePair<Entity, int>> _staleMappings = new();

    // Cached chunk queries (zero LINQ, zero closure allocation).
    private readonly EntityQuery<PhysicsBody> _bodyQuery;
    private readonly EntityQuery<PhysicsCollider> _colliderQuery;
    private readonly EntityQuery<PhysicsMaterial> _materialQuery;
    private readonly EntityQuery<PhysicsLayerFilter> _layerFilterQuery;
    private readonly EntityQuery<PhysicsContactEventElement> _contactBufferQuery;
    private readonly EntityQuery<PhysicsTriggerEventElement> _triggerBufferQuery;

    // Incremental change-version & structural-version tracking.
    private uint _lastSyncSystemVersion;
    private uint _lastStructuralVersion;
    private bool _hasCompletedInitialSync;
    private bool _hadContactBuffersPopulated;
    private bool _hadTriggerBuffersPopulated;

    // Reusable scratch buffers (0 B steady-state allocation).
    private PhysicsContactEvent[] _contactEvents = Array.Empty<PhysicsContactEvent>();
    private PhysicsBackendContactEvent[] _backendContactEvents = Array.Empty<PhysicsBackendContactEvent>();
    private PhysicsTriggerEvent[] _triggerEvents = Array.Empty<PhysicsTriggerEvent>();
    private PhysicsBackendTriggerEvent[] _backendTriggerEvents = Array.Empty<PhysicsBackendTriggerEvent>();
    private PhysicsBackendTriggerEvent[] _previousBackendTriggerEvents = Array.Empty<PhysicsBackendTriggerEvent>();
    private PhysicsTriggerEventPhase[] _triggerPhases = Array.Empty<PhysicsTriggerEventPhase>();
    private readonly HashSet<(int A, int B)> _previousTriggerPairs = new();
    private readonly HashSet<(int A, int B)> _currentTriggerPairs = new();
    private int _contactEventCount;
    private int _triggerEventCount;
    private int _previousTriggerEventCount;
    private Entity[] _contactBufferEntities = Array.Empty<Entity>();
    private Entity[] _triggerBufferEntities = Array.Empty<Entity>();
    private int[] _syncBackendIds = Array.Empty<int>();
    private PhysicsBody[] _syncBodies = Array.Empty<PhysicsBody>();
    private int _syncCount;
    private int[] _readBackendIds = Array.Empty<int>();
    private Entity[] _readEntities = Array.Empty<Entity>();
    private PhysicsPose[] _readPoses = Array.Empty<PhysicsPose>();
    private PhysicsRaycastHitBackend[] _queryHits = Array.Empty<PhysicsRaycastHitBackend>();
    private int[] _queryBackendIds = Array.Empty<int>();
    private bool _disposed;

    public PhysicsWorldBridge(EntityManager entityManager, IEcsPhysicsBackend backend)
    {
        _entityManager = entityManager ?? throw new ArgumentNullException(nameof(entityManager));
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _bodyQuery = entityManager.Query<PhysicsBody>();
        _colliderQuery = entityManager.Query<PhysicsCollider>();
        _materialQuery = entityManager.Query<PhysicsMaterial>();
        _layerFilterQuery = entityManager.Query<PhysicsLayerFilter>();
        _contactBufferQuery = entityManager.Query<PhysicsContactEventElement>();
        _triggerBufferQuery = entityManager.Query<PhysicsTriggerEventElement>();
    }

    public int BodyCount => _backendIds.Count;
    public int DynamicBodyCount => _dynamicEntities.Count;
    public ReadOnlyMemory<PhysicsContactEvent> ContactEvents => _contactEvents.AsMemory(0, _contactEventCount);

    public int Raycast(in PhysicsRay ray, Span<PhysicsRaycastHit> hits)
    {
        ThrowIfDisposed();
        if (_backend is not IEcsPhysicsQueryBackend query || hits.Length == 0) return 0;
        if (_queryHits.Length < hits.Length) _queryHits = new PhysicsRaycastHitBackend[hits.Length];
        int count = query.Raycast(ray, _queryHits.AsSpan(0, hits.Length));
        if ((uint)count > (uint)hits.Length) throw new InvalidOperationException("Physics backend returned too many raycast hits.");
        for (int i = 0; i < count; i++)
        {
            PhysicsRaycastHitBackend hit = _queryHits[i];
            hits[i] = new PhysicsRaycastHit(_entitiesByBackendId.TryGetValue(hit.BackendId, out Entity entity) ? entity : Entity.Null,
                hit.Point, hit.Normal, hit.Distance);
        }
        return count;
    }

    public int OverlapSphere(Float3 center, float radius, Span<Entity> entities)
    {
        ThrowIfDisposed();
        if (_backend is not IEcsPhysicsQueryBackend query || entities.Length == 0) return 0;
        if (_queryBackendIds.Length < entities.Length) _queryBackendIds = new int[entities.Length];
        int count = query.OverlapSphere(center, radius, _queryBackendIds.AsSpan(0, entities.Length));
        if ((uint)count > (uint)entities.Length) throw new InvalidOperationException("Physics backend returned too many overlap hits.");
        for (int i = 0; i < count; i++)
            entities[i] = _entitiesByBackendId.TryGetValue(_queryBackendIds[i], out Entity entity) ? entity : Entity.Null;
        return count;
    }

    public int OverlapBox(Float3 center, Float3 halfExtents, Float4 rotation, Span<Entity> entities)
    {
        ThrowIfDisposed();
        if (_backend is not IEcsPhysicsShapeQueryBackend query || entities.Length == 0) return 0;
        if (_queryBackendIds.Length < entities.Length) _queryBackendIds = new int[entities.Length];
        PhysicsBoxQuery box = new(center, halfExtents, rotation);
        int count = query.OverlapBox(in box, _queryBackendIds.AsSpan(0, entities.Length));
        if ((uint)count > (uint)entities.Length) throw new InvalidOperationException("Physics backend returned too many box overlap hits.");
        for (int i = 0; i < count; i++)
            entities[i] = _entitiesByBackendId.TryGetValue(_queryBackendIds[i], out Entity entity) ? entity : Entity.Null;
        return count;
    }

    public int OverlapCapsule(Float3 pointA, Float3 pointB, float radius, Span<Entity> entities)
    {
        ThrowIfDisposed();
        if (_backend is not IEcsPhysicsShapeQueryBackend query || entities.Length == 0) return 0;
        if (_queryBackendIds.Length < entities.Length) _queryBackendIds = new int[entities.Length];
        PhysicsCapsuleQuery capsule = new(pointA, pointB, radius);
        int count = query.OverlapCapsule(in capsule, _queryBackendIds.AsSpan(0, entities.Length));
        if ((uint)count > (uint)entities.Length) throw new InvalidOperationException("Physics backend returned too many capsule overlap hits.");
        for (int i = 0; i < count; i++)
            entities[i] = _entitiesByBackendId.TryGetValue(_queryBackendIds[i], out Entity entity) ? entity : Entity.Null;
        return count;
    }

    public void Step(float fixedDeltaTime)
    {
        ThrowIfDisposed();
        SyncToBackend();
        _backend.Step(fixedDeltaTime);
        CollectEvents();
        CollectTriggerEvents();
        PublishContactBuffers();
        PublishTriggerBuffers();
        SyncFromBackend();
        // Record post-step system version so our own pose readback does not falsely mark static chunks dirty.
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

        var bodyHandle = _entityManager.GetComponentTypeHandle<PhysicsBody>(isReadOnly: true);
        foreach (Chunk chunk in _bodyQuery.Chunks)
        {
            bool bodyDirty = !_hasCompletedInitialSync || chunk.DidChange(ref bodyHandle, lastVersion);
            if (!structuralChanged && !bodyDirty)
                continue; // O(1) skip of entire 16 KiB chunk of untouched bodies!

            ReadOnlySpan<Entity> entities = chunk.Entities;
            Span<PhysicsBody> bodies = chunk.GetComponentData(ref bodyHandle);
            for (int i = 0; i < entities.Length; i++)
            {
                Entity entity = entities[i];
                if (structuralChanged) _liveEntities.Add(entity);

                ref readonly PhysicsBody body = ref bodies[i];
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

                // Newly created bodies already received their initial pose in CreateBody;
                // existing bodies are only uploaded if their chunk actually changed.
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
            if (_backend is IEcsPhysicsBatchBackend batch)
                batch.WriteBodies(_syncBackendIds.AsSpan(0, _syncCount), _syncBodies.AsSpan(0, _syncCount));
            else
                for (int i = 0; i < _syncCount; i++) _backend.WriteBody(_syncBackendIds[i], _syncBodies[i]);
        }

        // Metadata sync (Chunk-level ChangeVersion skipped in O(1) when untouched!).
        if (_backend is IEcsPhysicsMetadataBackend metadata)
        {
            SyncMetadataChunks(metadata, lastVersion);
        }

        // Remove destroyed entities only when structural changes occurred.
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

    private void SyncMetadataChunks(IEcsPhysicsMetadataBackend metadata, uint lastVersion)
    {
        var colliderHandle = _entityManager.GetComponentTypeHandle<PhysicsCollider>(isReadOnly: true);
        foreach (Chunk chunk in _colliderQuery.Chunks)
        {
            if (_hasCompletedInitialSync && !chunk.DidChange(ref colliderHandle, lastVersion)) continue;
            ReadOnlySpan<Entity> entities = chunk.Entities;
            Span<PhysicsCollider> colliders = chunk.GetComponentData(ref colliderHandle);
            for (int i = 0; i < entities.Length; i++)
                if (_backendIds.TryGetValue(entities[i], out int id))
                    metadata.SetCollider(id, in colliders[i]);
        }

        var materialHandle = _entityManager.GetComponentTypeHandle<PhysicsMaterial>(isReadOnly: true);
        foreach (Chunk chunk in _materialQuery.Chunks)
        {
            if (_hasCompletedInitialSync && !chunk.DidChange(ref materialHandle, lastVersion)) continue;
            ReadOnlySpan<Entity> entities = chunk.Entities;
            Span<PhysicsMaterial> materials = chunk.GetComponentData(ref materialHandle);
            for (int i = 0; i < entities.Length; i++)
                if (_backendIds.TryGetValue(entities[i], out int id))
                    metadata.SetMaterial(id, in materials[i]);
        }

        var filterHandle = _entityManager.GetComponentTypeHandle<PhysicsLayerFilter>(isReadOnly: true);
        foreach (Chunk chunk in _layerFilterQuery.Chunks)
        {
            if (_hasCompletedInitialSync && !chunk.DidChange(ref filterHandle, lastVersion)) continue;
            ReadOnlySpan<Entity> entities = chunk.Entities;
            Span<PhysicsLayerFilter> filters = chunk.GetComponentData(ref filterHandle);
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
        if (dynCount == 0) return; // Zero readback cost for static-only worlds!

        if (_backend is IEcsPhysicsBatchReadBackend batch)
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
                ref readonly PhysicsPose pose = ref _readPoses[i];
                ref PhysicsBody body = ref _entityManager.GetComponent<PhysicsBody>(entity);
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
            if (_entityManager.Exists(entity) && _backend.TryReadBody(_dynamicBackendIds[i], out PhysicsPose pose))
            {
                ref PhysicsBody body = ref _entityManager.GetComponent<PhysicsBody>(entity);
                body.Position = pose.Position;
                body.LinearVelocity = pose.LinearVelocity;
                body.Rotation = pose.Rotation;
                body.AngularVelocity = pose.AngularVelocity;
            }
        }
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
        _contactEvents = Array.Empty<PhysicsContactEvent>();
        _backendContactEvents = Array.Empty<PhysicsBackendContactEvent>();
        _triggerEvents = Array.Empty<PhysicsTriggerEvent>();
        _backendTriggerEvents = Array.Empty<PhysicsBackendTriggerEvent>();
        _previousBackendTriggerEvents = Array.Empty<PhysicsBackendTriggerEvent>();
        _triggerPhases = Array.Empty<PhysicsTriggerEventPhase>();
        _previousTriggerPairs.Clear();
        _currentTriggerPairs.Clear();
        _contactEventCount = 0;
        _triggerEventCount = 0;
        _disposed = true;
    }

    private void CollectEvents()
    {
        if (_backend is IEcsPhysicsBackendEventSource backendEvents)
        {
            int backendCount = backendEvents.BackendEventCount;
            if (backendCount < 0) throw new InvalidOperationException("Physics backend returned a negative event count.");
            _contactEventCount = backendCount;
            if (backendCount == 0) return;
            if (_backendContactEvents.Length < backendCount) _backendContactEvents = new PhysicsBackendContactEvent[backendCount];
            if (_contactEvents.Length < backendCount) _contactEvents = new PhysicsContactEvent[backendCount];
            backendEvents.CopyBackendEvents(_backendContactEvents.AsSpan(0, backendCount));
            for (int i = 0; i < backendCount; i++)
            {
                PhysicsBackendContactEvent backendEvent = _backendContactEvents[i];
                _contactEvents[i] = new PhysicsContactEvent(
                    _entitiesByBackendId.TryGetValue(backendEvent.BackendIdA, out Entity entityA) ? entityA : Entity.Null,
                    _entitiesByBackendId.TryGetValue(backendEvent.BackendIdB, out Entity entityB) ? entityB : Entity.Null,
                    backendEvent.Position, backendEvent.Normal, backendEvent.Impulse);
            }
            return;
        }
        if (_backend is not IEcsPhysicsEventBackend events)
        {
            _contactEventCount = 0;
            return;
        }
        int count = events.EventCount;
        if (count < 0) throw new InvalidOperationException("Physics backend returned a negative event count.");
        _contactEventCount = count;
        if (count == 0) return;
        if (_contactEvents.Length < count) _contactEvents = new PhysicsContactEvent[count];
        events.CopyEvents(_contactEvents.AsSpan(0, count));
    }

    private void PublishContactBuffers()
    {
        if (_hadContactBuffersPopulated)
        {
            int previousCount = _contactBufferQuery.CalculateEntityCount();
            if (previousCount > 0)
            {
                if (_contactBufferEntities.Length < previousCount) _contactBufferEntities = new Entity[previousCount];
                _contactBufferQuery.CopyTo(_contactBufferEntities.AsSpan(0, previousCount));
                for (int i = 0; i < previousCount; i++)
                    _entityManager.GetBuffer<PhysicsContactEventElement>(_contactBufferEntities[i]).Clear();
            }
            _hadContactBuffersPopulated = false;
        }
        if (_contactEventCount == 0) return;
        for (int i = 0; i < _contactEventCount; i++)
        {
            PhysicsContactEvent contact = _contactEvents[i];
            if (_entityManager.Exists(contact.EntityA) && _entityManager.Exists(contact.EntityB))
            {
                AddContactBufferEvent(contact.EntityA, contact.EntityB, contact);
                AddContactBufferEvent(contact.EntityB, contact.EntityA, contact);
                _hadContactBuffersPopulated = true;
            }
        }
    }

    private void CollectTriggerEvents()
    {
        if (_backend is not IEcsPhysicsBackendTriggerEventSource source)
        {
            EmitTriggerEnds();
            return;
        }
        int count = source.BackendTriggerEventCount;
        if (count < 0) throw new InvalidOperationException("Physics backend returned a negative trigger event count.");
        if (count == 0 && _previousTriggerEventCount == 0)
        {
            _triggerEventCount = 0;
            return;
        }
        if (_backendTriggerEvents.Length < count) _backendTriggerEvents = new PhysicsBackendTriggerEvent[count];
        int capacity = checked(count + _previousTriggerEventCount);
        if (_triggerEvents.Length < capacity) _triggerEvents = new PhysicsTriggerEvent[capacity];
        if (_triggerPhases.Length < capacity) _triggerPhases = new PhysicsTriggerEventPhase[capacity];
        if (count > 0) source.CopyBackendTriggerEvents(_backendTriggerEvents.AsSpan(0, count));

        _previousTriggerPairs.Clear();
        for (int i = 0; i < _previousTriggerEventCount; i++) _previousTriggerPairs.Add(MakePair(_previousBackendTriggerEvents[i]));
        _currentTriggerPairs.Clear();
        _triggerEventCount = 0;
        for (int i = 0; i < count; i++)
        {
            PhysicsBackendTriggerEvent value = _backendTriggerEvents[i];
            _currentTriggerPairs.Add(MakePair(value));
            _triggerEvents[_triggerEventCount] = new PhysicsTriggerEvent(
                _entitiesByBackendId.TryGetValue(value.BackendIdA, out Entity entityA) ? entityA : Entity.Null,
                _entitiesByBackendId.TryGetValue(value.BackendIdB, out Entity entityB) ? entityB : Entity.Null,
                value.Position, value.Normal);
            _triggerPhases[_triggerEventCount++] = _previousTriggerPairs.Contains(MakePair(value))
                ? PhysicsTriggerEventPhase.Stay : PhysicsTriggerEventPhase.Begin;
        }
        for (int i = 0; i < _previousTriggerEventCount; i++)
        {
            PhysicsBackendTriggerEvent value = _previousBackendTriggerEvents[i];
            if (_currentTriggerPairs.Contains(MakePair(value))) continue;
            _triggerEvents[_triggerEventCount] = new PhysicsTriggerEvent(
                _entitiesByBackendId.TryGetValue(value.BackendIdA, out Entity entityA) ? entityA : Entity.Null,
                _entitiesByBackendId.TryGetValue(value.BackendIdB, out Entity entityB) ? entityB : Entity.Null,
                value.Position, value.Normal);
            _triggerPhases[_triggerEventCount++] = PhysicsTriggerEventPhase.End;
        }
        if (_previousBackendTriggerEvents.Length < count) _previousBackendTriggerEvents = new PhysicsBackendTriggerEvent[count];
        if (count > 0) _backendTriggerEvents.AsSpan(0, count).CopyTo(_previousBackendTriggerEvents);
        _previousTriggerEventCount = count;
    }

    private void EmitTriggerEnds()
    {
        if (_previousTriggerEventCount == 0) { _triggerEventCount = 0; return; }
        if (_triggerEvents.Length < _previousTriggerEventCount) _triggerEvents = new PhysicsTriggerEvent[_previousTriggerEventCount];
        if (_triggerPhases.Length < _previousTriggerEventCount) _triggerPhases = new PhysicsTriggerEventPhase[_previousTriggerEventCount];
        _triggerEventCount = 0;
        for (int i = 0; i < _previousTriggerEventCount; i++)
        {
            PhysicsBackendTriggerEvent value = _previousBackendTriggerEvents[i];
            _triggerEvents[_triggerEventCount] = new PhysicsTriggerEvent(
                _entitiesByBackendId.TryGetValue(value.BackendIdA, out Entity entityA) ? entityA : Entity.Null,
                _entitiesByBackendId.TryGetValue(value.BackendIdB, out Entity entityB) ? entityB : Entity.Null,
                value.Position, value.Normal);
            _triggerPhases[_triggerEventCount++] = PhysicsTriggerEventPhase.End;
        }
        _previousTriggerEventCount = 0;
    }

    private static (int A, int B) MakePair(PhysicsBackendTriggerEvent value)
        => value.BackendIdA <= value.BackendIdB ? (value.BackendIdA, value.BackendIdB) : (value.BackendIdB, value.BackendIdA);

    private void PublishTriggerBuffers()
    {
        if (_hadTriggerBuffersPopulated)
        {
            int previousCount = _triggerBufferQuery.CalculateEntityCount();
            if (previousCount > 0)
            {
                if (_triggerBufferEntities.Length < previousCount) _triggerBufferEntities = new Entity[previousCount];
                _triggerBufferQuery.CopyTo(_triggerBufferEntities.AsSpan(0, previousCount));
                for (int i = 0; i < previousCount; i++)
                    _entityManager.GetBuffer<PhysicsTriggerEventElement>(_triggerBufferEntities[i]).Clear();
            }
            _hadTriggerBuffersPopulated = false;
        }
        if (_triggerEventCount == 0) return;
        for (int i = 0; i < _triggerEventCount; i++)
        {
            PhysicsTriggerEvent trigger = _triggerEvents[i];
            if (_entityManager.Exists(trigger.EntityA) && _entityManager.Exists(trigger.EntityB))
            {
                AddTriggerBufferEvent(trigger.EntityA, trigger.EntityB, trigger, _triggerPhases[i]);
                AddTriggerBufferEvent(trigger.EntityB, trigger.EntityA, trigger, _triggerPhases[i]);
                _hadTriggerBuffersPopulated = true;
            }
        }
    }

    private void AddTriggerBufferEvent(Entity entity, Entity other, in PhysicsTriggerEvent trigger, PhysicsTriggerEventPhase phase)
        => _entityManager.GetBuffer<PhysicsTriggerEventElement>(entity).Add(new PhysicsTriggerEventElement
        {
            OtherEntity = other,
            Position = trigger.Position,
            Normal = trigger.Normal,
            Phase = phase,
        });

    private void AddContactBufferEvent(Entity entity, Entity other, in PhysicsContactEvent contact)
        => _entityManager.GetBuffer<PhysicsContactEventElement>(entity).Add(new PhysicsContactEventElement
        {
            OtherEntity = other,
            Position = contact.Position,
            Normal = contact.Normal,
            Impulse = contact.Impulse,
        });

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
        if (_readBackendIds.Length >= required) return;
        int capacity = _readBackendIds.Length == 0 ? 16 : _readBackendIds.Length;
        while (capacity < required) capacity = checked(capacity * 2);
        Array.Resize(ref _readBackendIds, capacity);
        Array.Resize(ref _readEntities, capacity);
        Array.Resize(ref _readPoses, capacity);
    }

    private void ThrowIfDisposed() { if (_disposed) throw new ObjectDisposedException(nameof(PhysicsWorldBridge)); }
}
