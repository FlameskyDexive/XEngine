// This file is part of the XEngine Game Engine (com.xengine.gas sample)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.GAS;

namespace XEngine.GAS.Samples.ArenaCombat;

/// <summary>Shared GameplayTags used across the Arena Combat sample.</summary>
public static class ArenaTags
{
    public static readonly GameplayTag TeamHero = new("Team.Hero");
    public static readonly GameplayTag TeamEnemy = new("Team.Enemy");

    public static readonly GameplayTag StateDead = new("State.Dead");
    public static readonly GameplayTag StateDebuff = new("State.Debuff");
    public static readonly GameplayTag StateDebuffBurn = new("State.Debuff.Burn");
    public static readonly GameplayTag StateDebuffStun = new("State.Debuff.Stun");
    public static readonly GameplayTag StateDebuffExposed = new("State.Debuff.Exposed");
    public static readonly GameplayTag StateDebuffTimeBomb = new("State.Debuff.TimeBomb");

    public static readonly GameplayTag StateBuff = new("State.Buff");
    public static readonly GameplayTag StateBuffBattleCry = new("State.Buff.BattleCry");
    public static readonly GameplayTag StateBuffUnstoppable = new("State.Buff.Unstoppable");
    public static readonly GameplayTag StateBuffRage = new("State.Buff.Rage");
    public static readonly GameplayTag StateActionCharging = new("State.Action.Charging");
    public static readonly GameplayTag StateActionCasting = new("State.Action.Casting");
    public static readonly GameplayTag StateComboWindow = new("State.Combat.ComboWindow");

    public static readonly GameplayTag AbilityMelee = new("Ability.Melee");
    public static readonly GameplayTag AbilityMeleeSlash = new("Ability.Melee.Slash");
    public static readonly GameplayTag AbilityMeleeSlam = new("Ability.Melee.Slam");
    public static readonly GameplayTag AbilityMagicFireball = new("Ability.Magic.Fireball");
    public static readonly GameplayTag AbilityMagicTimeBomb = new("Ability.Magic.TimeBomb");
    public static readonly GameplayTag AbilityBuffBattleCry = new("Ability.Buff.BattleCry");
    public static readonly GameplayTag AbilityBossCast = new("Ability.Boss.Cast");

    public static readonly GameplayTag CooldownFireball = new("Cooldown.Skill.Fireball");
    public static readonly GameplayTag CooldownSlam = new("Cooldown.Skill.Slam");
    public static readonly GameplayTag CooldownBattleCry = new("Cooldown.Skill.BattleCry");
    public static readonly GameplayTag CooldownTimeBomb = new("Cooldown.Skill.TimeBomb");

    public static readonly GameplayTag DataSkillRatio = new("Data.SkillRatio");
    public static readonly GameplayTag DataChargeRatio = new("Data.ChargeRatio");

    public static readonly GameplayTag EventHitTaken = new("Event.Combat.HitTaken");
    public static readonly GameplayTag EventDeath = new("Event.Combat.Death");

    public static readonly GameplayTag CueHitFlash = new("GameplayCue.Combat.HitFlash");
    public static readonly GameplayTag CueCritHit = new("GameplayCue.Combat.CriticalHit");
    public static readonly GameplayTag CueIgniteExplosion = new("GameplayCue.Combat.IgniteExplosion");
    public static readonly GameplayTag CueBattleCry = new("GameplayCue.Combat.BattleCry");
    public static readonly GameplayTag CueBombDetonate = new("GameplayCue.Combat.BombDetonate");
}

/// <summary>
/// Full RPG/Action combat AttributeSet demonstrating linked clamping, Shield absorption,
/// Meta Attributes (<see cref="IncomingDamage"/> / <see cref="IncomingHealing"/>), and automatic
/// <see cref="ArenaTags.EventHitTaken"/> / <see cref="ArenaTags.EventDeath"/> dispatch.
/// </summary>
public sealed class ArenaCombatAttributeSet : AttributeSet
{
    public readonly GameplayAttribute MaxHP;
    public readonly GameplayAttribute HP;
    public readonly GameplayAttribute MaxMP;
    public readonly GameplayAttribute MP;
    public readonly GameplayAttribute ATK;
    public readonly GameplayAttribute DEF;
    public readonly GameplayAttribute CritRate;
    public readonly GameplayAttribute CritDamage;
    public readonly GameplayAttribute MoveSpeed;
    public readonly GameplayAttribute AttackSpeed;
    public readonly GameplayAttribute Shield;
    public readonly GameplayAttribute Rage;

    public readonly GameplayAttribute IncomingDamage;
    public readonly GameplayAttribute IncomingHealing;

    public IAbilitySystemComponent? OwnerAsc;
    public event Action<float, bool, bool>? OnDamageApplied; // (finalDamage, isCrit, wasAbsorbedByShield)

    public ArenaCombatAttributeSet() : base("Combat")
    {
        MaxHP = RegisterAttribute("MaxHP", 500f, minValue: 1f);
        HP = RegisterAttribute("HP", 500f, minValue: 0f);
        MaxMP = RegisterAttribute("MaxMP", 100f, minValue: 0f);
        MP = RegisterAttribute("MP", 100f, minValue: 0f);
        ATK = RegisterAttribute("ATK", 45f, minValue: 0f);
        DEF = RegisterAttribute("DEF", 15f, minValue: 0f);
        CritRate = RegisterAttribute("CritRate", 0.25f, minValue: 0f, maxValue: 1f);
        CritDamage = RegisterAttribute("CritDamage", 1.75f, minValue: 1f, maxValue: 5f);
        MoveSpeed = RegisterAttribute("MoveSpeed", 6.5f, minValue: 0f, maxValue: 20f);
        AttackSpeed = RegisterAttribute("AttackSpeed", 1.0f, minValue: 0.2f, maxValue: 4f);
        Shield = RegisterAttribute("Shield", 0f, minValue: 0f);
        Rage = RegisterAttribute("Rage", 0f, minValue: 0f, maxValue: 100f);

        IncomingDamage = RegisterAttribute("IncomingDamage", 0f, isMetaAttribute: true);
        IncomingHealing = RegisterAttribute("IncomingHealing", 0f, isMetaAttribute: true);
    }

    public override void PreAttributeBaseChange(GameplayAttribute attribute, ref float newBaseValue)
    {
        if (ReferenceEquals(attribute, HP))
            newBaseValue = Math.Clamp(newBaseValue, 0f, MaxHP.CurrentValue);
        else if (ReferenceEquals(attribute, MP))
            newBaseValue = Math.Clamp(newBaseValue, 0f, MaxMP.CurrentValue);
    }

    public override void PostGameplayEffectExecute(in GameplayEffectModCallbackData data)
    {
        if (ReferenceEquals(data.Attribute, IncomingDamage))
        {
            float dmg = IncomingDamage.BaseValue;
            IncomingDamage.SetBaseValueWithoutEvent(0f);
            if (dmg <= 0f) return;

            bool isCrit = (data.EffectContext as GameplayEffectContext)?.IsCriticalHit ?? false;
            float absorbed = MathF.Min(Shield.BaseValue, dmg);
            bool fullyAbsorbed = absorbed >= dmg;

            if (absorbed > 0f)
            {
                Shield.SetBaseValue(Shield.BaseValue - absorbed);
                dmg -= absorbed;
            }

            if (dmg > 0f)
                HP.SetBaseValue(HP.BaseValue - dmg);

            OnDamageApplied?.Invoke(dmg + absorbed, isCrit, fullyAbsorbed);

            if (OwnerAsc != null)
            {
                var hitEvt = new GameplayEventData(
                    ArenaTags.EventHitTaken,
                    data.SourceOwner as IAbilitySystemComponent,
                    OwnerAsc,
                    dmg + absorbed,
                    data.EffectContext as GameplayEffectContext);
                OwnerAsc.SendGameplayEvent(ArenaTags.EventHitTaken, in hitEvt);

                if (HP.CurrentValue <= 0f && !OwnerAsc.Tags.HasTag(ArenaTags.StateDead))
                {
                    OwnerAsc.Tags.AddLooseTag(ArenaTags.StateDead);
                    OwnerAsc.Abilities.CancelAllAbilities();
                    var deathEvt = new GameplayEventData(ArenaTags.EventDeath, data.SourceOwner as IAbilitySystemComponent, OwnerAsc, 0f);
                    OwnerAsc.SendGameplayEvent(ArenaTags.EventDeath, in deathEvt);
                }
            }
        }
        else if (ReferenceEquals(data.Attribute, IncomingHealing))
        {
            float heal = IncomingHealing.BaseValue;
            IncomingHealing.SetBaseValueWithoutEvent(0f);
            if (heal > 0f)
                HP.SetBaseValue(HP.BaseValue + heal);
        }
    }
}
