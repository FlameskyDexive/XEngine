using System;
using System.Globalization;

namespace XEngine.Editor.AnimationEditor;

/// <summary>Parse original time-field text before converting it to a complete source frame.</summary>
internal static class AnimationTimeFieldText
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    internal static string Format(AnimationTimeFormat format, double time, int frame, float sourceRate)
        => format switch
        {
            AnimationTimeFormat.Frames => frame.ToString(Invariant),
            AnimationTimeFormat.Seconds => time.ToString("F4", Invariant),
            _ => AnimationTimecode.Format(time, sourceRate)
        };

    internal static bool TryGetFrame(AnimationTimeFormat format, string text, float sourceRate, out int frame)
    {
        frame = 0;
        if (string.IsNullOrEmpty(text) || text.Length > 128 || !float.IsFinite(sourceRate) || sourceRate <= 0) return false;
        double value;
        switch (format)
        {
            case AnimationTimeFormat.Frames:
                if (!double.TryParse(text, NumberStyles.Any, Invariant, out value)) return false;
                break;
            case AnimationTimeFormat.Seconds:
                if (!TryParseSeconds(text, out value)) return false;
                break;
            case AnimationTimeFormat.TimeCode:
                if (!AnimationTimecode.TryParse(text, sourceRate, out value)) return false;
                break;
            default: return false;
        }
        if (!double.IsFinite(value) || value < 0) return false;
        // Keep the existing exact source-rate Frames/Seconds contract. Time Code's
        // parser separately uses the installed integer display rate before this step.
        double frames = format == AnimationTimeFormat.Frames ? value : value * sourceRate;
        frame = (int)Math.Min(int.MaxValue, frames);
        return true;
    }

    internal static bool TryParseSeconds(string text, out double seconds)
    {
        seconds = 0;
        if (string.IsNullOrEmpty(text) || text.Length > 128) return false;
        Span<char> buffer = stackalloc char[128]; int length = 0;
        for (int i = 0; i < text.Length; i++) if (!char.IsWhiteSpace(text[i])) buffer[length++] = text[i];
        ReadOnlySpan<char> value = buffer[..length];
        Span<Range> segments = stackalloc Range[4];
        int count = value.Split(segments, ':'); if (count is < 1 or > 3) return false;
        var tail = value[segments[count - 1]];
        if (!double.TryParse(tail, NumberStyles.Integer, Invariant, out double last))
        {
            int dot = tail.IndexOf('.');
            if (dot < 0 || !Digits(tail[..dot], true) || !Digits(tail[(dot + 1)..], false)
                || !double.TryParse(tail, NumberStyles.AllowDecimalPoint, Invariant, out last)) return false;
        }
        double prefix = 0;
        for (int i = 0; i < count - 1; i++)
        {
            if (!int.TryParse(value[segments[i]], NumberStyles.AllowLeadingSign, Invariant, out int component)) return false;
            prefix = prefix * 60 + component;
        }
        // Widen before multiplying: malformed large input must not wrap an int or throw.
        seconds = prefix * 60 + last;
        return double.IsFinite(seconds) && seconds >= 0;
    }

    private static bool Digits(ReadOnlySpan<char> value, bool emptyAllowed)
    {
        if (value.IsEmpty) return emptyAllowed;
        for (int i = 0; i < value.Length; i++) if (value[i] is < '0' or > '9') return false;
        return true;
    }
}
