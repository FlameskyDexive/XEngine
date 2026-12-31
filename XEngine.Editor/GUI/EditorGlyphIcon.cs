// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.OrigamiUI;
using XEngine.Quill;
using XEngine.Vector;

using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI;

/// <summary>Which Font Awesome weight an <see cref="EditorGlyphIcon"/> renders in.</summary>
public enum GlyphWeight
{
    /// <summary>Default font + fallback chain (regular resolves before solid for shared codepoints).</summary>
    Auto,
    /// <summary>Force the filled (fa-solid) face.</summary>
    Solid,
    /// <summary>Force the outline (fa-regular) face.</summary>
    Outline,
}

/// <summary>
/// New artwork for catalog glyphs with a font fallback for other symbols.
/// </summary>
public sealed class EditorGlyphIcon : IStableOrigamiIcon
{
    public object? PaintDependency => _artwork?.PaintDependency ?? _artwork ?? (object?)ResolveFont();
    private readonly EditorRasterIcon? _artwork;
    private readonly string _glyph;
    private readonly float _scale;
    private readonly GlyphWeight _weight;

    public EditorGlyphIcon(string glyph, float scale = 0.82f, GlyphWeight weight = GlyphWeight.Auto)
    {
        _glyph = glyph ?? string.Empty;
        _scale = MathF.Max(0.05f, scale);
        _weight = weight;
        string? key = weight == GlyphWeight.Outline
            ? (glyph == Theming.EditorIcons.Star ? "Chrome.StarOutline" : null)
            : EditorIconBindings.ForGlyph(_glyph);
        if (key != null) _artwork = EditorRasterIcon.TryLoad(key);
    }

    private XEngine.Scribe.FontFile? ResolveFont() => (_weight switch
        {
            GlyphWeight.Solid => Theming.EditorTheme.FontIconSolid,
            GlyphWeight.Outline => Theming.EditorTheme.FontIconOutline,
            _ => Theming.EditorTheme.FontIconSolid ?? Theming.EditorTheme.DefaultFont,
        }) ?? Theming.EditorTheme.DefaultFont;

    public void Draw(Canvas canvas, Rect rect, Color color, float strokeWidth = 1.5f)
    {
        if (_artwork != null)
        {
            _artwork.Draw(canvas, rect, color, strokeWidth);
            return;
        }
        var font = ResolveFont();
        if (font == null || string.IsNullOrEmpty(_glyph)) return;

        float size = MathF.Min((float)rect.Size.X, (float)rect.Size.Y) * _scale;
        var m = canvas.MeasureText(_glyph, size, font);
        float tx = (float)(rect.Min.X + (rect.Size.X - m.X) / 2.0);
        float ty = (float)(rect.Min.Y + (rect.Size.Y - m.Y) / 2.0);
        canvas.DrawText(_glyph, tx, ty, Color32.FromArgb(color.A, color.R, color.G, color.B), size, font);
    }
}
