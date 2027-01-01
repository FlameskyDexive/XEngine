using System;
using System.Diagnostics;
using XEngine.Vector;

namespace XEngine.Ecs.Physics;

/// <summary>Measured result for a repeatable Jitter2 ECS fixed-step batch run.</summary>
public readonly record struct PhysicsBatchBenchmarkReport(
    int BodyCount,
    int Steps,
    long ElapsedTicks,
    long AllocatedBytes,
    int BatchWriteCalls,
    int BatchReadCalls)
{
    public double ElapsedMilliseconds => ElapsedTicks * 1000d / Stopwatch.Frequency;
    public double MillisecondsPerStep => Steps == 0 ? 0 : ElapsedMilliseconds / Steps;
}

/// <summary>
/// Opt-in benchmark harness for the ECS physics bridge. It deliberately creates bodies
/// outside the measured region and reports allocation separately from solver time.
/// </summary>
public static class PhysicsBatchBenchmark
{
    public static PhysicsBatchBenchmarkReport Run(int bodyCount, int steps = 1)
    {
        if (bodyCount <= 0) throw new ArgumentOutOfRangeException(nameof(bodyCount));
        if (steps <= 0) throw new ArgumentOutOfRangeException(nameof(steps));

        using var world = new World("physics-benchmark");
        using var backend = new Jitter2EcsPhysicsBackend();
        for (int i = 0; i < bodyCount; i++)
        {
            Entity entity = world.EntityManager.CreateEntity<PhysicsBody>();
            world.EntityManager.SetComponent(entity, new PhysicsBody
            {
                Position = new Float3((i % 100) * 2f, (i / 100 % 100) * 2f, (i / 10_000) * 2f),
                IsStatic = true,
                Mass = 1f,
            });
            world.EntityManager.AddComponent(entity, new PhysicsCollider { Shape = PhysicsShapeType.Sphere, Radius = 0.5f });
        }

        using var bridge = new PhysicsWorldBridge(world.EntityManager, backend);
        // Two warmup steps settle initial sync and Jitter2's internal lazy caches.
        bridge.Step(1f / 60f);
        bridge.Step(1f / 60f);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < steps; i++) bridge.Step(1f / 60f);
        long elapsed = Stopwatch.GetTimestamp() - start;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        return new PhysicsBatchBenchmarkReport(bodyCount, steps, elapsed, allocated,
            backend.BatchWriteCallCount, backend.BatchReadCallCount);
    }
}
