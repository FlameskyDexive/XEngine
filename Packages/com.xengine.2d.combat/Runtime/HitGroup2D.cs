// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.CameraRig;
using XEngine.GAS;
using XEngine.Runtime.ParticleSystem;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>Guard result. Invulnerable contacts do not consume the current attack.</summary>
public enum Guard2D { Open, Block, Parry, Invulnerable }

/// <summary>Contact on the receiving group. Point and normal are in world coordinates.</summary>
public readonly record struct HitResult2D(HitGroup2D Source, HitGroup2D Target, Float2 Point, Float2 Normal,
    Guard2D Guard, int AttackId, int Frame);

/// <summary>One receiving identity per actor. Damage rules are supplied by a GAS effect or the Hit event.</summary>
[AddComponentMenu("2D/Combat/Hit Group")]
public sealed class HitGroup2D : MonoBehaviour, IProjectileReceiver2D
{
    /// <summary>Zero is neutral. Nonzero matching teams ignore each other.</summary>
    public int Team;
    /// <summary>Persistent guard state, independent of temporary animation invulnerability.</summary>
    public Guard2D Guard;
    /// <summary>Interrupt and lock actions for this many local seconds on an open hit. Zero disables.</summary>
    public float StunDuration;
    /// <summary>Keep the active ability and ignore stun while still taking damage.</summary>
    public bool SuperArmor;
    /// <summary>Optional protection after an unguarded impact in local seconds.</summary>
    public float InvulnerabilityAfterHit;
    /// <summary>Remaining action lock after hit stop.</summary>
    public float StunRemaining { get; private set; }
    /// <summary>Remaining protection granted by a previous hit.</summary>
    public float RecoveryRemaining { get; private set; }
    /// <summary>Guard, action and post-hit immunity combined.</summary>
    public bool Invulnerable => Protected || RecoveryRemaining > 0 || Guard == Guard2D.Invulnerable;
    /// <summary>Common faction and immunity test for melee, projectiles and area skills.</summary>
    public bool CanReceive(HitGroup2D? attacker) => EnabledInHierarchy && !Invulnerable &&
        !ReferenceEquals(attacker, this) && (attacker is null || Team == 0 || attacker.Team != Team);

    bool IProjectileReceiver2D.AcceptProjectile(IAbilitySystemComponent source, out bool blocked)
    {
        blocked = Guard is Guard2D.Block or Guard2D.Parry;
        return CanReceive(source.OwnerGameObject?.GetComponent<HitGroup2D>());
    }
    /// <summary>Actor-local clock for particle, animation and ribbon playback.</summary>
    public ActionClock2D? Clock;
    /// <summary>Default open-hit profile. Individual weapons can override it.</summary>
    public AssetRef<HitFeedbackProfile2D> Feedback;
    /// <summary>Optional alternate feedback for blocked attacks.</summary>
    public AssetRef<HitFeedbackProfile2D> BlockFeedback;
    /// <summary>Optional alternate feedback for parries.</summary>
    public AssetRef<HitFeedbackProfile2D> ParryFeedback;
    /// <summary>Optional feedback renderer.</summary>
    public SpriteRenderer? FlashSprite;
    /// <summary>Flash tint, restored even if the component is disabled early.</summary>
    public Color FlashColor = new(3,3,3,1);
    /// <summary>Unscaled flash duration in seconds.</summary>
    public float FlashTime = .075f;
    /// <summary>Optional dedicated world-space impact burst.</summary>
    public ParticleSystemComponent? Sparks;
    /// <summary>Optional light at the point of contact.</summary>
    public Light2D? FlashLight;
    /// <summary>Optional listener-compatible camera impulse.</summary>
    public CameraRigImpulseSource? Shake;
    /// <summary>Optional sound configured on the receiver.</summary>
    public AudioSource? Audio;
    /// <summary>Invoked once per accepted contact, including blocks and parries.</summary>
    public event Action<HitResult2D>? Hit;
    internal bool Protected;
    private float _flash;
    private Color _previous;
    private bool _lit;
    private Float3 _lightPosition;
    private Float2 _push;
    private CharacterController2D? _controller;
    private SpriteRenderer? _flashed;
    private Light2D? _light;

    /// <summary>Apply the same local pause to the ability runner and the visual clock.</summary>
    public void Freeze(float seconds)
    {
        if (!(seconds > 0)) return;
        if (GetComponent<AbilitySystemComponent>() is { EnabledInHierarchy: true } asc)
        {
            asc.ActionClock ??= Clock;
            asc.TriggerHitStop(seconds);
        }
        else Clock?.Freeze(seconds);
    }

    /// <summary>Play feedback for an already resolved contact, including projectile impacts.</summary>
    public void Receive(in HitResult2D result, float impulse, float hitStop, HitFeedbackProfile2D? profile = null)
    {
        if (result.Guard == Guard2D.Invulnerable || !CanReceive(result.Source)) return;
        if (result.Guard == Guard2D.Open)
        {
            RecoveryRemaining = MathF.Max(0, InvulnerabilityAfterHit);
            if (!SuperArmor && StunDuration > 0)
            {
                StunRemaining = MathF.Max(StunRemaining, StunDuration);
                GetComponent<AbilitySystemComponent>()?.Abilities.CancelAllAbilities();
            }
        }
        if (result.Guard == Guard2D.Block) profile = BlockFeedback.Res ?? profile;
        if (result.Guard == Guard2D.Parry) profile = ParryFeedback.Res ?? profile;
        profile ??= Feedback.Res;
        if (profile is { FreezeSeconds: >= 0 }) hitStop = profile.FreezeSeconds;
        impulse *= profile?.KnockbackScale ?? 1;
        Float3 point = new(result.Point.X, result.Point.Y, Transform.Position.Z);
        Freeze(hitStop);
        result.Source.Freeze(hitStop);
        if (result.Guard == Guard2D.Open && impulse > 0)
        {
            Float2 force = result.Normal * -impulse;
            if (GetComponent<Rigidbody2D>() is { BodyType: RigidbodyType2D.Dynamic } body) body.AddImpulse(force);
            else if ((_controller = GetComponent<CharacterController2D>()) is not null) _push += force;
        }
        float duration = profile?.FlashSeconds ?? FlashTime;
        if (duration > 0)
        {
            if (_flash <= 0)
            {
                _flashed = FlashSprite;
                if (_flashed is not null) _previous = _flashed.Color;
                _light = FlashLight;
                if (_light is not null) { _lit = _light.Enabled; _lightPosition = _light.Transform.Position; }
            }
            if (_flashed is { IsDisposed: false }) _flashed.Color = profile?.Tint ?? FlashColor;
            if (_light is { IsDisposed: false }) { _light.Transform.Position = point; _light.Enabled = true; }
            _flash = duration;
        }
        if (Sparks is { IsDisposed: false } sparks && profile is not { Burst: <= 0 })
        {
            sparks.Transform.Position = point;
            sparks.ResetMotion();
            if (!sparks.IsPlaying) sparks.Play();
            sparks.Emit(profile?.Burst ?? 10);
        }
        if (profile is not { Sound: false } && Audio is { IsDisposed: false }) Audio.Play();
        if (Shake is { IsDisposed: false }) Shake.GenerateImpulseAt(point, Shake.DefaultVelocity * (profile?.ShakeScale ?? 1));
        Hit?.Invoke(result);
    }

    public override void OnEnable()
    {
        if (GetComponent<AbilitySystemComponent>() is { } asc) asc.ActionClock ??= Clock;
    }

    public override void FixedUpdate()
    {
        if (_push == Float2.Zero && RecoveryRemaining <= 0 && StunRemaining <= 0) return;
        float dt = Time.FixedDeltaTime * ActionClock2D.Rate(Clock);
        if (dt <= 0) return;
        RecoveryRemaining = MathF.Max(0, RecoveryRemaining - dt);
        StunRemaining = MathF.Max(0, StunRemaining - dt);
        if (_push == Float2.Zero || _controller is not { IsDisposed: false }) return;
        _controller.Move(_push * dt, dt);
        _push *= MathF.Exp(-12 * dt);
        if (_push.X * _push.X + _push.Y * _push.Y < .001f) _push = Float2.Zero;
    }

    public override void Update()
    {
        if (_flash > 0 && (_flash -= Time.UnscaledDeltaTime) <= 0) Restore();
    }

    private void Restore()
    {
        if (_flashed is { IsDisposed: false }) _flashed.Color = _previous;
        if (_light is { IsDisposed: false }) { _light.Enabled = _lit; _light.Transform.Position = _lightPosition; }
        _flashed = null;
        _light = null;
        _flash = 0;
    }

    public override void OnDisable() => ResetTransient();

    /// <summary>Release temporary state when restarting an encounter or recycling a character.</summary>
    public void GrantProtection(float seconds) => RecoveryRemaining = MathF.Max(RecoveryRemaining,seconds);

    public void ResetTransient()
    {
        GetComponent<AbilitySystemComponent>()?.ClearHitStop();
        Clock?.Resume();
        Restore();
        _push = Float2.Zero;
        Protected = false;
        StunRemaining = RecoveryRemaining = 0;
    }
}
