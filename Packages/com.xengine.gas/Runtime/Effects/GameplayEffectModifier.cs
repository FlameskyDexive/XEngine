// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.Runtime;

namespace XEngine.GAS;

/// <summary>Single attribute modification entry authored inside a <see cref="GameplayEffect"/>.</summary>
public sealed class GameplayEffectModifier
{
    public AttributeRef Attribute;
    public AttributeModifierOp Operation = AttributeModifierOp.Add;
    public ScalableFloat Magnitude = new(0f);

    /// <summary>Optional inline polymorphic calculator (takes precedence over <see cref="CalculationAsset"/>).</summary>
    public ModifierMagnitudeCalculation? Calculation;

    /// <summary>Optional reusable ScriptableObject MMC asset.</summary>
    public AssetRef<ModifierMagnitudeCalculationAsset> CalculationAsset;

    public GameplayTagRequirements SourceTagRequirements;
    public GameplayTagRequirements TargetTagRequirements;

    public bool AreTagRequirementsMet(GameplayEffectSpec spec)
    {
        if (!SourceTagRequirements.IsEmpty && (spec.Source == null || !SourceTagRequirements.RequirementsMet(spec.Source.Tags)))
            return false;
        if (!TargetTagRequirements.IsEmpty && (spec.Owner == null || !TargetTagRequirements.RequirementsMet(spec.Owner.Tags)))
            return false;
        return true;
    }

    public float EvaluateMagnitude(GameplayEffectSpec spec)
    {
        float baseValue = Magnitude.Evaluate(spec.Level);
        if (Calculation != null)
            return Calculation.CalculateMagnitude(spec, baseValue);
        ModifierMagnitudeCalculationAsset? asset = CalculationAsset.Res;
        if (asset is not null && !asset.IsDisposed)
            return asset.CalculateMagnitude(spec, baseValue);
        return baseValue;
    }

    public GameplayAttribute? ResolveTrackedAttribute(GameplayEffectSpec spec)
    {
        if (Calculation != null)
            return Calculation.ResolveTrackedAttribute(spec);
        ModifierMagnitudeCalculationAsset? asset = CalculationAsset.Res;
        if (asset is not null && !asset.IsDisposed)
            return asset.ResolveTrackedAttribute(spec);
        return null;
    }
}
