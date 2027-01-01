// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.GAS;

/// <summary>
/// Strongly-typed, allocation-free parameter block passed to GameplayCues (modeled after UE's
/// <c>FGameplayCueParameters</c>). Replaces boxed <c>object[]</c> argument arrays.
/// </summary>
public struct GameplayCueParameters
{
    public float RawMagnitude;
    public float NormalizedMagnitude;
    public GameplayTag MatchedTag;
    public GameplayTag OriginalTag;

    public GameplayEffectContext? EffectContext;
    public GameplayEffectSpec? SourceEffectSpec;
    public AbilitySpec? SourceAbilitySpec;

    public IAbilitySystemComponent? Instigator;
    public GameObject? EffectCauser;

    public Float3 Location;
    public Float3 Normal;
    public bool HasLocation;

    public float EffectLevel;
    public int AbilityLevel;
    public int StackCount;

    public static GameplayCueParameters FromEffectSpec(GameplayEffectSpec spec, GameplayTag matchedTag = default)
    {
        GameplayEffectContext ctx = spec.Context;
        Float3 loc = ctx.HasHitResult
            ? ctx.HitPosition
            : (spec.Owner?.OwnerGameObject is { IsDisposed: false } go ? go.Transform.Position : default);
        Float3 normal = ctx.HasHitResult ? ctx.HitNormal : new Float3(0f, 1f, 0f);

        return new GameplayCueParameters
        {
            MatchedTag = matchedTag,
            OriginalTag = matchedTag,
            EffectContext = ctx,
            SourceEffectSpec = spec,
            Instigator = spec.Source ?? ctx.Instigator,
            EffectCauser = ctx.EffectCauser ?? spec.Source?.OwnerGameObject,
            Location = loc,
            Normal = normal,
            HasLocation = ctx.HasHitResult || (spec.Owner?.OwnerGameObject is { IsDisposed: false }),
            EffectLevel = spec.Level,
            StackCount = spec.StackCount,
        };
    }

    public static GameplayCueParameters FromAbilitySpec(AbilitySpec spec, GameplayTag matchedTag = default)
    {
        GameObject? ownerGo = spec.Owner.OwnerGameObject;
        return new GameplayCueParameters
        {
            MatchedTag = matchedTag,
            OriginalTag = matchedTag,
            SourceAbilitySpec = spec,
            Instigator = spec.Owner,
            EffectCauser = ownerGo,
            Location = ownerGo is { IsDisposed: false } ? ownerGo.Transform.Position : default,
            Normal = ownerGo is { IsDisposed: false } ? ownerGo.Transform.Forward : new Float3(0f, 0f, 1f),
            HasLocation = ownerGo is { IsDisposed: false },
            AbilityLevel = spec.Level,
            StackCount = 1,
        };
    }
}
