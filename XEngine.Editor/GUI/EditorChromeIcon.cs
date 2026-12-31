// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.OrigamiUI;
using XEngine.Quill;
using XEngine.Vector;
using XEngine.Vector.Spatial;

using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI;

/// <summary>The accent family a chrome glyph resolves against the editor theme at draw time, so the
/// same geometry follows Dark/Light and state colours without new art (IP-A3.0 conventions).</summary>
internal enum ChromeHue
{
    /// <summary>Theme ink (mid grey) — line glyphs and neutral controls.</summary>
    Ink,
    /// <summary>Brighter theme ink for hover-weight states.</summary>
    InkStrong,
    /// <summary>The theme's blue accent (focus / selection family).</summary>
    Blue,
    /// <summary>The theme's amber accent (warnings, lights).</summary>
    Amber,
    /// <summary>The theme's red accent (errors).</summary>
    Red,
    /// <summary>The theme's green accent.</summary>
    Green,
    /// <summary>The theme's purple accent (mesh family).</summary>
    Purple,
}

/// <summary>Which palette slot one part of a glyph paints (IP-A3.0 style B — flat duotone).</summary>
internal enum ChromeSlot
{
    /// <summary>The deep tone: the accent mixed toward black.</summary>
    Body,
    /// <summary>The light tone: the accent mixed toward white.</summary>
    Face,
    /// <summary>The accent itself (the mid tone).</summary>
    Accent,
}

/// <summary>One parsed SVG path painted per draw as either a fill or a round-capped stroke. The
/// parse happens once; drawing only re-tints the cached element, exactly like <see cref="EditorSvgIcon"/>.</summary>
internal sealed class ChromeShape
{
    private readonly string _pathData;
    private readonly float _viewWidth;
    private readonly float _viewHeight;
    private readonly bool _stroked;
    private readonly float _strokeWidth;
    private SvgElement? _element;

    private ChromeShape(string pathData, float viewWidth, float viewHeight, bool stroked, float strokeWidth)
    {
        _pathData = pathData ?? string.Empty;
        _viewWidth = viewWidth > 0f ? viewWidth : 1f;
        _viewHeight = viewHeight > 0f ? viewHeight : 1f;
        _stroked = stroked;
        _strokeWidth = strokeWidth;
    }

    /// <summary>A filled path (knockouts are even-odd subpath holes — real transparency).</summary>
    public static ChromeShape Fill(string pathData) => new(pathData, 16f, 16f, stroked: false, 0f);

    /// <summary>A stroked path drawn with round caps and joins.</summary>
    public static ChromeShape Stroke(string pathData, float strokeWidth = 1.5f)
        => new(pathData, 16f, 16f, stroked: true, strokeWidth);

    public void Draw(Canvas canvas, Rect rect, Color color)
    {
        if (string.IsNullOrEmpty(_pathData) || rect.Size.X <= 0f || rect.Size.Y <= 0f || color.A == 0) return;
        var element = GetElement();

        if (_stroked)
        {
            element.fillType = SvgElement.ColorType.none;
            element.strokeType = SvgElement.ColorType.specific;
            element.stroke = color;
            element.strokeWidth = _strokeWidth;
        }
        else
        {
            element.fillType = SvgElement.ColorType.specific;
            element.fill = color;
            element.strokeType = SvgElement.ColorType.none;
        }

        float scale = (float)Math.Min(rect.Size.X / _viewWidth, rect.Size.Y / _viewHeight);
        float ox = (float)(rect.Min.X + (rect.Size.X - _viewWidth * scale) / 2.0);
        float oy = (float)(rect.Min.Y + (rect.Size.Y - _viewHeight * scale) / 2.0);

        canvas.SaveState();
        canvas.SetSolidity(WindingMode.OddEven);
        if (_stroked)
        {
            canvas.SetStrokeCap(EndCapStyle.Round);
            canvas.SetStrokeJoint(JointStyle.Round);
        }
        canvas.TransformBy(Transform2D.CreateTranslation(ox, oy));
        canvas.TransformBy(Transform2D.CreateScale(scale, scale));
        SVGRenderer.DrawToCanvas(canvas, Float2.Zero, element);
        canvas.RestoreState();
    }

    private SvgElement GetElement()
    {
        if (_element == null)
        {
            var path = new SvgPathElement { tag = SvgElement.TagType.path };
            path.Attributes["d"] = _pathData;
            path.Attributes["fill"] = "#ffffff"; // placeholder; the draw colour overrides this per call
            path.Attributes["fill-rule"] = "evenodd";
            path.Parse(SvgPaintContext.Root);
            _element = path;
        }
        return _element;
    }
}

/// <summary>An original XEngine vector glyph for editor chrome, painted in the IP-A3.0 style B
/// (flat duotone for filled glyphs, single-colour lines for small controls). Parts are authored
/// once on a 16-unit grid, parsed once, and tinted from the editor theme on every draw — no
/// per-draw allocation. Ink-hued glyphs are monochrome; hue glyphs paint two tones of one accent.</summary>
internal sealed class EditorChromeIcon : IStableOrigamiIcon
{
    private readonly struct Part
    {
        public readonly ChromeShape Shape;
        public readonly ChromeSlot Slot;
        public Part(ChromeShape shape, ChromeSlot slot) { Shape = shape; Slot = slot; }
    }

    private readonly Part[] _parts;
    private readonly ChromeHue _hue;
    private readonly bool _mono;
    private readonly Func<bool, Color>? _customAccent;

    /// <summary>Test seam: pins the polarity the glyphs resolve against without touching the
    /// global editor theme (which other editor subsystems read every frame). Null in production.</summary>
    internal static bool? ChromeThemeLightOverride { get; set; }

    private EditorChromeIcon(ChromeHue hue, bool mono, Part[] parts)
    {
        _hue = hue;
        _mono = mono;
        _parts = parts;
    }

    private EditorChromeIcon(Func<bool, Color> customAccent, Part[] parts)
    {
        _customAccent = customAccent;
        _mono = true;
        _parts = parts;
    }

    // Bound once as part of the static icon declaration. The baked artwork shares
    // this icon's lifetime, while ink and interaction state remain theme driven.
    private EditorRasterIcon? _artwork;
    internal EditorRasterIcon? Artwork => _artwork;
    internal EditorChromeIcon WithArtwork(string name)
    {
        _artwork = EditorRasterIcon.TryLoad(name);
        return this;
    }

    public object? PaintDependency => _artwork?.PaintDependency;

    /// <summary>Draw the glyph. <paramref name="color"/> contributes only its alpha, so hosts keep
    /// their disabled/fade behaviour; the hue itself follows the editor theme.</summary>
    public void Draw(Canvas canvas, Rect rect, Color color, float strokeWidth = 1.5f)
    {
        float master = color.A / 255f;
        if (_parts.Length == 0 || master <= 0f || rect.Size.X <= 0f || rect.Size.Y <= 0f) return;
        bool light = ChromeThemeLightOverride ?? Theming.EditorTheme.IsLight;
        Color accent = ResolveAccent(light);
        if (accent.A == 0) return;
        if (_artwork != null)
        {
            _artwork.Draw(canvas, rect, Tinted(accent, master));
            return;
        }
        for (int i = 0; i < _parts.Length; i++)
            _parts[i].Shape.Draw(canvas, rect, Tinted(ResolveSlot(_parts[i].Slot, accent, light), master));
    }

    private Color ResolveAccent(bool light)
    {
        if (_customAccent != null) return _customAccent(light);
        // Production reads the live editor theme (so transitions tint the glyphs); the test seam
        // resolves against a pinned polarity theme so tests never mutate global state.
        return ChromeThemeLightOverride is bool pinned ? Token(_hue, pinned) : LiveToken(_hue);
    }

    private static Color LiveToken(ChromeHue hue) => hue switch
    {
        ChromeHue.Ink => Theming.EditorTheme.Ink300,
        ChromeHue.InkStrong => Theming.EditorTheme.Ink500,
        ChromeHue.Blue => Theming.EditorTheme.Blue400,
        ChromeHue.Amber => Theming.EditorTheme.Amber400,
        ChromeHue.Red => Theming.EditorTheme.Red400,
        ChromeHue.Green => Theming.EditorTheme.Green400,
        _ => Theming.EditorTheme.Purple400,
    };

    private static readonly OrigamiTheme PinnedLight = OrigamiTheme.CreateUnity7Light();
    private static readonly OrigamiTheme PinnedDark = OrigamiTheme.CreateUnity7Dark();

    private static Color Token(ChromeHue hue, bool light)
    {
        var t = light ? PinnedLight : PinnedDark;
        return hue switch
        {
            ChromeHue.Ink => t.Ink.C300,
            ChromeHue.InkStrong => t.Ink.C500,
            ChromeHue.Blue => t.Blue.C500,
            ChromeHue.Amber => t.Amber.C500,
            ChromeHue.Red => t.Red.C500,
            ChromeHue.Green => t.Green.C500,
            _ => t.Primary.C500, // Purple follows the theme primary ramp (EditorTheme.Purple400)
        };
    }

    private Color ResolveSlot(ChromeSlot slot, Color accent, bool light)
    {
        if (_mono) return accent;
        return slot switch
        {
            ChromeSlot.Body => Mix(accent, 0, 0.34f),
            ChromeSlot.Face => Mix(accent, 255, 0.42f),
            _ => accent,
        };
    }

    private static Color Mix(Color c, byte other, float amount)
        => Color.FromArgb(255,
            (int)Math.Round(c.R + (other - c.R) * amount),
            (int)Math.Round(c.G + (other - c.G) * amount),
            (int)Math.Round(c.B + (other - c.B) * amount));

    private static Color Tinted(Color c, float master)
        => Color.FromArgb((int)Math.Round(c.A * master), c.R, c.G, c.B);

    /// <summary>Parts of one glyph, all authored on the 16-unit grid.</summary>
    public readonly struct Builder
    {
        private readonly ChromeHue _hue;
        private readonly bool _mono;
        private readonly Func<bool, Color>? _customAccent;

        private Builder(ChromeHue hue, bool mono, Func<bool, Color>? customAccent)
        {
            _hue = hue;
            _mono = mono;
            _customAccent = customAccent;
        }

        public static Builder OfHue(ChromeHue hue, bool mono) => new(hue, mono, null);

        /// <summary>A glyph whose colour comes from the caller (e.g. resolved from a toolbar background).</summary>
        public static Builder OfCustom(Func<bool, Color> accentByLightTheme) => new(default, mono: true, accentByLightTheme);

        public Builder Fill(string pathData, ChromeSlot slot) => Add(new Part(ChromeShape.Fill(pathData), slot));

        public Builder Stroke(string pathData, ChromeSlot slot, float width = 1.5f)
            => Add(new Part(ChromeShape.Stroke(pathData, width), slot));

        private readonly System.Collections.Generic.List<Part> _parts = new();

        private Builder Add(Part part)
        {
            _parts.Add(part);
            return this;
        }

        public EditorChromeIcon ToIcon()
        {
            var parts = _parts.ToArray();
            return _customAccent != null
                ? new EditorChromeIcon(_customAccent, parts)
                : new EditorChromeIcon(_hue, _mono, parts);
        }
    }
}

/// <summary>Convenience factories for the common glyph shapes (filled duotone, ink line, ink fill).</summary>
internal static class ChromeGlyph
{
    /// <summary>A duotone glyph: filled parts in two tones of one accent hue, details knocked out.</summary>
    public static EditorChromeIcon Duotone(ChromeHue hue, params (string PathData, ChromeSlot Slot)[] parts)
    {
        var builder = EditorChromeIcon.Builder.OfHue(hue, mono: false);
        foreach (var (pathData, slot) in parts) builder = builder.Fill(pathData, slot);
        return builder.ToIcon();
    }

    /// <summary>A single-colour line glyph in the theme ink.</summary>
    public static EditorChromeIcon InkLine(params (string PathData, float StrokeWidth)[] strokes)
        => Strokes(EditorChromeIcon.Builder.OfHue(ChromeHue.Ink, mono: true), strokes);

    /// <summary>A single-colour filled glyph in the theme ink.</summary>
    public static EditorChromeIcon InkFill(string pathData)
        => EditorChromeIcon.Builder.OfHue(ChromeHue.Ink, mono: true).Fill(pathData, ChromeSlot.Accent).ToIcon();

    /// <summary>A line glyph in a state hue (focus blue, hover-strong ink, ...).</summary>
    public static EditorChromeIcon Line(ChromeHue hue, params (string PathData, float StrokeWidth)[] strokes)
        => Strokes(EditorChromeIcon.Builder.OfHue(hue, mono: true), strokes);

    /// <summary>A filled glyph in a state hue.</summary>
    public static EditorChromeIcon Fill(ChromeHue hue, string pathData)
        => EditorChromeIcon.Builder.OfHue(hue, mono: true).Fill(pathData, ChromeSlot.Accent).ToIcon();

    /// <summary>A glyph whose colour is resolved by the caller (e.g. from the panel it sits on).</summary>
    public static EditorChromeIcon Custom(Func<bool, Color> accentByLightTheme, params (string PathData, float StrokeWidth)[] strokes)
        => Strokes(EditorChromeIcon.Builder.OfCustom(accentByLightTheme), strokes);

    private static EditorChromeIcon Strokes(EditorChromeIcon.Builder builder, (string PathData, float StrokeWidth)[] strokes)
    {
        foreach (var (pathData, width) in strokes) builder = builder.Stroke(pathData, ChromeSlot.Accent, width);
        return builder.ToIcon();
    }
}
