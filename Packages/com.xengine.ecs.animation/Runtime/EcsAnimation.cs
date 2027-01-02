using System;
using XEngine.Ecs;
using XEngine.Vector;

namespace XEngine.Ecs.Animation;

public struct AnimationState : IComponentData
{
    public int ControllerId;
    public int ClipId;
    public float NormalizedTime;
    public float Speed;
    public bool Loop;
}
public struct AnimationRootTransform : IComponentData { public Float4x4 Value; }
public readonly record struct AnimationRequest(Entity Entity, int ControllerId, int ClipId, float NormalizedTime);
public readonly record struct AnimationResult(Entity Entity, Float4x4 RootTransform);

public interface IEcsAnimationBackend
{
    void Evaluate(ReadOnlySpan<AnimationRequest> requests, Span<AnimationResult> results);
}

/// <summary>
/// Chunk-direct zero-allocation batch animation evaluator.
/// Mutates <see cref="AnimationState"/> in-place across 16 KiB chunks, invokes the backend in a
/// single contiguous span, and writes back <see cref="AnimationRootTransform"/> via O(1)
/// <see cref="ComponentLookup{T}"/> (0 B steady-state GC allocation).
/// </summary>
public sealed class EcsAnimationWorld
{
    private readonly EntityManager _entityManager;
    private readonly IEcsAnimationBackend _backend;
    private readonly EntityQuery<AnimationState> _stateQuery;
    private AnimationRequest[] _requests = Array.Empty<AnimationRequest>();
    private AnimationResult[] _results = Array.Empty<AnimationResult>();

    public EcsAnimationWorld(EntityManager entityManager, IEcsAnimationBackend backend)
    {
        _entityManager = entityManager ?? throw new ArgumentNullException(nameof(entityManager));
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _stateQuery = entityManager.Query<AnimationState>();
    }

    public int ScratchCapacity => _requests.Length;

    public int Evaluate(float deltaTime)
    {
        if (deltaTime < 0 || float.IsNaN(deltaTime) || float.IsInfinity(deltaTime))
            throw new ArgumentOutOfRangeException(nameof(deltaTime));

        int count = _stateQuery.CalculateEntityCount();
        if (count == 0) return 0;

        if (_requests.Length < count)
        {
            int capacity = Math.Max(16, _requests.Length * 2);
            while (capacity < count) capacity *= 2;
            _requests = new AnimationRequest[capacity];
            _results = new AnimationResult[capacity];
        }

        int requestCount = 0;
        var stateHandle = _entityManager.GetComponentTypeHandle<AnimationState>(isReadOnly: false);
        foreach (Chunk chunk in _stateQuery.Chunks)
        {
            ReadOnlySpan<Entity> entities = chunk.Entities;
            Span<AnimationState> states = chunk.GetComponentData(ref stateHandle);
            for (int i = 0; i < entities.Length; i++)
            {
                ref AnimationState state = ref states[i];
                float time = state.NormalizedTime + deltaTime * state.Speed;
                if (state.Loop) time -= MathF.Floor(time);
                else time = Math.Clamp(time, 0f, 1f);
                state.NormalizedTime = time;
                _requests[requestCount++] = new AnimationRequest(entities[i], state.ControllerId, state.ClipId, time);
            }
        }

        _backend.Evaluate(_requests.AsSpan(0, requestCount), _results.AsSpan(0, requestCount));

        // Fast unmanaged lookup writeback for entities already carrying AnimationRootTransform (0 B alloc);
        // structural AddComponent fallback only on first evaluation of a newly spawned animated entity.
        var rootLookup = _entityManager.GetComponentLookup<AnimationRootTransform>(isReadOnly: false);
        for (int i = 0; i < requestCount; i++)
        {
            ref readonly AnimationResult result = ref _results[i];
            if (!_entityManager.Exists(result.Entity)) continue;
            if (rootLookup.HasComponent(result.Entity))
                rootLookup[result.Entity] = new AnimationRootTransform { Value = result.RootTransform };
            else
                _entityManager.AddComponent(result.Entity, new AnimationRootTransform { Value = result.RootTransform });
        }

        return requestCount;
    }
}
