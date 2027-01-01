// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Runtime;

namespace XEngine.GAS;

/// <summary>
/// Implemented by GameObject wrapper scripts or actors that own or forward to an
/// <see cref="IAbilitySystemComponent"/> (mirrors UE's <c>IAbilitySystemInterface</c>).
/// </summary>
public interface IAbilitySystemOwner
{
    IAbilitySystemComponent? AbilitySystem { get; }
}

/// <summary>
/// Core contract of an AbilitySystemComponent consumed by Effects, Abilities, Cues, and Tests.
/// Implemented by <c>AbilitySystemComponent</c> (MonoBehaviour) and lightweight headless test doubles.
/// </summary>
public interface IAbilitySystemComponent
{
    string DisplayName { get; }
    int Level { get; }
    GameObject? OwnerGameObject { get; }

    GameplayTagCountContainer Tags { get; }
    AttributeSetContainer Attributes { get; }
    GameplayEffectContainer Effects { get; }
    AbilityContainer Abilities { get; }
    GameplayEventRouter Events { get; }

    GameplayEffectContext MakeEffectContext(object? sourceAbility = null, GameObject? causer = null);

    GameplayEffectSpec MakeOutgoingSpec(GameplayEffect effect, float? levelOverride = null, GameplayEffectContext? context = null);

    ActiveGameplayEffectHandle ApplyGameplayEffectSpecToTarget(GameplayEffectSpec spec, IAbilitySystemComponent target);

    ActiveGameplayEffectHandle ApplyGameplayEffectToTarget(
        GameplayEffect effect,
        IAbilitySystemComponent target,
        float? levelOverride = null,
        GameplayEffectContext? context = null);

    ActiveGameplayEffectHandle ApplyGameplayEffectToSelf(
        GameplayEffect effect,
        float? levelOverride = null,
        GameplayEffectContext? context = null);

    void SendGameplayEvent(GameplayTag eventTag, in GameplayEventData payload);

    void NotifyGameplayEffectCue(GameplayEffectSpec spec, GameplayCueTriggerPhase phase, float deltaTime = 0f);
    void NotifyGameplayEffectCueTag(GameplayTag cueTag, GameplayEffectSpec spec, GameplayCueTriggerPhase phase);
    void NotifyGameplayEffectCueTag(GameplayTag cueTag, GameplayEffectSpec spec, GameplayCueTriggerPhase phase, float rawMagnitude)
        => NotifyGameplayEffectCueTag(cueTag, spec, phase);
    void NotifyAbilityCueAsset(ScriptableObject cueAsset, AbilitySpec spec, GameplayCueTriggerPhase phase, float deltaTime = 0f);
    void NotifyAbilityCueTag(GameplayTag cueTag, AbilitySpec spec, GameplayCueTriggerPhase phase, float deltaTime = 0f);

    void NotifyEffectGrantedAbilitiesApplied(GameplayEffectSpec spec);
    void NotifyEffectGrantedAbilitiesDeactivated(GameplayEffectSpec spec);
    void NotifyEffectGrantedAbilitiesRemoved(GameplayEffectSpec spec);

    /// <summary>Remaining owner-scoped HitStop freeze time in seconds (0 when running normally).</summary>
    float HitStopRemaining => 0f;

    /// <summary>Freezes this actor's abilities, effects, and owned projectiles for <paramref name="seconds"/> without pausing <see cref="GasWorld"/>.</summary>
    void TriggerHitStop(float seconds) { }

    /// <summary>Clears any active owner-scoped HitStop immediately.</summary>
    void ClearHitStop() { }

    /// <summary>Raised when owner HitStop transitions between active (true) and cleared (false).</summary>
    event Action<bool>? OnHitStopChanged { add { } remove { } }
}
