// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using BenchmarkDotNet.Attributes;
using XEngine.GAS;
using XEngine.Runtime.Resources;

namespace XEngine.Runtime.Benchmarks;

/// <summary>Dense actor acquisition versus pursuit using the same scene, sensors and GAS actors.</summary>
public class Encounter2DBenchmarks
{
    private Scene _scene = null!;
    private CombatBrain2D[] _brains = null!;

    /// <summary>Number of enemies sharing one target.</summary>
    [Params(10, 50, 100)] public int Count;

    /// <summary>All actors are visible, with no filter on the candidate layer.</summary>
    [GlobalSetup]
    public void Setup()
    {
        Application.IsPlaying = true;
        Time.TimeStack.Push(new TimeData { DeltaTime = 1f / 60, UnscaledDeltaTime = 1f / 60 });
        _scene = new Scene();
        _brains = new CombatBrain2D[Count];
        for (int i = 0; i <= Count; i++)
        {
            var go = new GameObject("Fighter");
            go.Transform.Position = new(i == Count ? 0 : 4 + i * .02f, 0, 0);
            go.AddComponent<AbilitySystemComponent>().UpdateMode = GasUpdateMode.Manual;
            go.AddComponent<HitGroup2D>().Team = i == Count ? 1 : 2;
            go.AddComponent<CircleCollider2D>().IsTrigger = true;
            go.AddComponent<Hurtbox2D>();
            go.AddComponent<CombatLife2D>();
            if (i < Count)
            {
                go.AddComponent<Combatant2D>();
                go.AddComponent<CombatMotor2D>();
                go.AddComponent<Perception2D>().ViewAngle = 360;
                var brain = _brains[i] = go.AddComponent<CombatBrain2D>();
                brain.Manual = true;
                brain.ThinkSeconds = .15f;
                brain.InitialDelay = i % 9 / 60f;
            }
            _scene.Add(go);
        }
        _scene.Enable();
        for (int i = 0; i < 90; i++) Pursuit();
        if (_brains[^1].Decision != Decision2D.Chase) throw new InvalidOperationException("Pursuit setup failed");
    }

    /// <summary>All agents request a full scan on the same frame.</summary>
    [Benchmark]
    public void Acquire()
    {
        foreach (var brain in _brains) brain.Senses.Scan();
    }

    /// <summary>One 60 Hz decision tick with real memory and staggered retargeting.</summary>
    [Benchmark]
    public void Pursuit()
    {
        foreach (var brain in _brains) brain.Step(1f / 60);
    }

    /// <summary>Dispose the isolated physics scene.</summary>
    [GlobalCleanup]
    public void Cleanup()
    {
        _scene.Dispose();
        GasWorld.Current.Clear();
        Time.TimeStack.Pop();
    }
}
