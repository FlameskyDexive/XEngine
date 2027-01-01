// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

namespace XEngine.GAS;

/// <summary>
/// Context passed to <see cref="AttributeSet.PreGameplayEffectExecute"/> and
/// <see cref="AttributeSet.PostGameplayEffectExecute"/> when an Instant or Periodic
/// GameplayEffect modifies an attribute's base value (including Meta Attributes).
/// </summary>
public readonly struct GameplayEffectModCallbackData
{
    public readonly GameplayAttribute Attribute;
    public readonly AttributeModifierOp Operation;
    public readonly float EvaluatedMagnitude;
    public readonly object? EffectSpec;
    public readonly object? EffectContext;
    public readonly object? TargetOwner;
    public readonly object? SourceOwner;

    public GameplayEffectModCallbackData(
        GameplayAttribute attribute,
        AttributeModifierOp operation,
        float evaluatedMagnitude,
        object? effectSpec = null,
        object? effectContext = null,
        object? targetOwner = null,
        object? sourceOwner = null)
    {
        Attribute = attribute;
        Operation = operation;
        EvaluatedMagnitude = evaluatedMagnitude;
        EffectSpec = effectSpec;
        EffectContext = effectContext;
        TargetOwner = targetOwner;
        SourceOwner = sourceOwner;
    }
}

/// <summary>
/// Base class for a logical group of <see cref="GameplayAttribute"/>s attached to an
/// AbilitySystemComponent (e.g. Combat, Movement, Weapon). Supports both hand-authored C#
/// subclasses with UE-style execution hooks and data-driven <see cref="DynamicAttributeSet"/>.
/// </summary>
public abstract class AttributeSet
{
    private readonly List<GameplayAttribute> _attributes = new(8);
    private readonly Dictionary<string, GameplayAttribute> _byShortName = new(8, StringComparer.OrdinalIgnoreCase);

    protected AttributeSet(string? setName = null)
    {
        SetName = string.IsNullOrWhiteSpace(setName) ? DeriveDefaultSetName(GetType()) : setName;
    }

    public string SetName { get; }

    public IReadOnlyList<GameplayAttribute> Attributes => _attributes;

    public GameplayAttribute? this[string shortName] => GetAttribute(shortName);

    public GameplayAttribute? GetAttribute(string shortName)
    {
        if (string.IsNullOrEmpty(shortName))
            return null;
        return _byShortName.TryGetValue(shortName, out GameplayAttribute? attr) ? attr : null;
    }

    protected GameplayAttribute RegisterAttribute(
        string shortName,
        float initialValue = 0f,
        float minValue = float.NegativeInfinity,
        float maxValue = float.PositiveInfinity,
        AttributeCalculateMode calculateMode = AttributeCalculateMode.Stacking,
        AttributeSupportedOps supportedOps = AttributeSupportedOps.All,
        bool isMetaAttribute = false)
    {
        if (string.IsNullOrWhiteSpace(shortName))
            throw new ArgumentException("Attribute short name cannot be empty.", nameof(shortName));
        if (_byShortName.ContainsKey(shortName))
            throw new InvalidOperationException($"Attribute '{SetName}.{shortName}' is already registered.");

        var attr = new GameplayAttribute(
            SetName, shortName, initialValue, minValue, maxValue, calculateMode, supportedOps, isMetaAttribute)
        {
            OwnerSet = this,
        };
        _attributes.Add(attr);
        _byShortName[shortName] = attr;
        return attr;
    }

    /// <summary>Called before a BaseValue change is committed; clamp or adjust <paramref name="newBaseValue"/>.</summary>
    public virtual void PreAttributeBaseChange(GameplayAttribute attribute, ref float newBaseValue) { }

    /// <summary>Called before a CurrentValue change is committed; clamp or adjust <paramref name="newCurrentValue"/>.</summary>
    public virtual void PreAttributeChange(GameplayAttribute attribute, ref float newCurrentValue) { }

    /// <summary>
    /// Called immediately before an Instant/Periodic modifier commits to <c>BaseValue</c>.
    /// Return <c>false</c> to veto the modification entirely.
    /// </summary>
    public virtual bool PreGameplayEffectExecute(in GameplayEffectModCallbackData data) => true;

    /// <summary>
    /// Called immediately after an Instant/Periodic modifier commits to <c>BaseValue</c>.
    /// Ideal place to consume Meta Attributes (e.g. <c>IncomingDamage</c> -> subtract from <c>Shield</c>/<c>Health</c>),
    /// clamp linked attributes (e.g. <c>Health &lt;= MaxHealth</c>), and dispatch combat events.
    /// </summary>
    public virtual void PostGameplayEffectExecute(in GameplayEffectModCallbackData data) { }

    /// <summary>Optional cleanup hook when the owning ASC disables or removes this AttributeSet.</summary>
    public virtual void Dispose()
    {
        for (int i = 0; i < _attributes.Count; i++)
            _attributes[i].ClearListeners();
    }

    private static string DeriveDefaultSetName(Type type)
    {
        string name = type.Name;
        if (name.StartsWith("AS_", StringComparison.Ordinal) && name.Length > 3)
            return name.Substring(3);
        if (name.EndsWith("AttributeSet", StringComparison.Ordinal) && name.Length > "AttributeSet".Length)
            return name.Substring(0, name.Length - "AttributeSet".Length);
        return name;
    }
}
