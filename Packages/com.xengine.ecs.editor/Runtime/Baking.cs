using System;
using System.Collections.Generic;
using XEngine.Ecs;

namespace XEngine.Ecs.Editor;

/// <summary>Host-neutral baker contract. A host can adapt GameObject authoring types without
/// making the optional ECS package depend on the engine's object model.</summary>
public interface IBaker<in TAuthoring> where TAuthoring : class
{
    void Bake(TAuthoring authoring, ref BakerContext context);
}

/// <summary>Mutable context passed to one authoring baker invocation.</summary>
public struct BakerContext
{
    private readonly EntityManager _entityManager;

    internal BakerContext(World world, Entity entity)
    {
        World = world;
        Entity = entity;
        _entityManager = world.EntityManager;
    }

    public World World { get; }
    public Entity Entity { get; }

    public Entity CreateAdditionalEntity() => _entityManager.CreateEntity();
    public void AddComponent<T>() where T : struct, IComponentData => _entityManager.AddComponent<T>(Entity);
    public void AddComponent<T>(T value) where T : struct, IComponentData => _entityManager.AddComponent(Entity, value);
    public void SetComponent<T>(T value) where T : struct, IComponentData
    {
        if (_entityManager.HasComponent<T>(Entity)) _entityManager.SetComponent(Entity, value);
        else _entityManager.AddComponent(Entity, value);
    }
    public DynamicBuffer<T> GetBuffer<T>() where T : struct, IBufferElementData => _entityManager.GetBuffer<T>(Entity);
}

/// <summary>
/// Optional authoring-to-ECS conversion scope. Authoring objects are keyed by reference identity,
/// so rebaking the same host object updates its existing Entity instead of creating duplicates.
/// </summary>
public sealed class BakingWorld : IDisposable
{
    private readonly Dictionary<object, Entity> _entities = new(ReferenceEqualityComparer.Instance);
    private readonly World _world;
    private bool _disposed;

    public BakingWorld(World world)
        => _world = world ?? throw new ArgumentNullException(nameof(world));

    public World World => _world;
    public int AuthoringCount => _entities.Count;

    public Entity Bake<TAuthoring>(TAuthoring authoring, IBaker<TAuthoring> baker) where TAuthoring : class
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(authoring);
        ArgumentNullException.ThrowIfNull(baker);
        if (!_entities.TryGetValue(authoring, out Entity entity) || !_world.EntityManager.Exists(entity))
        {
            entity = _world.EntityManager.CreateEntity();
            _entities[authoring] = entity;
        }

        var context = new BakerContext(_world, entity);
        baker.Bake(authoring, ref context);
        return entity;
    }

    /// <summary>Bakes a span of authoring objects into caller-owned entity storage without intermediate arrays.</summary>
    public int BakeBatch<TAuthoring>(ReadOnlySpan<TAuthoring> authoringObjects, IBaker<TAuthoring> baker, Span<Entity> outEntities)
        where TAuthoring : class
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(baker);
        if (outEntities.Length < authoringObjects.Length)
            throw new ArgumentException("Output span is smaller than authoring batch.", nameof(outEntities));
        for (int i = 0; i < authoringObjects.Length; i++)
            outEntities[i] = Bake(authoringObjects[i], baker);
        return authoringObjects.Length;
    }

    public bool TryGetEntity(object authoring, out Entity entity)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(authoring);
        return _entities.TryGetValue(authoring, out entity) && _world.EntityManager.Exists(entity);
    }

    public bool Remove(object authoring)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(authoring);
        if (!_entities.Remove(authoring, out Entity entity)) return false;
        _world.EntityManager.DestroyEntity(entity);
        return true;
    }

    public void Clear()
    {
        ThrowIfDisposed();
        foreach (Entity entity in _entities.Values)
            _world.EntityManager.DestroyEntity(entity);
        _entities.Clear();
    }

    public void Dispose()
    {
        if (_disposed) return;
        if (_world.IsCreated)
            foreach (Entity entity in _entities.Values)
                _world.EntityManager.DestroyEntity(entity);
        _entities.Clear();
        _disposed = true;
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(BakingWorld));
        if (!_world.IsCreated) throw new ObjectDisposedException(_world.Name);
    }
}
