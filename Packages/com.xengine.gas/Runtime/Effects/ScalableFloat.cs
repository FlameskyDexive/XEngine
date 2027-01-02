// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine;
using XEngine.Runtime;

namespace XEngine.GAS;

/// <summary>
/// Level-scalable numeric magnitude backed by a base scalar and optional XEngine <see cref="AnimationCurve"/>.
/// Mirrors UE's <c>FScalableFloat</c>: when <see cref="UseCurve"/> is enabled, evaluates
/// <c>MultiplyByCurve ? Value * Curve.Evaluate(level) : Curve.Evaluate(level)</c>.
/// </summary>
[InlineProperty]
public struct ScalableFloat
{
    public float Value;
    public bool UseCurve;

    [ShowIf(nameof(UseCurve))]
    public AnimationCurve? ScalingCurve;

    [ShowIf(nameof(UseCurve))]
    public bool MultiplyByCurve;

    public ScalableFloat(float value)
    {
        Value = value;
        UseCurve = false;
        ScalingCurve = null;
        MultiplyByCurve = true;
    }

    public ScalableFloat(float value, AnimationCurve curve, bool multiplyByCurve = true)
    {
        Value = value;
        UseCurve = true;
        ScalingCurve = curve;
        MultiplyByCurve = multiplyByCurve;
    }

    [HotPath]
    public readonly float Evaluate(float level = 1f)
    {
        if (!UseCurve || ScalingCurve == null)
            return Value;
        float sampled = ScalingCurve.Evaluate(level);
        return MultiplyByCurve ? Value * sampled : sampled;
    }

    public static implicit operator ScalableFloat(float value) => new(value);
}
