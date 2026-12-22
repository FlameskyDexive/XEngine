using System;
using System.Globalization;

namespace XEngine.Editor.AnimationEditor;

/// <summary>Allocation-free 1/5 decade ticks. Installed CurveEditor uses the same periods,
/// linear strength and higher-level exclusion. Extend the decades for finite float assets.</summary>
internal readonly ref struct AnimationAxisTicks
{
    internal readonly double Min, Max, Pixels;
    internal readonly int FirstLevel, LastLevel;
    private readonly double _minSpacing, _fullSpacing;
    private readonly ReadOnlySpan<double> _periods;
    internal bool IsValid => Pixels > 0;

    internal AnimationAxisTicks(double min, double max, double pixels, double minSpacing, double fullSpacing,
        ReadOnlySpan<double> periods = default)
    {
        this = default;
        if (!double.IsFinite(min) || !double.IsFinite(max) || !double.IsFinite(pixels)
            || max <= min || pixels <= 0 || minSpacing <= 0 || fullSpacing <= minSpacing) return;
        Min = min; Max = max; Pixels = pixels;
        _minSpacing = minSpacing; _fullSpacing = fullSpacing;
        _periods = periods;
        FirstLevel = FindLevel((max - min) / pixels * minSpacing);
        LastLevel = FindLevel((max - min) / pixels * fullSpacing);
    }

    internal static double Period(int level)
    {
        int decade = (int)Math.Floor(level / 2d);
        return Math.Pow(10, decade) * (level - decade * 2 == 0 ? 1 : 5);
    }

    private static int LevelAtLeast(double period)
    {
        int level = (int)Math.Floor(Math.Log10(period)) * 2;
        while (Period(level) < period) level++;
        return level;
    }

    private int FindLevel(double period)
    {
        if (_periods.IsEmpty) return LevelAtLeast(period);
        for (int i = 0; i < _periods.Length; i++) if (_periods[i] >= period) return i;
        return _periods.Length - 1;
    }

    internal double GetPeriod(int level) => _periods.IsEmpty ? Period(level) : _periods[level];

    internal double Strength(int level) => !IsValid ? 0 : Math.Clamp(
        (GetPeriod(level) * Pixels / (Max - Min) - _minSpacing) / (_fullSpacing - _minSpacing), 0, 1);

    internal TickSeries Ticks(int level) => IsValid ? new(Min, Max, GetPeriod(level)) : default;
    internal TickSeries Labels(double spacing)
    {
        if (!IsValid || spacing <= 0) return default;
        int level = FindLevel((Max - Min) / Pixels * spacing);
        return GetPeriod(level) * Pixels / (Max - Min) >= spacing * (1 - 1e-12) ? Ticks(level) : default;
    }

    internal readonly struct TickSeries
    {
        internal readonly double Step, First;
        internal readonly int Count;
        internal TickSeries(double min, double max, double step)
        {
            Step = step; First = Math.Ceiling(min / step);
            // Index-based iteration cannot get stuck when addition rounds back to the same value.
            Count = (int)Math.Clamp(Math.Floor(max / step) - First + 1, 0, 4096);
        }
        internal double Value(int index) => (First + index) * Step;
        internal bool OnHigherLevel(int index, double higherPeriod)
        {
            double multiple = Value(index) / higherPeriod;
            return Math.Abs(multiple - Math.Round(multiple)) < 1e-7;
        }
        internal string Label(int index)
        {
            double value = Value(index);
            if (Math.Abs(value) < Step * 1e-6) value = 0;
            int decimals = Math.Clamp((int)Math.Ceiling(-Math.Log10(Step)), 0, 15);
            // The installed label rect is only 35px. Scientific fallback keeps extreme assets readable.
            if (Math.Abs(value) >= 1e7 || Step < 1e-6)
            {
                int precision = Math.Clamp((int)Math.Ceiling(Math.Log10(Math.Max(1, Math.Abs(value) / Step))), 0, 15);
                return value.ToString("E" + precision, CultureInfo.CurrentCulture);
            }
            return value.ToString("N" + decimals, CultureInfo.CurrentCulture);
        }
    }
}
