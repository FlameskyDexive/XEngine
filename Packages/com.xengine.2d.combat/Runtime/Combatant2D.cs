// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.GAS;
using XEngine.Runtime.ParticleSystem;

namespace XEngine.Runtime;

/// <summary>GAS timeline binding on the owner's GameObject. Use FixedUpdate on the ability system.</summary>
[AddComponentMenu("2D/Combat/Combatant")]
[RequireComponent(typeof(AbilitySystemComponent))]
public sealed class Combatant2D : MonoBehaviour, IAttackTarget2D, IAttackPreview2D
{
    /// <summary>Actor identity and feedback.</summary>
    public HitGroup2D? Receiver;
    /// <summary>Attack geometry, often on a weapon child.</summary>
    public Hitbox2D? Weapon;
    /// <summary>Animation source controlled during this action.</summary>
    public Animator2D? Animator;
    /// <summary>Optional arm solver evaluated before contact and burst sampling.</summary>
    public BoneIK2D? Arm;
    /// <summary>Optional weapon arc.</summary>
    public EffectRibbon2D? Slash;
    /// <summary>Optional emission source, positioned on the weapon.</summary>
    public ParticleSystemComponent? Burst;
    /// <summary>Whether the author permits the next combo action.</summary>
    public bool CanChain { get; private set; }
    /// <summary>Whether a dodge can interrupt the action.</summary>
    public bool CanCancel { get; private set; }
    /// <summary>Current local frame. Negative when idle.</summary>
    public int Frame { get; private set; } = -1;
    private AbilitySpec? _owner;
    private AttackWindow2D? _window;
    private bool _animated;

    string? IAttackPreview2D.Preview(AttackWindow2D window, float seconds)
    {
        var weapon = Weapon is { IsDisposed: false } ? Weapon : GetComponentInChildren<Hitbox2D>();
        if (weapon is null) return "Missing Hitbox2D";
        if (window.Animation.Res is { } clip)
        {
            var animator = Animator is { IsDisposed: false } ? Animator : GetComponent<Animator2D>();
            if (animator is null) return "Missing Animator2D";
            if (animator.PreviewBones(clip, seconds, weapon.DrawGizmos) < clip.Bones.Count)
                return "Unresolved animation bone path";
        }
        else weapon.DrawGizmos();
        return null;
    }

    public override void OnEnable()
    {
        Receiver ??= GetComponent<HitGroup2D>();
        Animator ??= GetComponent<Animator2D>();
        Weapon ??= GetComponentInChildren<Hitbox2D>();
        if (Slash is not null) Slash.Emitting = false;
    }

    /// <inheritdoc/>
    public void Begin(AbilitySpec spec, AttackWindow2D window)
    {
        if (!EnabledInHierarchy) return;
        if (Receiver is { StunRemaining: > 0 })
        {
            spec.CancelAbility();
            return;
        }
        Release(true);
        _owner = spec;
        _window = window;
        if (window.Animation.Res is { IsDisposed: false } clip && Animator is not null)
        {
            _animated = true;
            bool started = Animator.BeginTimeline(clip);
            if (!ReferenceEquals(spec, _owner) || !ReferenceEquals(window, _window)) return;
            _animated = started;
        }
        if (Slash is not null) Slash.Clear();
    }

    /// <inheritdoc/>
    public void Sample(AbilitySpec spec, AttackWindow2D window, int frame)
    {
        if (!ReferenceEquals(spec, _owner) || !ReferenceEquals(window, _window) || frame <= Frame) return;
        int previous = Frame;
        Frame = frame;
        if (_animated && frame > 0 && spec.Ability is TimelineAbility ability)
            Animator!.AdvanceTimeline((frame - Math.Max(0, previous)) / (float)Math.Max(1, ability.FrameRate));
        if (!ReferenceEquals(spec, _owner) || !ReferenceEquals(window, _window)) return; // event cancelled the ability
        if (Arm is { EnabledInHierarchy: true, Target: { IsDisposed: false } goal }) Arm.Solve(goal.Transform.Position.XY);
        CanChain = frame >= window.ComboStart && frame < window.ComboEnd;
        CanCancel = frame >= window.CancelStart && frame < window.CancelEnd;
        if (Receiver is not null)
            Receiver.Protected = frame >= window.InvincibleStart && frame < window.InvincibleEnd;
        bool active = frame >= window.Start && frame < window.End;
        if (Slash is not null) Slash.Emitting = active;
        if (!active)
        {
            Weapon?.Close();
            return;
        }
        if (frame == window.Start || (window.Repeat > 0 && (frame - window.Start) % window.Repeat == 0))
        {
            if (frame == window.Start) Weapon?.Open();
            else Weapon?.RepeatPulse();
            if (Burst is not null && window.Burst > 0)
            {
                if (!Burst.IsPlaying) Burst.Play();
                Burst.Emit(window.Burst);
            }
        }
        Weapon?.Sample(frame);
        if (Weapon is { Hits: > 0 } && Weapon.LastHit is { Guard: Guard2D.Parry } && spec.IsActive) spec.CancelAbility();
    }

    /// <inheritdoc/>
    public void Finish(AbilitySpec spec, AttackWindow2D window, bool cancelled)
    {
        if (ReferenceEquals(spec, _owner) && ReferenceEquals(window, _window)) Release(cancelled);
    }

    private void Release(bool cancelled)
    {
        if (_window is null) return;
        if (Receiver is { IsDisposed: false }) Receiver.Protected = false;
        if (Weapon is { IsDisposed: false }) Weapon.Close();
        if (Slash is { IsDisposed: false })
        {
            Slash.Emitting = false;
            if (cancelled) Slash.Clear();
        }
        if (_animated && Animator is { IsDisposed: false }) Animator.ReleaseTimeline();
        CanChain = CanCancel = _animated = false;
        Frame = -1;
        _owner = null;
        _window = null;
    }

    /// <summary>Interrupt only this weapon's action, preserving other active abilities.</summary>
    public void Interrupt()
    {
        if (_owner is { IsActive: true }) _owner.CancelAbility();
        Release(true);
    }

    public override void OnDisable() => Interrupt();
}
