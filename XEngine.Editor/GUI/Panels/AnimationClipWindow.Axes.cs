using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using XEngine.Editor.AnimationEditor;
using XEngine.Quill;
using XEngine.Vector;

namespace XEngine.Editor.GUI.Panels;

public partial class AnimationClipWindow
{
    private readonly List<double> _timeTickPeriods = new(48);
    private float _timeTickRate;

    private ReadOnlySpan<double> TimeTickPeriods()
    {
        float rate = _model.FrameRate;
        if (!float.IsFinite(rate) || rate <= 0) rate = AnimationFrameTime.PreviewFallbackRate;
        if (_timeTickRate == rate) return CollectionsMarshal.AsSpan(_timeTickPeriods);
        _timeTickRate = rate; _timeTickPeriods.Clear();
        if (rate > 1073741800 || rate != MathF.Round(rate))
        {
            for (int i = 0; i < 12; i++) _timeTickPeriods.Add(AnimationAxisTicks.Period(i) / rate);
        }
        else
        {
            // Match TickHandler's integer-frame factor order (60,30,20,10,5,2,3).
            int factor = 1;
            while (factor < rate)
            {
                int remainder = (int)Math.Round(rate / factor);
                int multiplier = remainder % 60 == 0 ? 2 : remainder % 30 == 0 ? 3
                    : remainder % 20 == 0 || remainder % 10 == 0 ? 2 : remainder % 5 == 0 ? 5
                    : remainder % 2 == 0 ? 2 : remainder % 3 == 0 ? 3 : 0;
                if (multiplier == 0) break;
                factor *= multiplier; _timeTickPeriods.Add(1d / factor);
            }
            _timeTickPeriods.Reverse();
        }
        if (rate <= 1073741800 && rate == MathF.Round(rate))
        {
            ReadOnlySpan<double> seconds = [1, 5, 10, 30, 60, 300, 600, 1800, 3600, 21600, 86400, 604800, 1209600];
            for (int i = 0; i < seconds.Length; i++) _timeTickPeriods.Add(seconds[i]);
        }
        return CollectionsMarshal.AsSpan(_timeTickPeriods);
    }

    private void DrawCurveAxes(Canvas canvas, Float2 origin, float width, float height, float min, float max)
    {
        float areaH = CurvePlotHeight(height);
        var time = new AnimationAxisTicks(_model.ScreenXToTime(0, width), _model.ScreenXToTime(width, width), width, 30, 80, TimeTickPeriods());
        double pad = ((double)max - min) * CurvePlotInset(height) / areaH;
        var values = new AnimationAxisTicks(min - pad, max + pad, height, 15, 40);
        canvas.SetStrokeWidth(1);
        for (int level = time.FirstLevel; time.IsValid && level <= time.LastLevel; level++)
        {
            float strength = (float)time.Strength(level); if (strength <= 0) continue;
            canvas.SetStrokeColor(new Color32(115, 115, 115, (byte)(38 * strength)));
            var ticks = time.Ticks(level);
            for (int i = 0; i < ticks.Count; i++)
            {
                if (level < time.LastLevel && ticks.OnHigherLevel(i, time.GetPeriod(level + 1))) continue;
                double t = ticks.Value(i); if (t < 0) continue;
                float x = origin.X + _model.TimeToScreenX((float)t, width);
                canvas.BeginPath(); canvas.MoveTo(x, origin.Y); canvas.LineTo(x, origin.Y + height); canvas.Stroke();
            }
        }
        // Unity's Animation settings use vTickStyle.stubs=true: value ticks extend 40px.
        for (int level = values.FirstLevel; values.IsValid && level <= values.LastLevel; level++)
        {
            float strength = (float)values.Strength(level); if (strength <= 0) continue;
            canvas.SetStrokeColor(new Color32(255, 255, 255, (byte)(38 * strength)));
            var ticks = values.Ticks(level);
            for (int i = 0; i < ticks.Count; i++)
            {
                if (level < values.LastLevel && ticks.OnHigherLevel(i, values.GetPeriod(level + 1))) continue;
                float y = origin.Y + CurvePlotInset(height) + areaH * (float)((max - ticks.Value(i)) / ((double)max - min));
                canvas.BeginPath(); canvas.MoveTo(origin.X, y); canvas.LineTo(origin.X + Math.Min(40, width), y); canvas.Stroke();
            }
        }
        var font = _font ?? Theming.EditorTheme.Font;
        if (font == null || !values.IsValid) return;
        var labels = values.Labels(30);
        canvas.SaveState();
        canvas.IntersectScissor(origin.X, origin.Y, Math.Min(35, width), height);
        for (int i = 0; i < labels.Count; i++)
        {
            float y = CurvePlotInset(height) + areaH * (float)((max - labels.Value(i)) / ((double)max - min));
            // Keep whole glyphs inside very short plots; the 4px plot inset is not a label header.
            if (height < 16 || y < 13 || y + 3 > height) continue;
            string text = labels.Label(i);
            float textWidth = canvas.MeasureText(text, 10, font).X;
            canvas.DrawText(text, origin.X + Math.Min(35, width) - textWidth, origin.Y + MathF.Floor(y) - 10,
                new Color32(255, 255, 255, 82), 10, font);
        }
        canvas.RestoreState();
    }
}
