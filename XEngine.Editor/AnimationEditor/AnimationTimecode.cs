using System;
using System.Globalization;

namespace XEngine.Editor.AnimationEditor;

public enum AnimationTimeFormat { Frames, TimeCode, Seconds }

/// <summary>Foundation TimeField time-code syntax, with bounded, culture-independent input.</summary>
internal static class AnimationTimecode
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    // Installed PlayControls/TimeArea construct FrameRate from (uint)sourceRate.
    // Keep sub-1/very large imported rates usable instead of reproducing invalid FrameRate.
    internal static double DisplayRate(float sourceRate) => float.IsFinite(sourceRate) && sourceRate > 0
        ? sourceRate >= 1 && sourceRate <= int.MaxValue ? Math.Truncate((double)sourceRate) : sourceRate : 30;

    internal static string Format(double time, float sourceRate, int digits = 4)
    {
        double rate = DisplayRate(sourceRate);
        time = double.IsFinite(time) ? Math.Clamp(time, 0, 9_000_000) : 0;
        int seconds = (int)time;
        int hours = seconds / 3600, minutes = seconds % 3600 / 60, remainder = seconds % 60;
        string clock = hours > 0 ? hours.ToString(Invariant) + ":" + minutes.ToString("D2", Invariant) + ":" + remainder.ToString("D2", Invariant)
            : minutes > 0 ? minutes.ToString(Invariant) + ":" + remainder.ToString("D2", Invariant) : remainder.ToString(Invariant);
        double exact = time * rate;
        double frames = Math.Floor(exact + Math.Max(time, 1) * rate * 1e-14)
            - Math.Floor(seconds * rate + Math.Max(seconds, 1) * rate * 1e-14);
        int width = Math.Clamp((int)Math.Floor(Math.Log10(rate) + 1), 0, 39);
        string frame = frames.ToString("0", Invariant).PadLeft(width, '0');
        if (Math.Abs(exact - Math.Round(exact)) >= Math.Max(time, 1) * rate * 1e-14)
        {
            string value = exact.ToString(digits == 2 ? "F2" : "F4", Invariant);
            int point = value.IndexOf('.');
            if (point >= 0) frame += " [" + value[point..] + "]";
        }
        return clock + ":" + frame;
    }

    internal static bool TryParse(string text, float sourceRate, out double seconds)
    {
        seconds = 0;
        if (string.IsNullOrEmpty(text) || text.Length > 128) return false;
        Span<char> buffer = stackalloc char[128]; int length = 0;
        for (int i = 0; i < text.Length; i++) if (!char.IsWhiteSpace(text[i])) buffer[length++] = text[i];
        ReadOnlySpan<char> value = buffer[..length];
        Span<Range> segments = stackalloc Range[5];
        int count = value.Split(segments, ':'); if (count is < 1 or > 4) return false;
        var tail = value[segments[count - 1]];
        int dot = tail.IndexOf('.');
        double frames = 0, clock;
        bool decimalSeconds = dot > 0 && Digits(tail[..dot]) && Digits(tail[(dot + 1)..]);
        if (decimalSeconds)
        {
            // A plain decimal last segment is seconds, not fractional frames.
            if (count > 3 || !double.TryParse(tail, NumberStyles.AllowDecimalPoint, Invariant, out clock)) return false;
        }
        else
        {
            clock = 0; int bracket = tail.IndexOf('[');
            if (bracket > 0 && tail.Length > bracket + 3 && tail[bracket + 1] == '.' && tail[^1] == ']'
                && Digits(tail[..bracket]) && Digits(tail[(bracket + 2)..^1]))
            {
                if (!double.TryParse(tail[..bracket], NumberStyles.None, Invariant, out double whole)
                    || !double.TryParse(tail[(bracket + 1)..^1], NumberStyles.AllowDecimalPoint, Invariant, out double fraction)) return false;
                frames = whole + fraction;
            }
            else
            {
                if (!Digits(tail) || !int.TryParse(tail, NumberStyles.None, Invariant, out int whole)) return false;
                frames = whole;
            }
        }
        double prefix = 0;
        for (int i = 0; i < count - 1; i++)
        {
            if (!int.TryParse(value[segments[i]], NumberStyles.AllowLeadingSign, Invariant, out int component)) return false;
            prefix = prefix * 60 + component;
        }
        seconds = frames / DisplayRate(sourceRate) + clock + prefix * (decimalSeconds ? 60 : 1);
        return double.IsFinite(seconds) && seconds >= 0;
    }

    internal static float RulerLabelSpacing(double end, float sourceRate)
    {
        string last = Format(Math.Max(0, end), sourceRate, 2);
        // A source-frame tick can lie between display frames even when the right
        // endpoint is exactly a second. Reserve its " [.xx]" suffix as well.
        int length = last.Length;
        if (sourceRate != DisplayRate(sourceRate) && !last.Contains('[')) length += 6;
        return Math.Max(40, length * 6 + 8);
    }

    private static bool Digits(ReadOnlySpan<char> value)
    {
        if (value.IsEmpty) return false;
        for (int i = 0; i < value.Length; i++) if (value[i] is < '0' or > '9') return false;
        return true;
    }
}
