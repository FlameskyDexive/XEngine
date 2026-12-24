using System;
using XEngine.Clay;

namespace XEngine.Editor.Inspector;

/// <summary>
/// FBX unit caption derived from Unity 7000.0.0a8's importer and SDK. Native custom-unit
/// captions and the editor Mono's number formatting still require live UI verification.
/// </summary>
internal static class UnitySourceUnitCaptionFormatter
{
    internal static bool TryFormatFbx(double? centimeters, SourceUnitOrigin origin,
        IFormatProvider? provider, out string? caption)
    {
        caption = null;
        if (origin is not (SourceUnitOrigin.Declared or SourceUnitOrigin.Defaulted)
            || centimeters is not double raw || !double.IsFinite(raw) || raw <= 0)
            return false;

        // Unity converts the source centimeters to single precision before scaling by 0.01f.
        float meters = (float)raw * 0.01f;
        if (!float.IsFinite(meters) || meters <= 0f) return false;
        string unit = UnitName(raw);
        // The provider defaults to the current culture, as in Unity's string.Format call.
        // .NET 11 and Unity Mono may choose different default float representations.
        caption = string.Format(provider, "1{0} (File) to {1}m (XEngine)", unit, meters);
        return true;
    }

    private static string UnitName(double raw)
    {
        const double tolerance = 0.000001d;
        if (Math.Abs(raw - 0.1d) <= tolerance) return "mm";
        if (Math.Abs(raw - 1d) <= tolerance) return "cm";
        if (Math.Abs(raw - 10d) <= tolerance) return "dm";
        if (Math.Abs(raw - 100d) <= tolerance) return "m";
        if (Math.Abs(raw - 100000d) <= tolerance) return "km";
        if (Math.Abs(raw - 2.54d) <= tolerance) return "in";
        if (Math.Abs(raw - 30.48d) <= tolerance) return "ft";
        if (Math.Abs(raw - 91.44d) <= tolerance) return "yd";
        if (Math.Abs(raw - 160934.4d) <= tolerance) return "mi";
        return "custom unit";
    }
}
