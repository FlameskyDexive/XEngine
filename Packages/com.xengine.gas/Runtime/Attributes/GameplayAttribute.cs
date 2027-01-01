// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine;

namespace XEngine.GAS;

/// <summary>Value-type backing data for a single GAS attribute.</summary>
public struct GameplayAttributeData
{
    public float BaseValue;
    public float CurrentValue;
    public float MinValue;
    public float MaxValue;
    public AttributeCalculateMode CalculateMode;
    public AttributeSupportedOps SupportedOps;
    public bool IsMetaAttribute;

    public GameplayAttributeData(
        float initialValue,
        float minValue = float.NegativeInfinity,
        float maxValue = float.PositiveInfinity,
        AttributeCalculateMode calculateMode = AttributeCalculateMode.Stacking,
        AttributeSupportedOps supportedOps = AttributeSupportedOps.All,
        bool isMetaAttribute = false)
    {
        MinValue = minValue;
        MaxValue = maxValue;
        CalculateMode = calculateMode;
        SupportedOps = supportedOps;
        IsMetaAttribute = isMetaAttribute;
        float clamped = isMetaAttribute ? initialValue : ClampValue(initialValue, minValue, maxValue);
        BaseValue = clamped;
        CurrentValue = clamped;
    }

    [HotPath]
    public static float ClampValue(float value, float min, float max)
    {
        if (value < min) return min;
        if (value > max) return max;
        return value;
    }
}

/// <summary>
/// Runtime GAS attribute unit holding Base and Current values, bounds, calculation rules,
/// and allocation-free pre/post change listener lists.
/// </summary>
public sealed class GameplayAttribute
{
    private const float Epsilon = 1e-6f;

    private GameplayAttributeData _data;
    private readonly List<Func<GameplayAttribute, float, float>> _preBaseListeners = new(2);
    private readonly List<Action<GameplayAttribute, float, float>> _postBaseListeners = new(4);
    private readonly List<Func<GameplayAttribute, float, float>> _preCurrentListeners = new(2);
    private readonly List<Action<GameplayAttribute, float, float>> _postCurrentListeners = new(4);

    public GameplayAttribute(
        string setName,
        string shortName,
        float initialValue = 0f,
        float minValue = float.NegativeInfinity,
        float maxValue = float.PositiveInfinity,
        AttributeCalculateMode calculateMode = AttributeCalculateMode.Stacking,
        AttributeSupportedOps supportedOps = AttributeSupportedOps.All,
        bool isMetaAttribute = false)
    {
        SetName = setName ?? throw new ArgumentNullException(nameof(setName));
        ShortName = shortName ?? throw new ArgumentNullException(nameof(shortName));
        FullName = $"{setName}.{shortName}";
        Reference = new AttributeRef(setName, shortName);
        _data = new GameplayAttributeData(
            initialValue, minValue, maxValue, calculateMode, supportedOps, isMetaAttribute);
    }

    public string SetName { get; }
    public string ShortName { get; }
    public string FullName { get; }
    public AttributeRef Reference { get; }

    public AttributeSet? OwnerSet { get; internal set; }

    public GameplayAttributeData Data => _data;
    public float BaseValue => _data.BaseValue;
    public float CurrentValue => _data.CurrentValue;
    public float MinValue => _data.MinValue;
    public float MaxValue => _data.MaxValue;
    public AttributeCalculateMode CalculateMode => _data.CalculateMode;
    public AttributeSupportedOps SupportedOps => _data.SupportedOps;
    public bool IsMetaAttribute => _data.IsMetaAttribute;

    public bool SupportsOperation(AttributeModifierOp op) => _data.SupportedOps.Supports(op);

    public void SetMinMax(float minValue, float maxValue)
    {
        _data.MinValue = minValue;
        _data.MaxValue = maxValue;
        if (!_data.IsMetaAttribute)
        {
            SetBaseValue(_data.BaseValue);
            SetCurrentValue(_data.CurrentValue);
        }
    }

    /// <summary>Initializes both Base and Current values cleanly (fires post-change events only if changed).</summary>
    public void InitValue(float value)
    {
        float clamped = _data.IsMetaAttribute
            ? value
            : GameplayAttributeData.ClampValue(value, _data.MinValue, _data.MaxValue);
        _data.BaseValue = clamped;
        _data.CurrentValue = clamped;
    }

    public void SetBaseValueWithoutEvent(float value)
    {
        _data.BaseValue = _data.IsMetaAttribute
            ? value
            : GameplayAttributeData.ClampValue(value, _data.MinValue, _data.MaxValue);
    }

    public void SetCurrentValueWithoutEvent(float value)
    {
        _data.CurrentValue = _data.IsMetaAttribute
            ? value
            : GameplayAttributeData.ClampValue(value, _data.MinValue, _data.MaxValue);
    }

    public void SetBaseValue(float proposedValue)
    {
        float next = proposedValue;
        OwnerSet?.PreAttributeBaseChange(this, ref next);

        for (int i = 0; i < _preBaseListeners.Count; i++)
            next = _preBaseListeners[i].Invoke(this, next);

        if (!_data.IsMetaAttribute)
            next = GameplayAttributeData.ClampValue(next, _data.MinValue, _data.MaxValue);

        float oldBase = _data.BaseValue;
        _data.BaseValue = next;

        if (MathF.Abs(oldBase - next) > Epsilon)
        {
            for (int i = 0; i < _postBaseListeners.Count; i++)
                _postBaseListeners[i].Invoke(this, oldBase, next);
        }
    }

    public void SetCurrentValue(float proposedValue)
    {
        float next = proposedValue;
        OwnerSet?.PreAttributeChange(this, ref next);

        for (int i = 0; i < _preCurrentListeners.Count; i++)
            next = _preCurrentListeners[i].Invoke(this, next);

        if (!_data.IsMetaAttribute)
            next = GameplayAttributeData.ClampValue(next, _data.MinValue, _data.MaxValue);

        float oldCurrent = _data.CurrentValue;
        _data.CurrentValue = next;

        if (MathF.Abs(oldCurrent - next) > Epsilon)
        {
            for (int i = 0; i < _postCurrentListeners.Count; i++)
                _postCurrentListeners[i].Invoke(this, oldCurrent, next);
        }
    }

    public void RegisterPreBaseValueChange(Func<GameplayAttribute, float, float> listener)
    {
        if (listener == null) return;
        for (int i = 0; i < _preBaseListeners.Count; i++)
            if (ReferenceEquals(_preBaseListeners[i], listener)) return;
        _preBaseListeners.Add(listener);
    }

    public void UnregisterPreBaseValueChange(Func<GameplayAttribute, float, float> listener)
    {
        for (int i = _preBaseListeners.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(_preBaseListeners[i], listener))
            {
                _preBaseListeners.RemoveAt(i);
                return;
            }
        }
    }

    public void RegisterPostBaseValueChange(Action<GameplayAttribute, float, float> listener)
    {
        if (listener == null) return;
        for (int i = 0; i < _postBaseListeners.Count; i++)
            if (ReferenceEquals(_postBaseListeners[i], listener)) return;
        _postBaseListeners.Add(listener);
    }

    public void UnregisterPostBaseValueChange(Action<GameplayAttribute, float, float> listener)
    {
        for (int i = _postBaseListeners.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(_postBaseListeners[i], listener))
            {
                _postBaseListeners.RemoveAt(i);
                return;
            }
        }
    }

    public void RegisterPreCurrentValueChange(Func<GameplayAttribute, float, float> listener)
    {
        if (listener == null) return;
        for (int i = 0; i < _preCurrentListeners.Count; i++)
            if (ReferenceEquals(_preCurrentListeners[i], listener)) return;
        _preCurrentListeners.Add(listener);
    }

    public void UnregisterPreCurrentValueChange(Func<GameplayAttribute, float, float> listener)
    {
        for (int i = _preCurrentListeners.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(_preCurrentListeners[i], listener))
            {
                _preCurrentListeners.RemoveAt(i);
                return;
            }
        }
    }

    public void RegisterPostCurrentValueChange(Action<GameplayAttribute, float, float> listener)
    {
        if (listener == null) return;
        for (int i = 0; i < _postCurrentListeners.Count; i++)
            if (ReferenceEquals(_postCurrentListeners[i], listener)) return;
        _postCurrentListeners.Add(listener);
    }

    public void UnregisterPostCurrentValueChange(Action<GameplayAttribute, float, float> listener)
    {
        for (int i = _postCurrentListeners.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(_postCurrentListeners[i], listener))
            {
                _postCurrentListeners.RemoveAt(i);
                return;
            }
        }
    }

    public void ClearListeners()
    {
        _preBaseListeners.Clear();
        _postBaseListeners.Clear();
        _preCurrentListeners.Clear();
        _postCurrentListeners.Clear();
    }
}
