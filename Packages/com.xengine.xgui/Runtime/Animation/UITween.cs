using System;
using System.Threading;
using XEngine.Async;
using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.Runtime.UI;

/// <summary>Standard easing curves for <see cref="UITween"/>.</summary>
public enum UIEase
{
    Linear = 0,
    InQuad,
    OutQuad,
    InOutQuad,
    InCubic,
    OutCubic,
    InOutCubic,
    InSine,
    OutSine,
    InOutSine,
    InBack,
    OutBack,
    InOutBack,
}

/// <summary>
/// Zero-allocation <see cref="XTask"/>-driven UI animation helpers (Fade, Move, Scale, Rotate,
/// Color, SizeDelta, FillAmount, and generic scalar Value). Defaults to <see cref="Time.UnscaledDeltaTime"/>
/// so pause screens, transitions, and dialogs animate smoothly when <c>Time.TimeScale == 0</c>.
/// </summary>
public static class UITween
{
    /// <summary>Evaluates an easing curve for normalized progress <paramref name="t"/> in [0, 1].</summary>
    public static float EvaluateEase(UIEase ease, float t)
    {
        t = Maths.Clamp(t, 0f, 1f);
        return ease switch
        {
            UIEase.Linear => t,
            UIEase.InQuad => t * t,
            UIEase.OutQuad => 1f - (1f - t) * (1f - t),
            UIEase.InOutQuad => t < 0.5f ? 2f * t * t : 1f - MathF.Pow(-2f * t + 2f, 2f) * 0.5f,
            UIEase.InCubic => t * t * t,
            UIEase.OutCubic => 1f - MathF.Pow(1f - t, 3f),
            UIEase.InOutCubic => t < 0.5f ? 4f * t * t * t : 1f - MathF.Pow(-2f * t + 2f, 3f) * 0.5f,
            UIEase.InSine => 1f - MathF.Cos(t * MathF.PI * 0.5f),
            UIEase.OutSine => MathF.Sin(t * MathF.PI * 0.5f),
            UIEase.InOutSine => -(MathF.Cos(MathF.PI * t) - 1f) * 0.5f,
            UIEase.InBack => EvalInBack(t),
            UIEase.OutBack => EvalOutBack(t),
            UIEase.InOutBack => EvalInOutBack(t),
            _ => t,
        };
    }

    private static float EvalInBack(float t)
    {
        const float c1 = 1.70158f;
        const float c3 = c1 + 1f;
        return c3 * t * t * t - c1 * t * t;
    }

    private static float EvalOutBack(float t)
    {
        const float c1 = 1.70158f;
        const float c3 = c1 + 1f;
        float x = t - 1f;
        return 1f + c3 * x * x * x + c1 * x * x;
    }

    private static float EvalInOutBack(float t)
    {
        const float c1 = 1.70158f;
        const float c2 = c1 * 1.525f;
        return t < 0.5f
            ? (MathF.Pow(2f * t, 2f) * ((c2 + 1f) * 2f * t - c2)) * 0.5f
            : (MathF.Pow(2f * t - 2f, 2f) * ((c2 + 1f) * (t * 2f - 2f) + c2) + 2f) * 0.5f;
    }

    private static float ReadDelta(bool unscaledTime) => unscaledTime ? Time.UnscaledDeltaTime : Time.DeltaTime;

    private static async XTask DelaySeconds(float delay, bool unscaledTime, CancellationToken ct)
    {
        float remaining = delay;
        while (remaining > 0f)
        {
            ct.ThrowIfCancellationRequested();
            await XTask.Yield(FrameTiming.Update);
            remaining -= MathF.Max(0f, ReadDelta(unscaledTime));
        }
    }

    public static XTask FadeTo(CanvasGroup target, float toAlpha, float duration,
        UIEase ease = UIEase.OutQuad, bool unscaledTime = true, float delay = 0f, CancellationToken ct = default)
        => target == null || target.IsDisposed
            ? XTask.CompletedTask
            : Fade(target, target.Alpha, toAlpha, duration, ease, unscaledTime, delay, ct);

    public static async XTask Fade(CanvasGroup target, float fromAlpha, float toAlpha, float duration,
        UIEase ease = UIEase.OutQuad, bool unscaledTime = true, float delay = 0f, CancellationToken ct = default)
    {
        if (target == null || target.IsDisposed) return;
        if (delay > 0f) await DelaySeconds(delay, unscaledTime, ct);
        if (target.IsDisposed || ct.IsCancellationRequested) return;

        if (duration <= 0f)
        {
            target.Alpha = toAlpha;
            return;
        }

        target.Alpha = fromAlpha;
        float elapsed = 0f;
        while (elapsed < duration)
        {
            await XTask.Yield(FrameTiming.Update);
            if (target.IsDisposed || ct.IsCancellationRequested) return;
            elapsed += MathF.Max(0f, ReadDelta(unscaledTime));
            float k = EvaluateEase(ease, elapsed / duration);
            target.Alpha = fromAlpha + (toAlpha - fromAlpha) * k;
        }
        if (!target.IsDisposed) target.Alpha = toAlpha;
    }

    public static async XTask FadeGraphic(Graphic target, float toAlpha, float duration,
        UIEase ease = UIEase.OutQuad, bool unscaledTime = true, float delay = 0f, CancellationToken ct = default)
    {
        if (target == null || target.IsDisposed) return;
        if (delay > 0f) await DelaySeconds(delay, unscaledTime, ct);
        if (target.IsDisposed || ct.IsCancellationRequested) return;

        Color start = target.Color;
        if (duration <= 0f)
        {
            target.Color = new Color(start.R, start.G, start.B, toAlpha);
            return;
        }

        float fromAlpha = start.A;
        float elapsed = 0f;
        while (elapsed < duration)
        {
            await XTask.Yield(FrameTiming.Update);
            if (target.IsDisposed || ct.IsCancellationRequested) return;
            elapsed += MathF.Max(0f, ReadDelta(unscaledTime));
            float k = EvaluateEase(ease, elapsed / duration);
            Color cur = target.Color;
            target.Color = new Color(cur.R, cur.G, cur.B, fromAlpha + (toAlpha - fromAlpha) * k);
        }
        if (!target.IsDisposed)
        {
            Color cur = target.Color;
            target.Color = new Color(cur.R, cur.G, cur.B, toAlpha);
        }
    }

    public static async XTask ColorTo(Graphic target, Color toColor, float duration,
        UIEase ease = UIEase.OutQuad, bool unscaledTime = true, float delay = 0f, CancellationToken ct = default)
    {
        if (target == null || target.IsDisposed) return;
        if (delay > 0f) await DelaySeconds(delay, unscaledTime, ct);
        if (target.IsDisposed || ct.IsCancellationRequested) return;

        Color from = target.Color;
        if (duration <= 0f)
        {
            target.Color = toColor;
            return;
        }

        float elapsed = 0f;
        while (elapsed < duration)
        {
            await XTask.Yield(FrameTiming.Update);
            if (target.IsDisposed || ct.IsCancellationRequested) return;
            elapsed += MathF.Max(0f, ReadDelta(unscaledTime));
            float k = EvaluateEase(ease, elapsed / duration);
            target.Color = Color.Lerp(from, toColor, k);
        }
        if (!target.IsDisposed) target.Color = toColor;
    }

    public static XTask MoveTo(RectTransform target, Float2 toAnchoredPosition, float duration,
        UIEase ease = UIEase.OutQuad, bool unscaledTime = true, float delay = 0f, CancellationToken ct = default)
        => target == null || target.IsDisposed
            ? XTask.CompletedTask
            : Move(target, target.AnchoredPosition, toAnchoredPosition, duration, ease, unscaledTime, delay, ct);

    public static async XTask Move(RectTransform target, Float2 fromAnchoredPosition, Float2 toAnchoredPosition, float duration,
        UIEase ease = UIEase.OutQuad, bool unscaledTime = true, float delay = 0f, CancellationToken ct = default)
    {
        if (target == null || target.IsDisposed) return;
        if (delay > 0f) await DelaySeconds(delay, unscaledTime, ct);
        if (target.IsDisposed || ct.IsCancellationRequested) return;

        if (duration <= 0f)
        {
            target.AnchoredPosition = toAnchoredPosition;
            return;
        }

        target.AnchoredPosition = fromAnchoredPosition;
        float elapsed = 0f;
        while (elapsed < duration)
        {
            await XTask.Yield(FrameTiming.Update);
            if (target.IsDisposed || ct.IsCancellationRequested) return;
            elapsed += MathF.Max(0f, ReadDelta(unscaledTime));
            float k = EvaluateEase(ease, elapsed / duration);
            target.AnchoredPosition = Maths.Lerp(fromAnchoredPosition, toAnchoredPosition, k);
        }
        if (!target.IsDisposed) target.AnchoredPosition = toAnchoredPosition;
    }

    public static XTask ScaleTo(RectTransform target, Float2 toScale, float duration,
        UIEase ease = UIEase.OutQuad, bool unscaledTime = true, float delay = 0f, CancellationToken ct = default)
        => ScaleTo(target, new Float3(toScale.X, toScale.Y, 1f), duration, ease, unscaledTime, delay, ct);

    public static async XTask ScaleTo(RectTransform target, Float3 toScale, float duration,
        UIEase ease = UIEase.OutQuad, bool unscaledTime = true, float delay = 0f, CancellationToken ct = default)
    {
        if (target == null || target.IsDisposed) return;
        if (delay > 0f) await DelaySeconds(delay, unscaledTime, ct);
        if (target.IsDisposed || ct.IsCancellationRequested) return;

        Float3 from = target.LocalScale;
        if (duration <= 0f)
        {
            target.LocalScale = toScale;
            return;
        }

        float elapsed = 0f;
        while (elapsed < duration)
        {
            await XTask.Yield(FrameTiming.Update);
            if (target.IsDisposed || ct.IsCancellationRequested) return;
            elapsed += MathF.Max(0f, ReadDelta(unscaledTime));
            float k = EvaluateEase(ease, elapsed / duration);
            target.LocalScale = Maths.Lerp(from, toScale, k);
        }
        if (!target.IsDisposed) target.LocalScale = toScale;
    }

    public static async XTask RotateZTo(RectTransform target, float toDegrees, float duration,
        UIEase ease = UIEase.OutQuad, bool unscaledTime = true, float delay = 0f, CancellationToken ct = default)
    {
        if (target == null || target.IsDisposed) return;
        if (delay > 0f) await DelaySeconds(delay, unscaledTime, ct);
        if (target.IsDisposed || ct.IsCancellationRequested) return;

        Float3 euler = target.LocalEulerAngles;
        float fromZ = euler.Z;
        if (duration <= 0f)
        {
            target.LocalEulerAngles = new Float3(euler.X, euler.Y, toDegrees);
            return;
        }

        float elapsed = 0f;
        while (elapsed < duration)
        {
            await XTask.Yield(FrameTiming.Update);
            if (target.IsDisposed || ct.IsCancellationRequested) return;
            elapsed += MathF.Max(0f, ReadDelta(unscaledTime));
            float k = EvaluateEase(ease, elapsed / duration);
            target.LocalEulerAngles = new Float3(euler.X, euler.Y, fromZ + (toDegrees - fromZ) * k);
        }
        if (!target.IsDisposed) target.LocalEulerAngles = new Float3(euler.X, euler.Y, toDegrees);
    }

    public static async XTask SizeDeltaTo(RectTransform target, Float2 toSizeDelta, float duration,
        UIEase ease = UIEase.OutQuad, bool unscaledTime = true, float delay = 0f, CancellationToken ct = default)
    {
        if (target == null || target.IsDisposed) return;
        if (delay > 0f) await DelaySeconds(delay, unscaledTime, ct);
        if (target.IsDisposed || ct.IsCancellationRequested) return;

        Float2 from = target.SizeDelta;
        if (duration <= 0f)
        {
            target.SizeDelta = toSizeDelta;
            return;
        }

        float elapsed = 0f;
        while (elapsed < duration)
        {
            await XTask.Yield(FrameTiming.Update);
            if (target.IsDisposed || ct.IsCancellationRequested) return;
            elapsed += MathF.Max(0f, ReadDelta(unscaledTime));
            float k = EvaluateEase(ease, elapsed / duration);
            target.SizeDelta = Maths.Lerp(from, toSizeDelta, k);
        }
        if (!target.IsDisposed) target.SizeDelta = toSizeDelta;
    }

    public static async XTask FillAmountTo(Image target, float toFill, float duration,
        UIEase ease = UIEase.OutQuad, bool unscaledTime = true, float delay = 0f, CancellationToken ct = default)
    {
        if (target == null || target.IsDisposed) return;
        if (delay > 0f) await DelaySeconds(delay, unscaledTime, ct);
        if (target.IsDisposed || ct.IsCancellationRequested) return;

        float from = target.FillAmount;
        if (duration <= 0f)
        {
            target.FillAmount = toFill;
            return;
        }

        float elapsed = 0f;
        while (elapsed < duration)
        {
            await XTask.Yield(FrameTiming.Update);
            if (target.IsDisposed || ct.IsCancellationRequested) return;
            elapsed += MathF.Max(0f, ReadDelta(unscaledTime));
            float k = EvaluateEase(ease, elapsed / duration);
            target.FillAmount = from + (toFill - from) * k;
        }
        if (!target.IsDisposed) target.FillAmount = toFill;
    }

    public static async XTask ValueTo(float from, float to, float duration, Action<float> setter,
        UIEase ease = UIEase.OutQuad, bool unscaledTime = true, float delay = 0f, CancellationToken ct = default)
    {
        if (setter == null) return;
        if (delay > 0f) await DelaySeconds(delay, unscaledTime, ct);
        if (ct.IsCancellationRequested) return;

        if (duration <= 0f)
        {
            setter(to);
            return;
        }

        setter(from);
        float elapsed = 0f;
        while (elapsed < duration)
        {
            await XTask.Yield(FrameTiming.Update);
            if (ct.IsCancellationRequested) return;
            elapsed += MathF.Max(0f, ReadDelta(unscaledTime));
            float k = EvaluateEase(ease, elapsed / duration);
            setter(from + (to - from) * k);
        }
        setter(to);
    }
}
