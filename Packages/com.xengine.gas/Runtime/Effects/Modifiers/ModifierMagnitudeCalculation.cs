// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.Runtime;

namespace XEngine.GAS;

/// <summary>
/// Base class for custom modifier magnitude calculators (MMC).
/// Can be embedded inline polymorphically inside a <see cref="GameplayEffectModifier"/> or
/// shared across multiple effects via <see cref="ModifierMagnitudeCalculationAsset"/>.
/// </summary>
public abstract class ModifierMagnitudeCalculation
{
    /// <summary>Computes the final modifier magnitude given the active spec and base scalable value.</summary>
    public abstract float CalculateMagnitude(GameplayEffectSpec spec, float baseMagnitude);

    /// <summary>
    /// Optional hook returning a live <see cref="GameplayAttribute"/> to track for Duration/Infinite
    /// modifier auto-recalculation when that attribute changes.
    /// </summary>
    public virtual GameplayAttribute? ResolveTrackedAttribute(GameplayEffectSpec spec) => null;
}

/// <summary>Reusable ScriptableObject asset wrapping any <see cref="ModifierMagnitudeCalculation"/>.</summary>
[CreateAssetMenu("GAS/Modifier Magnitude Calculation")]
public sealed class ModifierMagnitudeCalculationAsset : ScriptableObject
{
    public string Description = "";
    public ModifierMagnitudeCalculation? Calculation = new ScalableFloatMMC();

    public float CalculateMagnitude(GameplayEffectSpec spec, float baseMagnitude)
        => Calculation != null ? Calculation.CalculateMagnitude(spec, baseMagnitude) : baseMagnitude;

    public GameplayAttribute? ResolveTrackedAttribute(GameplayEffectSpec spec)
        => Calculation?.ResolveTrackedAttribute(spec);
}

/// <summary>Linear / level-curved scaling over the modifier's base magnitude: <c>baseMagnitude * Coefficient + PreMultiplyAdditive</c>.</summary>
public sealed class ScalableFloatMMC : ModifierMagnitudeCalculation
{
    public float Coefficient = 1f;
    public float PostMultiplyAdditive;
    public ScalableFloat LevelMultiplier = new(1f);

    public override float CalculateMagnitude(GameplayEffectSpec spec, float baseMagnitude)
    {
        float levelScale = LevelMultiplier.Evaluate(spec.Level);
        return (baseMagnitude * Coefficient * levelScale) + PostMultiplyAdditive;
    }
}

/// <summary>
/// Computes magnitude from a Source or Target attribute (Snapshot or live Track, Current/Base/Bonus):
/// <c>(CapturedValue + PreMultiplyAdditive) * Coefficient + PostMultiplyAdditive</c>.
/// </summary>
public sealed class AttributeBasedMMC : ModifierMagnitudeCalculation
{
    public AttributeRef BackingAttribute;
    public AttributeCaptureSource CaptureSource = AttributeCaptureSource.Source;
    public AttributeCaptureType CaptureType = AttributeCaptureType.Snapshot;
    public AttributeCaptureValueSource ValueSource = AttributeCaptureValueSource.CurrentValue;

    public float Coefficient = 1f;
    public float PreMultiplyAdditive;
    public float PostMultiplyAdditive;

    public GameplayTagRequirements SourceTagFilter;
    public GameplayTagRequirements TargetTagFilter;

    public override float CalculateMagnitude(GameplayEffectSpec spec, float baseMagnitude)
    {
        if (!SourceTagFilter.IsEmpty && (spec.Source == null || !SourceTagFilter.RequirementsMet(spec.Source.Tags)))
            return 0f;
        if (!TargetTagFilter.IsEmpty && (spec.Owner == null || !TargetTagFilter.RequirementsMet(spec.Owner.Tags)))
            return 0f;

        if (!spec.TryGetCapturedAttributeValue(BackingAttribute, CaptureSource, CaptureType, ValueSource, out float captured))
            captured = 0f;

        return ((captured + PreMultiplyAdditive) * Coefficient) + PostMultiplyAdditive;
    }

    public override GameplayAttribute? ResolveTrackedAttribute(GameplayEffectSpec spec)
    {
        if (CaptureType != AttributeCaptureType.Track || !BackingAttribute.IsValid)
            return null;

        IAbilitySystemComponent? participant = CaptureSource == AttributeCaptureSource.Source
            ? spec.Source
            : spec.Owner;
        if (participant == null)
            return null;

        return participant.Attributes.TryGetAttribute(in BackingAttribute, out GameplayAttribute? attr)
            ? attr
            : null;
    }
}

/// <summary>Reads a runtime caller-injected magnitude from <see cref="GameplayEffectSpec"/> by Tag or string key.</summary>
public sealed class SetByCallerMMC : ModifierMagnitudeCalculation
{
    public bool UseTag = true;

    [ShowIf(nameof(UseTag))]
    public GameplayTag DataTag;

    [HideIf(nameof(UseTag))]
    public string DataKey = "";

    public float DefaultValue;
    public float Coefficient = 1f;
    public float Additive;

    public override float CalculateMagnitude(GameplayEffectSpec spec, float baseMagnitude)
    {
        float raw = UseTag
            ? (spec.TryGetSetByCallerValue(DataTag, out float tv) ? tv : DefaultValue)
            : (spec.TryGetSetByCallerValue(DataKey, out float kv) ? kv : DefaultValue);
        return (raw * Coefficient) + Additive;
    }
}

/// <summary>Scales modifier magnitude by the active effect's <see cref="GameplayEffectSpec.StackCount"/>.</summary>
public sealed class StackCountMMC : ModifierMagnitudeCalculation
{
    public float CoefficientPerStack = 1f;
    public float BaseOffset;
    public bool MultiplyWithBaseMagnitude = true;
    public AnimationCurve? StackCurve;

    public override float CalculateMagnitude(GameplayEffectSpec spec, float baseMagnitude)
    {
        float stacks = spec.StackCount;
        float scaled = StackCurve != null
            ? StackCurve.Evaluate(stacks)
            : (stacks * CoefficientPerStack) + BaseOffset;
        return MultiplyWithBaseMagnitude ? baseMagnitude * scaled : scaled;
    }
}
