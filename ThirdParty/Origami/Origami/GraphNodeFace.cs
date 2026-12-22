using XEngine.Quill;
using XEngine.Vector;
using Color = System.Drawing.Color;

namespace XEngine.OrigamiUI;

/// <summary>Optional host-owned node skin. Logical bounds drive layout and input; the painter
/// may extend outside them for shadows. Unskinned graphs keep their existing cards and ports.</summary>
public abstract class GraphNodeFace
{
    public abstract float Height { get; }
    public virtual float TitleHeight => Height;
    public virtual float TitleWidth => 140f;
    public virtual float FontSize => 12f;
    public virtual bool HidePortGlyphs => true;
    public virtual float OverflowLeft => 0;
    public virtual float OverflowRight => 0;
    public virtual float OverflowTop => 0;
    public virtual float OverflowBottom => 0;
    public virtual Color TitleColor => Color.FromArgb(191, 191, 191);
    /// <summary>Optional host progress skin. Default retains the existing three-unit stripe.</summary>
    public virtual void DrawProgress(Canvas canvas, Rect bounds, float progress, Color color, float zoom, float dpiScale)
        => canvas.RectFilled(bounds.Min.X, bounds.Max.Y - 3 * zoom,
            bounds.Size.X * progress, 3 * zoom, Color32.FromArgb(color.A, color.R, color.G, color.B));
    public abstract void Draw(Canvas canvas, Rect logicalBounds, bool selected, float zoom, float dpiScale);
}
