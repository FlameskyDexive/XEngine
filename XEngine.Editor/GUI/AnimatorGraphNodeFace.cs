// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.OrigamiUI;
using XEngine.Quill;
using XEngine.Vector;

using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI;

/// <summary>Procedurally painted Animator graph node skins (original XEngine artwork, flat duotone
/// per the IP-A3.0 style gate). Logical sizes are padding/content-derived adaptations (not measured
/// live GUILayout geometry); typography uses the editor font. The painted region keeps the exact
/// overflow metrics the bitmap skins used, so node layout and hit bounds do not shift.</summary>
internal sealed class AnimatorGraphNodeFace : GraphNodeFace
{
    internal const float StateHeight = 39, SpecialHeight = 29, MachineHeight = 39;
    private const float CornerRadius = 5f;
    private const int TitleInkLevel = 16;
    private static readonly Color32 SelectionRing = new(96, 165, 250, 255);
    private static readonly Color32 SelectionRingSoft = new(96, 165, 250, 90);
    private static readonly Color32 LiveTray = new(0, 0, 0, 64);
    private static readonly Color32 LiveTrayEdge = new(0, 0, 0, 140);
    private static readonly Color32 LiveBar = new(96, 165, 250, 255);
    private static readonly AnimatorGraphNodeFace Grey = new(0), Orange = new(5);
    private static readonly AnimatorGraphNodeFace Aqua = new(2, special: true), Green = new(3, special: true), Red = new(6, special: true);
    private static readonly AnimatorGraphNodeFace HexGrey = new(0, hex: true), HexOrange = new(5, hex: true), HexBlue = new(1, hex: true);

    /// <summary>One flat-duotone skin: a light title stripe, a darker body and a border, all mixed
    /// from the accent hue (style gate B paint map).</summary>
    private readonly struct Skin(Color32 stripe, Color32 body, Color32 border)
    {
        public readonly Color32 Stripe = stripe, Body = body, Border = border;
    }

    private static readonly Skin[] Sheets = BuildSheets();

    private readonly bool _hex, _special;
    internal int ColorIndex { get; }
    internal bool Hex => _hex;
    private AnimatorGraphNodeFace(int color, bool hex = false, bool special = false)
    { ColorIndex = color; _hex = hex; _special = special; }
    public override float Height => _special ? SpecialHeight : StateHeight;
    public override float TitleHeight => _hex ? Height : SpecialHeight;
    /// <summary>State and special titles sit on the light stripe; machine titles sit on the dark body.</summary>
    public override Color TitleColor => _hex ? Color.FromArgb(235, 235, 235) : Color.FromArgb(TitleInkLevel, TitleInkLevel, TitleInkLevel);
    public override float OverflowLeft => _hex ? 6 : 7;
    public override float OverflowRight => OverflowLeft;
    public override float OverflowTop => _hex ? 5 : 6;
    public override float OverflowBottom => _hex ? 7 : 9;
    internal static AnimatorGraphNodeFace State(bool isDefault) => isDefault ? Orange : Grey;
    internal static AnimatorGraphNodeFace Machine(bool isDefault, bool active = false) => active ? HexBlue : isDefault ? HexOrange : HexGrey;
    internal static AnimatorGraphNodeFace Entry => Green;
    internal static AnimatorGraphNodeFace AnyState => Aqua;
    internal static AnimatorGraphNodeFace Exit => Red;

    internal static (Rect fill, Rect frame) ProgressRects(Rect bounds, float fraction, float zoom)
    {
        float y = bounds.Max.Y - 10 * zoom;
        var frame = new Rect(bounds.Min.X + 2 * zoom, y, bounds.Max.X - 2 * zoom, y + 8 * zoom);
        float width = (bounds.Size.X - 6 * zoom) * Math.Clamp(fraction, 0, 1) + 2 * zoom;
        return (new Rect(bounds.Min.X + 3 * zoom, y, bounds.Min.X + 3 * zoom + width, y + 8 * zoom), frame);
    }

    public override void DrawProgress(Canvas canvas, Rect bounds, float progress, Color color, float zoom, float dpiScale)
    {
        if (_hex || _special) return;
        var rects = ProgressRects(bounds, progress, zoom);
        float fx = (float)rects.frame.Min.X, fy = (float)rects.frame.Min.Y;
        float fw = (float)rects.frame.Size.X, fh = (float)rects.frame.Size.Y;
        float trayRadius = MathF.Min(3f * zoom, fh * .5f);
        canvas.RoundedRectFilled(fx, fy, fw, fh, trayRadius, LiveTray);
        canvas.RoundedRectBorder(fx, fy, fw, fh, trayRadius, MathF.Max(1f, zoom), LiveTrayEdge);
        float bx = (float)rects.fill.Min.X, by = (float)rects.fill.Min.Y;
        float bw = (float)rects.fill.Size.X, bh = (float)rects.fill.Size.Y;
        if (bw <= 0f || bh <= 0f) return;
        canvas.RoundedRectFilled(bx, by, bw, bh, MathF.Min(2f * zoom, bh * .5f), LiveBar);
    }

    public override void Draw(Canvas canvas, Rect logicalBounds, bool selected, float zoom, float dpiScale)
    {
        var sheet = Sheets[ColorIndex];
        float left = OverflowLeft * zoom, right = OverflowRight * zoom;
        float top = OverflowTop * zoom, bottom = OverflowBottom * zoom;
        float x = (float)(logicalBounds.Min.X - left), y = (float)(logicalBounds.Min.Y - top);
        float w = (float)(logicalBounds.Size.X + left + right), h = (float)(logicalBounds.Size.Y + top + bottom);
        if (w <= 0f || h <= 0f) return;
        float radius = MathF.Min(CornerRadius * zoom, h * .5f);
        float border = MathF.Max(1f, zoom);

        if (_hex)
        {
            // State machine chip: dark hexagonal body with a light inner ring as the duotone detail.
            canvas.RoundedRectFilled(x, y, w, h, radius, sheet.Body);
            PaintHexRing(canvas, x, y, w, h, 3f * zoom, sheet.Stripe);
            canvas.RoundedRectBorder(x, y, w, h, radius, border, selected ? SelectionRing : sheet.Border);
        }
        else
        {
            canvas.RoundedRectFilled(x, y, w, h, radius, sheet.Body);
            // Title stripe: from the painted top down through the title band, square bottom corners.
            float stripeHeight = MathF.Min(top + TitleHeight * zoom, h);
            canvas.RoundedRectFilled(x, y, w, stripeHeight, radius, radius, 0f, 0f, sheet.Stripe);
            canvas.RoundedRectBorder(x, y, w, h, radius, border, selected ? SelectionRing : sheet.Border);
        }
        if (selected)
        {
            // The old selected skin glowed outside the body; the flat equivalent is a soft ring.
            float ringPad = 1.6f * zoom;
            canvas.RoundedRectBorder(x - ringPad, y - ringPad, w + ringPad * 2f, h + ringPad * 2f,
                radius + ringPad, MathF.Max(1f, zoom * .8f), SelectionRingSoft);
        }
    }

    /// <summary>A hexagon outline inset by <paramref name="inset"/> — six segments with round
    /// joins, unrolled so the paint path allocates nothing.</summary>
    private static void PaintHexRing(Canvas canvas, float x, float y, float w, float h, float inset, Color32 color)
    {
        float top = y + inset, bottom = y + h - inset;
        float leftEdge = x + inset, rightEdge = x + w - inset;
        float shoulder = (bottom - top) * 0.25f;
        if (bottom - top <= 0f || rightEdge - leftEdge <= 0f) return;
        canvas.SaveState();
        canvas.SetStrokeColor(color);
        canvas.SetStrokeJoint(JointStyle.Round);
        canvas.SetStrokeCap(EndCapStyle.Round);
        canvas.BeginPath();
        canvas.MoveTo((x + w) * .5f, top);
        canvas.LineTo(rightEdge, top + shoulder);
        canvas.LineTo(rightEdge, bottom - shoulder);
        canvas.LineTo((x + w) * .5f, bottom);
        canvas.LineTo(leftEdge, bottom - shoulder);
        canvas.LineTo(leftEdge, top + shoulder);
        canvas.ClosePath();
        canvas.Stroke();
        canvas.RestoreState();
    }

    /// <summary>The accent hues, one slot per legacy colour index: grey, blue, cyan, green,
    /// orange, red — the families the IP-A3.0 sample sheet already uses.</summary>
    private static Skin[] BuildSheets()
    {
        var sheets = new Skin[7];
        sheets[0] = BuildSheet(0x94, 0x8F, 0xAB);
        sheets[1] = BuildSheet(0x60, 0xA5, 0xFA);
        sheets[2] = BuildSheet(0x34, 0xD3, 0xEE);
        sheets[3] = BuildSheet(0x4A, 0xDE, 0x80);
        sheets[5] = BuildSheet(0xFB, 0x92, 0x3C);
        sheets[6] = BuildSheet(0xFB, 0x71, 0x85);
        return sheets;
    }

    private static Skin BuildSheet(byte r, byte g, byte b)
    {
        // Style gate B: stripe mixes the accent toward white, body and border toward black.
        return new Skin(Mix(r, g, b, 255, 255, 255, 0.10f), Mix(r, g, b, 0, 0, 0, 0.55f), Mix(r, g, b, 0, 0, 0, 0.30f));
    }

    private static Color32 Mix(byte r, byte g, byte b, byte or, byte og, byte ob, float amount)
    {
        byte Mix(byte from, byte to) => (byte)Math.Clamp((int)MathF.Round(from + (to - from) * amount), 0, 255);
        return new Color32(Mix(r, or), Mix(g, og), Mix(b, ob), (byte)255);
    }
}
