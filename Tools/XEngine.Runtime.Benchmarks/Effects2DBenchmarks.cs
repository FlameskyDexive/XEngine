// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using BenchmarkDotNet.Attributes;
using XEngine.Runtime.ParticleSystem;
using XEngine.Runtime.ParticleSystem.Modules;
using XEngine.Runtime.Resources;

namespace XEngine.Runtime.Benchmarks;

/// <summary>Fixed live population. Measure simulation only, excluding emission, rendering and asset resolution.</summary>
public class Effects2DBenchmarks
{
    private Scene _scene = null!;
    private ParticleSystemComponent _particles = null!;

    /// <summary>Live particles per fixed step.</summary>
    [Params(0, 1, 64, 1024)] public int Count;

    /// <summary>A long-lived stream bounces between two static colliders.</summary>
    [GlobalSetup]
    public void Setup()
    {
        Application.IsPlaying = true;
        _scene = new Scene();
        foreach (float y in new[] { -2f, 2f })
        {
            var wall = new GameObject("Wall");
            wall.Transform.Position = new(0, y, 0);
            wall.AddComponent<BoxCollider2D>().Size = new(128, .25f);
            _scene.Add(wall);
        }
        _scene.Enable();
        var emitter = new GameObject("Emitter");
        _particles = emitter.AddComponent<ParticleSystemComponent>();
        _particles.Enabled = false; // No GPU quad in this CPU benchmark.
        _scene.Add(emitter);
        _particles.MaxParticles = Count;
        _particles.Duration = 1e8f; // Do not split steps at the end of a short emission cycle.
        _particles.Emission.ShapeEnabled = false;
        _particles.Initial.StartSpeed = new(7.5f);
        _particles.Initial.StartLifetime = new(1e8f);
        _particles.Collision.Mode = CollisionMode.World2D;
        _particles.Collision.Dampen = 0;
        _particles.Collision.Bounce = 1;
        _particles.UV.Enabled = true;
        _particles.UV.Mode = UVAnimationMode.Sprites;
        _particles.UV.Sprites = new AssetRef<Sprite>[8];
        _particles.RandomSeed = 123;
        _particles.Play();
        _particles.Emit(Count);
        if (Count > 0)
        {
            bool hit = false;
            for (int i = 0; i < 32; ++i)
            {
                FramesWithPhysics();
                hit |= _particles.Collision.CollidedSeeds.Count == Count;
            }
            if (!hit) throw new InvalidOperationException("Wall not registered in the scene.");
        }
    }

    /// <summary>Fixed step with only sprite animation.</summary>
    [Benchmark(Baseline = true)]
    public void Frames()
    {
        _particles.Collision.Enabled = false;
        _particles.Simulate(1f / 60);
    }

    /// <summary>Same parameters with native circle sweeps.</summary>
    [Benchmark]
    public void FramesWithPhysics()
    {
        _particles.Collision.Enabled = true;
        _particles.Simulate(1f / 60);
    }

    /// <summary>Release all scene state after each case.</summary>
    [GlobalCleanup]
    public void Cleanup()
    {
        try
        {
            if (_particles.ParticleCount != Count || _particles.Collision.Enabled &&
                (_particles.Collision.CastCount2D != Count || Count > 0 && MathF.Abs(_particles.Particles[0].Position.Y) > 2))
                throw new InvalidOperationException("Expected a fixed population and one sweep per moving particle.");
        }
        finally { _scene.Dispose(); }
    }
}
