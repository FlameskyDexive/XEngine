// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;

using XEngine.Editor.Projects;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;
using XEngine.Vector;

using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI;

/// <summary>[Max(max)] - clamps numeric fields/properties to an upper bound (also honors paired [Min]).</summary>
public sealed class MaxAttributeHandler : AttributeHandler
{
    public override bool HandlesControlDraw => true;

    public override bool OnDrawControl(Paper paper, string id, Attribute attr,
        MemberInfo member, object target, object? value, Type valueType, Action<object?> onChange, int depth)
    {
        var max = (MaxAttribute)attr;
        var minAttr = member.GetCustomAttribute<MinAttribute>();

        if (valueType == typeof(float))
        {
            float f = (float)(value ?? 0f);
            var nf = Origami.NumericField<float>(paper, $"{id}_nf", f, v =>
            {
                if (minAttr != null && v < minAttr.Min) v = minAttr.Min;
                if (v > max.Max) v = max.Max;
                onChange(v);
            }).Max(max.Max).MixedValue(PropertyGridRenderer.IsMixedField);
            if (minAttr != null) nf.Min(minAttr.Min);
            nf.Show();
            return true;
        }
        if (valueType == typeof(int))
        {
            int hi = (int)MathF.Floor(max.Max);
            int? lo = minAttr != null ? (int)MathF.Ceiling(minAttr.Min) : null;
            int i = (int)(value ?? 0);
            var nf = Origami.NumericField<int>(paper, $"{id}_nf", i, v =>
            {
                if (lo.HasValue && v < lo.Value) v = lo.Value;
                if (v > hi) v = hi;
                onChange(v);
            }).Max(hi).MixedValue(PropertyGridRenderer.IsMixedField);
            if (lo.HasValue) nf.Min(lo.Value);
            nf.Show();
            return true;
        }
        if (valueType == typeof(double))
        {
            double d = (double)(value ?? 0.0);
            var nf = Origami.NumericField<double>(paper, $"{id}_nf", d, v =>
            {
                if (minAttr != null && v < minAttr.Min) v = minAttr.Min;
                if (v > max.Max) v = max.Max;
                onChange(v);
            }).Max(max.Max).MixedValue(PropertyGridRenderer.IsMixedField);
            if (minAttr != null) nf.Min(minAttr.Min);
            nf.Show();
            return true;
        }
        return false;
    }
}

/// <summary>[MinMaxSlider(min, max)] - draws a Float2 or Int2 as a two-thumb Origami RangeSlider.</summary>
public sealed class MinMaxSliderAttributeHandler : AttributeHandler
{
    public override bool HandlesControlDraw => true;

    public override bool OnDrawControl(Paper paper, string id, Attribute attr,
        MemberInfo member, object target, object? value, Type valueType, Action<object?> onChange, int depth)
    {
        var slider = (MinMaxSliderAttribute)attr;
        float minBound = !string.IsNullOrEmpty(slider.MinValueGetter)
            ? (float)InspectorExpressionResolver.ResolveDouble(slider.MinValueGetter, target, slider.MinValue)
            : slider.MinValue;
        float maxBound = !string.IsNullOrEmpty(slider.MaxValueGetter)
            ? (float)InspectorExpressionResolver.ResolveDouble(slider.MaxValueGetter, target, slider.MaxValue)
            : slider.MaxValue;
        if (maxBound <= minBound) maxBound = minBound + 1f;

        if (valueType == typeof(Float2))
        {
            var v = value is Float2 f2 ? f2 : new Float2(minBound, maxBound);
            Origami.RangeSlider(paper, $"{id}_mm", v.X, v.Y,
                (lo, hi) => onChange(new Float2(lo, hi)), minBound, maxBound)
                .ShowValue(slider.ShowFields)
                .Format("F2")
                .Small()
                .Show();
            return true;
        }

        if (valueType == typeof(Int2))
        {
            int iMin = (int)MathF.Floor(minBound);
            int iMax = (int)MathF.Ceiling(maxBound);
            if (iMax <= iMin) iMax = iMin + 1;
            var v = value is Int2 i2 ? i2 : new Int2(iMin, iMax);
            Origami.IntRangeSlider(paper, $"{id}_mm", v.X, v.Y,
                (lo, hi) => onChange(new Int2(lo, hi)), iMin, iMax)
                .ShowValue(slider.ShowFields)
                .Step(1)
                .Small()
                .Show();
            return true;
        }

        return false;
    }
}

/// <summary>
/// [ProgressBar(min, max)] - draws a numeric member as an Origami progress bar.
/// Supports dynamic bounds, custom color, value label, and interactive drag editing when editable.
/// </summary>
public sealed class ProgressBarAttributeHandler : AttributeHandler
{
    public override bool HandlesControlDraw => true;

    public override bool OnDrawControl(Paper paper, string id, Attribute attr,
        MemberInfo member, object target, object? value, Type valueType, Action<object?> onChange, int depth)
    {
        if (!InspectorExpressionResolver.TryConvertToDouble(value, out double cur))
            return false;

        var bar = (ProgressBarAttribute)attr;
        double min = !string.IsNullOrEmpty(bar.MinGetter)
            ? InspectorExpressionResolver.ResolveDouble(bar.MinGetter, target, bar.Min, value)
            : bar.Min;
        double max = !string.IsNullOrEmpty(bar.MaxGetter)
            ? InspectorExpressionResolver.ResolveDouble(bar.MaxGetter, target, bar.Max, value)
            : bar.Max;
        if (max <= min) max = min + 1.0;

        float t = (float)Math.Clamp((cur - min) / (max - min), 0.0, 1.0);
        float height = MathF.Max(10f, bar.Height);

        Color? fillColor = null;
        if (!string.IsNullOrEmpty(bar.ColorMember))
            fillColor = InspectorExpressionResolver.ResolveColorSpec(bar.ColorMember, target, value);
        else if (bar.HasCustomColor)
            fillColor = Color.FromArgb(255,
                (int)Math.Clamp(MathF.Round(bar.R * 255f), 0f, 255f),
                (int)Math.Clamp(MathF.Round(bar.G * 255f), 0f, 255f),
                (int)Math.Clamp(MathF.Round(bar.B * 255f), 0f, 255f));

        bool editable = !Origami.IsReadOnly && !PropertyGridRenderer.CurrentFieldPrivate;
        ElementHandle hostHandle = default;
        var host = paper.Box($"{id}_pb_host").Width(UnitValue.Stretch()).Height(UnitValue.Auto);

        if (editable)
        {
            void ApplyPointer(Float2 ptr)
            {
                var r = hostHandle.Data.LayoutRect;
                double w = Math.Max(1.0, r.Size.X - (bar.DrawValueLabel ? 52.0 : 0.0));
                double nt = Math.Clamp((ptr.X - r.Min.X) / w, 0.0, 1.0);
                double next = min + nt * (max - min);
                object? converted = ConvertDoubleBack(next, valueType);
                if (converted != null) onChange(converted);
            }

            host.Cursor(PaperCursor.Pointer)
                .OnClick(e => ApplyPointer(e.PointerPosition))
                .OnDragging(e => ApplyPointer(e.PointerPosition));
        }

        using (host.Enter())
        {
            hostHandle = paper.CurrentParent;
            var pb = Origami.ProgressBar(paper, $"{id}_pb", t)
                .Thickness(height)
                .Striped(bar.Segmented);

            if (fillColor.HasValue)
                pb.FillColor(fillColor.Value);

            if (bar.DrawValueLabel)
            {
                bool isIntegral = valueType == typeof(int) || valueType == typeof(long) || valueType == typeof(short) || valueType == typeof(byte);
                string readout = isIntegral
                    ? $"{Math.Round(cur).ToString(CultureInfo.InvariantCulture)}/{Math.Round(max).ToString(CultureInfo.InvariantCulture)}"
                    : $"{cur.ToString("0.#", CultureInfo.InvariantCulture)}/{max.ToString("0.#", CultureInfo.InvariantCulture)}";
                pb.TrailingText(readout);
            }

            pb.Show();
        }

        return true;
    }

    private static object? ConvertDoubleBack(double value, Type targetType)
    {
        if (targetType == typeof(float)) return (float)value;
        if (targetType == typeof(double)) return value;
        if (targetType == typeof(int)) return (int)Math.Round(value);
        if (targetType == typeof(long)) return (long)Math.Round(value);
        if (targetType == typeof(short)) return (short)Math.Round(value);
        if (targetType == typeof(byte)) return (byte)Math.Clamp(Math.Round(value), 0, 255);
        if (targetType == typeof(decimal)) return (decimal)value;
        return null;
    }
}

/// <summary>
/// [EnumToggleButtons] - renders a single-choice enum as an Origami ButtonGroup, or a [Flags] enum
/// as a row of independent toggle buttons, honoring [LabelText] / [InspectorName] enum entry labels.
/// </summary>
public sealed class EnumToggleButtonsAttributeHandler : AttributeHandler
{
    public override bool HandlesControlDraw => true;

    public override bool OnDrawControl(Paper paper, string id, Attribute attr,
        MemberInfo member, object target, object? value, Type valueType, Action<object?> onChange, int depth)
    {
        if (!valueType.IsEnum) return false;

        PropertyGridRenderer.GetEnumDisplayOptions(valueType, out string[] names, out object?[] values);
        if (names.Length == 0) return false;

        if (valueType.IsDefined(typeof(FlagsAttribute), false))
        {
            ulong curBits = value != null ? Convert.ToUInt64(value) : 0UL;
            using (paper.Row($"{id}_flags").Width(UnitValue.Stretch()).Height(UnitValue.Auto).RowBetween(4f).Enter())
            {
                for (int i = 0; i < values.Length; i++)
                {
                    if (values[i] == null) continue;
                    ulong bit = Convert.ToUInt64(values[i]);
                    if (bit == 0) continue; // skip None=0 flag
                    bool isSet = (curBits & bit) == bit;
                    ulong capturedBit = bit;
                    var btn = Origami.Button(paper, $"{id}_fb_{i}", names[i], () =>
                    {
                        ulong next = isSet ? (curBits & ~capturedBit) : (curBits | capturedBit);
                        onChange(Enum.ToObject(valueType, next));
                    }).Small().Width(UnitValue.Stretch());
                    if (isSet) btn.Primary().Filled();
                    else btn.Outline();
                    if (Origami.IsReadOnly) btn.Disabled();
                    btn.Show();
                }
            }
            return true;
        }

        int currentIdx = value != null ? Array.IndexOf(values, value) : 0;
        if (currentIdx < 0) currentIdx = 0;

        var group = Origami.ButtonGroup(paper, $"{id}_eg", currentIdx, idx =>
        {
            if ((uint)idx < (uint)values.Length)
                onChange(values[idx]);
        }).FullWidth().Height(MathF.Max(22f, Origami.Current.Metrics.RowHeight));

        for (int i = 0; i < names.Length; i++)
            group.Item(names[i]);

        if (Origami.IsReadOnly) group.Disabled();
        group.Show();
        return true;
    }
}

/// <summary>[ValueDropdown("getter")] - draws a dynamic Origami Dropdown populated from a member or @expr.</summary>
public sealed class ValueDropdownAttributeHandler : AttributeHandler
{
    public override bool HandlesControlDraw => true;

    public override bool OnDrawControl(Paper paper, string id, Attribute attr,
        MemberInfo member, object target, object? value, Type valueType, Action<object?> onChange, int depth)
    {
        var vd = (ValueDropdownAttribute)attr;
        var options = InspectorExpressionResolver.ResolveDropdownItems(vd.ValuesGetter, target);
        if (options == null || options.Count == 0) return false;

        var labels = new string[options.Count];
        int selected = -1;
        for (int i = 0; i < options.Count; i++)
        {
            labels[i] = options[i].Label;
            if (selected < 0 && InspectorExpressionResolver.AreValuesEquivalent(options[i].Value, value))
                selected = i;
        }
        if (selected < 0) selected = 0;

        Origami.Dropdown(paper, $"{id}_vd", selected, idx =>
        {
            if ((uint)idx < (uint)options.Count)
                onChange(ConvertOptionValue(options[idx].Value, valueType));
        }, labels).Show();

        return true;
    }

    private static object? ConvertOptionValue(object? raw, Type targetType)
    {
        if (raw == null || targetType.IsInstanceOfType(raw)) return raw;
        try
        {
            if (targetType.IsEnum)
                return raw is string s ? Enum.Parse(targetType, s) : Enum.ToObject(targetType, raw);
            return Convert.ChangeType(raw, targetType, CultureInfo.InvariantCulture);
        }
        catch
        {
            return raw;
        }
    }
}

/// <summary>[DisplayAsString] - draws the value as a read-only formatted label.</summary>
public sealed class DisplayAsStringAttributeHandler : AttributeHandler
{
    public override bool HandlesControlDraw => true;

    public override bool OnDrawControl(Paper paper, string id, Attribute attr,
        MemberInfo member, object target, object? value, Type valueType, Action<object?> onChange, int depth)
    {
        var das = (DisplayAsStringAttribute)attr;
        var theme = Origami.Current;
        var m = theme.Metrics;
        var font = theme.Font;
        if (font == null) return true;

        string text = value?.ToString() ?? string.Empty;
        float fontSize = das.FontSize > 0f ? das.FontSize : (m.Fields?.FontSize ?? m.FontSize);

        var box = paper.Box($"{id}_das")
            .Width(UnitValue.Stretch())
            .Height(das.Overflow ? UnitValue.Pixels(m.RowHeight) : UnitValue.Auto)
            .MinHeight(m.RowHeight)
            .IsNotInteractable()
            .Text(text, font)
            .TextColor(theme.Ink.C500)
            .FontSize(fontSize)
            .Alignment(das.Overflow ? XEngine.PaperUI.TextAlignment.MiddleLeft : XEngine.PaperUI.TextAlignment.Left);

        if (das.Overflow) box.TextTruncate();
        else box.Wrap(XEngine.Scribe.TextWrapMode.Wrap);

        return true;
    }
}

/// <summary>[FolderPath] - string field with a trailing folder picker button.</summary>
public sealed class FolderPathAttributeHandler : AttributeHandler
{
    public override bool HandlesControlDraw => true;

    public override bool OnDrawControl(Paper paper, string id, Attribute attr,
        MemberInfo member, object target, object? value, Type valueType, Action<object?> onChange, int depth)
    {
        if (valueType != typeof(string)) return false;
        var fp = (FolderPathAttribute)attr;
        string current = (string?)value ?? string.Empty;
        var m = Origami.Current.Metrics;

        using (paper.Row($"{id}_fp").Width(UnitValue.Stretch()).Height(UnitValue.Auto).RowBetween(4f).Enter())
        {
            var tf = Origami.TextField(paper, $"{id}_tf", current, v => onChange(v ?? string.Empty));
            if (fp.RequireExistingPath && !string.IsNullOrWhiteSpace(current)
                && !Directory.Exists(ResolveAbsolutePath(current, fp.ParentFolder)))
                tf.Error("Folder not found");
            tf.Show();

            var browse = Origami.IconButton(paper, $"{id}_br", OrigamiIconSet.Folder, () =>
            {
                string start = ResolveStartDirectory(current, fp.ParentFolder);
                Origami.OpenFileDialog(FileDialogMode.SelectFolder, picked =>
                {
                    if (!string.IsNullOrEmpty(picked))
                        onChange(FormatPickedPath(picked, fp.ParentFolder, fp.AbsolutePath));
                }, startPath: start);
            }).Height(m.RowHeight).Tooltip("Browse Folder");
            if (Origami.IsReadOnly) browse.Disabled();
            browse.Show();
        }
        return true;
    }

    internal static string ResolveBaseDirectory(string? parentFolder)
    {
        string projectRoot = Project.Current?.RootPath ?? Directory.GetCurrentDirectory();
        if (string.IsNullOrWhiteSpace(parentFolder))
            return Project.Current?.AssetsPath ?? projectRoot;
        return Path.IsPathRooted(parentFolder) ? parentFolder : Path.Combine(projectRoot, parentFolder);
    }

    internal static string ResolveAbsolutePath(string path, string? parentFolder)
        => Path.IsPathRooted(path) ? path : Path.Combine(ResolveBaseDirectory(parentFolder), path);

    internal static string ResolveStartDirectory(string current, string? parentFolder)
    {
        if (!string.IsNullOrWhiteSpace(current))
        {
            string abs = ResolveAbsolutePath(current, parentFolder);
            if (Directory.Exists(abs)) return abs;
            string? dir = Path.GetDirectoryName(abs);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) return dir;
        }
        string baseDir = ResolveBaseDirectory(parentFolder);
        return Directory.Exists(baseDir) ? baseDir : Directory.GetCurrentDirectory();
    }

    internal static string FormatPickedPath(string picked, string? parentFolder, bool absolutePath)
    {
        string normalized = picked.Replace('\\', '/');
        if (absolutePath) return normalized;

        string baseDir = ResolveBaseDirectory(parentFolder);
        try
        {
            string rel = Path.GetRelativePath(baseDir, picked).Replace('\\', '/');
            if (!rel.StartsWith("..", StringComparison.Ordinal))
                return rel;
        }
        catch { }
        return normalized;
    }
}

/// <summary>[FilePath] - string field with a trailing file picker button.</summary>
public sealed class FilePathAttributeHandler : AttributeHandler
{
    public override bool HandlesControlDraw => true;

    public override bool OnDrawControl(Paper paper, string id, Attribute attr,
        MemberInfo member, object target, object? value, Type valueType, Action<object?> onChange, int depth)
    {
        if (valueType != typeof(string)) return false;
        var fp = (FilePathAttribute)attr;
        string current = (string?)value ?? string.Empty;
        var m = Origami.Current.Metrics;

        using (paper.Row($"{id}_fp").Width(UnitValue.Stretch()).Height(UnitValue.Auto).RowBetween(4f).Enter())
        {
            var tf = Origami.TextField(paper, $"{id}_tf", current, v => onChange(v ?? string.Empty));
            if (fp.RequireExistingPath && !string.IsNullOrWhiteSpace(current)
                && !File.Exists(FolderPathAttributeHandler.ResolveAbsolutePath(current, fp.ParentFolder)))
                tf.Error("File not found");
            tf.Show();

            var browse = Origami.IconButton(paper, $"{id}_br", OrigamiIconSet.File, () =>
            {
                string start = FolderPathAttributeHandler.ResolveStartDirectory(current, fp.ParentFolder);
                string[]? filters = ParseExtensionFilters(fp.Extensions);
                Origami.OpenFileDialog(FileDialogMode.Open, picked =>
                {
                    if (!string.IsNullOrEmpty(picked))
                        onChange(FolderPathAttributeHandler.FormatPickedPath(picked, fp.ParentFolder, fp.AbsolutePath));
                }, startPath: start, filters: filters);
            }).Height(m.RowHeight).Tooltip("Browse File");
            if (Origami.IsReadOnly) browse.Disabled();
            browse.Show();
        }
        return true;
    }

    internal static string[]? ParseExtensionFilters(string? extensions)
    {
        if (string.IsNullOrWhiteSpace(extensions)) return null;
        string[] raw = extensions.Split(',', StringSplitOptions.RemoveEmptyEntries);
        var list = new List<string>(raw.Length);
        for (int i = 0; i < raw.Length; i++)
        {
            string ext = raw[i].Trim();
            if (ext.Length == 0) continue;
            if (ext[0] != '.') ext = "." + ext;
            list.Add(ext);
        }
        return list.Count == 0 ? null : list.ToArray();
    }
}

/// <summary>
/// [DatePicker] - draws a DateTime, DateOnly, formatted string, or Unix timestamp long with an
/// interactive Origami DatePicker control.
/// </summary>
public sealed class DatePickerAttributeHandler : AttributeHandler
{
    public override bool HandlesControlDraw => true;

    public override bool OnDrawControl(Paper paper, string id, Attribute attr,
        MemberInfo member, object target, object? value, Type valueType, Action<object?> onChange, int depth)
    {
        var dp = (DatePickerAttribute)attr;
        DatePickerMode mode = dp.Mode switch
        {
            DatePickerModeOption.Time => DatePickerMode.Time,
            DatePickerModeOption.DateTime => DatePickerMode.DateTime,
            _ => DatePickerMode.Date,
        };
        string fmt = !string.IsNullOrEmpty(dp.Format)
            ? dp.Format
            : mode switch
            {
                DatePickerMode.Time => dp.Use24Hour ? "HH:mm" : "hh:mm tt",
                DatePickerMode.DateTime => dp.Use24Hour ? "yyyy-MM-dd HH:mm" : "yyyy-MM-dd hh:mm tt",
                _ => "yyyy-MM-dd",
            };

        if (valueType == typeof(DateTime))
        {
            DateTime dt = value is DateTime existing && existing != default ? existing : DateTime.Today;
            BuildPicker(paper, $"{id}_dp", dt, mode, fmt, dp.Use24Hour, next => onChange(next));
            return true;
        }

        if (valueType == typeof(DateOnly))
        {
            DateTime dt = value is DateOnly d && d != default ? d.ToDateTime(TimeOnly.MinValue) : DateTime.Today;
            BuildPicker(paper, $"{id}_dp", dt, DatePickerMode.Date, fmt, dp.Use24Hour, next => onChange(DateOnly.FromDateTime(next)));
            return true;
        }

        if (valueType == typeof(string))
        {
            string s = (string?)value ?? string.Empty;
            DateTime dt = ParseStringDate(s, fmt);
            BuildPicker(paper, $"{id}_dp", dt, mode, fmt, dp.Use24Hour,
                next => onChange(next.ToString(fmt, CultureInfo.InvariantCulture)));
            return true;
        }

        if (valueType == typeof(long))
        {
            long ts = value is long l ? l : 0L;
            DateTime dt = ts == 0L
                ? DateTime.Today
                : (dp.UnixMilliseconds
                    ? DateTimeOffset.FromUnixTimeMilliseconds(ts).LocalDateTime
                    : DateTimeOffset.FromUnixTimeSeconds(ts).LocalDateTime);
            BuildPicker(paper, $"{id}_dp", dt, mode, fmt, dp.Use24Hour, next =>
            {
                var dto = new DateTimeOffset(DateTime.SpecifyKind(next, DateTimeKind.Local));
                onChange(dp.UnixMilliseconds ? dto.ToUnixTimeMilliseconds() : dto.ToUnixTimeSeconds());
            });
            return true;
        }

        return false;
    }

    private static void BuildPicker(Paper paper, string id, DateTime dt, DatePickerMode mode, string fmt, bool use24h, Action<DateTime> onPick)
    {
        var builder = Origami.DatePicker(paper, id, dt, onPick)
            .Mode(mode)
            .Use24Hour(use24h)
            .Format(fmt);
        if (Origami.IsReadOnly) builder.ReadOnly();
        builder.Show();
    }

    internal static DateTime ParseStringDate(string text, string fmt)
    {
        if (!string.IsNullOrWhiteSpace(text))
        {
            if (DateTime.TryParseExact(text, fmt, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime exact))
                return exact;
            if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime parsed))
                return parsed;
        }
        return DateTime.Today;
    }
}
