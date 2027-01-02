// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.GAS;

/// <summary>Base class for single-frame tasks executed on an <see cref="InstantTaskTrack"/>.</summary>
public abstract class InstantAbilityTask
{
    public string Label = "";

    public abstract void Execute(AbilitySpec spec, int frame);
}

/// <summary>Base class for multi-frame clip tasks executed on an <see cref="OngoingTaskTrack"/>.</summary>
public abstract class OngoingAbilityTask
{
    public string Label = "";

    public abstract void OnStart(AbilitySpec spec, int startFrame, int endFrame);
    /// <summary>Called once for each crossed authored frame, including the start, excluding the end.
    /// Task definitions are shared. Keep mutable playback state on the spec or owner.</summary>
    public virtual void OnFrame(AbilitySpec spec, int frame, int startFrame, int endFrame) { }
    public virtual void OnTick(AbilitySpec spec, int currentFrame, int startFrame, int endFrame, float deltaTime) { }
    public abstract void OnEnd(AbilitySpec spec, int currentFrame, bool wasCancelled);
}

/// <summary>Commits the owning ability's Cost and Cooldown at the exact release frame (supports wind-up cancellation).</summary>
public sealed class CommitCostAndCooldownTask : InstantAbilityTask
{
    [Min(0f)]
    public float CustomCooldownDuration;
    public bool CancelIfCommitFails = true;

    public CommitCostAndCooldownTask() => Label = "Commit Cost & CD";

    public override void Execute(AbilitySpec spec, int frame)
    {
        float? overrideCd = CustomCooldownDuration > 0f ? CustomCooldownDuration : null;
        if (!spec.CommitAbility(overrideCd) && CancelIfCommitFails)
            spec.CancelAbility();
    }
}

/// <summary>Dispatches a <see cref="GameplayEventData"/> on the owner ASC at a specific skill frame.</summary>
public sealed class SendGameplayEventTask : InstantAbilityTask
{
    public GameplayTag EventTag;
    public float Magnitude;

    public SendGameplayEventTask() => Label = "Send Gameplay Event";

    public override void Execute(AbilitySpec spec, int frame)
    {
        if (!EventTag.IsValid)
            return;
        var payload = new GameplayEventData(EventTag, spec.Owner, spec.CurrentContext.Target, Magnitude, spec.Owner.MakeEffectContext(spec));
        spec.Owner.SendGameplayEvent(EventTag, in payload);
    }
}

/// <summary>Translates the owner's Transform by a local-space lunge/step vector on a single frame.</summary>
public sealed class ApplyLocalOffsetTask : InstantAbilityTask
{
    public Float3 LocalOffset = new(0f, 0f, 1f);

    public ApplyLocalOffsetTask() => Label = "Local Step";

    public override void Execute(AbilitySpec spec, int frame)
    {
        GameObject? go = spec.Owner.OwnerGameObject;
        if (go is null || go.IsDisposed)
            return;
        go.Transform.Position += go.Transform.TransformDirection(LocalOffset);
    }
}

/// <summary>Code-only callback instant task for unit tests and script-authored timelines.</summary>
public sealed class DelegateInstantTask : InstantAbilityTask
{
    public Action<AbilitySpec, int>? Callback;

    public override void Execute(AbilitySpec spec, int frame) => Callback?.Invoke(spec, frame);
}

/// <summary>Plays an <see cref="AnimationClip"/> on the owner's <see cref="Animator"/> across a timeline clip.</summary>
public sealed class PlayAnimationClipTask : OngoingAbilityTask
{
    public AssetRef<AnimationClip> Clip;
    [Min(0f)]
    public float FadeDuration = 0.08f;
    [Min(0.05f)]
    public float Speed = 1f;

    public PlayAnimationClipTask() => Label = "Play Animation";

    public override void OnStart(AbilitySpec spec, int startFrame, int endFrame)
    {
        GameObject? go = spec.Owner.OwnerGameObject;
        AnimationClip? clip = Clip.Res;
        if (go is null || go.IsDisposed || clip is null || clip.IsDisposed)
            return;

        Animator? animator = go.GetComponent<Animator>() ?? go.GetComponentInChildren<Animator>();
        if (animator is null || animator.IsDisposed)
            return;

        var state = animator.CrossFade(clip, FadeDuration);
        if (state != null)
            state.Speed = Speed;
    }

    public override void OnEnd(AbilitySpec spec, int currentFrame, bool wasCancelled) { }
}

/// <summary>
/// Opens a combo transition window by granting a temporary Loose Tag (e.g. <c>State.Combat.ComboWindow</c>)
/// during the clip's frame range and removing it cleanly on clip end or ability cancellation.
/// </summary>
public sealed class ComboWindowTask : OngoingAbilityTask
{
    public GameplayTag WindowTag = new("State.Combat.ComboWindow");

    public ComboWindowTask() => Label = "Combo Window";

    public override void OnStart(AbilitySpec spec, int startFrame, int endFrame)
    {
        if (WindowTag.IsValid)
            spec.Owner.Tags.AddLooseTag(WindowTag);
    }

    public override void OnEnd(AbilitySpec spec, int currentFrame, bool wasCancelled)
    {
        if (WindowTag.IsValid)
            spec.Owner.Tags.RemoveLooseTag(WindowTag);
    }
}

/// <summary>Moves the owner GameObject forward at a configured speed during the clip window (lunge/dash).</summary>
public sealed class DashMoveTask : OngoingAbilityTask
{
    public Float3 LocalVelocity = new(0f, 0f, 8f);

    public DashMoveTask() => Label = "Dash Move";

    public override void OnStart(AbilitySpec spec, int startFrame, int endFrame) { }

    public override void OnTick(AbilitySpec spec, int currentFrame, int startFrame, int endFrame, float deltaTime)
    {
        GameObject? go = spec.Owner.OwnerGameObject;
        if (go is null || go.IsDisposed || deltaTime <= 0f)
            return;
        Float3 worldVel = go.Transform.TransformDirection(LocalVelocity);
        go.Transform.Position += worldVel * deltaTime;
    }

    public override void OnEnd(AbilitySpec spec, int currentFrame, bool wasCancelled) { }
}

/// <summary>Code-only callback ongoing task for unit tests and dynamic skills.</summary>
public sealed class DelegateOngoingTask : OngoingAbilityTask
{
    public Action<AbilitySpec, int, int>? OnStartAction;
    public Action<AbilitySpec, int, float>? OnTickAction;
    public Action<AbilitySpec, int, bool>? OnEndAction;

    public override void OnStart(AbilitySpec spec, int startFrame, int endFrame) => OnStartAction?.Invoke(spec, startFrame, endFrame);
    public override void OnTick(AbilitySpec spec, int currentFrame, int startFrame, int endFrame, float deltaTime) => OnTickAction?.Invoke(spec, currentFrame, deltaTime);
    public override void OnEnd(AbilitySpec spec, int currentFrame, bool wasCancelled) => OnEndAction?.Invoke(spec, currentFrame, wasCancelled);
}

/// <summary>Spawns a delayed, moving, or multi-pulse <see cref="GasProjectileSpec"/> on <see cref="GasWorld.Projectiles"/>.</summary>
public sealed class SpawnProjectileTask : InstantAbilityTask
{
    public GasProjectileDef? Projectile;

    public SpawnProjectileTask() => Label = "Spawn Projectile";

    public override void Execute(AbilitySpec spec, int frame)
    {
        if (Projectile == null)
            return;

        IAbilitySystemComponent owner = spec.Owner;
        Float3 origin;
        if (GasWorld.Current.TargetQueryProvider is { } provider)
            origin = provider.GetActorPosition(owner);
        else if (owner.OwnerGameObject is { IsDisposed: false } go)
            origin = go.Transform.Position;
        else
            origin = spec.CurrentContext.AimOrigin;

        Float3 forward = owner.OwnerGameObject is { IsDisposed: false } fwdGo
            ? fwdGo.Transform.Forward
            : spec.CurrentContext.AimDirection;

        if (Projectile.UseXY && spec.CurrentContext.AimDirection.XY != Float2.Zero)
            forward = spec.CurrentContext.AimDirection;

        if (Projectile.SourceAbility == null)
            Projectile.SourceAbility = spec.Ability;

        GasWorld.Current.Projectiles.Spawn(owner, Projectile, origin, forward, spec.Level, spec.CurrentContext.Target);
    }
}
