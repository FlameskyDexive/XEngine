// This file is part of the XEngine Game Engine (com.xengine.gas sample)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.GAS;

namespace XEngine.GAS.Samples.ArenaCombat;

/// <summary>
/// Full UE-style multi-attribute GEEC damage pipeline for the Arena Combat sample:
/// <c>Damage = max(1, (Source.ATK * SkillRatio * ChargeMultiplier - Target.DEF * 0.45)) * ExposedBonus * CritMultiplier</c>.
/// </summary>
public sealed class ArenaDamageExecution : GameplayEffectExecutionCalculation
{
    private static readonly AttributeCaptureDefinition s_atk =
        new(new AttributeRef("Combat", "ATK"), AttributeCaptureSource.Source, AttributeCaptureType.Snapshot);
    private static readonly AttributeCaptureDefinition s_critRate =
        new(new AttributeRef("Combat", "CritRate"), AttributeCaptureSource.Source, AttributeCaptureType.Snapshot);
    private static readonly AttributeCaptureDefinition s_critDamage =
        new(new AttributeRef("Combat", "CritDamage"), AttributeCaptureSource.Source, AttributeCaptureType.Snapshot);
    private static readonly AttributeCaptureDefinition s_def =
        new(new AttributeRef("Combat", "DEF"), AttributeCaptureSource.Target, AttributeCaptureType.Track);

    /// <summary>Optional deterministic crit roll override in [0, 1) for tests; null uses <see cref="Random.Shared"/>.</summary>
    public float? FixedCritRoll;
    public float BaseSkillRatio = 1.0f;

    public override void Execute(in GameplayEffectExecutionParameters p, GameplayEffectExecutionOutput output)
    {
        float atk = p.GetCapturedMagnitudeOrDefault(in s_atk, 20f);
        float def = p.GetCapturedMagnitudeOrDefault(in s_def, 0f);
        float critRate = p.GetCapturedMagnitudeOrDefault(in s_critRate, 0.2f);
        float critDmg = p.GetCapturedMagnitudeOrDefault(in s_critDamage, 1.5f);

        float ratio = p.Spec.TryGetSetByCallerValue(ArenaTags.DataSkillRatio, out float r) ? r : BaseSkillRatio;
        float chargeScale = p.Spec.TryGetSetByCallerValue(ArenaTags.DataChargeRatio, out float c) ? (1f + c * 1.5f) : 1f;

        float raw = MathF.Max(1f, (atk * ratio * chargeScale) - (def * 0.45f));

        if (p.Target.Tags.HasTag(ArenaTags.StateDebuffExposed))
            raw *= 1.25f;

        float roll = FixedCritRoll ?? (float)Random.Shared.NextDouble();
        if (roll < critRate)
        {
            raw *= critDmg;
            p.Context.IsCriticalHit = true;
            output.AddConditionalCueTag(ArenaTags.CueCritHit);
        }

        output.AddOutputModifier(new AttributeRef("Combat", "IncomingDamage"), AttributeModifierOp.Add, raw);
        output.AddConditionalCueTag(ArenaTags.CueHitFlash);
    }
}
