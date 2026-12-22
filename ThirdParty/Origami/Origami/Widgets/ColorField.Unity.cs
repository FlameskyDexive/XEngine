using System;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Quill;
using XEngine.Vector;
using SysColor = System.Drawing.Color;

namespace XEngine.OrigamiUI;

/// <summary>An editor may resolve a live asset on every read/write, including after reimport.</summary>
public sealed class ColorFieldEditSession(Func<Color?> read, Action<Color> change, Action? end = null)
{
    public Func<Color?> Read { get; } = read;
    public Action<Color> Change { get; } = change;
    public Action? End { get; } = end;
    internal IModal? Modal;
    public bool IsOpen => Modal != null && global::XEngine.OrigamiUI.Modal.Contains(Modal);
}

public sealed partial class ColorFieldBuilder
{
    private bool _unityStyle;
    private static readonly int[] UnityModes = [0, 1, 2];
    private Func<ColorFieldEditSession>? _beginEdit;
    private sealed class HdrState
    {
        internal Color Last;
        internal float Exposure;
        internal bool Initialized;
    }
    /// <summary>Compact color strip, alpha indicator and ring picker. Other color fields retain their theme.</summary>
    public ColorFieldBuilder UnityStyle() { _unityStyle = true; _height = 18; return this; }
    /// <summary>Start one editor transaction per picker opening, instead of retaining the original target.</summary>
    public ColorFieldBuilder EditSession(Func<ColorFieldEditSession> begin) { _beginEdit = begin; return this; }

    private void ShowUnityField()
    {
        var field = _paper.Box(_id).Width(_width).Height(_height)
            .Margin(0, 0, UnitValue.Stretch(), UnitValue.Stretch())
            .BorderColor(_theme.BorderStrong).BorderWidth(1).Rounded(1)
            .OnPostLayout((handle, _) => _paper.Draw(ref handle, (canvas, rect) =>
                PaintUnitySwatch(canvas, (float)rect.Min.X + 1, (float)rect.Min.Y + 1,
                    MathF.Max(0, (float)rect.Size.X - 2), MathF.Max(0, (float)rect.Size.Y - 2), _value, _showAlpha)));
        if (!_readOnly)
            field.Cursor(PaperCursor.Pointer).Hovered.BorderColor(_theme.Primary.C500).End().OnClick(e =>
            {
                e.StopPropagation();
                Modal.Push(new ColorPickerModal(_id, _value, _setter, _showAlpha, _hdr, _palette,
                    (float)e.ElementRect.Min.X, (float)e.ElementRect.Max.Y + 2, true, _beginEdit?.Invoke()), _paper);
            });
        else field.IsNotFocusable();
    }

    private static void PaintUnitySwatch(Canvas canvas, float x, float y, float w, float h, Color value, bool alpha)
    {
        // Unity's color field is the color itself; it has no separate alpha band. Alpha below one
        // shows as translucency over the field background.
        int opacity = alpha ? Clamp255(value.A) : 255;
        canvas.RectFilled(x, y, w, h, Color32.FromArgb(opacity, Clamp255(value.R), Clamp255(value.G), Clamp255(value.B)));
    }

    internal void RenderUnityPopover(Color original, Action close)
    {
        var font = _theme.Font;
        if (font == null) return;
        float width = MathF.Min(235, MathF.Max(1, _paper.Width - 16));
        float wheel = MathF.Max(40, width - 16);
        // Scrolling keeps channel inputs reachable in short owner surfaces.
        using (_paper.Column($"{_id}_unity_content").Width(width).Height(MathF.Min(686, MathF.Max(64, _paper.Height - 16)))
            .Padding(8, 8, 4, 8).ColBetween(4).Enter())
        {
            using (_paper.Row($"{_id}_unity_title").Height(20).Enter())
            {
                _paper.Box($"{_id}_unity_caption").Width(UnitValue.Stretch()).Height(20).Text("Color", font)
                    .TextColor(_theme.Ink.C500).FontSize(_theme.Metrics.FontSize);
                Origami.Button(_paper, $"{_id}_unity_close", "×", close).Width(20).Height(20).Show();
            }
            Origami.ScrollView(_paper, $"{_id}_unity_scroll", width - 16, MathF.Min(646, MathF.Max(32, _paper.Height - 56))).Body(() =>
            {
                var root = _paper.CurrentParent;
                var hdr = _paper.GetElementStorage<HdrState?>(root, "unity.hdr");
                if (hdr == null) _paper.SetElementStorage(root, "unity.hdr", hdr = new HdrState());
                if (!hdr.Initialized || hdr.Last.R != _value.R || hdr.Last.G != _value.G || hdr.Last.B != _value.B)
                {
                    float peak = MathF.Max(_value.R, MathF.Max(_value.G, _value.B));
                    hdr.Exposure = _hdr && peak > 0 && (peak > 1 || peak < 1f / 255) ? MathF.Log2(peak / (191f / 255)) : 0;
                    hdr.Last = _value; hdr.Initialized = true;
                }
                float factor = MathF.Pow(2, hdr.Exposure);
                var baseColor = new Color(_value.R / factor, _value.G / factor, _value.B / factor, _value.A);
                void EmitBase(Color c)
                {
                    hdr.Last = new(c.R * factor, c.G * factor, c.B * factor, c.A);
                    _setter(hdr.Last);
                }
                ColorToHSV(baseColor, out float h, out float s, out float v);
                s = Math.Clamp(s, 0, 1); v = Math.Clamp(v, 0, 1);
                if (s < .00001f) h = _paper.GetElementStorage(root, "unity.hue", h);
                _paper.SetElementStorage(root, "unity.hue", h);
                using (_paper.Row($"{_id}_unity_previews").Height(24).Enter())
                {
                    _paper.Box($"{_id}_unity_preview_space").Width(UnitValue.Stretch()).Height(24).IsNotInteractable();
                    _paper.Box($"{_id}_unity_original").Width(38).Height(24).Tooltip("Original color: click to restore")
                        .OnPostLayout((handle, _) => _paper.Draw(ref handle, (c, r) => PaintUnitySwatch(c, (float)r.Min.X, (float)r.Min.Y, (float)r.Size.X, (float)r.Size.Y, original, _showAlpha)))
                        .OnClick(e => { e.StopPropagation(); _setter(original); });
                    _paper.Box($"{_id}_unity_current").Width(38).Height(24).Tooltip("Current color")
                        .OnPostLayout((handle, _) => _paper.Draw(ref handle, (c, r) => PaintUnitySwatch(c, (float)r.Min.X, (float)r.Min.Y, (float)r.Size.X, (float)r.Size.Y, _value, _showAlpha)));
                }
                using (_paper.Box($"{_id}_unity_wheel_host").Size(wheel, wheel).Enter())
                {
                    _paper.Box($"{_id}_unity_hue").Size(wheel, wheel)
                        .OnClick(e => SetRingHue(root, e, s, v, EmitBase)).OnDragging(e => SetRingHue(root, e, s, v, EmitBase))
                        .OnPostLayout((handle, _) => _paper.Draw(ref handle, (canvas, rect) =>
                        {
                            float cx = (float)rect.Min.X + wheel * .5f, cy = (float)rect.Min.Y + wheel * .5f;
                            float radius = wheel * .45f;
                            for (int i = 0; i < 120; i++)
                            {
                                float a = i * MathF.Tau / 120, b = (i + 1.05f) * MathF.Tau / 120;
                                float outer = wheel * .50f, inner = wheel * .40f;
                                canvas.SetFillColor(HSVToColor32(i * 3, 1, 1));
                                canvas.BeginPath(); canvas.MoveTo(cx + MathF.Cos(a) * outer, cy - MathF.Sin(a) * outer);
                                canvas.LineTo(cx + MathF.Cos(b) * outer, cy - MathF.Sin(b) * outer);
                                canvas.LineTo(cx + MathF.Cos(b) * inner, cy - MathF.Sin(b) * inner);
                                canvas.LineTo(cx + MathF.Cos(a) * inner, cy - MathF.Sin(a) * inner); canvas.ClosePath(); canvas.Fill();
                            }
                            float angle = h / 360 * MathF.Tau;
                            canvas.SetStrokeWidth(2); canvas.SetStrokeColor(Color32.FromArgb(255, 255, 255, 255));
                            canvas.BeginPath(); canvas.Circle(cx + MathF.Cos(angle) * radius, cy - MathF.Sin(angle) * radius, wheel * .047f, 24); canvas.Stroke();
                        }));
                    float square = wheel * .48f, offset = (wheel - square) * .5f;
                    using (_paper.Box($"{_id}_unity_sv_host").PositionType(PositionType.SelfDirected).Position(offset, offset).Size(square, square).Enter())
                    {
                        _paper.SetElementStorage(root, "h", h); _paper.SetElementStorage(root, "a", _value.A);
                        DrawSVSquare(root, square, h, s, v, _value.A, EmitBase);
                    }
                }
                int mode = _paper.GetElementStorage(root, "unity.mode", _hdr ? 1 : 0);
                Origami.Dropdown(_paper, $"{_id}_unity_mode", mode, m => _paper.SetElementStorage(root, "unity.mode", m), UnityModes)
                    .Display(m => m == 0 ? "RGB 0-255" : m == 1 ? (_hdr ? "RGB 0-Inf" : "RGB 0-1.0") : "HSV").Height(18).Show();
                if (mode == 2)
                {
                    UnityChannel("H", h, 0, 360, nh => { _paper.SetElementStorage(root, "unity.hue", nh); EmitBase(HSVToColor(nh, s, v, _value.A)); });
                    UnityChannel("S", s * 100, 0, 100, ns => EmitBase(HSVToColor(h, ns / 100, v, _value.A)));
                    UnityChannel("V", v * 100, 0, 100, nv => EmitBase(HSVToColor(h, s, nv / 100, _value.A)));
                }
                else
                {
                    float scale = mode == 0 ? 255 : 1;
                    var channels = mode == 0 ? baseColor : _value;
                    Action<Color> emit = mode == 0 ? EmitBase : _setter;
                    UnityChannel("R", channels.R * scale, 0, _hdr && mode != 0 ? MathF.Max(scale, channels.R * scale) : scale, r => emit(new(r / scale, channels.G, channels.B, _value.A)), mode != 0);
                    UnityChannel("G", channels.G * scale, 0, _hdr && mode != 0 ? MathF.Max(scale, channels.G * scale) : scale, g => emit(new(channels.R, g / scale, channels.B, _value.A)), mode != 0);
                    UnityChannel("B", channels.B * scale, 0, _hdr && mode != 0 ? MathF.Max(scale, channels.B * scale) : scale, b => emit(new(channels.R, channels.G, b / scale, _value.A)), mode != 0);
                }
                float alphaScale = mode == 0 ? 255 : mode == 2 ? 100 : 1;
                if (_showAlpha) UnityChannel("A", _value.A * alphaScale, 0, alphaScale,
                    a => _setter(new(_value.R, _value.G, _value.B, a / alphaScale)));
                if (_hdr)
                {
                    using (_paper.Row($"{_id}_unity_intensity_row").Height(22).Enter())
                    {
                        _paper.Box($"{_id}_unity_intensity_label").Width(85).Height(20).Text("Intensity", font).TextColor(_theme.Ink.C300).FontSize(_theme.Metrics.FontSize - 1);
                        Origami.NumericField<float>(_paper, $"{_id}_unity_intensity", hdr.Exposure, exposure =>
                        {
                            if (!float.IsFinite(exposure)) return;
                            exposure = Math.Clamp(exposure, -126, 126);
                            float scale = MathF.Pow(2, exposure);
                            var next = new Color(baseColor.R * scale, baseColor.G * scale, baseColor.B * scale, _value.A);
                            if (!float.IsFinite(next.R) || !float.IsFinite(next.G) || !float.IsFinite(next.B)) return;
                            hdr.Exposure = exposure; hdr.Last = next; _setter(next);
                        }).Width(UnitValue.Stretch()).Height(18).Show();
                    }
                }
                using (_paper.Row($"{_id}_unity_hex_row").Height(20).Enter())
                {
                    _paper.Box($"{_id}_unity_hex_label").Width(85).Height(20).Text("Hexadecimal", font).TextColor(_theme.Ink.C300).FontSize(_theme.Metrics.FontSize - 1);
                    string hex = $"{Clamp255(baseColor.R):X2}{Clamp255(baseColor.G):X2}{Clamp255(baseColor.B):X2}";
                    Origami.TextField(_paper, $"{_id}_unity_hex", hex, raw =>
                    {
                        if (TryParseHex(raw.Trim().TrimStart('#'), out var color))
                            EmitBase(new(color.R, color.G, color.B, _value.A));
                    }).Width(UnitValue.Stretch()).Height(18).Show();
                }
                bool defaultsOpen = _paper.GetElementStorage(root, "unity.defaults", true);
                _paper.Box($"{_id}_unity_defaults_title").Height(18).Text("Defaults", font).TextColor(_theme.Ink.C300).FontSize(_theme.Metrics.FontSize - 1)
                    .OnClick(e => { e.StopPropagation(); _paper.SetElementStorage(root, "unity.defaults", !defaultsOpen); });
                int columns = Math.Max(1, Math.Min(15, (int)((width - 16) / 14)));
                for (int row = 0; defaultsOpen && row < (DefaultSwatches.Length + columns - 1) / columns; row++)
                    using (_paper.Row($"{_id}_unity_defaults_{row}").Height(14).RowBetween(0).Enter())
                        for (int col = 0; col < columns && row * columns + col < DefaultSwatches.Length; col++)
                        {
                            var item = DefaultSwatches[row * columns + col]; var color = item.Color;
                            _paper.Box($"{_id}_unity_default_{row}_{col}").Size(14, 14).Tooltip(item.Name)
                                .BackgroundColor(SysColor.FromArgb(255, Clamp255(color.R), Clamp255(color.G), Clamp255(color.B)))
                                .OnClick(color, (c, e) => { e.StopPropagation(); _setter(c); });
                        }
                if (_palette != null)
                {
                    bool swatchesOpen = _paper.GetElementStorage(root, "unity.swatches", true);
                    _paper.Box($"{_id}_unity_swatches_title").Height(18).Text("Swatches", font).TextColor(_theme.Ink.C300).FontSize(_theme.Metrics.FontSize - 1)
                        .OnClick(e => { e.StopPropagation(); _paper.SetElementStorage(root, "unity.swatches", !swatchesOpen); });
                    int total = _palette.Colors.Count + 1;
                    for (int row = 0; swatchesOpen && row < (total + columns - 1) / columns; row++)
                        using (_paper.Row($"{_id}_unity_swatches_{row}").Height(14).RowBetween(0).Enter())
                            for (int col = 0; col < columns && row * columns + col < total; col++)
                            {
                                int index = row * columns + col;
                                if (index == _palette.Colors.Count)
                                {
                                    _paper.Box($"{_id}_unity_swatch_add").Size(14, 14).Text("+", font).TextColor(_theme.Ink.C500).Tooltip("Save current color")
                                        .OnClick(e => { e.StopPropagation(); if (_palette.OnAddColor != null) _palette.OnAddColor(_value); else { var c = _palette.OnAdd?.Invoke(); if (c.HasValue) _palette.Colors.Add(c.Value); } });
                                }
                                else
                                {
                                    var c = _palette.Colors[index];
                                    _paper.Box($"{_id}_unity_swatch_{index}").Size(14, 14).Tooltip("Click to use; right-click to remove")
                                        .OnPostLayout((handle, _) => _paper.Draw(ref handle, (canvas, r) => PaintUnitySwatch(canvas, (float)r.Min.X, (float)r.Min.Y, 14, 14, c, true)))
                                        .OnClick(e => { e.StopPropagation(); _setter(c); })
                                        .OnRightClick(e => { e.StopPropagation(); if (index < _palette.Colors.Count) { _palette.Colors.RemoveAt(index); _palette.OnRemoved?.Invoke(index); } });
                                }
                            }
                }
            });
        }
    }

    private void SetRingHue(ElementHandle root, PaperUI.Events.ElementEvent e, float s, float v, Action<Color> emit)
    {
        float x = (float)e.NormalizedPosition.X - .5f, y = .5f - (float)e.NormalizedPosition.Y;
        if (x * x + y * y < .15f) return;
        float h = (MathF.Atan2(y, x) * 180 / MathF.PI + 360) % 360;
        _paper.SetElementStorage(root, "unity.hue", h);
        emit(HSVToColor(h, s, v, _value.A));
    }

    private void UnityChannel(string label, float value, float min, float max, Action<float> change, bool rawHdr = false)
    {
        using (_paper.Row($"{_id}_unity_channel_{label}").Height(22).RowBetween(4).Enter())
        {
            _paper.Box($"{_id}_unity_channel_label_{label}").Width(12).Height(20).Text(label, _theme.Font!)
                .FontSize(_theme.Metrics.FontSize - 1).TextColor(_theme.Ink.C300);
            Origami.Slider(_paper, $"{_id}_unity_slider_{label}", value, change, min, max).Height(20).ShowValue(false).ShowTooltip(false)
                .CustomTrack((canvas, context) =>
                {
                    float x = (float)context.Rect.Min.X, y = (float)context.Rect.Min.Y + 3;
                    float w = (float)context.Rect.Size.X, ht = 14;
                    if (label == "A") DrawCheckerboard(canvas, x, y, w, ht, 4);
                    int segments = label == "H" ? 12 : 1;
                    for (int i = 0; i < segments; i++)
                    {
                        float left = i / (float)segments, right = (i + 1f) / segments;
                        canvas.SetLinearBrush(x + w * left, y, x + w * right, y, TrackColor(label, left), TrackColor(label, right));
                        canvas.RectFilled(x + w * left, y, w / segments + .1f, ht, Color32.FromArgb(255, 255, 255, 255));
                        canvas.ClearBrush();
                    }
                    canvas.SetStrokeWidth(1); canvas.SetStrokeColor(Color32.FromArgb(255, 20, 20, 20));
                    canvas.BeginPath(); canvas.Rect(x, y, w, ht); canvas.Stroke();
                })
                .CustomThumb((canvas, context) =>
                {
                    float x = context.Center.X, y = context.Center.Y;
                    canvas.RectFilled(x - 2, y - 8, 4, 16, Color32.FromArgb(255, 0, 0, 0));
                    canvas.RectFilled(x - 1, y - 7, 2, 14, Color32.FromArgb(255, 230, 230, 230));
                }).Show();
            var numeric = Origami.NumericField<float>(_paper, $"{_id}_unity_number_{label}", value, change)
                .Width(52).Height(18).Format(max > 1 && !_hdr ? "F0" : "G5");
            if (!_hdr || !rawHdr) numeric.Min(min).Max(max);
            numeric.Show();
        }
    }

    private Color32 TrackColor(string label, float t)
    {
        float peak = MathF.Max(1, MathF.Max(_value.R, MathF.Max(_value.G, _value.B)));
        var c = new Color(_value.R / peak, _value.G / peak, _value.B / peak, 1);
        ColorToHSV(c, out float h, out float s, out float v);
        c = label switch
        {
            "R" => new(t, c.G, c.B, 1), "G" => new(c.R, t, c.B, 1), "B" => new(c.R, c.G, t, 1),
            "H" => HSVToColor(t * 360, 1, 1), "S" => HSVToColor(h, t, v), "V" => HSVToColor(h, s, t),
            "A" => new(c.R, c.G, c.B, t), _ => c,
        };
        return Color32.FromArgb(Clamp255(c.A), Clamp255(c.R), Clamp255(c.G), Clamp255(c.B));
    }
}
