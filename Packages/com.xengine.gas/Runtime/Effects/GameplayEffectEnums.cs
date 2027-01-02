// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

namespace XEngine.GAS;

/// <summary>Lifetime model of a <see cref="GameplayEffect"/>.</summary>
public enum EffectsDurationPolicy : byte
{
    /// <summary>Executes once immediately on BaseValue and does not remain active.</summary>
    Instant = 0,

    /// <summary>Remains active for a finite duration (modifies CurrentValue or ticks periodically).</summary>
    Duration = 1,

    /// <summary>Remains active indefinitely until explicitly removed or removed by tags.</summary>
    Infinite = 2,
}

/// <summary>How multiple applications of the same stackable GameplayEffect combine.</summary>
public enum StackingType : byte
{
    /// <summary>Each application creates an independent active GameplayEffect instance.</summary>
    None = 0,

    /// <summary>Stacks are grouped separately per instigating source ASC.</summary>
    AggregateBySource = 1,

    /// <summary>All sources share one combined stack counter on the target ASC.</summary>
    AggregateByTarget = 2,
}

/// <summary>Whether re-applying a stacked GameplayEffect refreshes its remaining duration.</summary>
public enum StackDurationRefreshPolicy : byte
{
    NeverRefresh = 0,
    RefreshOnSuccessfulApplication = 1,
}

/// <summary>Whether re-applying a stacked GameplayEffect resets its periodic tick timer.</summary>
public enum StackPeriodResetPolicy : byte
{
    NeverReset = 0,
    ResetOnSuccessfulApplication = 1,
}

/// <summary>Behavior when a stacked Duration GameplayEffect reaches the end of its duration.</summary>
public enum StackExpirationPolicy : byte
{
    /// <summary>Removes the entire stack at once.</summary>
    ClearEntireStack = 0,

    /// <summary>Decrements StackCount by 1 and restarts Duration until StackCount hits 0.</summary>
    RemoveSingleStackAndRefreshDuration = 1,

    /// <summary>Refreshes Duration indefinitely (must be removed explicitly or via tags).</summary>
    RefreshDuration = 2,
}

/// <summary>Which participant supplies an attribute captured by MMC or ExecutionCalculation.</summary>
public enum AttributeCaptureSource : byte
{
    Source = 0,
    Target = 1,
}

/// <summary>When an attribute value is read by MMC or ExecutionCalculation.</summary>
public enum AttributeCaptureType : byte
{
    /// <summary>Read from the attribute snapshot taken when the GameplayEffectSpec was created.</summary>
    Snapshot = 0,

    /// <summary>Read live from the participant's current AttributeSet (auto-subscribes for Duration/Infinite).</summary>
    Track = 1,
}

/// <summary>Which aspect of a captured attribute to read.</summary>
public enum AttributeCaptureValueSource : byte
{
    CurrentValue = 0,
    BaseValue = 1,
    /// <summary>CurrentValue - BaseValue (pure buff/debuff bonus delta).</summary>
    BonusValue = 2,
}

/// <summary>Lifecycle trigger phases forwarded from GameplayEffects to GameplayCues.</summary>
public enum GameplayCueTriggerPhase : byte
{
    OnExecute = 0,
    OnAdd = 1,
    OnRemove = 2,
    OnActivate = 3,
    OnDeactivate = 4,
    OnImmunity = 5,
    OnTick = 6,
}

/// <summary>Controls when an ability granted by a GameplayEffect activates.</summary>
public enum GrantedAbilityActivationPolicy : byte
{
    /// <summary>Granted only; caller activates manually.</summary>
    Manual = 0,

    /// <summary>Attempts activation once when the effect activates.</summary>
    ActivateOnEffectActivated = 1,

    /// <summary>Activates when effect activates and ends when effect deactivates.</summary>
    SyncWithEffect = 2,
}

/// <summary>Controls what happens to a GE-granted ability when the granting GE is removed.</summary>
public enum GrantedAbilityRemovePolicy : byte
{
    KeepAfterEffectRemoved = 0,
    CancelAndRemoveOnEffectRemoved = 1,
    RemoveAfterAbilityEnds = 2,
}
