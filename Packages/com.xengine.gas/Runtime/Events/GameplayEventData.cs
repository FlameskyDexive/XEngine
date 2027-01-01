// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

namespace XEngine.GAS;

/// <summary>
/// Structured combat event payload dispatched through <see cref="GameplayEventRouter"/>
/// (mirrors UE's <c>FGameplayEventData</c>).
/// </summary>
public struct GameplayEventData
{
    public GameplayTag EventTag;
    public IAbilitySystemComponent? Instigator;
    public IAbilitySystemComponent? Target;
    public float EventMagnitude;
    public GameplayEffectContext? Context;
    public GameplayTagSet InstigatorTags;
    public GameplayTagSet TargetTags;
    public object? OptionalObject;

    public GameplayEventData(
        GameplayTag eventTag,
        IAbilitySystemComponent? instigator = null,
        IAbilitySystemComponent? target = null,
        float magnitude = 0f,
        GameplayEffectContext? context = null,
        object? optionalObject = null)
    {
        EventTag = eventTag;
        Instigator = instigator;
        Target = target;
        EventMagnitude = magnitude;
        Context = context;
        InstigatorTags = GameplayTagSet.Empty;
        TargetTags = GameplayTagSet.Empty;
        OptionalObject = optionalObject;
    }
}
