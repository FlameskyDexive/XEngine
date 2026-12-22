using System;

namespace XEngine.Editor.AnimationEditor;

/// <summary>Normal Unity7 MinMax rail geometry. All data arithmetic stays in double;
/// only the bounded display rectangle is converted to float.</summary>
internal readonly struct AnimationMinMaxScrollbar
{
    internal readonly double Min, Max, Lower, Upper, PixelsPerUnit;
    internal readonly float Length, ThumbStart, ThumbLength;
    internal bool IsValid => PixelsPerUnit > 0 && double.IsFinite(PixelsPerUnit);
    internal AnimationMinMaxScrollbar(double min, double max, double lower, double upper, float length)
    {
        this = default;
        if (!double.IsFinite(min) || !double.IsFinite(max) || !double.IsFinite(lower) || !double.IsFinite(upper)
            || min >= max || !float.IsFinite(length) || length <= 26) return;
        Min = min; Max = max; Lower = Math.Min(lower, min); Upper = Math.Max(upper, max); Length = length;
        PixelsPerUnit = (length + 2 - 26) / (Upper - Lower);
        ThumbStart = (float)((min - Lower) * PixelsPerUnit - 1);
        ThumbLength = (float)((max - min) * PixelsPerUnit + 26);
    }
    // -1 leading edge, +1 trailing edge, 0 center, 2 track.
    internal int Hit(float pixel) => pixel < ThumbStart || pixel > ThumbStart + ThumbLength ? 2
        : pixel < ThumbStart + 13 ? -1 : pixel > ThumbStart + ThumbLength - 13 ? 1 : 0;
    internal (double Min, double Max) Drag(int part, double pixels, double minSpan)
    {
        if (!IsValid || !double.IsFinite(pixels)) return (Min, Max);
        minSpan = Math.Min(Math.Max(double.Epsilon, minSpan), Max - Min);
        double delta = pixels / PixelsPerUnit;
        if (part < 0) return (Math.Clamp(Min + delta, Lower, Math.Min(Math.BitDecrement(Max), Max - minSpan)), Max);
        if (part == 1) return (Min, Math.Clamp(Max + delta, Math.Max(Math.BitIncrement(Min), Min + minSpan), Upper));
        double min = Math.Clamp(Min + delta, Lower, Upper - (Max - Min));
        double max = min + (Max - Min);
        return min < max && max <= Upper ? (min, max) : (Min, Max);
    }
    internal (double Min, double Max) Reposition(float pixel)
    {
        if (!IsValid) return (Min, Max);
        double min = Math.Clamp((pixel - ThumbLength * .5) / PixelsPerUnit + Lower - (Max - Min) * .5,
            Lower, Upper - (Max - Min));
        double max = min + (Max - Min);
        return min < max && max <= Upper ? (min, max) : (Min, Max);
    }
}
