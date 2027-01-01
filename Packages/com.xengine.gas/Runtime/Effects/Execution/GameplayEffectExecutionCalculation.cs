// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Runtime;

namespace XEngine.GAS;

/// <summary>Declares one Source or Target attribute captured for a <see cref="GameplayEffectExecutionCalculation"/>.</summary>
public readonly struct AttributeCaptureDefinition
{
    public readonly AttributeRef Attribute;
    public readonly AttributeCaptureSource Source;
    public readonly AttributeCaptureType CaptureType;
    public readonly AttributeCaptureValueSource ValueSource;

    public AttributeCaptureDefinition(
        AttributeRef attribute,
        AttributeCaptureSource source,
        AttributeCaptureType captureType = AttributeCaptureType.Snapshot,
        AttributeCaptureValueSource valueSource = AttributeCaptureValueSource.CurrentValue)
    {
        Attribute = attribute;
        Source = source;
        CaptureType = captureType;
        ValueSource = valueSource;
    }
}

/// <summary>One concrete attribute modification emitted by a <see cref="GameplayEffectExecutionCalculation"/>.</summary>
public readonly struct EvaluatedExecutionModifier
{
    public readonly AttributeRef TargetAttribute;
    public readonly AttributeModifierOp Operation;
    public readonly float Magnitude;

    public EvaluatedExecutionModifier(AttributeRef targetAttribute, AttributeModifierOp operation, float magnitude)
    {
        TargetAttribute = targetAttribute;
        Operation = operation;
        Magnitude = magnitude;
    }
}

/// <summary>Read-only inputs provided to <see cref="GameplayEffectExecutionCalculation.Execute"/>.</summary>
public readonly struct GameplayEffectExecutionParameters
{
    public readonly GameplayEffectSpec Spec;
    public readonly IAbilitySystemComponent? Source;
    public readonly IAbilitySystemComponent Target;
    public readonly GameplayEffectContext Context;

    public GameplayEffectExecutionParameters(
        GameplayEffectSpec spec,
        IAbilitySystemComponent? source,
        IAbilitySystemComponent target,
        GameplayEffectContext context)
    {
        Spec = spec;
        Source = source;
        Target = target;
        Context = context;
    }

    public bool TryGetCapturedMagnitude(in AttributeCaptureDefinition def, out float value)
    {
        return Spec.TryGetCapturedAttributeValue(def.Attribute, def.Source, def.CaptureType, def.ValueSource, out value);
    }

    public float GetCapturedMagnitudeOrDefault(in AttributeCaptureDefinition def, float fallback = 0f)
    {
        return TryGetCapturedMagnitude(in def, out float value) ? value : fallback;
    }
}

/// <summary>Conditional GameplayCue entry emitted by a <see cref="GameplayEffectExecutionCalculation"/> with optional evaluated magnitude.</summary>
public readonly struct ConditionalCueEntry
{
    public readonly GameplayTag CueTag;
    public readonly float Magnitude;

    public ConditionalCueEntry(GameplayTag cueTag, float magnitude = 0f)
    {
        CueTag = cueTag;
        Magnitude = magnitude;
    }
}

/// <summary>Reusable output collector populated by <see cref="GameplayEffectExecutionCalculation.Execute"/>.</summary>
public sealed class GameplayEffectExecutionOutput
{
    private readonly List<EvaluatedExecutionModifier> _modifiers = new(4);
    private readonly List<GameplayTag> _conditionalCueTags = new(2);
    private readonly List<ConditionalCueEntry> _conditionalCues = new(2);

    public bool SuppressDefaultCues { get; set; }
    public IReadOnlyList<EvaluatedExecutionModifier> Modifiers => _modifiers;
    public IReadOnlyList<GameplayTag> ConditionalCueTags => _conditionalCueTags;
    public IReadOnlyList<ConditionalCueEntry> ConditionalCues => _conditionalCues;

    public void AddOutputModifier(AttributeRef targetAttribute, AttributeModifierOp op, float magnitude)
    {
        _modifiers.Add(new EvaluatedExecutionModifier(targetAttribute, op, magnitude));
    }

    public void AddConditionalCueTag(GameplayTag cueTag) => AddConditionalCueTag(cueTag, 0f);

    public void AddConditionalCueTag(GameplayTag cueTag, float magnitude)
    {
        if (cueTag.IsValid)
        {
            _conditionalCueTags.Add(cueTag);
            _conditionalCues.Add(new ConditionalCueEntry(cueTag, magnitude));
        }
    }

    public void Reset()
    {
        _modifiers.Clear();
        _conditionalCueTags.Clear();
        _conditionalCues.Clear();
        SuppressDefaultCues = false;
    }
}

/// <summary>
/// Full UE-style multi-attribute GameplayEffect execution calculation (GEEC).
/// Captures arbitrary Source &amp; Target attributes (Snapshot or Track), reads Source &amp; Target
/// tags and SetByCaller magnitudes, mutates <see cref="GameplayEffectContext"/> flags (e.g. Crit),
/// and emits zero or more evaluated attribute modifications.
/// </summary>
public abstract class GameplayEffectExecutionCalculation
{
    public virtual ReadOnlySpan<AttributeCaptureDefinition> RelevantAttributesToCapture => ReadOnlySpan<AttributeCaptureDefinition>.Empty;

    public abstract void Execute(
        in GameplayEffectExecutionParameters parameters,
        GameplayEffectExecutionOutput output);
}

/// <summary>Reusable ScriptableObject asset hosting a polymorphic <see cref="GameplayEffectExecutionCalculation"/>.</summary>
[CreateAssetMenu("GAS/Gameplay Effect Execution")]
public sealed class GameplayEffectExecutionAsset : ScriptableObject
{
    public string Description = "";
    public GameplayEffectExecutionCalculation? Execution;
}
