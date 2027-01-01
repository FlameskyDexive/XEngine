using System;

namespace XEngine.Ecs.Physics;

/// <summary>Fixed-step accumulator that keeps ECS physics deterministic under variable frame time.</summary>
public sealed class PhysicsStepScheduler
{
    private readonly PhysicsWorldBridge _bridge;
    private float _accumulator;
    public PhysicsStepScheduler(PhysicsWorldBridge bridge, float fixedDeltaTime = 1f / 60f, int maxSubSteps = 4)
    {
        _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
        if (fixedDeltaTime <= 0) throw new ArgumentOutOfRangeException(nameof(fixedDeltaTime));
        if (maxSubSteps <= 0) throw new ArgumentOutOfRangeException(nameof(maxSubSteps));
        FixedDeltaTime = fixedDeltaTime;
        MaxSubSteps = maxSubSteps;
    }
    public float FixedDeltaTime { get; }
    public int MaxSubSteps { get; }
    public float Accumulator => _accumulator;
    /// <summary>Total simulation time discarded when a frame exceeds the substep budget.</summary>
    public float DroppedTime { get; private set; }
    public long DroppedSubSteps { get; private set; }
    public int Advance(float deltaTime)
    {
        if (deltaTime < 0 || float.IsNaN(deltaTime) || float.IsInfinity(deltaTime)) throw new ArgumentOutOfRangeException(nameof(deltaTime));
        _accumulator += deltaTime;
        int steps = 0;
        while (_accumulator >= FixedDeltaTime && steps < MaxSubSteps)
        {
            _bridge.Step(FixedDeltaTime);
            _accumulator -= FixedDeltaTime;
            steps++;
        }
        if (steps == MaxSubSteps && _accumulator >= FixedDeltaTime)
        {
            float retained = FixedDeltaTime * 0.999f;
            DroppedTime += _accumulator - retained;
            DroppedSubSteps += (long)MathF.Floor(_accumulator / FixedDeltaTime);
            _accumulator = FixedDeltaTime * 0.999f;
        }
        return steps;
    }
}
