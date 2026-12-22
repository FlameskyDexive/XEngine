// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;

using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Quill;

using Color = System.Drawing.Color;

namespace XEngine.OrigamiUI;

/// <summary>
/// Host hook for numeric field submits. When set, invoked with the raw submitted text and the
/// field's current value before normal parsing; returning true consumes the submit. The property
/// grid uses this to apply multi-object expressions (L(a,b)/R(a,b)) per target.
/// Must live outside the generic builder so all closed types share one slot.
/// </summary>
public static class NumericSubmit
{
    public static Func<string, double, bool>? Interceptor;

    /// <summary>Drawing scope only. Numeric fields capture this factory before events dispatch.</summary>
    [ThreadStatic] public static Func<ITextInputEditSession>? EditSessionFactory;
    [ThreadStatic] public static Func<IInputEditSession>? DragEditSessionFactory;
}

/// <summary>
/// Per-thread direct-mapped formatted-string cache for <see cref="NumericFieldBuilder{T}"/>.
/// Eliminates per-frame <see cref="IFormattable.ToString(string?, IFormatProvider?)"/> string
/// allocations across steady-state Inspector / SceneView / PropertyGrid rendering.
/// </summary>
public static class NumericFormatCache
{
    private const int SlotCount = 256;
    private const int SlotMask = SlotCount - 1;

    private static class Store<T> where T : struct, INumber<T>
    {
        internal struct Entry
        {
            public bool Valid;
            public bool Negative;
            public T Value;
            public string Format;
            public CultureInfo Culture;
            public string Text;
        }

        [ThreadStatic]
        internal static Entry[]? Slots;
    }

    public static string Format<T>(T value, string format, CultureInfo culture) where T : struct, INumber<T>
    {
        var slots = Store<T>.Slots ??= new Store<T>.Entry[SlotCount];
        bool negative = T.IsNegative(value);
        int slot = HashCode.Combine(
            EqualityComparer<T>.Default.GetHashCode(value),
            negative,
            format,
            RuntimeHelpers.GetHashCode(culture)) & SlotMask;

        ref var entry = ref slots[slot];
        if (entry.Valid
            && entry.Negative == negative
            && EqualityComparer<T>.Default.Equals(entry.Value, value)
            && ReferenceEquals(entry.Culture, culture)
            && (ReferenceEquals(entry.Format, format) || string.Equals(entry.Format, format, StringComparison.Ordinal)))
        {
            return entry.Text;
        }

        string text;
        try { text = value.ToString(format, culture); }
        catch { text = value.ToString() ?? string.Empty; }

        entry.Valid = true;
        entry.Negative = negative;
        entry.Value = value;
        entry.Format = format;
        entry.Culture = culture;
        entry.Text = text;
        return text;
    }

    /// <summary>Clear the calling thread's cache for <typeparamref name="T"/> (used by tests).</summary>
    public static void Clear<T>() where T : struct, INumber<T>
    {
        var slots = Store<T>.Slots;
        if (slots != null) Array.Clear(slots);
    }
}

/// <summary>
/// Generic numeric input field for any <see cref="INumber{T}"/> — float, double, decimal,
/// int, uint, long, short, byte, sbyte, etc. Culture-aware (defaults to
/// <see cref="CultureInfo.CurrentCulture"/>); supports min/max clamping, step quantisation,
/// formatting, validation, and full <see cref="TextFieldBuilder"/> chrome (placeholder,
/// helper text, error state, leading/trailing slots).
/// </summary>
public sealed class NumericFieldBuilder<T> where T : struct, INumber<T>
{
    private static readonly object s_stepPaintSource = new();

    private static readonly bool s_isFloatingPoint
        = typeof(T) == typeof(float)
        || typeof(T) == typeof(double)
        || typeof(T) == typeof(decimal)
        || typeof(T) == typeof(Half);

    private static readonly bool s_isSigned
        = T.IsNegative(T.Zero - T.One); // detect signed by trying -1; unsigned types don't change sign here

    private readonly Paper _paper;
    private readonly string _id;
    private readonly OrigamiTheme _theme;
    private bool _disabled;
    private readonly T _value;
    private readonly Action<T> _setter;

    private OrigamiVariant _variant = OrigamiVariant.Default;
    private UnitValue _width = UnitValue.Stretch();
    private float _height = 24f;
    private bool _readOnly;
    private bool _delayed;
    private bool _ignoreTab;
    private bool _toolbar;
    private bool _mono;
    private bool _toolbarStripEnd;
    private float _toolbarFontSize = 12f;
    private string _placeholder = "";
    private bool _selectAllOnFocus;
    private bool _mixed;

    private T? _min;
    private T? _max;
    private T? _step;
    private CultureInfo _culture = CultureInfo.CurrentCulture;
    private string _format = "G";

    private string? _error;
    private string? _helperText;
    private Func<T, (bool ok, string? message)>? _validator;

    private string? _leadingIconGlyph;
    private string? _trailingIconGlyph;
    private Action? _trailingIconClick;
    private string? _prefixText;
    private Color? _prefixColor;
    private string? _suffixText;
    private bool _stepper;
    private bool _dragLabel;
    private bool _prefixCompact;

    internal NumericFieldBuilder(Paper paper, string id, T value, Action<T> setter, OrigamiTheme theme)
    {
        _paper = paper ?? throw new ArgumentNullException(nameof(paper));
        _id = id ?? throw new ArgumentNullException(nameof(id));
        _setter = setter ?? throw new ArgumentNullException(nameof(setter));
        _theme = theme ?? throw new ArgumentNullException(nameof(theme));
        _value = value;
        _height = _theme.Metrics.RowHeight;
    }

    // ── Variant + sizing (delegated to TextField behind the scenes) ─

    public NumericFieldBuilder<T> Variant(OrigamiVariant variant) { _variant = variant; return this; }
    public NumericFieldBuilder<T> Primary() => Variant(OrigamiVariant.Primary);
    public NumericFieldBuilder<T> Success() => Variant(OrigamiVariant.Success);
    public NumericFieldBuilder<T> Warning() => Variant(OrigamiVariant.Warning);
    public NumericFieldBuilder<T> Danger() => Variant(OrigamiVariant.Danger);
    public NumericFieldBuilder<T> Info() => Variant(OrigamiVariant.Info);
    public NumericFieldBuilder<T> Subtle() => Variant(OrigamiVariant.Subtle);

    public NumericFieldBuilder<T> Width(UnitValue width) { _width = width; return this; }
    public NumericFieldBuilder<T> Height(float height) { _height = MathF.Max(_toolbar ? 1 : _theme.Metrics.Fields?.MinimumHeight ?? 20, height); return this; }
    public NumericFieldBuilder<T> ReadOnly(bool readOnly = true) { _readOnly = readOnly; return this; }
    public NumericFieldBuilder<T> Disabled(bool disabled = true) { _disabled = disabled; return this; }
    /// <summary>Commit typed input on Enter or focus loss; Escape cancels the draft.</summary>
    public NumericFieldBuilder<T> Delayed(bool delayed = true) { _delayed = delayed; return this; }
    /// <summary>Prevent Tab from entering the text value when a containing editor owns Tab navigation.</summary>
    public NumericFieldBuilder<T> IgnoreTab(bool ignore = true) { _ignoreTab = ignore; return this; }
    /// <summary>Opt-in monospace digits (Unity 7 numeric fields use body Inter by default).</summary>
    public NumericFieldBuilder<T> Mono(bool enabled = true) { _mono = enabled; return this; }
    /// <summary>Use compact toolbar text/keyboard chrome without altering ordinary property fields.</summary>
    public NumericFieldBuilder<T> Toolbar(float fontSize = 12f, bool stripEnd = false)
    { _toolbar = true; _toolbarFontSize = fontSize; _toolbarStripEnd = stripEnd; return this; }
    public NumericFieldBuilder<T> Placeholder(string text) { _placeholder = text ?? string.Empty; return this; }
    public NumericFieldBuilder<T> SelectAllOnFocus(bool select = true) { _selectAllOnFocus = select; return this; }
    /// <summary>Show a dash for differing target values without changing the numeric scrub base.</summary>
    public NumericFieldBuilder<T> MixedValue(bool mixed = true) { _mixed = mixed; return this; }

    // ── Numeric range / step / format ───────────────────────────────

    /// <summary>Inclusive minimum. Values from the user are clamped before being passed to the setter.</summary>
    public NumericFieldBuilder<T> Min(T min) { _min = min; return this; }

    /// <summary>Inclusive maximum.</summary>
    public NumericFieldBuilder<T> Max(T max) { _max = max; return this; }

    /// <summary>
    /// Round / quantise the parsed value to the nearest multiple of <paramref name="step"/>.
    /// Useful for editor sliders or when you want clean increments.
    /// </summary>
    public NumericFieldBuilder<T> Step(T step) { _step = step; return this; }

    /// <summary>Override the format string used to render the value (default <c>"G"</c>). Examples: <c>"F2"</c>, <c>"N0"</c>.</summary>
    public NumericFieldBuilder<T> Format(string format) { _format = format ?? "G"; return this; }

    /// <summary>
    /// Override the culture used for parse + format. Defaults to
    /// <see cref="CultureInfo.CurrentCulture"/>; pass <see cref="CultureInfo.InvariantCulture"/>
    /// for code-facing fields (e.g. asset settings) where the decimal separator must be <c>.</c>.
    /// </summary>
    public NumericFieldBuilder<T> Culture(CultureInfo culture) { _culture = culture ?? CultureInfo.CurrentCulture; return this; }

    // ── Validation / helper / slots ─────────────────────────────────

    public NumericFieldBuilder<T> Error(string? message) { _error = message; return this; }
    public NumericFieldBuilder<T> HelperText(string? text) { _helperText = text; return this; }
    public NumericFieldBuilder<T> Validator(Func<T, (bool ok, string? message)> validator) { _validator = validator; return this; }

    public NumericFieldBuilder<T> LeadingIcon(string glyph) { _leadingIconGlyph = glyph; return this; }

    /// <summary>
    /// Show a small colored label badge inside the field, before the text input.
    /// Useful for channel labels like "H", "S", "V" or "R", "G", "B".
    /// </summary>
    public NumericFieldBuilder<T> Prefix(string text, Color color) { _prefixText = text; _prefixColor = color; return this; }
    public NumericFieldBuilder<T> TrailingIcon(string glyph, Action? onClick = null)
    {
        _trailingIconGlyph = glyph;
        _trailingIconClick = onClick;
        return this;
    }

    /// <summary>Muted mono unit suffix inside the field (e.g. "kg", "%").</summary>
    public NumericFieldBuilder<T> Suffix(string text) { _suffixText = text; return this; }

    /// <summary>Show up/down stepper buttons on the right that increment/decrement by the step.</summary>
    public NumericFieldBuilder<T> Stepper(bool enabled = true) { _stepper = enabled; return this; }

    /// <summary>Make the <see cref="Prefix"/> label a horizontal scrub handle (drag to change the value).
    /// <paramref name="compact"/> tightens the label padding (for vector axis tags).</summary>
    public NumericFieldBuilder<T> DraggableLabel(string text, Color color, bool compact = false)
    {
        _prefixText = text; _prefixColor = color; _dragLabel = true; _prefixCompact = compact; return this;
    }

    // ── Terminator ──────────────────────────────────────────────────

    public void Show()
    {
        if (Origami.IsReadOnly || _disabled) _readOnly = true;
        // Format current value to a string for the underlying TextField via the thread-static
        // zero-alloc cache. The text still reflects the live value every frame, so a parse
        // failure gracefully reverts to the last good value on re-render without per-frame GC.
        string text = _mixed ? "" : NumericFormatCache.Format(_value, _format, _culture);

        // Translate validator on T into validator on string for the underlying TextField.
        Func<string, (bool, string?)>? stringValidator = null;
        if (_validator != null)
        {
            var captured = _validator;
            stringValidator = s =>
            {
                if (!TryParse(s, out T parsed)) return (false, "Invalid number");
                return captured(parsed);
            };
        }

        var interceptor = NumericSubmit.Interceptor;
        var tb = new TextFieldBuilder(_paper, _id, text, raw => HandleChange(raw, interceptor), _theme)
            .Variant(_variant)
            .Width(_width)
            .Height(_height)
            .ReadOnly(_readOnly)
            .Disabled(_disabled)
            .Delayed(_delayed)
            .IgnoreTab(_ignoreTab)
            .Placeholder(_mixed ? "—" : _placeholder)
            .SelectAllOnFocus(_selectAllOnFocus)
            .SubmitOnEnter()
            .EditSession(NumericSubmit.EditSessionFactory)
            .CharFilter(NumericCharFilter);
        if (_mono) tb.Mono();

        if (_toolbar) tb.Toolbar(_height, _toolbarFontSize, _toolbarStripEnd);
        if (!string.IsNullOrEmpty(_leadingIconGlyph))
            tb.LeadingIcon(_leadingIconGlyph!);
        if (!string.IsNullOrEmpty(_trailingIconGlyph))
            tb.TrailingIcon(_trailingIconGlyph!, _trailingIconClick);
        if (!string.IsNullOrEmpty(_prefixText))
        {
            tb.Prefix(_prefixText!, _prefixColor ?? _theme.Ink.C400);
            if (_dragLabel && !_readOnly)
            {
                if (_theme.Metrics.EditorNumericScrub) tb.PrefixNumericScrub(Convert.ToDouble(_value, _culture), s_isFloatingPoint, SetScrubValue);
                else tb.PrefixDrag(AddDelta);
            }
            if (_prefixCompact) tb.PrefixPad(5, 2);
        }
        if (!string.IsNullOrEmpty(_suffixText)) tb.Suffix(_suffixText!);
        if (_stepper) tb.TrailingContent(DrawStepper);

        if (_error != null) tb.Error(_error);
        if (_helperText != null) tb.HelperText(_helperText);
        if (stringValidator != null) tb.Validator(stringValidator);

        tb.Show();
    }

    // ── Stepper / scrub ─────────────────────────────────────────────

    private void DrawStepper()
    {
        var ink = _theme.Ink;
        Color bdSoft = _theme.BorderSoft;
        Color hover = _theme.Hover;
        float h = _height;

        _paper.Box($"{_id}_stepdiv").Width(1).Height(h).BackgroundColor(bdSoft).IsNotInteractable();
        using (_paper.Column($"{_id}_step").Width(22).Height(h).Enter())
        {
            StepBtn($"{_id}_stup", true, h * 0.5f, hover, ink.C200);
            StepBtn($"{_id}_stdn", false, h - h * 0.5f, hover, ink.C200);
        }
    }

    private void StepBtn(string bid, bool up, float bh, Color hover, Color icon)
    {
        float r = MathF.Max(0f, _theme.Metrics.Rounding - 1f);
        var b = _paper.Box(bid).Width(22).Height(bh)
            .Rounded(0f, up ? r : 0f, up ? 0f : r, 0f)   // round the outer corner against the field
            .Hovered.BackgroundColor(_readOnly ? Color.Transparent : hover).End();
        if (_readOnly) b.IsNotInteractable();
        else b.OnClick(0, (_, _) => Increment(up ? 1 : -1)).Cursor(PaperCursor.Pointer);
        ulong stepVersion = unchecked((uint)HashCode.Combine(up, icon.ToArgb()));
        b.OnPostLayout((hh, r) => _paper.DrawVersioned(ref hh, "origami.numeric.step", stepVersion, 0,
            s_stepPaintSource, null, (canvas, rr) =>
        {
            float cx = (float)(rr.Min.X + rr.Size.X * 0.5f);
            float cy = (float)(rr.Min.Y + rr.Size.Y * 0.5f);
            canvas.SaveState();
            canvas.SetStrokeColor(icon);
            canvas.SetStrokeWidth(1.3f);
            canvas.SetStrokeCap(EndCapStyle.Round);
            canvas.SetStrokeJoint(JointStyle.Round);
            canvas.BeginPath();
            if (up) { canvas.MoveTo(cx - 3f, cy + 1.5f); canvas.LineTo(cx, cy - 1.6f); canvas.LineTo(cx + 3f, cy + 1.5f); }
            else { canvas.MoveTo(cx - 3f, cy - 1.5f); canvas.LineTo(cx, cy + 1.6f); canvas.LineTo(cx + 3f, cy - 1.5f); }
            canvas.Stroke();
            canvas.RestoreState();
        }));
    }

    private void Increment(int dir)
    {
        T s = _step ?? T.One;
        T nv = _value + s * T.CreateChecked(dir);
        if (_min is T mn && nv < mn) nv = mn;
        if (_max is T mx && nv > mx) nv = mx;
        _setter(nv);
    }

    private void AddDelta(float dx)
    {
        float mult = _paper.IsKeyDown(PaperKey.LeftShift) || _paper.IsKeyDown(PaperKey.RightShift) ? 10f
                   : _paper.IsKeyDown(PaperKey.LeftControl) || _paper.IsKeyDown(PaperKey.RightControl) ? 0.1f : 1f;
        double cur = Convert.ToDouble(_value, _culture);
        double stepv = _step is T s ? Convert.ToDouble(s, _culture) : (s_isFloatingPoint ? 0.1 : 1.0);
        cur += dx * stepv * 0.5 * mult;
        if (!s_isFloatingPoint) cur = Math.Round(cur);
        if (_min is T mn) cur = Math.Max(cur, Convert.ToDouble(mn, _culture));
        if (_max is T mx) cur = Math.Min(cur, Convert.ToDouble(mx, _culture));
        _setter(T.CreateChecked(cur));
    }

    private void SetScrubValue(double value)
    {
        T result = T.CreateSaturating(value);
        if (_min is T mn && result < mn) result = mn;
        if (_max is T mx && result > mx) result = mx;
        _setter(result);
    }

    // ── Internals ───────────────────────────────────────────────────

    private bool NumericCharFilter(char c, string current)
    {
        var nf = _culture.NumberFormat;

        if (char.IsDigit(c)) return true;

        // Math expression characters: operators, parentheses, letters (for pi, e, tau, functions)
        if (c == '*' || c == '/' || c == '^' || c == '(' || c == ')' || c == ',') return true;
        if (c == '%' || c == '=') return true; // modulo operator + compound assignment (+=)
        if (char.IsLetter(c)) return true; // allows pi, e, tau, sin, L(...), R(...)

        // Sign: + and - allowed anywhere (they're also math operators)
        if (c == '-' || c == '+') return true;

        // Decimal separator
        if (s_isFloatingPoint)
        {
            string dec = nf.NumberDecimalSeparator;
            if (dec.Length == 1 && c == dec[0]) return true;
        }

        // Space (ignored by math parser)
        if (c == ' ') return true;

        return false;
    }

    private bool TryParse(string s, out T result)
    {
        if (string.IsNullOrWhiteSpace(s)) { result = default; return false; }

        var styles = s_isFloatingPoint
            ? NumberStyles.Float | NumberStyles.AllowThousands
            : NumberStyles.Integer | NumberStyles.AllowThousands;

        // Try direct parse first (fast path for plain numbers)
        if (T.TryParse(s, styles, _culture, out result))
            return true;

        // If direct parse fails, try evaluating as a math expression. Compound assignments
        // (e.g. "+=2") resolve against the field's current value, so pass it along.
        double current;
        try { current = Convert.ToDouble(_value, _culture); }
        catch { current = 0; }
        if (MathParser.TryEvaluate(s, current, 0, 1, out double evaluated))
        {
            // Convert the double result to T
            string evalStr = evaluated.ToString("G15", System.Globalization.CultureInfo.InvariantCulture);
            return T.TryParse(evalStr, NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out result);
        }

        result = default;
        return false;
    }

    private void HandleChange(string raw, Func<string, double, bool>? interceptor)
    {
        // Host consumers first (e.g. the property grid's per-target L(a,b)/R(a,b) submits).
        if (interceptor != null)
        {
            double cur;
            try { cur = Convert.ToDouble(_value, _culture); }
            catch { cur = 0; }
            if (interceptor(raw, cur)) return;
        }

        if (!TryParse(raw, out T parsed)) return;

        // Apply step quantisation, then clamp.
        if (_step is T step && step != T.Zero)
        {
            // Round to nearest multiple. For floating-point we route through double (or
            // decimal) for proper half-away-from-zero rounding; for integers, the natural
            // (parsed / step) * step truncates and is exactly the snap behaviour we want.
            if (s_isFloatingPoint)
            {
                if (typeof(T) == typeof(decimal))
                {
                    decimal pd = (decimal)(object)parsed;
                    decimal sd = (decimal)(object)step;
                    decimal rounded = Math.Round(pd / sd, MidpointRounding.AwayFromZero) * sd;
                    parsed = (T)(object)rounded;
                }
                else
                {
                    double pd = Convert.ToDouble(parsed, _culture);
                    double sd = Convert.ToDouble(step, _culture);
                    double rounded = Math.Round(pd / sd, MidpointRounding.AwayFromZero) * sd;
                    parsed = T.CreateChecked(rounded);
                }
            }
            else
            {
                parsed = (parsed / step) * step;
            }
        }

        if (_min is T min && parsed < min) parsed = min;
        if (_max is T max && parsed > max) parsed = max;

        _setter(parsed);
    }
}
