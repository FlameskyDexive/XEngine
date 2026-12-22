using System;
using XEngine.Runtime;

namespace XEngine.Editor.AnimationEditor;

/// <summary>Editor frame coordinates; never changes clip time units or curve timestamps.</summary>
internal static class AnimationFrameTime
{
    public const float PreviewFallbackRate = 30f;
    public const string UnknownRateHint = "* 30 FPS preview; source rate unknown.";

    public static float Rate(AnimationClip? clip) => clip?.FrameRate > 0f ? clip.FrameRate : PreviewFallbackRate;

    public static int Frame(float time, float rate, bool nearest = false)
    {
        double frames = (double)FiniteSeconds(time) * rate;
        frames = nearest ? Math.Round(frames) : Math.Floor(frames);
        return frames >= int.MaxValue ? int.MaxValue : (int)frames;
    }

    public static float Seconds(int frame, float rate) => ToSeconds(Math.Max(0, frame) / (double)rate);

    // Key insertion can extend a clip, so snapping deliberately has no duration clamp.
    public static float Snap(float time, float rate) => ToSeconds(Math.Round((double)FiniteSeconds(time) * rate) / rate);

    public static float Step(float time, int direction, float rate, float duration)
    {
        duration = FiniteSeconds(duration);
        time = Math.Min(FiniteSeconds(time), duration);
        if (direction == 0) return time;
        double frames = (double)time * rate;
        double nearest = Math.Round(frames);
        // Float timestamps produced by the previous step can sit just above/below their grid.
        // Compare their actual float representation, without snapping arbitrary off-grid input.
        if (ToSeconds(nearest / rate) == time) frames = nearest;
        double next = direction > 0 ? Math.Floor(frames) + 1d : Math.Ceiling(frames) - 1d;
        return Math.Min(duration, ToSeconds(next / rate));
    }

    private static float FiniteSeconds(float value) => float.IsFinite(value) && value > 0f ? value : 0f;
    private static float ToSeconds(double value) => value <= 0d ? 0f : value >= float.MaxValue ? float.MaxValue : (float)value;
}
