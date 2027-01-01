// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Runtime;

namespace XEngine.GAS;

/// <summary>Serializable schema entry for one attribute inside <see cref="AttributeSetDefinitionAsset"/>.</summary>
public sealed class AttributeDefinitionEntry
{
    [Required]
    public string Name = "Health";

    public float DefaultValue = 100f;

    public bool ClampMin;
    [ShowIf(nameof(ClampMin))]
    public float MinValue;

    public bool ClampMax;
    [ShowIf(nameof(ClampMax))]
    public float MaxValue = 100f;

    public AttributeCalculateMode CalculateMode = AttributeCalculateMode.Stacking;
    public AttributeSupportedOps SupportedOps = AttributeSupportedOps.All;
    public bool IsMetaAttribute;
}

/// <summary>
/// Data-driven AttributeSet schema persisted as Echo text.
/// Can be instantiated directly at runtime via <see cref="DynamicAttributeSet"/> or optionally
/// compiled into a strongly-typed C# subclass from the GAS Workbench.
/// </summary>
[CreateAssetMenu("GAS/Attribute Set Definition")]
public sealed class AttributeSetDefinitionAsset : ScriptableObject
{
    [Required]
    public string SetName = "Combat";

    public string Description = "";

    [ListDrawerSettings(ShowItemCount = true, ListElementLabelName = "Name")]
    public List<AttributeDefinitionEntry> Attributes = new();

    public override void OnValidate()
    {
        Attributes ??= new List<AttributeDefinitionEntry>();
        if (string.IsNullOrWhiteSpace(SetName))
            SetName = "Combat";
    }
}

/// <summary>
/// Runtime data-driven <see cref="AttributeSet"/> constructed from an
/// <see cref="AttributeSetDefinitionAsset"/> or populated dynamically via code.
/// </summary>
public sealed class DynamicAttributeSet : AttributeSet
{
    public DynamicAttributeSet(string setName) : base(setName) { }

    public DynamicAttributeSet(AttributeSetDefinitionAsset definition)
        : base(definition?.SetName ?? "Dynamic")
    {
        if (definition is null || definition.IsDisposed || definition.Attributes == null)
            return;

        for (int i = 0; i < definition.Attributes.Count; i++)
        {
            AttributeDefinitionEntry entry = definition.Attributes[i];
            if (entry == null || string.IsNullOrWhiteSpace(entry.Name))
                continue;
            float min = entry.ClampMin ? entry.MinValue : float.NegativeInfinity;
            float max = entry.ClampMax ? entry.MaxValue : float.PositiveInfinity;
            RegisterAttribute(
                entry.Name,
                entry.DefaultValue,
                min,
                max,
                entry.CalculateMode,
                entry.SupportedOps,
                entry.IsMetaAttribute);
        }
    }

    public GameplayAttribute AddAttribute(
        string shortName,
        float initialValue = 0f,
        float minValue = float.NegativeInfinity,
        float maxValue = float.PositiveInfinity,
        AttributeCalculateMode calculateMode = AttributeCalculateMode.Stacking,
        AttributeSupportedOps supportedOps = AttributeSupportedOps.All,
        bool isMetaAttribute = false)
    {
        return RegisterAttribute(shortName, initialValue, minValue, maxValue, calculateMode, supportedOps, isMetaAttribute);
    }
}
