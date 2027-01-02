// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

namespace XEngine.XTween;

/// <summary>Standard easing curve identifiers for XTween animations.</summary>
public enum XEase : byte
{
    Linear = 0,
    InSine,
    OutSine,
    InOutSine,
    InQuad,
    OutQuad,
    InOutQuad,
    InCubic,
    OutCubic,
    InOutCubic,
    InQuart,
    OutQuart,
    InOutQuart,
    InQuint,
    OutQuint,
    InOutQuint,
    InExpo,
    OutExpo,
    InOutExpo,
    InCirc,
    OutCirc,
    InOutCirc,
    InBack,
    OutBack,
    InOutBack,
    InElastic,
    OutElastic,
    InOutElastic,
    InBounce,
    OutBounce,
    InOutBounce,
    Custom,
}

/// <summary>Looping mode for tweens and sequences.</summary>
public enum XLoopType : byte
{
    /// <summary>Restarts from the initial value on each loop.</summary>
    Restart = 0,
    /// <summary>Alternates forward and backward across consecutive loops.</summary>
    Yoyo = 1,
    /// <summary>Accumulates the total delta onto each subsequent loop.</summary>
    Incremental = 2,
}

/// <summary>Engine phase in which a tween advances.</summary>
public enum XUpdateType : byte
{
    Normal = 0,
    Fixed = 1,
    Late = 2,
}

/// <summary>Lifecycle policy applied when a tween is linked to a <c>GameObject</c> or <c>EngineObject</c>.</summary>
public enum XLinkBehaviour : byte
{
    KillOnDestroy = 0,
    PauseOnDisable = 1,
    PauseOnDisablePlayOnEnable = 2,
    PauseOnDisableRestartOnEnable = 3,
    CompleteOnDisable = 4,
    RewindOnDisable = 5,
    KillOnDisable = 6,
}

/// <summary>Rotation interpolation mode for Euler angle shortcuts.</summary>
public enum XRotateMode : byte
{
    /// <summary>Shortest-path angle interpolation per Euler axis.</summary>
    Fast = 0,
    /// <summary>Direct linear interpolation allowing rotations beyond 360 degrees.</summary>
    FastBeyond360 = 1,
    /// <summary>Adds the target Euler delta in world space.</summary>
    WorldAxisAdd = 2,
    /// <summary>Adds the target Euler delta in local space.</summary>
    LocalAxisAdd = 3,
}

/// <summary>Pure mathematical evaluator for <see cref="XEase"/> curves.</summary>
public static class XEaseEvaluator
{
    private const float Pi = MathF.PI;
    private const float HalfPi = MathF.PI * 0.5f;
    private const float BackC1 = 1.70158f;
    private const float BackC2 = BackC1 * 1.525f;
    private const float BackC3 = BackC1 + 1f;
    private const float ElasticC4 = 2f * MathF.PI / 3f;
    private const float ElasticC5 = 2f * MathF.PI / 4.5f;

    /// <summary>
    /// Evaluates an easing curve at normalized time <paramref name="t"/> (typically in [0, 1]).
    /// When <paramref name="ease"/> is <see cref="XEase.Custom"/>, invokes <paramref name="customEase"/>.
    /// </summary>
    public static float Evaluate(
        XEase ease,
        float t,
        float overshootOrAmplitude = 1.70158f,
        float period = 0f,
        Func<float, float>? customEase = null)
    {
        if (ease == XEase.Custom && customEase != null)
            return customEase(t);

        if (t <= 0f) return 0f;
        if (t >= 1f) return 1f;

        return ease switch
        {
            XEase.Linear => t,

            XEase.InSine => 1f - MathF.Cos(t * HalfPi),
            XEase.OutSine => MathF.Sin(t * HalfPi),
            XEase.InOutSine => -0.5f * (MathF.Cos(Pi * t) - 1f),

            XEase.InQuad => t * t,
            XEase.OutQuad => 1f - (1f - t) * (1f - t),
            XEase.InOutQuad => t < 0.5f
                ? 2f * t * t
                : 1f - 0.5f * MathF.Pow(-2f * t + 2f, 2f),

            XEase.InCubic => t * t * t,
            XEase.OutCubic => 1f - MathF.Pow(1f - t, 3f),
            XEase.InOutCubic => t < 0.5f
                ? 4f * t * t * t
                : 1f - 0.5f * MathF.Pow(-2f * t + 2f, 3f),

            XEase.InQuart => t * t * t * t,
            XEase.OutQuart => 1f - MathF.Pow(1f - t, 4f),
            XEase.InOutQuart => t < 0.5f
                ? 8f * t * t * t * t
                : 1f - 0.5f * MathF.Pow(-2f * t + 2f, 4f),

            XEase.InQuint => t * t * t * t * t,
            XEase.OutQuint => 1f - MathF.Pow(1f - t, 5f),
            XEase.InOutQuint => t < 0.5f
                ? 16f * t * t * t * t * t
                : 1f - 0.5f * MathF.Pow(-2f * t + 2f, 5f),

            XEase.InExpo => MathF.Pow(2f, 10f * t - 10f),
            XEase.OutExpo => 1f - MathF.Pow(2f, -10f * t),
            XEase.InOutExpo => t < 0.5f
                ? 0.5f * MathF.Pow(2f, 20f * t - 10f)
                : 1f - 0.5f * MathF.Pow(2f, -20f * t + 10f),

            XEase.InCirc => 1f - MathF.Sqrt(MathF.Max(0f, 1f - t * t)),
            XEase.OutCirc => MathF.Sqrt(MathF.Max(0f, 1f - (t - 1f) * (t - 1f))),
            XEase.InOutCirc => t < 0.5f
                ? 0.5f * (1f - MathF.Sqrt(MathF.Max(0f, 1f - 4f * t * t)))
                : 0.5f * (MathF.Sqrt(MathF.Max(0f, 1f - MathF.Pow(-2f * t + 2f, 2f))) + 1f),

            XEase.InBack => EvalInBack(t, overshootOrAmplitude),
            XEase.OutBack => EvalOutBack(t, overshootOrAmplitude),
            XEase.InOutBack => EvalInOutBack(t, overshootOrAmplitude),

            XEase.InElastic => EvalInElastic(t, overshootOrAmplitude, period),
            XEase.OutElastic => EvalOutElastic(t, overshootOrAmplitude, period),
            XEase.InOutElastic => EvalInOutElastic(t, overshootOrAmplitude, period),

            XEase.InBounce => 1f - EvalOutBounce(1f - t),
            XEase.OutBounce => EvalOutBounce(t),
            XEase.InOutBounce => t < 0.5f
                ? 0.5f * (1f - EvalOutBounce(1f - 2f * t))
                : 0.5f * (1f + EvalOutBounce(2f * t - 1f)),

            _ => t,
        };
    }

    private static float EvalInBack(float t, float s)
    {
        float c1 = s == BackC1 ? BackC1 : s;
        float c3 = c1 + 1f;
        return c3 * t * t * t - c1 * t * t;
    }

    private static float EvalOutBack(float t, float s)
    {
        float c1 = s == BackC1 ? BackC1 : s;
        float c3 = c1 + 1f;
        float x = t - 1f;
        return 1f + c3 * x * x * x + c1 * x * x;
    }

    private static float EvalInOutBack(float t, float s)
    {
        float c2 = s == BackC1 ? BackC2 : s * 1.525f;
        return t < 0.5f
            ? 0.5f * (4f * t * t * ((c2 + 1f) * 2f * t - c2))
            : 0.5f * (MathF.Pow(2f * t - 2f, 2f) * ((c2 + 1f) * (2f * t - 2f) + c2) + 2f);
    }

    private static float EvalInElastic(float t, float amplitude, float period)
    {
        float p = period > 0f ? period : 0.3f;
        float a = MathF.Max(1f, amplitude);
        float s = p / (2f * Pi) * MathF.Asin(Math.Clamp(1f / a, -1f, 1f));
        float x = t - 1f;
        return -(a * MathF.Pow(2f, 10f * x) * MathF.Sin((x - s) * (2f * Pi) / p));
    }

    private static float EvalOutElastic(float t, float amplitude, float period)
    {
        float p = period > 0f ? period : 0.3f;
        float a = MathF.Max(1f, amplitude);
        float s = period > 0f
            ? p / (2f * Pi) * MathF.Asin(Math.Clamp(1f / a, -1f, 1f))
            : 0f;
        float freq = period > 0f ? (2f * Pi / p) : ElasticC4;
        return a * MathF.Pow(2f, -10f * t) * MathF.Sin((t - s) * freq) + 1f;
    }

    private static float EvalInOutElastic(float t, float amplitude, float period)
    {
        float p = period > 0f ? period : 0.45f;
        float a = MathF.Max(1f, amplitude);
        float s = period > 0f
            ? p / (2f * Pi) * MathF.Asin(Math.Clamp(1f / a, -1f, 1f))
            : 0f;
        float freq = period > 0f ? (2f * Pi / p) : ElasticC5;
        return t < 0.5f
            ? -0.5f * (a * MathF.Pow(2f, 20f * t - 10f) * MathF.Sin((2f * t - 1f - s) * freq))
            : 0.5f * (a * MathF.Pow(2f, -20f * t + 10f) * MathF.Sin((2f * t - 1f - s) * freq)) + 1f;
    }

    private static float EvalOutBounce(float t)
    {
        const float n1 = 7.5625f;
        const float d1 = 2.75f;
        if (t < 1f / d1)
            return n1 * t * t;
        if (t < 2f / d1)
        {
            t -= 1.5f / d1;
            return n1 * t * t + 0.75f;
        }
        if (t < 2.5f / d1)
        {
            t -= 2.25f / d1;
            return n1 * t * t + 0.9375f;
        }
        t -= 2.625f / d1;
        return n1 * t * t + 0.984375f;
    }
}
