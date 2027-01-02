// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Runtime;

namespace XEngine.GAS;

/// <summary>Remaining and total cooldown duration returned by cooldown tag queries.</summary>
public readonly struct CooldownTimer
{
    public readonly float TimeRemaining;
    public readonly float Duration;

    public CooldownTimer(float timeRemaining, float duration)
    {
        TimeRemaining = timeRemaining;
        Duration = duration;
    }

    public bool IsOnCooldown => TimeRemaining > 0f || TimeRemaining < 0f;
    public bool IsInfinite => TimeRemaining < 0f;
    public float NormalizedRemaining => Duration > 0f && TimeRemaining > 0f ? Math.Clamp(TimeRemaining / Duration, 0f, 1f) : (IsInfinite ? 1f : 0f);
}

/// <summary>Tag gates, grants, immunity, and removal configuration for a <see cref="GameplayEffect"/>.</summary>
[InlineProperty]
public sealed class GameplayEffectTagConfig
{
    /// <summary>Descriptive tags identifying this effect (e.g. <c>Effect.Damage.Fire</c>, <c>Effect.Debuff.Burn</c>).</summary>
    public GameplayTagSet AssetTags = GameplayTagSet.Empty;

    /// <summary>Tags granted to the target ASC while this Duration/Infinite effect is active.</summary>
    public GameplayTagSet GrantedTags = GameplayTagSet.Empty;

    /// <summary>Tag requirements the instigating Source ASC must satisfy for application to succeed.</summary>
    public GameplayTagRequirements ApplicationSourceTags;

    /// <summary>Tag requirements the Target ASC must satisfy for application to succeed.</summary>
    public GameplayTagRequirements ApplicationTargetTags;

    /// <summary>Tag requirements the Source ASC must satisfy for an applied Duration/Infinite effect to remain active.</summary>
    public GameplayTagRequirements OngoingSourceTags;

    /// <summary>Tag requirements the Target ASC must satisfy for an applied Duration/Infinite effect to remain active.</summary>
    public GameplayTagRequirements OngoingTargetTags;

    /// <summary>If the Target ASC satisfies these requirements while non-empty, this effect is prematurely removed.</summary>
    public GameplayTagRequirements RemovalTargetTags;

    /// <summary>Removes active effects on the target whose AssetTags or GrantedTags match any of these tags.</summary>
    public GameplayTagSet RemoveEffectsWithTags = GameplayTagSet.Empty;

    /// <summary>If the target owns any of these tags, this effect is blocked by immunity.</summary>
    public GameplayTagSet ApplicationImmunityTags = GameplayTagSet.Empty;
}

/// <summary>Stacking rules and overflow behavior for Duration/Infinite GameplayEffects.</summary>
[InlineProperty]
public sealed class GameplayEffectStacking
{
    public StackingType StackingType = StackingType.None;

    [ShowIf("@StackingType != StackingType.None")]
    public string StackCode = "";

    [ShowIf("@StackingType != StackingType.None")]
    [Min(1f)]
    public int LimitCount = 1;

    [ShowIf("@StackingType != StackingType.None")]
    public StackDurationRefreshPolicy DurationRefreshPolicy = StackDurationRefreshPolicy.RefreshOnSuccessfulApplication;

    [ShowIf("@StackingType != StackingType.None")]
    public StackPeriodResetPolicy PeriodResetPolicy = StackPeriodResetPolicy.NeverReset;

    [ShowIf("@StackingType != StackingType.None")]
    public StackExpirationPolicy ExpirationPolicy = StackExpirationPolicy.ClearEntireStack;

    [ShowIf("@StackingType != StackingType.None")]
    public bool DenyOverflowApplication;

    [ShowIf("@StackingType != StackingType.None && DenyOverflowApplication")]
    public bool ClearStackOnOverflow;

    [ShowIf("@StackingType != StackingType.None")]
    public List<AssetRef<GameplayEffectAsset>> OverflowEffectAssets = new();

    /// <summary>Runtime-built overflow effects (populated by code builders or resolved from <see cref="OverflowEffectAssets"/>).</summary>
    [HideInInspector]
    public List<GameplayEffect> RuntimeOverflowEffects = new();

    public ulong ComputeStackKeyHash(string fallbackEffectName)
    {
        string key = !string.IsNullOrWhiteSpace(StackCode) ? StackCode : fallbackEffectName;
        return GameplayTagRegistry.ComputeHash64(key);
    }
}

/// <summary>Declares an ability temporarily granted while a Duration/Infinite effect is applied.</summary>
public sealed class GrantedAbilityConfig
{
    public string AbilityName = "";
    public int LevelOverride;
    public GrantedAbilityActivationPolicy ActivationPolicy = GrantedAbilityActivationPolicy.Manual;
    public GrantedAbilityRemovePolicy RemovePolicy = GrantedAbilityRemovePolicy.CancelAndRemoveOnEffectRemoved;
}
