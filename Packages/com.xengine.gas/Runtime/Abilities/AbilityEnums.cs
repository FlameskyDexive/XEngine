// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.GAS;

/// <summary>Outcome of <see cref="AbilitySpec.CanActivate"/> / <see cref="AbilitySpec.TryActivate"/>.</summary>
public enum AbilityActivateResult : byte
{
    Success = 0,
    FailAlreadyActive = 1,
    FailTagRequirement = 2,
    FailBlockedByOtherAbility = 3,
    FailSourceOrTargetTags = 4,
    FailCost = 5,
    FailCooldown = 6,
    FailCustom = 7,
}

/// <summary>How an ability responds to input or granting.</summary>
public enum AbilityActivationPolicy : byte
{
    /// <summary>Activates once on input press or explicit TryActivate call.</summary>
    OnInputTriggered = 0,

    /// <summary>Attempts activation continuously while bound input is held.</summary>
    WhileInputActive = 1,

    /// <summary>Passive ability: automatically activates as soon as it is granted.</summary>
    OnSpawn = 2,
}

/// <summary>Event or tag condition that automatically activates a granted ability.</summary>
public enum AbilityTriggerSource : byte
{
    /// <summary>Triggered when <see cref="IAbilitySystemComponent.SendGameplayEvent"/> matches TriggerTag.</summary>
    GameplayEvent = 0,

    /// <summary>Triggered when TriggerTag count transitions 0 -> &gt;0 on the owner ASC.</summary>
    OnTagAdded = 1,

    /// <summary>Activated while TriggerTag is present and cancelled when TriggerTag drops to 0.</summary>
    OnTagPresent = 2,
}

/// <summary>Stable handle identifying a granted ability spec on an <see cref="AbilityContainer"/>.</summary>
public readonly struct AbilitySpecHandle : IEquatable<AbilitySpecHandle>
{
    public static readonly AbilitySpecHandle Invalid = default;

    public readonly int Id;

    internal AbilitySpecHandle(int id) => Id = id;

    public bool IsValid => Id > 0;
    public bool Equals(AbilitySpecHandle other) => Id == other.Id;
    public override bool Equals(object? obj) => obj is AbilitySpecHandle other && Id == other.Id;
    public override int GetHashCode() => Id;
    public static bool operator ==(AbilitySpecHandle a, AbilitySpecHandle b) => a.Id == b.Id;
    public static bool operator !=(AbilitySpecHandle a, AbilitySpecHandle b) => a.Id != b.Id;
    public override string ToString() => IsValid ? $"AbilityHandle({Id})" : "AbilityHandle(Invalid)";
}

/// <summary>Complete tag interaction rules for a <see cref="GameplayAbility"/> (UE GAS parity).</summary>
[InlineProperty]
public sealed class AbilityTagConfig
{
    /// <summary>Descriptive tags identifying this ability (used by Cancel/Block/TryActivateByTag).</summary>
    public GameplayTagSet AssetTags = GameplayTagSet.Empty;

    /// <summary>Active abilities with any of these AssetTags are cancelled when this ability activates.</summary>
    public GameplayTagSet CancelAbilitiesWithTags = GameplayTagSet.Empty;

    /// <summary>Abilities with any of these AssetTags cannot activate while this ability is active.</summary>
    public GameplayTagSet BlockAbilitiesWithTags = GameplayTagSet.Empty;

    /// <summary>Tags granted to the owner ASC while this ability is active.</summary>
    public GameplayTagSet ActivationOwnedTags = GameplayTagSet.Empty;

    /// <summary>Owner must possess ALL of these tags to activate.</summary>
    public GameplayTagSet ActivationRequiredTags = GameplayTagSet.Empty;

    /// <summary>Owner must possess NONE of these tags to activate.</summary>
    public GameplayTagSet ActivationBlockedTags = GameplayTagSet.Empty;

    /// <summary>Source tag requirements (mirrors UE SourceRequiredTags / SourceBlockedTags).</summary>
    public GameplayTagRequirements SourceTags;

    /// <summary>Target tag requirements checked when an explicit activation Target is supplied.</summary>
    public GameplayTagRequirements TargetTags;
}

/// <summary>Declarative automatic activation trigger on a <see cref="GameplayAbility"/>.</summary>
public sealed class AbilityTriggerData
{
    public GameplayTag TriggerTag;
    public AbilityTriggerSource TriggerSource = AbilityTriggerSource.GameplayEvent;
}

/// <summary>
/// Combo/cancel transition window allowing an input pressed during <c>[MinTimeSeconds, MaxTimeSeconds]</c>
/// of an active ability to cancel directly into <see cref="NextAbilityName"/> (or stage a serial follow-up
/// window after the ability ends).
/// </summary>
public sealed class AbilityCancelRule
{
    public int InputId = -1;
    public float MinTimeSeconds;
    public float MaxTimeSeconds;
    public string NextAbilityName = "";
    public bool IsChainContinuation;
    public float SerialFollowUpWindowSeconds;
}

/// <summary>Parameters passed into an ability activation.</summary>
public struct AbilityActivationContext
{
    public static readonly AbilityActivationContext Empty = default;

    public IAbilitySystemComponent? Target;
    public GameplayEventData? TriggerEvent;
    public Float3 AimOrigin;
    public Float3 AimDirection;
    public object? Payload;

    public AbilityActivationContext(
        IAbilitySystemComponent? target = null,
        GameplayEventData? triggerEvent = null,
        object? payload = null)
    {
        Target = target;
        TriggerEvent = triggerEvent;
        AimOrigin = default;
        AimDirection = new Float3(0f, 0f, 1f);
        Payload = payload;
    }
}
