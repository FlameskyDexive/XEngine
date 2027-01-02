// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

namespace XEngine.GAS;

/// <summary>How an <see cref="AttributeAggregator"/> combines multiple active modifiers.</summary>
public enum AttributeCalculateMode : byte
{
    /// <summary>Standard deterministic channel formula: ((Base + Add) * (1 + AddPercent) * Mult / Div) + PostAdd, or Override.</summary>
    Stacking = 0,

    /// <summary>Takes the smallest Override modifier magnitude (useful for speed caps or cooldown floors).</summary>
    MinValueOnly = 1,

    /// <summary>Takes the largest Override modifier magnitude (useful for highest-priority armor/level).</summary>
    MaxValueOnly = 2,
}

/// <summary>Mathematical operation applied by a GameplayEffect modifier.</summary>
public enum AttributeModifierOp : byte
{
    /// <summary>Additive delta in the pre-multiply channel (use negative values to subtract).</summary>
    Add = 0,

    /// <summary>Additive percentage bonus summed before multiplying: <c>(Base + Add) * (1 + Sum(AddPercent))</c> (e.g. 0.25 = +25%).</summary>
    AddPercent = 1,

    /// <summary>Compound multiplicative factor: <c>*= magnitude</c>.</summary>
    Multiply = 2,

    /// <summary>Divisive factor: <c>/= magnitude</c> (ignores zero safely).</summary>
    Divide = 3,

    /// <summary>Flat additive delta applied after percentage and multiplicative scaling.</summary>
    PostAdd = 4,

    /// <summary>Directly replaces the evaluated value (overrides additive/multiplicative channels).</summary>
    Override = 5,
}

/// <summary>Bitmask of modifier operations permitted on a specific <see cref="GameplayAttribute"/>.</summary>
[Flags]
public enum AttributeSupportedOps : byte
{
    None = 0,
    Add = 1 << 0,
    AddPercent = 1 << 1,
    Multiply = 1 << 2,
    Divide = 1 << 3,
    PostAdd = 1 << 4,
    Override = 1 << 5,
    All = Add | AddPercent | Multiply | Divide | PostAdd | Override,
}

public static class AttributeSupportedOpsExtensions
{
    public static bool Supports(this AttributeSupportedOps mask, AttributeModifierOp op) => op switch
    {
        AttributeModifierOp.Add => (mask & AttributeSupportedOps.Add) != 0,
        AttributeModifierOp.AddPercent => (mask & AttributeSupportedOps.AddPercent) != 0,
        AttributeModifierOp.Multiply => (mask & AttributeSupportedOps.Multiply) != 0,
        AttributeModifierOp.Divide => (mask & AttributeSupportedOps.Divide) != 0,
        AttributeModifierOp.PostAdd => (mask & AttributeSupportedOps.PostAdd) != 0,
        AttributeModifierOp.Override => (mask & AttributeSupportedOps.Override) != 0,
        _ => false,
    };
}
