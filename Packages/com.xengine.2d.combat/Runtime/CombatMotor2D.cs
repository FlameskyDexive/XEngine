// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.GAS;
using XEngine.InputSystem;
using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>Shared player, AI and replay commands. Bind the pivot above the character's weapons.</summary>
[ExecutionOrder(-50), AddComponentMenu("2D/Combat/Motor")]
[RequireComponent(typeof(Combatant2D))]
public sealed class CombatMotor2D : MonoBehaviour
{
    /// <summary>Optional child to turn without rotating the physics body.</summary>
    public GameObject? Pivot;
    /// <summary>Target used for aim and ability activation context.</summary>
    public HitGroup2D? LockTarget;
    /// <summary>Maximum movement speed.</summary>
    public float Speed = 4;
    /// <summary>Platform jump velocity.</summary>
    public float JumpSpeed = 9;
    /// <summary>Downward acceleration in platform mode.</summary>
    public float Gravity = 18;
    /// <summary>Dodge duration in action seconds.</summary>
    public float DodgeSeconds = .13f;
    /// <summary>Dodge speed.</summary>
    public float DodgeSpeed = 13;
    /// <summary>Navigation has taken ownership of horizontal motion.</summary>
    public bool Navigating { get; set; }
    /// <summary>Current normalized aim.</summary>
    public Float2 Facing { get; private set; } = new(1, 0);
    /// <summary>Can accept movement and ability requests.</summary>
    public bool Ready => EnabledInHierarchy && _asc is { EnabledInHierarchy: true, HitStopRemaining: <= 0 }
        && ActionClock2D.Rate(_asc.ActionClock) > 0 && _group is not { StunRemaining: > 0 } && _dodge <= 0 && !GasWorld.Current.IsPaused;
    /// <summary>Whether a timeline controls the current weapon.</summary>
    public bool Attacking => _actor is { Frame: >= 0 };
    private Combatant2D? _actor;
    private HitGroup2D? _group;
    private AbilitySystemComponent? _asc;
    private CharacterController2D? _body;
    private Float2 _walk;
    private float _vertical, _dodge;
    private bool _jump, _ownsGuard;
    private Guard2D _original;

    public override void OnEnable()
    {
        _asc = GetComponent<AbilitySystemComponent>();
        _actor = GetComponent<Combatant2D>();
        _body = GetComponent<CharacterController2D>();
        _group = GetComponent<HitGroup2D>();
    }

    /// <summary>Retained until replaced. Discrete jump and drop requests are consumed once.</summary>
    public void Move(Float2 direction, bool jump = false, bool drop = false)
    {
        _walk = direction / MathF.Max(1, Float2.Length(direction));
        _jump |= jump;
        if (drop && Ready && _body is { EnabledInHierarchy: true }) _body.DropThrough();
    }

    /// <summary>Face the actor's target or fallback direction, respecting the current swing.</summary>
    public void Aim(Float2 direction)
    {
        if (!Ready || Attacking) return;
        if (LockTarget is { EnabledInHierarchy: true }) direction = LockTarget.Transform.Position.XY - Transform.Position.XY;
        if (_body is { MotionMode: CharacterMotionMode2D.Platformer }) direction.Y = 0;
        float length = Float2.Length(direction);
        if (length < 1e-5f) return;
        Facing = direction / length;
        if (Pivot is { IsDisposed: false }) Pivot.Transform.LocalEulerAngles =
            new(0, 0, MathF.Atan2(Facing.Y, Facing.X) * Maths.Rad2Deg);
    }

    private AbilityActivationContext Context() => new()
    {
        AimOrigin = Transform.Position,
        AimDirection = new(Facing.X, Facing.Y, 0),
        Target = LockTarget is { EnabledInHierarchy: true } ? LockTarget.GetComponent<AbilitySystemComponent>() : null
    };

    /// <summary>Submit a normal buffered GAS input.</summary>
    public bool Press(int input) => Ready && _asc!.Abilities.TryTriggerInput(input, Context());

    /// <summary>Request a named GAS skill under the same action lock.</summary>
    public bool Cast(string name) => Ready && !Attacking && _asc!.Abilities.TryActivateAbility(name, Context());

    /// <summary>Start a cancellable invulnerable dash.</summary>
    public bool Dodge()
    {
        if (!Ready || (Attacking && !_actor!.CanCancel) || DodgeSeconds <= 0) return false;
        _asc!.Abilities.ClearInputBuffer();
        if (_actor is { IsDisposed: false }) _actor.Interrupt();
        _dodge = DodgeSeconds;
        SetGuard(Guard2D.Invulnerable);
        return true;
    }

    /// <summary>Hold block or parry. Open releases only guards acquired by this motor.</summary>
    public void Guard(Guard2D value)
    {
        if (_dodge > 0) return;
        if (value == Guard2D.Open) RestoreGuard();
        else if (Ready && !Attacking) SetGuard(value);
    }

    private void SetGuard(Guard2D value)
    {
        if (_group is null) return;
        if (!_ownsGuard) _original = _group.Guard;
        _ownsGuard = true;
        _group.Guard = value;
    }

    private void RestoreGuard()
    {
        if (_ownsGuard && _group is { IsDisposed: false }) _group.Guard = _original;
        _ownsGuard = false;
    }

    [HotPath]
    public override void FixedUpdate()
    {
        if (_asc is not { EnabledInHierarchy: true, HitStopRemaining: <= 0 } || GasWorld.Current.IsPaused) return;
        float dt = Time.FixedDeltaTime * ActionClock2D.Rate(_asc.ActionClock);
        if (dt <= 0) return;
        bool dash = _dodge > 0;
        Float2 velocity = dash ? Facing * DodgeSpeed : Ready ? _walk * Speed : Float2.Zero;
        if (dash && (_dodge -= dt) <= 0) RestoreGuard();
        if (_body is not { EnabledInHierarchy: true } || Navigating) return;
        if (_body.MotionMode == CharacterMotionMode2D.Platformer)
        {
            if (_body.IsGrounded) _vertical = _jump && Ready ? JumpSpeed : 0;
            _vertical -= Gravity * dt;
            velocity.Y = _vertical;
        }
        _jump = false;
        _body.Move(velocity * dt, dt);
        if (_body.IsOnCeiling) _vertical = 0;
    }

    public override void OnDisable() => ResetCommands();

    /// <summary>Clear queued movement, guard and dodge when reusing a live actor.</summary>
    public void ResetCommands()
    {
        RestoreGuard();
        LockTarget = null;
        _walk = default;
        _dodge = _vertical = 0;
        Navigating = _jump = false;
    }
}

/// <summary>Optional action map adapter. Button edges are retained across render and fixed updates.</summary>
[ExecutionOrder(-100), AddComponentMenu("2D/Combat/Player Commands")]
[RequireComponent(typeof(CombatMotor2D))]
public sealed class CombatPlayer2D : MonoBehaviour
{
    /// <summary>Input System component. Defaults to the same GameObject.</summary>
    public PlayerInput? Player;
    /// <summary>GAS binding for Attack.</summary>
    public int AttackInput;
    /// <summary>GAS binding for Skill.</summary>
    public int SkillInput = 1;
    private CombatMotor2D? _motor;
    private Float2 _move, _aim;
    private bool _attack, _skill, _jump, _dodge, _block, _parry;

    public override void OnEnable()
    {
        if (Player is not { IsDisposed: false }) Player = GetComponent<PlayerInput>();
        _motor = GetComponent<CombatMotor2D>();
    }

    public override void Update()
    {
        if (Player is not { EnabledInHierarchy: true, Actions: { } map }) { Clear(); return; }
        _move = ReadVector(map.FindAction("Move"));
        _aim = ReadVector(map.FindAction("Aim"));
        _jump |= map.FindAction("Jump")?.WasPressedThisFrame() == true;
        _dodge |= map.FindAction("Dodge")?.WasPressedThisFrame() == true;
        _attack |= map.FindAction("Attack")?.WasPressedThisFrame() == true;
        _skill |= map.FindAction("Skill")?.WasPressedThisFrame() == true;
        _block = map.FindAction("Block")?.IsPressed() == true;
        _parry = map.FindAction("Parry")?.IsPressed() == true;
    }

    public override void FixedUpdate()
    {
        if (_motor is not { EnabledInHierarchy: true } || GasWorld.Current.IsPaused) { Clear(); return; }
        if (!_motor.Ready) return;
        _motor.Move(_move, _jump);
        _motor.Aim(_aim == default ? _move : _aim);
        _motor.Guard(_parry ? Guard2D.Parry : _block ? Guard2D.Block : Guard2D.Open);
        if (_dodge) _motor.Dodge();
        if (_attack) _motor.Press(AttackInput);
        if (_skill) _motor.Press(SkillInput);
        _jump = _dodge = _attack = _skill = false;
    }

    // An incomplete action map can still have its default scalar bindings.
    private static Float2 ReadVector(InputAction? action) =>
        action is { Enabled: true } && action.ReadValueAsObject() is Float2 vector ? vector : default;

    private void Clear()
    {
        _move = _aim = default;
        _jump = _dodge = _attack = _skill = _block = _parry = false;
    }

    public override void OnDisable()
    {
        Clear();
        if (_motor is not { IsDisposed: false }) return;
        _motor.Move(default);
        _motor.Guard(Guard2D.Open);
    }
}
