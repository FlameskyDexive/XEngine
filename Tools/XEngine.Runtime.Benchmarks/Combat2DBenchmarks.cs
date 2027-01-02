// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using BenchmarkDotNet.Attributes;

using XEngine.GAS;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Runtime.Benchmarks;

/// <summary>Warm CPU combat queries, GAS execution and feedback. No graphics device required.</summary>
public class Combat2DBenchmarks
{
    private Scene _scene = null!;
    private Hitbox2D _box = null!;
    private HitGroup2D _hero = null!, _target = null!;
    private GasProjectileRunner _shots = null!;
    private readonly GasProjectileDef _shot = new()
    {
        UseXY = true,
        Continuous2D = true,
        MoveSpeed = 120,
        TargetCatcher = new CatchCircle2D { Radius = .08f },
        DamageEndSeconds = 1
    };
    private GameplayEffectAsset _damage = null!;
    private AbilitySystemComponent _asc = null!;
    private bool _left;

    /// <summary>Number of targets or independent shots in the batch.</summary>
    [Params(1, 10, 100, 500)] public int Count;

    /// <summary>Populate an isolated collision world.</summary>
    [GlobalSetup]
    public void Setup()
    {
        Application.IsPlaying = true;
        Time.TimeStack.Push(new TimeData { DeltaTime = 1f / 60, UnscaledDeltaTime = 1f / 60 });
        _scene = new Scene();
        var actor = new GameObject("Attacker");
        _hero = actor.AddComponent<HitGroup2D>();
        _asc = actor.AddComponent<AbilitySystemComponent>();
        _box = actor.AddComponent<Hitbox2D>();
        _box.Reserve(Count + 1);
        _box.HitStop = _box.Knockback = 0;
        _box.Size = new(2, 1);
        _scene.Add(actor);
        for (int n = 0; n < Count; n++)
        {
            var go = new GameObject("Target");
            go.Transform.Position = new(.5f + n % 25 * .04f, n / 25 * .06f, 0);
            go.AddComponent<CircleCollider2D>().Radius = .025f;
            _target = go.AddComponent<HitGroup2D>();
            _target.FlashSprite = go.AddComponent<SpriteRenderer>();
            go.AddComponent<Hurtbox2D>();
            go.AddComponent<AbilitySystemComponent>().AddAttributeSet<Stats>();
            _scene.Add(go);
        }
        _scene.Enable();
        _damage = new GameplayEffectAsset { EffectName = "Strike" };
        _damage.Modifiers.Add(new GameplayEffectModifier
        {
            Attribute = new AttributeRef("Actor", "HP"),
            Operation = AttributeModifierOp.Add,
            Magnitude = new(-1)
        });
        _asc.GrantAbility(new TimelineAbility("Cycle", 60, 60));
        _shots = new GasProjectileRunner(Count);
        _shots.Reserve(Count + 1);
        for (int i = 0; i < Count; i++) _shots.Spawn(_asc, _shot, new Float3(0, -1, 0), Float3.UnitX);
        _shots.Clear();
    }

    private sealed class Stats : AttributeSet
    {
        public Stats() : base("Actor") => RegisterAttribute("HP", 1000);
    }

    /// <summary>Overlapping melee contacts without effects.</summary>
    [Benchmark] public int Overlap() => Strike(false);
    /// <summary>One real GAS damage modifier per accepted target.</summary>
    [Benchmark] public int Damage() => Strike(true);

    private int Strike(bool damage)
    {
        _box.Shape = AttackShape2D.Circle;
        _box.Radius = 3;
        if (damage) _box.Effect = _damage;
        else _box.Effect = default;
        _box.Open();
        _box.Sample(1);
        return _box.Hits;
    }

    /// <summary>Large arc rotating between two sampled poses.</summary>
    [Benchmark]
    public int Blade()
    {
        _box.Shape = AttackShape2D.Blade;
        _box.Radius = .04f;
        _box.Open();
        _box.Sample(0);
        _hero.Transform.LocalEulerAngles = new(0, 0, (_left = !_left) ? 80 : -80);
        _box.Sample(1);
        return _box.Hits;
    }

    /// <summary>Spawn, advance a fast volley and release pooled instances.</summary>
    [Benchmark]
    public void Projectiles()
    {
        for (int i = 0; i < Count; i++) _shots.Spawn(_asc, _shot, Float3.Zero, Float3.UnitX);
        _shots.Tick(1f / 60);
        _shots.Clear();
    }

    /// <summary>Batch sequential action frames, including normal expiry and activation.</summary>
    [Benchmark]
    public void Timeline()
    {
        for (int i = 0; i < Count; i++)
        {
            if (!_asc.Abilities.FindByName("Cycle")!.IsActive) _asc.Abilities.TryActivateAbility("Cycle");
            _asc.TickSimulation(1f / 60);
        }
    }

    /// <summary>Open contact and flash updates without GPU rendering.</summary>
    [Benchmark]
    public void Feedback()
    {
        var result = new HitResult2D(_hero, _target, default, Float2.UnitX, Guard2D.Open, 0, 0);
        for (int i = 0; i < Count; i++) { _target.Receive(result, 0, 0); _target.Update(); }
    }

    /// <summary>Release all benchmark state.</summary>
    [GlobalCleanup]
    public void Cleanup()
    {
        _damage.Dispose();
        _scene.Dispose();
        GasWorld.Current.Clear();
        Time.TimeStack.Pop();
    }
}
