// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.XTween;

/// <summary>
/// Convenience tween shortcuts for <see cref="Transform"/> and <see cref="GameObject"/>.
/// Every shortcut auto-links the owning <see cref="GameObject"/> so disposal stops writes and kills the tween cleanly.
/// </summary>
public static class XTweenTransformExtensions
{
    private static T AttachTransformLink<T>(T tween, Transform transform) where T : XTweenBase
    {
        tween.SetTarget(transform);
        if (transform.GameObject is not null)
            tween.SetLink(transform.GameObject);
        return tween;
    }

    // ───────────────────────── Move ─────────────────────────

    public static XTweener<Float3> XMove(this Transform transform, Float3 endValue, float duration)
        => AttachTransformLink(XTween.To(() => transform.Position, v => transform.Position = v, endValue, duration), transform);

    public static XTweener<float> XMoveX(this Transform transform, float endValue, float duration)
        => AttachTransformLink(XTween.To(() => transform.Position.X, x =>
        {
            Float3 p = transform.Position;
            p.X = x;
            transform.Position = p;
        }, endValue, duration), transform);

    public static XTweener<float> XMoveY(this Transform transform, float endValue, float duration)
        => AttachTransformLink(XTween.To(() => transform.Position.Y, y =>
        {
            Float3 p = transform.Position;
            p.Y = y;
            transform.Position = p;
        }, endValue, duration), transform);

    public static XTweener<float> XMoveZ(this Transform transform, float endValue, float duration)
        => AttachTransformLink(XTween.To(() => transform.Position.Z, z =>
        {
            Float3 p = transform.Position;
            p.Z = z;
            transform.Position = p;
        }, endValue, duration), transform);

    public static XTweener<Float3> XLocalMove(this Transform transform, Float3 endValue, float duration)
        => AttachTransformLink(XTween.To(() => transform.LocalPosition, v => transform.LocalPosition = v, endValue, duration), transform);

    public static XTweener<float> XLocalMoveX(this Transform transform, float endValue, float duration)
        => AttachTransformLink(XTween.To(() => transform.LocalPosition.X, x =>
        {
            Float3 p = transform.LocalPosition;
            p.X = x;
            transform.LocalPosition = p;
        }, endValue, duration), transform);

    public static XTweener<float> XLocalMoveY(this Transform transform, float endValue, float duration)
        => AttachTransformLink(XTween.To(() => transform.LocalPosition.Y, y =>
        {
            Float3 p = transform.LocalPosition;
            p.Y = y;
            transform.LocalPosition = p;
        }, endValue, duration), transform);

    public static XTweener<float> XLocalMoveZ(this Transform transform, float endValue, float duration)
        => AttachTransformLink(XTween.To(() => transform.LocalPosition.Z, z =>
        {
            Float3 p = transform.LocalPosition;
            p.Z = z;
            transform.LocalPosition = p;
        }, endValue, duration), transform);

    // ───────────────────────── Rotate ─────────────────────────

    public static XTweener<Quaternion> XRotateQuaternion(this Transform transform, Quaternion endValue, float duration)
        => AttachTransformLink(XTween.To(() => transform.Rotation, v => transform.Rotation = v, endValue, duration), transform);

    public static XTweener<Quaternion> XLocalRotateQuaternion(this Transform transform, Quaternion endValue, float duration)
        => AttachTransformLink(XTween.To(() => transform.LocalRotation, v => transform.LocalRotation = v, endValue, duration), transform);

    public static XTweener<Float3> XRotate(this Transform transform, Float3 endEulerDegrees, float duration, XRotateMode mode = XRotateMode.Fast)
    {
        Quaternion startQ = Quaternion.Identity;
        Float3 targetEuler = endEulerDegrees;
        bool initialized = false;
        return AttachTransformLink(XTween.To(
            () => transform.EulerAngles,
            e =>
            {
                if (!initialized)
                {
                    startQ = transform.Rotation;
                    initialized = true;
                }
                switch (mode)
                {
                    case XRotateMode.WorldAxisAdd:
                        transform.Rotation = Quaternion.FromEuler(e) * startQ;
                        break;
                    case XRotateMode.LocalAxisAdd:
                        transform.Rotation = startQ * Quaternion.FromEuler(e);
                        break;
                    default:
                        transform.EulerAngles = e;
                        break;
                }
            },
            mode is XRotateMode.WorldAxisAdd or XRotateMode.LocalAxisAdd ? targetEuler : endEulerDegrees,
            duration), transform);
    }

    public static XTweener<Float3> XLocalRotate(this Transform transform, Float3 endEulerDegrees, float duration)
        => AttachTransformLink(XTween.To(() => transform.LocalEulerAngles, v => transform.LocalEulerAngles = v, endEulerDegrees, duration), transform);

    // ───────────────────────── Scale ─────────────────────────

    public static XTweener<Float3> XScale(this Transform transform, Float3 endValue, float duration)
        => AttachTransformLink(XTween.To(() => transform.LocalScale, v => transform.LocalScale = v, endValue, duration), transform);

    public static XTweener<Float3> XScale(this Transform transform, float uniformEndValue, float duration)
        => XScale(transform, new Float3(uniformEndValue, uniformEndValue, uniformEndValue), duration);

    public static XTweener<float> XScaleX(this Transform transform, float endValue, float duration)
        => AttachTransformLink(XTween.To(() => transform.LocalScale.X, x =>
        {
            Float3 s = transform.LocalScale;
            s.X = x;
            transform.LocalScale = s;
        }, endValue, duration), transform);

    public static XTweener<float> XScaleY(this Transform transform, float endValue, float duration)
        => AttachTransformLink(XTween.To(() => transform.LocalScale.Y, y =>
        {
            Float3 s = transform.LocalScale;
            s.Y = y;
            transform.LocalScale = s;
        }, endValue, duration), transform);

    public static XTweener<float> XScaleZ(this Transform transform, float endValue, float duration)
        => AttachTransformLink(XTween.To(() => transform.LocalScale.Z, z =>
        {
            Float3 s = transform.LocalScale;
            s.Z = z;
            transform.LocalScale = s;
        }, endValue, duration), transform);

    // ───────────────────────── Punch & Shake ─────────────────────────

    public static XTweener<float> XPunchPosition(this Transform transform, Float3 punch, float duration, int vibrato = 10, float elasticity = 1f)
    {
        Float3 origin = default;
        bool captured = false;
        return AttachTransformLink(XTween.To(
            () => 0f,
            t =>
            {
                if (!captured) { origin = transform.LocalPosition; captured = true; }
                float factor = EvaluatePunch(t, vibrato, elasticity);
                transform.LocalPosition = origin + punch * factor;
            },
            1f,
            duration).SetEase(XEase.Linear), transform);
    }

    public static XTweener<float> XPunchScale(this Transform transform, Float3 punch, float duration, int vibrato = 10, float elasticity = 1f)
    {
        Float3 origin = default;
        bool captured = false;
        return AttachTransformLink(XTween.To(
            () => 0f,
            t =>
            {
                if (!captured) { origin = transform.LocalScale; captured = true; }
                float factor = EvaluatePunch(t, vibrato, elasticity);
                transform.LocalScale = origin + punch * factor;
            },
            1f,
            duration).SetEase(XEase.Linear), transform);
    }

    public static XTweener<float> XPunchRotation(this Transform transform, Float3 punchEuler, float duration, int vibrato = 10, float elasticity = 1f)
    {
        Float3 origin = default;
        bool captured = false;
        return AttachTransformLink(XTween.To(
            () => 0f,
            t =>
            {
                if (!captured) { origin = transform.LocalEulerAngles; captured = true; }
                float factor = EvaluatePunch(t, vibrato, elasticity);
                transform.LocalEulerAngles = origin + punchEuler * factor;
            },
            1f,
            duration).SetEase(XEase.Linear), transform);
    }

    public static XTweener<float> XShakePosition(this Transform transform, float duration, float strength = 1f, int vibrato = 10, int seed = 0)
    {
        Float3 origin = default;
        bool captured = false;
        return AttachTransformLink(XTween.To(
            () => 0f,
            t =>
            {
                if (!captured) { origin = transform.LocalPosition; captured = true; }
                transform.LocalPosition = origin + EvaluateShakeOffset(t, strength, vibrato, seed);
            },
            1f,
            duration).SetEase(XEase.Linear), transform);
    }

    public static XTweener<float> XShakeScale(this Transform transform, float duration, float strength = 0.5f, int vibrato = 10, int seed = 0)
    {
        Float3 origin = default;
        bool captured = false;
        return AttachTransformLink(XTween.To(
            () => 0f,
            t =>
            {
                if (!captured) { origin = transform.LocalScale; captured = true; }
                transform.LocalScale = origin + EvaluateShakeOffset(t, strength, vibrato, seed);
            },
            1f,
            duration).SetEase(XEase.Linear), transform);
    }

    private static float EvaluatePunch(float t, int vibrato, float elasticity)
    {
        if (t <= 0f || t >= 1f) return 0f;
        float decay = 1f - t;
        float freq = Math.Max(1, vibrato) * MathF.PI;
        float wave = MathF.Sin(t * freq);
        if (wave < 0f) wave *= Math.Clamp(elasticity, 0f, 1f);
        return wave * decay;
    }

    private static Float3 EvaluateShakeOffset(float t, float strength, int vibrato, int seed)
    {
        if (t <= 0f || t >= 1f) return Float3.Zero;
        float decay = 1f - t;
        int steps = Math.Max(1, vibrato);
        float phase = t * steps * MathF.PI * 2f;
        float s = seed * 1.6180339f;
        float x = MathF.Sin(phase + s) * strength * decay;
        float y = MathF.Sin(phase * 1.37f + s + 2.094f) * strength * decay;
        float z = MathF.Sin(phase * 1.73f + s + 4.188f) * strength * decay;
        return new Float3(x, y, z);
    }

    // ───────────────────────── GameObject Shortcuts & Controls ─────────────────────────

    public static XTweener<Float3> XMove(this GameObject go, Float3 endValue, float duration) => go.Transform.XMove(endValue, duration);
    public static XTweener<Float3> XLocalMove(this GameObject go, Float3 endValue, float duration) => go.Transform.XLocalMove(endValue, duration);
    public static XTweener<Quaternion> XRotateQuaternion(this GameObject go, Quaternion endValue, float duration) => go.Transform.XRotateQuaternion(endValue, duration);
    public static XTweener<Float3> XScale(this GameObject go, Float3 endValue, float duration) => go.Transform.XScale(endValue, duration);
    public static XTweener<Float3> XScale(this GameObject go, float uniformEndValue, float duration) => go.Transform.XScale(uniformEndValue, duration);

    public static int XKill(this Transform transform, bool complete = false) => XTween.Kill(transform, complete);
    public static int XKill(this GameObject go, bool complete = false) => XTween.Kill(go, complete);
    public static int XPause(this Transform transform) => XTween.Pause(transform);
    public static int XPlay(this Transform transform) => XTween.Play(transform);
    public static int XComplete(this Transform transform) => XTween.Complete(transform);
}
