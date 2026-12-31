// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Editor.AnimationEditor;
using XEngine.OrigamiUI;
using XEngine.Quill;
using XEngine.Vector;
using XEngine.Vector.Spatial;

using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI;

/// <summary>The glyphs painted by <see cref="AnimationIcons"/>. State pairs (lock, visibility)
/// are separate glyphs so callers select them exactly like the old bitmap On/Off resources did.</summary>
internal enum AnimationGlyph
{
    AddKey,
    AddEvent,
    Create,
    Dropdown,
    Filter,
    Options,
    Record,
    TransportFirst,
    TransportPrevious,
    TransportPlay,
    TransportNext,
    TransportLast,
    LockOpen,
    LockClosed,
    EyeOn,
    EyeOff
}

/// <summary>Animation controls share the editor's tinted artwork. Keep the procedural
/// paths available when a requested image is absent.</summary>
internal sealed class AnimationIcons : IStableOrigamiIcon
{
    public object? PaintDependency => null;
    private readonly AnimationGlyph _glyph;

    private readonly EditorRasterIcon? _artwork;
    internal EditorRasterIcon? Artwork => _artwork;

    private AnimationIcons(AnimationGlyph glyph, string key)
    {
        _glyph = glyph;
        _artwork = EditorRasterIcon.TryLoad(key);
    }

    public static readonly AnimationIcons AddKey = new(AnimationGlyph.AddKey, "Chrome.AddKey");
    public static readonly AnimationIcons AddEvent = new(AnimationGlyph.AddEvent, "Chrome.AddEvent");
    public static readonly AnimationIcons Create = new(AnimationGlyph.Create, "Chrome.Plus");
    public static readonly AnimationIcons Dropdown = new(AnimationGlyph.Dropdown, "Chrome.CaretDown");
    public static readonly AnimationIcons Filter = new(AnimationGlyph.Filter, "Chrome.Filter");
    public static readonly AnimationIcons FilterSelection = new(AnimationGlyph.Filter, "Chrome.FilterSelection");
    public static readonly AnimationIcons Options = new(AnimationGlyph.Options, "Chrome.EllipsisVertical");
    public static readonly AnimationIcons Record = new(AnimationGlyph.Record, "Chrome.Record");
    public static readonly AnimationIcons TransportFirst = new(AnimationGlyph.TransportFirst, "Chrome.TransportFirst");
    public static readonly AnimationIcons TransportPrevious = new(AnimationGlyph.TransportPrevious, "Chrome.TransportPrevious");
    public static readonly AnimationIcons TransportPlay = new(AnimationGlyph.TransportPlay, "Chrome.Play");
    public static readonly AnimationIcons TransportNext = new(AnimationGlyph.TransportNext, "Chrome.TransportNext");
    public static readonly AnimationIcons TransportLast = new(AnimationGlyph.TransportLast, "Chrome.TransportLast");
    public static readonly AnimationIcons LockOpen = new(AnimationGlyph.LockOpen, "Chrome.LockOpen");
    public static readonly AnimationIcons LockClosed = new(AnimationGlyph.LockClosed, "Chrome.LockClosed");
    public static readonly AnimationIcons EyeOn = new(AnimationGlyph.EyeOn, "Chrome.Eye");
    public static readonly AnimationIcons EyeOff = new(AnimationGlyph.EyeOff, "Chrome.EyeSlash");

    /// <summary>Theme ink for the Animation window chrome, which follows the editor theme. The
    /// tint alpha (used for disabled states) is preserved; the RGB comes from the theme.</summary>
    public static Color ChromeInk(int alpha) => Color.FromArgb(alpha,
        AnimationEditorChrome.TextBright.R, AnimationEditorChrome.TextBright.G, AnimationEditorChrome.TextBright.B);

    public void Draw(Canvas canvas, Rect rect, Color color, float strokeWidth = 1.5f)
    {
        float width = (float)rect.Size.X, height = (float)rect.Size.Y;
        if (width <= 0f || height <= 0f) return;
        if (_artwork != null)
        {
            _artwork.Draw(canvas, rect, color);
            return;
        }
        float scale = MathF.Min(width, height) / 16f;
        float originX = (float)(rect.Min.X + (width - 16f * scale) * 0.5);
        float originY = (float)(rect.Min.Y + (height - 16f * scale) * 0.5);
        canvas.SaveState();
        canvas.TransformBy(Transform2D.CreateTranslation(originX, originY));
        canvas.TransformBy(Transform2D.CreateScale(scale, scale));
        AnimationGlyphPaint.Paint(canvas, _glyph, new Color32(color.R, color.G, color.B, color.A), strokeWidth);
        canvas.RestoreState();
    }
}

/// <summary>Filled surface art for the Animator window chrome (breadcrumb backgrounds). The
/// Animator sidebar keeps its fixed dark tokens in both themes, so the surface colours are static
/// like the chrome they sit on.</summary>
internal sealed class AnimationSurfaceIcon : IStableOrigamiIcon
{
    private static readonly Color32 CrumbFill = new(70, 70, 70, 255);
    private static readonly Color32 CrumbEdge = new(32, 32, 32, 255);

    public object? PaintDependency => null;
    private readonly bool _start;

    private AnimationSurfaceIcon(bool start) => _start = start;

    /// <summary>The first breadcrumb: a rounded chip with soft left corners.</summary>
    public static readonly AnimationSurfaceIcon BreadcrumbStart = new(true);
    /// <summary>A nested breadcrumb: the same chip with a darker joint line on its left edge.</summary>
    public static readonly AnimationSurfaceIcon BreadcrumbSegment = new(false);

    public void Draw(Canvas canvas, Rect rect, Color color, float strokeWidth = 1.5f)
    {
        float x = (float)rect.Min.X, y = (float)rect.Min.Y;
        float w = (float)rect.Size.X, h = (float)rect.Size.Y;
        if (w <= 0f || h <= 0f) return;
        float radius = MathF.Min(3f, h * 0.5f);
        canvas.RoundedRectFilled(x, y, w, h, radius, CrumbFill);
        canvas.RoundedRectBorder(x, y, w, h, radius, 1f, CrumbEdge);
        if (!_start) canvas.RectFilled(x, y, 1f, h, CrumbEdge);
    }
}

/// <summary>The glyph geometry. Every shape is drawn fresh for XEngine on the 16×16 authoring grid
/// with a 1.5 unit stroke, round joins and round caps; no outline is derived from another
/// product's artwork.</summary>
internal static class AnimationGlyphPaint
{
    private const float DefaultStroke = 1.5f;
    private const float Tau = MathF.PI * 2f;

    /// <summary>Precomputed gear tick endpoints (8 ticks, x1,y1,x2,y2 each), built once.</summary>
    private static readonly float[] GearTicks = BuildGearTicks();

    internal static void Paint(Canvas canvas, AnimationGlyph glyph, Color32 ink, float stroke)
    {
        canvas.SaveState();
        canvas.SetFillColor(ink);
        canvas.SetStrokeColor(ink);
        canvas.SetStrokeJoint(JointStyle.Round);
        canvas.SetStrokeCap(EndCapStyle.Round);
        canvas.SetStrokeWidth(stroke > 0f ? stroke : DefaultStroke);
        switch (glyph)
        {
            case AnimationGlyph.AddKey: PaintAddKey(canvas); break;
            case AnimationGlyph.AddEvent: PaintAddEvent(canvas); break;
            case AnimationGlyph.Create: PaintCreate(canvas); break;
            case AnimationGlyph.Dropdown: PaintDropdown(canvas, stroke > 0f ? stroke : DefaultStroke); break;
            case AnimationGlyph.Filter: PaintFilter(canvas); break;
            case AnimationGlyph.Options: PaintOptions(canvas, ink); break;
            case AnimationGlyph.Record: PaintRecord(canvas); break;
            case AnimationGlyph.TransportFirst: PaintTransport(canvas, first: true); break;
            case AnimationGlyph.TransportPrevious: PaintTransport(canvas, previous: true); break;
            case AnimationGlyph.TransportPlay: PaintTransport(canvas, play: true); break;
            case AnimationGlyph.TransportNext: PaintTransport(canvas, next: true); break;
            case AnimationGlyph.TransportLast: PaintTransport(canvas, last: true); break;
            case AnimationGlyph.LockOpen: PaintLock(canvas, closed: false); break;
            case AnimationGlyph.LockClosed: PaintLock(canvas, closed: true); break;
            case AnimationGlyph.EyeOn: PaintEye(canvas, off: false); break;
            case AnimationGlyph.EyeOff: PaintEye(canvas, off: true); break;
        }
        canvas.RestoreState();
    }

    // Add keyframe: a small construction plus beside a rounded keyframe diamond.
    private static void PaintAddKey(Canvas canvas)
    {
        Segment(canvas, 4.4f, 2.3f, 4.4f, 6.5f);
        Segment(canvas, 2.3f, 4.4f, 6.5f, 4.4f);
        canvas.BeginPath();
        canvas.MoveTo(10.0f, 6.9f);
        canvas.LineTo(13.1f, 10.0f);
        canvas.LineTo(10.0f, 13.1f);
        canvas.LineTo(6.9f, 10.0f);
        canvas.ClosePath();
        canvas.Stroke();
    }

    // Add event: a marker pennant on a pole plus a construction plus.
    private static void PaintAddEvent(Canvas canvas)
    {
        Segment(canvas, 4.4f, 2.6f, 4.4f, 13.4f);
        canvas.BeginPath();
        canvas.MoveTo(4.4f, 3.2f);
        canvas.LineTo(11.6f, 5.4f);
        canvas.LineTo(4.4f, 7.6f);
        canvas.ClosePath();
        canvas.Stroke();
        Segment(canvas, 11.0f, 9.0f, 11.0f, 13.0f);
        Segment(canvas, 9.0f, 11.0f, 13.0f, 11.0f);
    }

    // Add property: a construction plus above an authored animation curve.
    private static void PaintCreate(Canvas canvas)
    {
        Segment(canvas, 5.0f, 2.7f, 5.0f, 7.7f);
        Segment(canvas, 2.5f, 5.2f, 7.5f, 5.2f);
        canvas.BeginPath();
        canvas.MoveTo(2.6f, 12.7f);
        canvas.BezierCurveTo(5.9f, 13.5f, 8.9f, 7.7f, 13.4f, 9.3f);
        canvas.Stroke();
    }

    private static void PaintDropdown(Canvas canvas, float stroke)
    {
        canvas.SetStrokeWidth(stroke * 1.3f);
        canvas.BeginPath();
        canvas.MoveTo(3.9f, 6.0f);
        canvas.LineTo(8.0f, 10.1f);
        canvas.LineTo(12.1f, 6.0f);
        canvas.Stroke();
    }

    // Filter by selection: a ring around a construction plus.
    private static void PaintFilter(Canvas canvas)
    {
        Ring(canvas, 8f, 8f, 4.5f);
        Segment(canvas, 8f, 5.6f, 8f, 10.4f);
        Segment(canvas, 5.6f, 8f, 10.4f, 8f);
    }

    // Options: an eight-tick control wheel with a hub dot.
    private static void PaintOptions(Canvas canvas, Color32 ink)
    {
        Ring(canvas, 8f, 8f, 3.3f);
        for (int i = 0; i < 8; i++)
        {
            int t = i * 4;
            Segment(canvas, GearTicks[t], GearTicks[t + 1], GearTicks[t + 2], GearTicks[t + 3]);
        }
        canvas.BeginPath();
        canvas.Arc(8f, 8f, 1.5f, 0f, Tau);
        canvas.Fill();
    }

    // Record: a ring around a solid dot.
    private static void PaintRecord(Canvas canvas)
    {
        Ring(canvas, 8f, 8f, 5.3f);
        canvas.BeginPath();
        canvas.Arc(8f, 8f, 2.5f, 0f, Tau);
        canvas.Fill();
    }

    // Transport family: bar + pointing triangles. First/Last add a second triangle.
    private static void PaintTransport(Canvas canvas,
        bool first = false, bool previous = false, bool play = false, bool next = false, bool last = false)
    {
        if (first)
        {
            Segment(canvas, 2.5f, 4.1f, 2.5f, 11.9f);
            Triangle(canvas, 12.8f, 4.5f, 8.6f, 8f, 12.8f, 11.5f);
            Triangle(canvas, 6.8f, 4.5f, 4.3f, 8f, 6.8f, 11.5f);
        }
        else if (previous)
        {
            Segment(canvas, 3.4f, 4.1f, 3.4f, 11.9f);
            Triangle(canvas, 12.4f, 4.5f, 6.6f, 8f, 12.4f, 11.5f);
        }
        else if (play)
        {
            Triangle(canvas, 5.4f, 4.2f, 12.2f, 8f, 5.4f, 11.8f);
        }
        else if (next)
        {
            Triangle(canvas, 4.6f, 4.5f, 10.4f, 8f, 4.6f, 11.5f);
            Segment(canvas, 12.5f, 4.1f, 12.5f, 11.9f);
        }
        else if (last)
        {
            Triangle(canvas, 3.4f, 4.5f, 7.4f, 8f, 3.4f, 11.5f);
            Triangle(canvas, 8.7f, 4.5f, 11.9f, 8f, 8.7f, 11.5f);
            Segment(canvas, 13.5f, 4.1f, 13.5f, 11.9f);
        }
    }

    // Padlock. Open: the shackle's left leg stops above the body. Closed: both legs land and a
    // keyhole dot marks the body.
    private static void PaintLock(Canvas canvas, bool closed)
    {
        canvas.BeginPath();
        canvas.RoundedRect(4.7f, 7.6f, 6.6f, 5.0f, 1.6f);
        canvas.Stroke();
        canvas.BeginPath();
        if (closed) canvas.MoveTo(6.5f, 7.6f);
        else canvas.MoveTo(6.5f, 6.4f);
        canvas.LineTo(6.5f, 5.4f);
        canvas.Arc(8.1f, 5.4f, 1.6f, MathF.PI, Tau);
        canvas.LineTo(9.7f, 7.6f);
        canvas.Stroke();
        if (closed)
        {
            canvas.BeginPath();
            canvas.Arc(8.0f, 10.0f, 1.15f, 0f, Tau);
            canvas.Fill();
        }
    }

    // Visibility: an eye outline; Off adds a slash and drops the iris.
    private static void PaintEye(Canvas canvas, bool off)
    {
        canvas.BeginPath();
        canvas.MoveTo(2.6f, 8f);
        canvas.QuadraticCurveTo(8f, 3.1f, 13.4f, 8f);
        canvas.QuadraticCurveTo(8f, 12.9f, 2.6f, 8f);
        canvas.ClosePath();
        canvas.Stroke();
        if (off) Segment(canvas, 3.3f, 12.7f, 12.7f, 3.3f);
        else
        {
            canvas.BeginPath();
            canvas.Arc(8f, 8f, 2.1f, 0f, Tau);
            canvas.Fill();
        }
    }

    private static void Segment(Canvas canvas, float x1, float y1, float x2, float y2)
    {
        canvas.BeginPath();
        canvas.MoveTo(x1, y1);
        canvas.LineTo(x2, y2);
        canvas.Stroke();
    }

    private static void Ring(Canvas canvas, float cx, float cy, float radius)
    {
        canvas.BeginPath();
        canvas.Arc(cx, cy, radius, 0f, Tau);
        canvas.Stroke();
    }

    private static void Triangle(Canvas canvas, float ax, float ay, float bx, float by, float cx, float cy)
    {
        canvas.BeginPath();
        canvas.MoveTo(ax, ay);
        canvas.LineTo(bx, by);
        canvas.LineTo(cx, cy);
        canvas.ClosePath();
        canvas.Stroke();
    }

    private static float[] BuildGearTicks()
    {
        var ticks = new float[32];
        for (int i = 0; i < 8; i++)
        {
            float angle = Tau * i / 8f;
            float cos = MathF.Cos(angle), sin = MathF.Sin(angle);
            ticks[i * 4] = 8f + cos * 4.7f;
            ticks[i * 4 + 1] = 8f + sin * 4.7f;
            ticks[i * 4 + 2] = 8f + cos * 6.3f;
            ticks[i * 4 + 3] = 8f + sin * 6.3f;
        }
        return ticks;
    }
}
