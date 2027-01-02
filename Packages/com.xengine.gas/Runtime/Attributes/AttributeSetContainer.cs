// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

namespace XEngine.GAS;

/// <summary>
/// Manages all <see cref="AttributeSet"/>s and their paired <see cref="AttributeAggregator"/>s
/// on a single AbilitySystemComponent.
/// </summary>
public sealed class AttributeSetContainer
{
    private const float DivideEpsilon = 1e-6f;

    private readonly List<AttributeSet> _setList = new(4);
    private readonly Dictionary<string, AttributeSet> _setsByName = new(4, StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Type, AttributeSet> _setsByType = new(4);
    private readonly Dictionary<string, GameplayAttribute> _attributesByFullName = new(16, StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<GameplayAttribute, AttributeAggregator> _aggregators = new(16);
    private bool _enabled;

    public IReadOnlyList<AttributeSet> Sets => _setList;

    public void Enable()
    {
        if (_enabled) return;
        _enabled = true;
        foreach (var kv in _aggregators)
            kv.Value.Enable();
    }

    public void Disable()
    {
        if (!_enabled) return;
        _enabled = false;
        foreach (var kv in _aggregators)
            kv.Value.Disable();
    }

    public T AddSet<T>() where T : AttributeSet, new()
    {
        if (_setsByType.TryGetValue(typeof(T), out AttributeSet? existing))
            return (T)existing;

        var instance = new T();
        AddSetInstance(instance);
        return instance;
    }

    public AttributeSet AddSet(Type attributeSetType)
    {
        if (attributeSetType == null || !typeof(AttributeSet).IsAssignableFrom(attributeSetType) || attributeSetType.IsAbstract)
            throw new ArgumentException($"Invalid AttributeSet type: '{attributeSetType?.FullName}'.", nameof(attributeSetType));

        if (_setsByType.TryGetValue(attributeSetType, out AttributeSet? existing))
            return existing;

        var instance = (AttributeSet)Activator.CreateInstance(attributeSetType)!;
        AddSetInstance(instance);
        return instance;
    }

    public AttributeSet AddSetInstance(AttributeSet set)
    {
        if (set == null)
            throw new ArgumentNullException(nameof(set));

        if (_setsByName.TryGetValue(set.SetName, out AttributeSet? existing))
            return existing;

        _setList.Add(set);
        _setsByName[set.SetName] = set;
        Type concreteType = set.GetType();
        if (concreteType != typeof(DynamicAttributeSet) && !_setsByType.ContainsKey(concreteType))
            _setsByType[concreteType] = set;

        IReadOnlyList<GameplayAttribute> attrs = set.Attributes;
        for (int i = 0; i < attrs.Count; i++)
        {
            GameplayAttribute attr = attrs[i];
            _attributesByFullName[attr.FullName] = attr;
            var aggregator = new AttributeAggregator(attr);
            _aggregators[attr] = aggregator;
            if (_enabled)
                aggregator.Enable();
        }

        return set;
    }

    public bool TryGetSet<T>(out T? set) where T : AttributeSet
    {
        if (_setsByType.TryGetValue(typeof(T), out AttributeSet? found))
        {
            set = (T)found;
            return true;
        }
        set = null;
        return false;
    }

    public T? GetSet<T>() where T : AttributeSet => TryGetSet<T>(out T? set) ? set : null;

    public AttributeSet? GetSetByName(string setName)
    {
        if (string.IsNullOrEmpty(setName))
            return null;
        return _setsByName.TryGetValue(setName, out AttributeSet? set) ? set : null;
    }

    public bool TryGetAttribute(in AttributeRef attrRef, out GameplayAttribute? attribute)
    {
        return TryGetAttribute(attrRef.SetName, attrRef.AttributeName, out attribute);
    }

    public bool TryGetAttribute(string setName, string shortName, out GameplayAttribute? attribute)
    {
        if (_setsByName.TryGetValue(setName, out AttributeSet? set))
        {
            attribute = set.GetAttribute(shortName);
            return attribute != null;
        }
        attribute = null;
        return false;
    }

    public bool TryGetAttributeByFullName(string fullName, out GameplayAttribute? attribute)
    {
        if (string.IsNullOrEmpty(fullName))
        {
            attribute = null;
            return false;
        }
        return _attributesByFullName.TryGetValue(fullName, out attribute);
    }

    public AttributeAggregator? GetAggregator(GameplayAttribute attribute)
    {
        return _aggregators.TryGetValue(attribute, out AttributeAggregator? agg) ? agg : null;
    }

    public float? GetCurrentValue(in AttributeRef attrRef)
        => TryGetAttribute(in attrRef, out GameplayAttribute? attr) ? attr!.CurrentValue : null;

    public float? GetBaseValue(in AttributeRef attrRef)
        => TryGetAttribute(in attrRef, out GameplayAttribute? attr) ? attr!.BaseValue : null;

    /// <summary>
    /// Applies an Instant or Periodic modifier directly to an attribute's BaseValue,
    /// invoking <see cref="AttributeSet.PreGameplayEffectExecute"/> and
    /// <see cref="AttributeSet.PostGameplayEffectExecute"/> and auto-resetting Meta Attributes.
    /// </summary>
    public bool ApplyInstantModifier(
        GameplayAttribute attribute,
        AttributeModifierOp op,
        float evaluatedMagnitude,
        object? effectSpec = null,
        object? effectContext = null,
        object? targetOwner = null,
        object? sourceOwner = null)
    {
        if (attribute == null)
            return false;

        if (!attribute.SupportsOperation(op))
            throw new InvalidOperationException($"Attribute '{attribute.FullName}' does not support '{op}'.");

        if (attribute.CalculateMode != AttributeCalculateMode.Stacking && !attribute.IsMetaAttribute)
            throw new InvalidOperationException(
                $"Instant modifiers only apply to Stacking or Meta attributes (got '{attribute.FullName}' with {attribute.CalculateMode}).");

        AttributeSet? ownerSet = attribute.OwnerSet;
        var callbackData = new GameplayEffectModCallbackData(
            attribute, op, evaluatedMagnitude, effectSpec, effectContext, targetOwner, sourceOwner);

        if (ownerSet != null && !ownerSet.PreGameplayEffectExecute(in callbackData))
            return false;

        float nextBase = ComputeInstantBaseValue(attribute.BaseValue, op, evaluatedMagnitude);
        attribute.SetBaseValue(nextBase);

        // If aggregator is not yet enabled, keep CurrentValue synchronized for direct/instant modifications.
        if (!_enabled && _aggregators.TryGetValue(attribute, out AttributeAggregator? agg))
            agg.Recalculate();

        ownerSet?.PostGameplayEffectExecute(in callbackData);

        // Meta Attributes (like IncomingDamage / IncomingHealing) are transient accumulators
        // consumed inside PostGameplayEffectExecute and reset back to 0 immediately after.
        if (attribute.IsMetaAttribute)
        {
            attribute.SetBaseValueWithoutEvent(0f);
            attribute.SetCurrentValueWithoutEvent(0f);
        }

        return true;
    }

    private static float ComputeInstantBaseValue(float currentBase, AttributeModifierOp op, float magnitude)
    {
        switch (op)
        {
            case AttributeModifierOp.Add:
            case AttributeModifierOp.PostAdd:
                return currentBase + magnitude;
            case AttributeModifierOp.AddPercent:
                return currentBase * (1f + magnitude);
            case AttributeModifierOp.Multiply:
                return currentBase * magnitude;
            case AttributeModifierOp.Divide:
                return MathF.Abs(magnitude) > DivideEpsilon ? currentBase / magnitude : currentBase;
            case AttributeModifierOp.Override:
                return magnitude;
            default:
                return currentBase;
        }
    }

    /// <summary>Captures every attribute's CurrentValue into a caller-owned dictionary (reusable buffer).</summary>
    public void CaptureCurrentSnapshot(Dictionary<string, float> destination)
    {
        destination.Clear();
        for (int s = 0; s < _setList.Count; s++)
        {
            IReadOnlyList<GameplayAttribute> attrs = _setList[s].Attributes;
            for (int a = 0; a < attrs.Count; a++)
            {
                GameplayAttribute attr = attrs[a];
                destination[attr.FullName] = attr.CurrentValue;
            }
        }
    }

    /// <summary>Captures every attribute's BaseValue into a caller-owned dictionary (reusable buffer).</summary>
    public void CaptureBaseSnapshot(Dictionary<string, float> destination)
    {
        destination.Clear();
        for (int s = 0; s < _setList.Count; s++)
        {
            IReadOnlyList<GameplayAttribute> attrs = _setList[s].Attributes;
            for (int a = 0; a < attrs.Count; a++)
            {
                GameplayAttribute attr = attrs[a];
                destination[attr.FullName] = attr.BaseValue;
            }
        }
    }

    public void ClearAllModifiers()
    {
        foreach (var kv in _aggregators)
            kv.Value.ClearModifiers();
    }

    public void Clear()
    {
        Disable();
        for (int i = 0; i < _setList.Count; i++)
            _setList[i].Dispose();
        _setList.Clear();
        _setsByName.Clear();
        _setsByType.Clear();
        _attributesByFullName.Clear();
        _aggregators.Clear();
    }
}
