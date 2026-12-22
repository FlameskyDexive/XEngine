// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;

using Jitter2.Collision.Shapes;
using Jitter2.LinearMath;

using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.Runtime.Benchmarks;

/// <summary>
/// Steady-state 3D physics dispatch and query costs. Targets (validated by
/// <c>PhysicsPerfTests</c> in Release): empty / no-listener <c>Dispatch</c> 0 B;
/// layer-masked <c>Raycast</c> 0 B.
/// </summary>
[MemoryDiagnoser]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
[CategoriesColumn]
public class PhysicsBenchmarks
{
    private PhysicsWorld _empty = null!;
    private PhysicsWorld _noListeners = null!;
    private PhysicsWorld _query = null!;
    private LayerMask _mask;
    private Float3 _origin;
    private Float3 _down;

    [GlobalSetup]
    public void Setup()
    {
        _mask = LayerMask.Everything;
        _origin = new Float3(0, 5, 0);
        _down = new Float3(0, -1, 0);

        _empty = new PhysicsWorld();
        _empty.UseMultithreading = false;

        _noListeners = new PhysicsWorld();
        _noListeners.UseMultithreading = false;
        var a = _noListeners.World.CreateRigidBody();
        a.AddShape(new BoxShape(1f));
        a.Position = JVector.Zero;
        var b = _noListeners.World.CreateRigidBody();
        b.AddShape(new BoxShape(1f));
        b.Position = new JVector(0.5f, 0f, 0f);
        _noListeners.World.Step(1f / 60f, multiThread: false);

        _query = new PhysicsWorld();
        _query.UseMultithreading = false;
        var box = _query.World.CreateRigidBody();
        box.AddShape(new BoxShape(1f));
        box.Position = JVector.Zero;
        _query.World.Step(1f / 60f, multiThread: false);

        for (int i = 0; i < 8; i++)
        {
            _empty.ContactEvents.Dispatch(_empty.World);
            _noListeners.ContactEvents.Dispatch(_noListeners.World);
            _query.Raycast(_origin, _down, 10f, _mask);
        }
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _empty.World.Dispose();
        _noListeners.World.Dispose();
        _query.World.Dispose();
    }

    [Benchmark]
    [BenchmarkCategory("Dispatch")]
    public void Dispatch_EmptyWorld() => _empty.ContactEvents.Dispatch(_empty.World);

    [Benchmark]
    [BenchmarkCategory("Dispatch")]
    public void Dispatch_NoListeners() => _noListeners.ContactEvents.Dispatch(_noListeners.World);

    [Benchmark]
    [BenchmarkCategory("Query")]
    public bool Raycast_LayerMask() => _query.Raycast(_origin, _down, 10f, _mask);
}
