// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine;
using XEngine.Runtime;

namespace XEngine.GAS;

/// <summary>
/// Allocation-free evaluator callback used by <see cref="AttributeAggregator"/> to compute
/// dynamic modifier magnitudes without allocating per-modifier closure delegates.
/// </summary>
public interface IAggregatorModifierEvaluator
{
    float EvaluateMagnitude(object source, int modifierIndex);
}

/// <summary>Single active modifier entry tracked by an <see cref="AttributeAggregator"/>.</summary>
public readonly struct AggregatorModifierEntry
{
    public readonly object Source;
    public readonly string SourceLabel;
    public readonly AttributeModifierOp Operation;
    public readonly float StaticMagnitude;
    public readonly IAggregatorModifierEvaluator? DynamicEvaluator;
    public readonly int ModifierIndex;
    public readonly GameplayAttribute? TrackedDependency;

    public AggregatorModifierEntry(
        object source,
        string sourceLabel,
        AttributeModifierOp operation,
        float staticMagnitude,
        IAggregatorModifierEvaluator? dynamicEvaluator = null,
        int modifierIndex = 0,
        GameplayAttribute? trackedDependency = null)
    {
        Source = source;
        SourceLabel = sourceLabel;
        Operation = operation;
        StaticMagnitude = staticMagnitude;
        DynamicEvaluator = dynamicEvaluator;
        ModifierIndex = modifierIndex;
        TrackedDependency = trackedDependency;
    }

    [HotPath]
    public float Evaluate()
    {
        return DynamicEvaluator != null
            ? DynamicEvaluator.EvaluateMagnitude(Source, ModifierIndex)
            : StaticMagnitude;
    }
}

/// <summary>Snapshot entry exposed to editor debuggers showing every active modifier on an attribute.</summary>
public readonly struct ActiveModifierDebugInfo
{
    public readonly string SourceLabel;
    public readonly AttributeModifierOp Operation;
    public readonly float EvaluatedMagnitude;

    public ActiveModifierDebugInfo(string sourceLabel, AttributeModifierOp operation, float evaluatedMagnitude)
    {
        SourceLabel = sourceLabel;
        Operation = operation;
        EvaluatedMagnitude = evaluatedMagnitude;
    }
}

/// <summary>
/// Deterministic, order-independent modifier aggregator for a single <see cref="GameplayAttribute"/>.
/// Evaluates active Duration/Infinite modifiers using channel ordering:
/// <c>((BaseValue + SumAdd) * (1 + SumAddPercent) * ProdMultiply / ProdDivide) + SumPostAdd</c>,
/// with Override precedence, Track-mode dependency subscription, and cycle-guard protection.
/// </summary>
public sealed class AttributeAggregator
{
    private const float DivideEpsilon = 1e-6f;

    private readonly GameplayAttribute _attribute;
    private readonly List<AggregatorModifierEntry> _modifiers = new(8);
    private readonly List<GameplayAttribute> _subscribedDependencies = new(4);
    private readonly Action<GameplayAttribute, float, float> _onBaseChangedHandler;
    private readonly Action<GameplayAttribute, float, float> _onDependencyChangedHandler;
    private bool _enabled;
    private bool _isRecalculating;

    public AttributeAggregator(GameplayAttribute attribute)
    {
        _attribute = attribute ?? throw new ArgumentNullException(nameof(attribute));
        _onBaseChangedHandler = OnBaseValueChanged;
        _onDependencyChangedHandler = OnDependencyAttributeChanged;
    }

    public GameplayAttribute Attribute => _attribute;
    public int ActiveModifierCount => _modifiers.Count;

    public void Enable()
    {
        if (_enabled) return;
        _enabled = true;
        _attribute.RegisterPostBaseValueChange(_onBaseChangedHandler);
        Recalculate();
    }

    public void Disable()
    {
        if (!_enabled) return;
        _enabled = false;
        _attribute.UnregisterPostBaseValueChange(_onBaseChangedHandler);
        UnsubscribeAllDependencies();
        _modifiers.Clear();
    }

    /// <summary>Clears all modifiers cleanly and resets CurrentValue back to BaseValue.</summary>
    public void ClearModifiers()
    {
        UnsubscribeAllDependencies();
        if (_modifiers.Count == 0)
            return;
        _modifiers.Clear();
        Recalculate();
    }

    /// <summary>Begins a batch rebuild of the active modifier list (pair with <see cref="EndRebuild"/>).</summary>
    public void BeginRebuild()
    {
        UnsubscribeAllDependencies();
        _modifiers.Clear();
    }

    /// <summary>Appends one active modifier during a rebuild or direct add.</summary>
    public void AddModifier(in AggregatorModifierEntry entry, bool recalculateImmediately = false)
    {
        if (!_attribute.SupportsOperation(entry.Operation))
            throw new InvalidOperationException(
                $"Attribute '{_attribute.FullName}' does not support modifier operation '{entry.Operation}'.");

        if (_attribute.CalculateMode != AttributeCalculateMode.Stacking && entry.Operation != AttributeModifierOp.Override)
            throw new InvalidOperationException(
                $"Attribute '{_attribute.FullName}' uses {nameof(AttributeCalculateMode)}.{_attribute.CalculateMode} and only accepts Override modifiers.");

        _modifiers.Add(entry);
        if (entry.TrackedDependency != null && !ReferenceEquals(entry.TrackedDependency, _attribute))
            SubscribeDependency(entry.TrackedDependency);

        if (recalculateImmediately)
            Recalculate();
    }

    /// <summary>Removes all modifiers originating from <paramref name="source"/>.</summary>
    public bool RemoveModifiersFromSource(object source, bool recalculateImmediately = true)
    {
        if (source == null || _modifiers.Count == 0)
            return false;

        bool removed = false;
        for (int i = _modifiers.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(_modifiers[i].Source, source))
            {
                _modifiers.RemoveAt(i);
                removed = true;
            }
        }

        if (removed)
        {
            RebuildDependencySubscriptions();
            if (recalculateImmediately)
                Recalculate();
        }
        return removed;
    }

    /// <summary>Finishes a batch rebuild and recalculates CurrentValue once.</summary>
    public void EndRebuild() => Recalculate();

    /// <summary>Re-evaluates CurrentValue from BaseValue + active modifiers with cycle protection.</summary>
    public void Recalculate()
    {
        if (_isRecalculating)
        {
            Debug.LogWarning($"[GAS] Cyclic Track dependency detected while recalculating '{_attribute.FullName}'. Breaking cycle.");
            return;
        }

        _isRecalculating = true;
        try
        {
            float evaluated = EvaluateFormula();
            _attribute.SetCurrentValue(evaluated);
        }
        finally
        {
            _isRecalculating = false;
        }
    }

    /// <summary>Pure deterministic formula evaluation (zero allocations).</summary>
    [HotPath]
    public float EvaluateFormula()
    {
        int count = _modifiers.Count;
        if (count == 0)
            return _attribute.BaseValue;

        switch (_attribute.CalculateMode)
        {
            case AttributeCalculateMode.Stacking:
                return EvaluateStacking(count);
            case AttributeCalculateMode.MinValueOnly:
                return EvaluateMinOnly(count);
            case AttributeCalculateMode.MaxValueOnly:
                return EvaluateMaxOnly(count);
            default:
                return _attribute.BaseValue;
        }
    }

    [HotPath]
    private float EvaluateStacking(int count)
    {
        float sumAdd = 0f;
        float sumAddPercent = 0f;
        float prodMultiply = 1f;
        float prodDivide = 1f;
        float sumPostAdd = 0f;
        bool hasOverride = false;
        float overrideValue = 0f;

        for (int i = 0; i < count; i++)
        {
            AggregatorModifierEntry entry = _modifiers[i];
            float mag = entry.Evaluate();
            switch (entry.Operation)
            {
                case AttributeModifierOp.Add:
                    sumAdd += mag;
                    break;
                case AttributeModifierOp.AddPercent:
                    sumAddPercent += mag;
                    break;
                case AttributeModifierOp.Multiply:
                    prodMultiply *= mag;
                    break;
                case AttributeModifierOp.Divide:
                    if (MathF.Abs(mag) > DivideEpsilon)
                        prodDivide *= mag;
                    break;
                case AttributeModifierOp.PostAdd:
                    sumPostAdd += mag;
                    break;
                case AttributeModifierOp.Override:
                    hasOverride = true;
                    overrideValue = mag;
                    break;
            }
        }

        if (hasOverride)
            return overrideValue;

        float basePlusAdd = _attribute.BaseValue + sumAdd;
        float scaled = basePlusAdd * (1f + sumAddPercent) * prodMultiply;
        if (MathF.Abs(prodDivide) > DivideEpsilon)
            scaled /= prodDivide;
        return scaled + sumPostAdd;
    }

    [HotPath]
    private float EvaluateMinOnly(int count)
    {
        bool found = false;
        float min = float.PositiveInfinity;
        for (int i = 0; i < count; i++)
        {
            float mag = _modifiers[i].Evaluate();
            if (!found || mag < min)
            {
                min = mag;
                found = true;
            }
        }
        return found ? min : _attribute.BaseValue;
    }

    [HotPath]
    private float EvaluateMaxOnly(int count)
    {
        bool found = false;
        float max = float.NegativeInfinity;
        for (int i = 0; i < count; i++)
        {
            float mag = _modifiers[i].Evaluate();
            if (!found || mag > max)
            {
                max = mag;
                found = true;
            }
        }
        return found ? max : _attribute.BaseValue;
    }

    public void FillActiveModifiersDebug(List<ActiveModifierDebugInfo> results)
    {
        results.Clear();
        for (int i = 0; i < _modifiers.Count; i++)
        {
            AggregatorModifierEntry e = _modifiers[i];
            results.Add(new ActiveModifierDebugInfo(e.SourceLabel, e.Operation, e.Evaluate()));
        }
    }

    private void OnBaseValueChanged(GameplayAttribute attr, float oldBase, float newBase)
    {
        Recalculate();
    }

    private void OnDependencyAttributeChanged(GameplayAttribute dep, float oldVal, float newVal)
    {
        Recalculate();
    }

    private void SubscribeDependency(GameplayAttribute dep)
    {
        for (int i = 0; i < _subscribedDependencies.Count; i++)
        {
            if (ReferenceEquals(_subscribedDependencies[i], dep))
                return;
        }
        _subscribedDependencies.Add(dep);
        dep.RegisterPostCurrentValueChange(_onDependencyChangedHandler);
    }

    private void UnsubscribeAllDependencies()
    {
        for (int i = 0; i < _subscribedDependencies.Count; i++)
            _subscribedDependencies[i].UnregisterPostCurrentValueChange(_onDependencyChangedHandler);
        _subscribedDependencies.Clear();
    }

    private void RebuildDependencySubscriptions()
    {
        UnsubscribeAllDependencies();
        for (int i = 0; i < _modifiers.Count; i++)
        {
            GameplayAttribute? dep = _modifiers[i].TrackedDependency;
            if (dep != null && !ReferenceEquals(dep, _attribute))
                SubscribeDependency(dep);
        }
    }
}
