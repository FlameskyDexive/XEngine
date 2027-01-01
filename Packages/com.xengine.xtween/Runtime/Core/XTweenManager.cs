// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Async;
using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.XTween;

/// <summary>
/// Central static entry point for creating, updating, querying, and controlling XTween animations.
/// Auto-pumps via <see cref="XTask"/> on <see cref="FrameTiming.Update"/>, <see cref="FrameTiming.FixedUpdate"/>,
/// and <see cref="FrameTiming.LateUpdate"/>; supports deterministic stepping via <see cref="ManualUpdate(float, float)"/>.
/// </summary>
public static class XTween
{
    /// <summary>Default easing curve applied to newly created tweens.</summary>
    public static XEase DefaultEase { get; set; } = XEase.OutQuad;

    /// <summary>Global time scale multiplier applied to all tweens.</summary>
    public static float GlobalTimeScale { get; set; } = 1f;

    /// <summary>When true, XTween runs lightweight XTask pumps automatically when active tweens exist.</summary>
    public static bool AutoUpdate => XTweenManager.AutoUpdate;

    /// <summary>Total number of currently active top-level tweens and sequences.</summary>
    public static int ActiveTweenCount => XTweenManager.ActiveCount;

    /// <summary>Enables or disables automatic XTask-driven frame pumping.</summary>
    public static void SetAutoUpdate(bool enabled) => XTweenManager.SetAutoUpdate(enabled);

    /// <summary>Advances all three update phases (<c>Normal</c>, <c>Fixed</c>, <c>Late</c>) deterministically.</summary>
    public static void ManualUpdate(float deltaTime, float unscaledDeltaTime = -1f)
    {
        float unscaled = unscaledDeltaTime >= 0f ? unscaledDeltaTime : deltaTime;
        float scaled = deltaTime * GlobalTimeScale;
        float scaledUnscaled = unscaled * GlobalTimeScale;
        XTweenManager.StepPhase(XUpdateType.Normal, scaled, scaledUnscaled);
        XTweenManager.StepPhase(XUpdateType.Fixed, scaled, scaledUnscaled);
        XTweenManager.StepPhase(XUpdateType.Late, scaled, scaledUnscaled);
    }

    /// <summary>Advances a single update phase deterministically.</summary>
    public static void ManualUpdate(XUpdateType updateType, float deltaTime, float unscaledDeltaTime = -1f)
    {
        float unscaled = unscaledDeltaTime >= 0f ? unscaledDeltaTime : deltaTime;
        XTweenManager.StepPhase(updateType, deltaTime * GlobalTimeScale, unscaled * GlobalTimeScale);
    }

    /// <summary>Kills and clears all active tweens (useful for scene teardown or unit tests).</summary>
    public static void ResetForTests() => XTweenManager.Reset();

    // ───────────────────────── Factory Methods ─────────────────────────

    public static XTweener<float> To(Func<float> getter, Action<float> setter, float endValue, float duration)
        => XTweenManager.Create(getter, setter, endValue, duration, XTweenPlugins.Float);

    public static XTweener<double> To(Func<double> getter, Action<double> setter, double endValue, float duration)
        => XTweenManager.Create(getter, setter, endValue, duration, XTweenPlugins.Double);

    public static XTweener<int> To(Func<int> getter, Action<int> setter, int endValue, float duration)
        => XTweenManager.Create(getter, setter, endValue, duration, XTweenPlugins.Int);

    public static XTweener<long> To(Func<long> getter, Action<long> setter, long endValue, float duration)
        => XTweenManager.Create(getter, setter, endValue, duration, XTweenPlugins.Long);

    public static XTweener<uint> To(Func<uint> getter, Action<uint> setter, uint endValue, float duration)
        => XTweenManager.Create(getter, setter, endValue, duration, XTweenPlugins.UInt);

    public static XTweener<Float2> To(Func<Float2> getter, Action<Float2> setter, Float2 endValue, float duration)
        => XTweenManager.Create(getter, setter, endValue, duration, XTweenPlugins.Vector2);

    public static XTweener<Float3> To(Func<Float3> getter, Action<Float3> setter, Float3 endValue, float duration)
        => XTweenManager.Create(getter, setter, endValue, duration, XTweenPlugins.Vector3);

    public static XTweener<Float4> To(Func<Float4> getter, Action<Float4> setter, Float4 endValue, float duration)
        => XTweenManager.Create(getter, setter, endValue, duration, XTweenPlugins.Vector4);

    public static XTweener<Quaternion> To(Func<Quaternion> getter, Action<Quaternion> setter, Quaternion endValue, float duration)
        => XTweenManager.Create(getter, setter, endValue, duration, XTweenPlugins.Quaternion);

    public static XTweener<Color> To(Func<Color> getter, Action<Color> setter, Color endValue, float duration)
        => XTweenManager.Create(getter, setter, endValue, duration, XTweenPlugins.Color);

    public static XTweener<string> To(Func<string> getter, Action<string> setter, string endValue, float duration)
        => XTweenManager.Create(getter, setter, endValue, duration, XTweenPlugins.String);

    public static XTweener<TValue> To<TValue>(
        Func<TValue> getter, Action<TValue> setter, TValue endValue, float duration, IXTweenPlugin<TValue> plugin)
        => XTweenManager.Create(getter, setter, endValue, duration, plugin);

    /// <summary>Creates a new empty <see cref="XSequence"/> timeline.</summary>
    public static XSequence Sequence() => XTweenManager.CreateSequence();

    /// <summary>Creates a timed callback tween that invokes <paramref name="callback"/> after <paramref name="delay"/> seconds.</summary>
    public static XTweener<float> DelayedCall(float delay, Action callback, bool ignoreTimeScale = false)
    {
        ArgumentNullException.ThrowIfNull(callback);
        float dummy = 0f;
        XTweener<float> tween = To(() => dummy, v => dummy = v, 1f, MathF.Max(0f, delay))
            .SetEase(XEase.Linear)
            .SetUpdate(ignoreTimeScale)
            .OnComplete(callback);
        return tween;
    }

    // ───────────────────────── Global & Filtered Controls ─────────────────────────

    public static int KillAll(bool complete = false) => XTweenManager.KillAll(complete);
    public static int Kill(object targetOrId, bool complete = false) => XTweenManager.KillByTargetOrId(targetOrId, complete);
    public static int CompleteAll() => XTweenManager.CompleteAll();
    public static int Complete(object targetOrId) => XTweenManager.CompleteByTargetOrId(targetOrId);
    public static int PauseAll() => XTweenManager.PauseAll();
    public static int Pause(object targetOrId) => XTweenManager.PauseByTargetOrId(targetOrId);
    public static int PlayAll() => XTweenManager.PlayAll();
    public static int Play(object targetOrId) => XTweenManager.PlayByTargetOrId(targetOrId);
    public static int RewindAll(bool includeDelay = true) => XTweenManager.RewindAll(includeDelay);
    public static int RestartAll(bool includeDelay = true) => XTweenManager.RestartAll(includeDelay);
    public static bool IsTweening(object targetOrId) => XTweenManager.IsTweening(targetOrId);
}

internal static class XTweenManager
{
    private static readonly List<XTweenBase> s_active = new(64);
    private static readonly bool[] s_pumpRunning = new bool[3];
    private static bool s_autoUpdate = true;
    private static int s_updateDepth;
    private static bool s_hasPendingKills;

    internal static bool AutoUpdate => s_autoUpdate;
    internal static int ActiveCount => s_active.Count;

    internal static void SetAutoUpdate(bool enabled) => s_autoUpdate = enabled;

    internal static XTweener<TValue> Create<TValue>(
        Func<TValue> getter,
        Action<TValue> setter,
        TValue endValue,
        float duration,
        IXTweenPlugin<TValue> plugin)
    {
        ArgumentNullException.ThrowIfNull(getter);
        ArgumentNullException.ThrowIfNull(setter);
        ArgumentNullException.ThrowIfNull(plugin);

        XTweener<TValue> tween = XTweener<TValue>.Rent(getter, setter, endValue, duration, plugin);
        s_active.Add(tween);
        EnsurePumpRunning(tween._updateType);
        return tween;
    }

    internal static XSequence CreateSequence()
    {
        XSequence seq = XSequence.Rent();
        s_active.Add(seq);
        EnsurePumpRunning(seq._updateType);
        return seq;
    }

    internal static void DetachIntoSequence(XTweenBase tween)
    {
        int idx = s_active.IndexOf(tween);
        if (idx >= 0)
            s_active.RemoveAt(idx);
    }

    internal static void NotifyKillRequested(XTweenBase tween)
    {
        s_hasPendingKills = true;
        if (s_updateDepth == 0)
            SweepKilled();
    }

    internal static void EnsurePumpRunning(XUpdateType updateType)
    {
        if (!s_autoUpdate) return;
        int phase = (int)updateType;
        if (s_pumpRunning[phase]) return;
        s_pumpRunning[phase] = true;
        PumpLoopAsync(updateType).Forget();
    }

    private static async XTaskVoid PumpLoopAsync(XUpdateType updateType)
    {
        int phase = (int)updateType;
        FrameTiming timing = updateType switch
        {
            XUpdateType.Fixed => FrameTiming.FixedUpdate,
            XUpdateType.Late => FrameTiming.LateUpdate,
            _ => FrameTiming.Update,
        };

        try
        {
            while (s_autoUpdate && HasActiveInPhase(updateType))
            {
                await XTask.Yield(timing);
                if (!s_autoUpdate)
                    break;

                float dt = updateType == XUpdateType.Fixed ? Time.FixedDeltaTime : Time.DeltaTime;
                float unscaledDt = updateType == XUpdateType.Fixed ? Time.FixedDeltaTime : Time.UnscaledDeltaTime;
                StepPhase(updateType, dt * XTween.GlobalTimeScale, unscaledDt * XTween.GlobalTimeScale);
            }
        }
        finally
        {
            s_pumpRunning[phase] = false;
        }
    }

    private static bool HasActiveInPhase(XUpdateType updateType)
    {
        for (int i = 0; i < s_active.Count; i++)
        {
            XTweenBase t = s_active[i];
            if (t._isActive && !t._pendingKill && t._updateType == updateType)
                return true;
        }
        return false;
    }

    internal static void StepPhase(XUpdateType updateType, float scaledDelta, float unscaledDelta)
    {
        if (s_active.Count == 0) return;
        s_updateDepth++;
        try
        {
            // Snapshot count so tweens spawned during callbacks wait until next tick.
            int count = s_active.Count;
            for (int i = 0; i < count && i < s_active.Count; i++)
            {
                XTweenBase t = s_active[i];
                if (!t._isActive || t._pendingKill || t._updateType != updateType)
                    continue;
                t.Advance(scaledDelta, unscaledDelta);
            }
        }
        finally
        {
            s_updateDepth--;
            if (s_updateDepth == 0 && s_hasPendingKills)
                SweepKilled();
        }
    }

    private static void SweepKilled()
    {
        s_hasPendingKills = false;
        int write = 0;
        for (int read = 0; read < s_active.Count; read++)
        {
            XTweenBase t = s_active[read];
            if (t._pendingKill || !t._isActive)
            {
                t.RecycleToPool();
                continue;
            }
            if (write != read)
                s_active[write] = t;
            write++;
        }
        if (write < s_active.Count)
            s_active.RemoveRange(write, s_active.Count - write);
    }

    internal static void Reset()
    {
        s_updateDepth++;
        try
        {
            for (int i = 0; i < s_active.Count; i++)
                s_active[i].Kill(complete: false);
        }
        finally
        {
            s_updateDepth--;
        }
        SweepKilled();
        s_active.Clear();
        XTween.GlobalTimeScale = 1f;
        XTween.DefaultEase = XEase.OutQuad;
    }

    internal static int KillAll(bool complete)
    {
        int count = 0;
        s_updateDepth++;
        try
        {
            for (int i = 0; i < s_active.Count; i++)
            {
                XTweenBase t = s_active[i];
                if (!t.IsActive) continue;
                t.Kill(complete);
                count++;
            }
        }
        finally
        {
            s_updateDepth--;
            if (s_updateDepth == 0 && s_hasPendingKills)
                SweepKilled();
        }
        return count;
    }

    internal static int KillByTargetOrId(object targetOrId, bool complete)
    {
        int count = 0;
        s_updateDepth++;
        try
        {
            for (int i = 0; i < s_active.Count; i++)
            {
                XTweenBase t = s_active[i];
                if (!t.IsActive || !Matches(t, targetOrId)) continue;
                t.Kill(complete);
                count++;
            }
        }
        finally
        {
            s_updateDepth--;
            if (s_updateDepth == 0 && s_hasPendingKills)
                SweepKilled();
        }
        return count;
    }

    internal static int CompleteAll()
    {
        int count = 0;
        s_updateDepth++;
        try
        {
            for (int i = 0; i < s_active.Count; i++)
            {
                XTweenBase t = s_active[i];
                if (!t.IsActive) continue;
                t.Complete();
                count++;
            }
        }
        finally
        {
            s_updateDepth--;
            if (s_updateDepth == 0 && s_hasPendingKills)
                SweepKilled();
        }
        return count;
    }

    internal static int CompleteByTargetOrId(object targetOrId)
    {
        int count = 0;
        s_updateDepth++;
        try
        {
            for (int i = 0; i < s_active.Count; i++)
            {
                XTweenBase t = s_active[i];
                if (!t.IsActive || !Matches(t, targetOrId)) continue;
                t.Complete();
                count++;
            }
        }
        finally
        {
            s_updateDepth--;
            if (s_updateDepth == 0 && s_hasPendingKills)
                SweepKilled();
        }
        return count;
    }

    internal static int PauseAll()
    {
        int count = 0;
        for (int i = 0; i < s_active.Count; i++)
        {
            if (s_active[i].IsPlaying) { s_active[i].Pause(); count++; }
        }
        return count;
    }

    internal static int PauseByTargetOrId(object targetOrId)
    {
        int count = 0;
        for (int i = 0; i < s_active.Count; i++)
        {
            XTweenBase t = s_active[i];
            if (t.IsPlaying && Matches(t, targetOrId)) { t.Pause(); count++; }
        }
        return count;
    }

    internal static int PlayAll()
    {
        int count = 0;
        for (int i = 0; i < s_active.Count; i++)
        {
            XTweenBase t = s_active[i];
            if (t.IsActive && !t.IsPlaying && !t.IsComplete) { t.Play(); count++; }
        }
        return count;
    }

    internal static int PlayByTargetOrId(object targetOrId)
    {
        int count = 0;
        for (int i = 0; i < s_active.Count; i++)
        {
            XTweenBase t = s_active[i];
            if (t.IsActive && !t.IsPlaying && !t.IsComplete && Matches(t, targetOrId)) { t.Play(); count++; }
        }
        return count;
    }

    internal static int RewindAll(bool includeDelay)
    {
        int count = 0;
        for (int i = 0; i < s_active.Count; i++)
        {
            if (s_active[i].IsActive) { s_active[i].Rewind(includeDelay); count++; }
        }
        return count;
    }

    internal static int RestartAll(bool includeDelay)
    {
        int count = 0;
        for (int i = 0; i < s_active.Count; i++)
        {
            if (s_active[i].IsActive) { s_active[i].Restart(includeDelay); count++; }
        }
        return count;
    }

    internal static bool IsTweening(object targetOrId)
    {
        for (int i = 0; i < s_active.Count; i++)
        {
            XTweenBase t = s_active[i];
            if (t.IsActive && !t.IsComplete && Matches(t, targetOrId))
                return true;
        }
        return false;
    }

    private static bool Matches(XTweenBase tween, object targetOrId)
        => ReferenceEquals(tween._target, targetOrId)
            || (tween._id != null && Equals(tween._id, targetOrId))
            || ReferenceEquals(tween._linkedObject, targetOrId);
}
