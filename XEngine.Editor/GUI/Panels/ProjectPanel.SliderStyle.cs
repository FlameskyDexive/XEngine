using System;
using XEngine.OrigamiUI;
using XEngine.Quill;
using XEngine.Vector;
using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI.Panels;

/// <summary>Unity 7000.0.0a8 DarkSkin StylePainter values, sampled in Project OnGUI.
/// These are the modern StyleCatalog blocks, not the unused legacy @2x backgrounds.</summary>
internal sealed class ProjectThumbnailSliderSkin : IOrigamiSliderSkin
{
    internal static readonly ProjectThumbnailSliderSkin Instance = new();
    public object? PaintDependency => null;
    public uint PaintVersion => 1;

    public Rect GetThumbRect(Rect row, float t, bool vertical)
    {
        float x = row.Min.X, y = row.Min.Y;
        if (vertical) { x += 4; y += MathF.Max(0, row.Size.Y - 10) * (1 - t); }
        else { x += MathF.Max(0, row.Size.X - 10) * t; y += 4; }
        return new Rect(x, y, x + 10, y + 10);
    }

    public void Draw(Canvas canvas, in SliderSkinContext context)
    {
        var row = context.Row;
        var thumb = context.Thumb;
        Color track = context.Interactive ? Color.FromArgb(94, 94, 94) : Color.FromArgb(87, 87, 87);
        if (context.Vertical) canvas.RectFilled(row.Min.X + 8, row.Min.Y, 2, row.Size.Y, track);
        else canvas.RectFilled(row.Min.X, row.Min.Y + 8, row.Size.X, 2, track);
        float cx = thumb.Min.X + 5, cy = thumb.Min.Y + 5;
        if (context.Interactive && (context.Active || context.Focused))
            canvas.CircleFilled(cx, cy, 9, Color.FromArgb(128, 16, 111, 205));
        Color border = context.Interactive ? Color.FromArgb(153, 153, 153) : Color.FromArgb(102, 102, 102);
        Color fill = context.Interactive && (context.Active || context.Hovered || context.Focused)
            ? Color.FromArgb(234, 234, 234) : border;
        canvas.CircleFilled(cx, cy, 5, border);
        canvas.CircleFilled(cx, cy, 4, fill);
    }
}
