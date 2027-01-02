// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Runtime;

namespace XEngine.GAS;

/// <summary>Base authoring asset for cosmetic visual/audio GameplayCues (must never mutate combat stats).</summary>
public abstract class GameplayCueAsset : ScriptableObject
{
    [BoxGroup("Cue")]
    public string Description = "";

    [BoxGroup("Cue/Tag Filter")]
    public GameplayTagSet RequiredTags = GameplayTagSet.Empty;

    [BoxGroup("Cue/Tag Filter")]
    public GameplayTagSet ImmunityTags = GameplayTagSet.Empty;

    public bool CanTrigger(IAbilitySystemComponent owner)
    {
        if (owner == null)
            return false;
        if (!RequiredTags.IsEmpty && !owner.Tags.HasAllTags(in RequiredTags))
            return false;
        if (!ImmunityTags.IsEmpty && owner.Tags.HasAnyTags(in ImmunityTags))
            return false;
        return true;
    }
}

/// <summary>One-shot instant GameplayCue asset (hit flash, impact sound, burst VFX).</summary>
public abstract class GameplayCueInstantAsset : GameplayCueAsset
{
    public abstract GameplayCueInstantSpec CreateSpec(IAbilitySystemComponent owner, in GameplayCueParameters parameters);
}

/// <summary>Durational GameplayCue asset whose lifecycle syncs with an active GE or TimelineAbility clip.</summary>
public abstract class GameplayCueDurationalAsset : GameplayCueAsset
{
    public abstract GameplayCueDurationalSpec CreateSpec(IAbilitySystemComponent owner, in GameplayCueParameters parameters);
}

/// <summary>Base runtime spec for an active or triggered GameplayCue.</summary>
public abstract class GameplayCueSpec
{
    protected GameplayCueSpec(GameplayCueAsset cue, IAbilitySystemComponent owner, in GameplayCueParameters parameters)
    {
        Cue = cue ?? throw new ArgumentNullException(nameof(cue));
        Owner = owner ?? throw new ArgumentNullException(nameof(owner));
        Parameters = parameters;
    }

    public GameplayCueAsset Cue { get; }
    public IAbilitySystemComponent Owner { get; }
    public GameplayCueParameters Parameters { get; }

    public virtual bool CanTrigger() => Cue.CanTrigger(Owner);
}

/// <summary>Runtime spec for an instant one-shot cue.</summary>
public abstract class GameplayCueInstantSpec : GameplayCueSpec
{
    protected GameplayCueInstantSpec(GameplayCueInstantAsset cue, IAbilitySystemComponent owner, in GameplayCueParameters parameters)
        : base(cue, owner, in parameters)
    {
    }

    public abstract void Trigger();
}

/// <summary>Runtime spec for a durational cue synchronized with a GE or Timeline clip.</summary>
public abstract class GameplayCueDurationalSpec : GameplayCueSpec
{
    protected GameplayCueDurationalSpec(GameplayCueDurationalAsset cue, IAbilitySystemComponent owner, in GameplayCueParameters parameters)
        : base(cue, owner, in parameters)
    {
    }

    public bool IsAdded { get; internal set; }

    public virtual void OnAdd() { }
    public virtual void OnRemove() { }
    public virtual void OnEffectActivated() { }
    public virtual void OnEffectDeactivated() { }
    public virtual void OnTick(float deltaTime) { }
}

/// <summary>
/// Lightweight code-first interface for Tag-routed GameplayCues registered with
/// <see cref="GameplayCueManager"/> without creating a ScriptableObject asset.
/// </summary>
public interface IGameplayCueHandler
{
    void HandleCue(IAbilitySystemComponent target, GameplayCueTriggerPhase phase, in GameplayCueParameters parameters, float deltaTime = 0f);
}
