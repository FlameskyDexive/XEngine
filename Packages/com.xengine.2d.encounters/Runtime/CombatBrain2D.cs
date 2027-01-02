// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.GAS;
using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>Built-in tactics or external NodePlay control.</summary>
public enum Tactic2D { Melee, Archer, Charger, Defender, Mage, Boss, Graph }
/// <summary>Current decision visible in the AI monitor.</summary>
public enum Decision2D { Idle, Patrol, Chase, Investigate, Return, Retreat, Block, WaitSlot, Strike, Stunned, Blocked, Cooldown, InvalidSkill }

/// <summary>Directional link between authored platform edges. Drop requires a one-way floor.</summary>
[Serializable]
public sealed class PlatformLink2D
{
    /// <summary>World-space takeoff marker.</summary>
    public GameObject? From;
    /// <summary>Landing marker.</summary>
    public GameObject? To;
    /// <summary>Drop through a one-way platform instead of jumping.</summary>
    public bool Drop;
}

/// <summary>Fixed-step combat decisions. All movement, defense and skill execution go through existing actors.</summary>
[ExecutionOrder(-150), AddComponentMenu("2D/AI/Combat Brain")]
[RequireComponent(typeof(Perception2D), typeof(CombatMotor2D))]
public sealed class CombatBrain2D : MonoBehaviour
{
    /// <summary>Choose Graph to run only sensing and let NodePlay issue commands.</summary>
    public Tactic2D Tactic;
    public AssetRef<EnemyProfile2D> Profile;
    public BossPhase2D[] Phases = [];
    public int Phase { get; private set; }
    public event Action<BossPhase2D>? EnterPhase, ExitPhase;
    private BossPhase2D? _stage;
    private float _elapsed, _initialSpeed, _initialRecovery, _initialNavSpeed;
    private bool _initialArmor;
    internal float Lease;
    internal bool Queued;
    internal int LastRequest;
    internal HitGroup2D? Requested;
    public string? RejectedSkill { get; private set; }
    /// <summary>Granted attack ability.</summary>
    public string Skill = "Strike";
    /// <summary>Alternate attack after the boss phase transition.</summary>
    public string Special = "Nova";
    /// <summary>Override range for a boss or mage spell. Zero follows the primary skill.</summary>
    public float SpecialRange;
    /// <summary>Last successfully activated ability.</summary>
    public string LastSkill { get; private set; } = "";
    /// <summary>Idle decision interval relative to the combat interval.</summary>
    public float IdleMultiplier = 2;
    /// <summary>Fraction of maximum health at which the boss changes attacks.</summary>
    public float PhaseThreshold = .5f;
    /// <summary>Maximum casting range.</summary>
    public float Range = 1.4f;
    /// <summary>Ranged retreat distance.</summary>
    public float MinimumRange = 2;
    /// <summary>Recovery between attacks.</summary>
    public float Recovery = .7f;
    /// <summary>Time between near-field decisions.</summary>
    public float ThinkSeconds = .1f;
    /// <summary>Full search interval while tracking a visible target. Zero searches every decision.</summary>
    public float RetargetSeconds = .5f;
    /// <summary>Initial scan offset in seconds for standalone groups. Encounter waves distribute this automatically.</summary>
    public float InitialDelay;
    /// <summary>Limit pursuit to this radius around the spawn point.</summary>
    public float Leash = 14;
    /// <summary>Ordered patrol loop.</summary>
    public GameObject[] PatrolPoints = [];
    /// <summary>Directed jump/drop links. Ignored on top-down grids.</summary>
    public PlatformLink2D[] Links = [];
    public PlatformGraph2D? Platforms;
    /// <summary>Optional visual warning, active during attack startup.</summary>
    public GameObject? Warning;
    /// <summary>Telegraph duration in local seconds.</summary>
    public float Windup = .25f;
    /// <summary>Optional manual control for deterministic stepping tools.</summary>
    public bool Manual;
    /// <summary>Last resolved behaviour.</summary>
    public Decision2D Decision { get; private set; }
    /// <summary>Bound awareness component.</summary>
    public Perception2D Senses { get; private set; } = null!;
    /// <summary>Bound combat motor.</summary>
    public CombatMotor2D Motor { get; private set; } = null!;
    /// <summary>Target locked for the current attack.</summary>
    public HitGroup2D? Engaged { get; private set; }
    /// <summary>Currently executing an ability.</summary>
    public bool Busy => _attack is { IsActive: true } || Motor is { Attacking: true };
    /// <summary>Raised once on entering the boss's second phase.</summary>
    public event Action<CombatBrain2D>? Enraged;
    /// <summary>Boss phase state.</summary>
    public bool PhaseTwo { get; private set; }
    /// <summary>Seconds to next attack.</summary>
    public float Cooldown { get; private set; }
    /// <summary>How many paths have been requested since activation.</summary>
    public int Routes { get; private set; }
    /// <summary>Last GAS rejection reason.</summary>
    public AbilityActivateResult LastCheck { get; private set; }
    /// <summary>Leash anchor.</summary>
    public Float2 Home { get; private set; }
    private AbilitySystemComponent _asc = null!;
    private NavMeshAgent2D? _agent;
    private CharacterController2D? _body;
    private CombatLife2D? _life;
    private Encounter2D? _arena;
    private AbilitySpec? _attack;
    private float _retarget, _think, _warning, _routeDelay, _charge, _linkTime;
    private int _patrol, _slot, _size = 1;
    private bool _returning;
    private Float2 _landing;

    public override void OnEnable()
    {
        Motor = GetComponent<CombatMotor2D>()!;
        Senses = GetComponent<Perception2D>()!;
        _asc = GetComponent<AbilitySystemComponent>()!;
        _body = GetComponent<CharacterController2D>();
        _agent = GetComponent<NavMeshAgent2D>();
        _life = GetComponent<CombatLife2D>();
        Profile.Res?.Apply(this);
        _initialSpeed = Motor.Speed;
        _initialNavSpeed = _agent?.Speed ?? Motor.Speed;
        _initialRecovery = Recovery;
        _initialArmor = GetComponent<HitGroup2D>()?.SuperArmor ?? false;
        RejectedSkill = null;
        Phase = 0;
        _elapsed = 0;
        Home = Transform.Position.XY;
        _think = MathF.Max(0, InitialDelay);
        _retarget = Cooldown = _warning = _routeDelay = _charge = _linkTime = 0;
        Routes = _patrol = 0;
        _slotAttack = _returning = PhaseTwo = false;
        Decision = Decision2D.Idle;
        LastSkill = "";
        LastCheck = default;
        _size = 1;
        _slot = 0;
        SetWarning(false);
    }

    internal void Assign(Encounter2D arena, int index, int count)
    {
        _arena = arena;
        Home = Transform.Position.XY;
        _slot = index;
        _size = Math.Max(1, count);
        _think = ThinkSeconds * (index % 11) / 11f;
    }

    public override void OnDisable()
    {
        SetWarning(false);
        Stop();
        if (Motor is { IsDisposed: false }) { Motor.Guard(Guard2D.Open); Motor.LockTarget = null; }
        _attack = null;
        Engaged = null;
        _arena?.Withdraw(this);
        _arena = null;
        Requested = null;
        Queued = false;
        if (_stage != null)
        {
            Motor.Speed = _initialSpeed;
            if (_agent is { IsDisposed: false }) _agent.Speed = _initialNavSpeed;
            Recovery = _initialRecovery;
            if (GetComponent<HitGroup2D>() is { } group) group.SuperArmor = _initialArmor;
            ExitPhase?.Invoke(_stage);
            _stage = null;
        }
        Senses?.Forget();
    }

    private void SetWarning(bool value)
    {
        if (Warning is { IsDisposed: false } && Warning.Enabled != value) Warning.Enabled = value;
    }

    [HotPath]
    public override void FixedUpdate()
    {
        if (!Manual) Step(Time.FixedDeltaTime);
    }

    /// <summary>Advance local sensors and decisions once. Do not call alongside automatic ticking.</summary>
    [HotPath]
    public void Step(float dt)
    {
        if (!EnabledInHierarchy || Motor is null || Senses is null || _asc is null || _life is { Dying: true } || !float.IsFinite(dt) || dt <= 0) return;
        dt *= ActionClock2D.Rate(_asc.ActionClock);
        if (!Motor.Ready || !(dt > 0))
        {
            Stop();
            if (!Busy) { Engaged = null; SetWarning(false); }
            Decision = Decision2D.Stunned;
            return;
        }
        Senses.Advance(dt);
        if (Senses.Target is null) Motor.LockTarget = null;
        _retarget -= dt;
        _routeDelay -= dt;
        _linkTime -= dt;
        Cooldown = MathF.Max(0, Cooldown - dt);
        if (_warning > 0 && (_warning -= dt) <= 0) SetWarning(false);
        _elapsed += dt;
        while (Tactic == Tactic2D.Boss && _life is { Bound: true } && Phase < Phases.Length)
        {
            var nextPhase = Phases[Phase];
            if (nextPhase == null) { Phase++; continue; }
            if (_life.Current > _life.Maximum * nextPhase.HealthFraction &&
                (nextPhase.AfterSeconds <= 0 || _elapsed < nextPhase.AfterSeconds)) break;
            if (_stage is { } prior)
            {
                _stage = null;
                ExitPhase?.Invoke(prior);
            }
            if (!EnabledInHierarchy || _life.Dying) return;
            Phase++;
            _stage = nextPhase;
            PhaseTwo = _slotAttack = true;
            Motor.Speed = _stage.Speed;
            if (_agent is not null) _agent.Speed = _stage.Speed;
            Recovery = _stage.Recovery;
            if (GetComponent<HitGroup2D>() is { } group)
            {
                group.SuperArmor = _stage.Armor;
                group.GrantProtection(_stage.Invulnerable);
            }
            if (!string.IsNullOrWhiteSpace(_stage.Cue))
                _asc.ExecuteGameplayCue(new GameplayTag(_stage.Cue), new GameplayCueParameters
                {
                    Instigator = _asc,
                    Location = Transform.Position,
                    HasLocation = true,
                    RawMagnitude = Phase
                });
            if (!EnabledInHierarchy || _life.Dying || _stage is null) return;
            EnterPhase?.Invoke(_stage);
            if (!EnabledInHierarchy || _life.Dying) return;
        }
        if (Phases.Length == 0 && Tactic == Tactic2D.Boss && !PhaseTwo && _life is { Bound: true } &&
            _life.Current <= _life.Maximum * PhaseThreshold)
        {
            PhaseTwo = _slotAttack = true;
            Enraged?.Invoke(this);
            if (!EnabledInHierarchy || _life.Dying) return;
        }
        if (Busy)
        {
            if (Tactic == Tactic2D.Charger && _warning <= 0 && _charge > 0)
            {
                _charge -= dt;
                if (_body is { IsOnWall: true }) { _attack?.CancelAbility(); Stop(); }
                else if (_charge > 0) Motor.Move(Motor.Facing);
                else Stop();
            }
            return;
        }
        SetWarning(false);
        if (Engaged is not null && Tactic == Tactic2D.Charger) Stop();
        if (Engaged is not null) _arena?.Withdraw(this);
        Engaged = null;
        if ((_think -= dt) > 0) return;
        Senses.Facing = Motor.Facing;
        if (_retarget <= 0 || !Senses.Track())
        {
            if (_arena is not null && !_arena.AllowScan(this)) { Stop(); return; }
            Senses.Scan();
            _retarget = RetargetSeconds;
        }
        _think = MathF.Max(.016f, ThinkSeconds) * (Senses.Target is null ? MathF.Max(1, IdleMultiplier) : 1);
        if (Tactic == Tactic2D.Graph) return;
        Motor.Guard(Guard2D.Open);
        var pos = Transform.Position.XY;
        if (Leash > 0 && Float2.Distance(Home, pos) > Leash) _returning = true;
        if (_returning)
        {
            Motor.LockTarget = null;
            Senses.Forget();
            if (Float2.Distance(pos, Home) > .35f) { Go(Home, Decision2D.Return); return; }
            _returning = false;
        }
        if (Senses.Target is null)
        {
            Motor.LockTarget = null;
            Patrol();
            return;
        }
        if (!Senses.Visible)
        {
            Motor.LockTarget = null;
            Go(Senses.LastKnown, Decision2D.Investigate);
            return;
        }
        Face();
        var delta = Senses.LastKnown - pos;
        float distance = Float2.Length(delta);
        string next = (PhaseTwo || Tactic == Tactic2D.Mage) && _slotAttack && !string.IsNullOrEmpty(Special) ? Special : Skill;
        if (_stage is not null) next = PickSkill(_stage.Skills, distance);
        if (next != Skill && (!ReadySkill(next) || (distance > Reach(next) && distance <= Range)))
        {
            RejectedSkill = next;
            next = Skill;
        }
        if (distance > Reach(next))
        {
            Float2 goal = Senses.LastKnown;
            if (_size > 1 && _body?.MotionMode == CharacterMotionMode2D.TopDown && Tactic is Tactic2D.Melee or Tactic2D.Defender)
            {
                var (s, c) = MathF.SinCos(_slot * 2 * MathF.PI / _size);
                goal += new Float2(c, s) * Range * .65f;
            }
            else if (_size > 1 && _body?.MotionMode == CharacterMotionMode2D.TopDown && Tactic is Tactic2D.Archer or Tactic2D.Mage)
            {
                var normal = delta / MathF.Max(.01f, distance);
                goal += new Float2(normal.Y, -normal.X) * ((_slot % 2 == 0 ? 1 : -1) * Range * .45f);
            }
            Go(goal, Decision2D.Chase);
            return;
        }
        if (Tactic is Tactic2D.Archer or Tactic2D.Mage && distance < MinimumRange && Cooldown > 0)
        {
            KeepDistance();
            return;
        }
        Stop();
        if (Tactic == Tactic2D.Defender && Cooldown > .12f)
        {
            Motor.Guard(Guard2D.Block);
            Decision = Decision2D.Block;
            return;
        }
        if (!Use(next) && next != Skill && Decision != Decision2D.WaitSlot) Use(Skill);
    }

    private bool _slotAttack;
    private bool ReadySkill(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || _asc.Abilities.FindByName(name) is not { } spec)
        { Decision = Decision2D.InvalidSkill; return false; }
        LastCheck = spec.CanActivate(Senses.Target?.GetComponent<AbilitySystemComponent>());
        return LastCheck == AbilityActivateResult.Success;
    }

    private string PickSkill(PhaseSkill2D[] options, float distance)
    {
        float sum = 0;
        string choice = Skill;
        foreach (var option in options)
        {
            if (option == null || option.Weight <= 0 || distance > Reach(option.Name) || !ReadySkill(option.Name)) continue;
            sum += option.Weight;
            if (System.Random.Shared.NextSingle() * sum < option.Weight) choice = option.Name;
        }
        return choice;
    }

    private float Reach(string name)
    {
        if (_stage != null)
            foreach (var s in _stage.Skills)
                if (s != null && s.Name == name && s.Range > 0) return s.Range;
        return SpecialRange > 0 && name == Special ? SpecialRange : Range;
    }

    /// <summary>Query GAS, local recovery and target visibility without consuming a slot.</summary>
    public bool CanUse(string name)
    {
        if (_life is { Dying: true } || !EnabledInHierarchy || Cooldown > 0 || !Motor.Ready || Busy) { Decision = Decision2D.Cooldown; return false; }
        if (Senses.Target is not { EnabledInHierarchy: true } target || !Senses.Visible || !Senses.Selectable(target) ||
            Float2.Distance(Transform.Position.XY, target.Transform.Position.XY) > Reach(name)) return false;
        var ability = string.IsNullOrWhiteSpace(name) ? null : _asc.Abilities.FindByName(name);
        if (ability == null) { Decision = Decision2D.InvalidSkill; return false; }
        LastCheck = ability.CanActivate(target.GetComponent<AbilitySystemComponent>());
        if (LastCheck != AbilityActivateResult.Success) { Decision = Decision2D.Cooldown; return false; }
        return true;
    }

    /// <summary>Acquire an attack slot and request the named action through the motor.</summary>
    public bool Use(string name)
    {
        if (!CanUse(name)) return false;
        if (_arena is not null && !_arena.Admit(this, Senses.Target!)) { Decision = Decision2D.WaitSlot; return false; }
        Stop();
        Face();
        if (!Motor.Cast(name)) { _arena?.Withdraw(this); RejectedSkill = name; return false; }
        _arena?.RecordAttack();
        LastSkill = name;
        Engaged = Senses.Target;
        _attack = _asc.Abilities.FindByName(name);
        Cooldown = MathF.Max(.01f, Recovery) * (PhaseTwo && _stage == null ? .55f : 1);
        _slotAttack = !_slotAttack;
        _warning = Windup;
        _charge = .28f;
        SetWarning(_warning > 0);
        Decision = Decision2D.Strike;
        return true;
    }

    /// <summary>Face the current visible target.</summary>
    public void Face()
    {
        Motor.LockTarget = Senses.Visible ? Senses.Target : null;
        Motor.Aim(Senses.LastKnown - Transform.Position.XY);
    }

    /// <summary>Stop both direct motion and navigation.</summary>
    public void Stop()
    {
        if (_agent is { IsDisposed: false }) _agent.IsStopped = true;
        if (Motor is { IsDisposed: false }) { Motor.Navigating = false; Motor.Move(default); }
    }

    /// <summary>Patrol the next authored point.</summary>
    public void Patrol()
    {
        if (PatrolPoints.Length == 0) { Stop(); Decision = Decision2D.Idle; return; }
        _patrol %= PatrolPoints.Length;
        var point = PatrolPoints[_patrol];
        if (point is not { IsDisposed: false } || Go(point.Transform.Position.XY, Decision2D.Patrol)) _patrol = (_patrol + 1) % PatrolPoints.Length;
    }

    /// <summary>Reposition in the preferred ranged band.</summary>
    public bool KeepDistance()
    {
        var away = Transform.Position.XY - Senses.LastKnown;
        float distance = Float2.Length(away);
        if (distance >= MinimumRange && distance <= Range) { Stop(); return true; }
        var dir = distance > .001f ? away / distance : -Motor.Facing;
        return Go(Senses.LastKnown + dir * ((MinimumRange + Range) * .5f), Decision2D.Retreat);
    }

    /// <summary>Move via a weighted grid or traverse directional platform links using the character controller.</summary>
    public bool Go(Float2 point, Decision2D decision)
    {
        Decision = decision;
        var pos = Transform.Position.XY;
        if (Float2.Distance(point, pos) < .22f) { Stop(); return true; }
        if (_agent is { EnabledInHierarchy: true, Grid: not null } && _body?.MotionMode != CharacterMotionMode2D.Platformer)
        {
            Motor.Move(default);
            Motor.Navigating = true;
            _agent.IsStopped = false;
            if (_routeDelay <= 0)
            {
                _routeDelay = MathF.Max(.08f, _agent.RepathInterval);
                Routes++;
                if (!_agent.SetDestination(new(point.X, point.Y, Transform.Position.Z)))
                {
                    _agent.ResetPath();
                    Decision = Decision2D.Blocked;
                }
            }
            if (_agent.IsBlocked) Decision = Decision2D.Blocked;
            return false;
        }
        bool jump = false, drop = false;
        if (_body?.MotionMode == CharacterMotionMode2D.Platformer)
        {
            if (_linkTime > 0) point = _landing;
            else if (Platforms is { EnabledInHierarchy: true } graph && _body.IsGrounded &&
                     graph.Route(pos, point, Motor, out var launch, out var landing, out bool through, out float duration))
            {
                Routes++;
                point = launch;
                if (duration > 0 && MathF.Abs(launch.X - pos.X) < .3f)
                {
                    _landing = point = landing;
                    _linkTime = duration;
                    drop = through;
                    jump = !drop;
                }
            }
            else if (MathF.Abs(point.Y - pos.Y) > .6f)
            {
                float best = float.PositiveInfinity;
                PlatformLink2D? selected = null;
                foreach (var link in Links)
                {
                    if (link?.From is not { IsDisposed: false } || link.To is not { IsDisposed: false }) continue;
                    var a = link.From.Transform.Position.XY;
                    var b = link.To.Transform.Position.XY;
                    if (MathF.Abs(a.Y - pos.Y) > .7f || MathF.Abs(b.Y - point.Y) >= MathF.Abs(pos.Y - point.Y)) continue;
                    float score = Float2.Distance(a, pos) + Float2.Distance(b, point);
                    if (score < best) { selected = link; best = score; }
                }
                if (selected != null)
                {
                    point = selected.From!.Transform.Position.XY;
                    if (MathF.Abs(point.X - pos.X) < .35f && _body.IsGrounded)
                    {
                        _landing = point = selected.To!.Transform.Position.XY;
                        _linkTime = .55f;
                        drop = selected.Drop;
                        jump = !drop;
                    }
                }
            }
            if (_body.IsOnWall && _body.IsGrounded) jump = true;
            point.Y = pos.Y;
        }
        var move = point - pos;
        Motor.Move(move / MathF.Max(.001f, Float2.Length(move)), jump, drop);
        if (!Senses.Visible) Motor.Aim(move);
        return false;
    }

    public override void DrawGizmosSelected()
    {
        Debug.DrawWireCircle(Transform.Position, Float3.UnitZ, Range, Color.Red);
        Debug.DrawWireCircle(new(Home.X, Home.Y, Transform.Position.Z), Float3.UnitZ, Leash, Color.Yellow);
        foreach (var link in Links)
            if (link?.From is { IsDisposed: false } && link.To is { IsDisposed: false }) Debug.DrawLine(link.From.Transform.Position, link.To.Transform.Position, Color.Blue);
    }
}
