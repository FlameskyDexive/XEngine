// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.GAS;

/// <summary>
/// Rich combat context carried by a <see cref="GameplayEffectSpec"/>, execution calculation,
/// attribute callback, and GameplayCue (modeled after UE's <c>FGameplayEffectContext</c>).
/// </summary>
public sealed class GameplayEffectContext : IGasPoolable
{
    public IAbilitySystemComponent? Instigator;
    public GameObject? EffectCauser;
    public object? SourceAbility;

    public bool HasHitResult;
    public Float3 HitPosition;
    public Float3 HitNormal;

    public bool IsCriticalHit;
    public bool IsBlocked;

    public readonly GameplayTagContainer ContextTags = new(4);
    public object? CustomData;

    public void SetHitResult(Float3 position, Float3 normal)
    {
        HasHitResult = true;
        HitPosition = position;
        HitNormal = normal;
    }

    public GameplayEffectContext Clone()
    {
        var copy = new GameplayEffectContext
        {
            Instigator = Instigator,
            EffectCauser = EffectCauser,
            SourceAbility = SourceAbility,
            HasHitResult = HasHitResult,
            HitPosition = HitPosition,
            HitNormal = HitNormal,
            IsCriticalHit = IsCriticalHit,
            IsBlocked = IsBlocked,
            CustomData = CustomData,
        };
        copy.ContextTags.AddTags(ContextTags);
        return copy;
    }

    public void ResetForPool()
    {
        Instigator = null;
        EffectCauser = null;
        SourceAbility = null;
        HasHitResult = false;
        HitPosition = default;
        HitNormal = default;
        IsCriticalHit = false;
        IsBlocked = false;
        ContextTags.Clear();
        CustomData = null;
    }
}
