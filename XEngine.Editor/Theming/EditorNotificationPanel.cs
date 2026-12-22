using System;

using XEngine.Editor.GUI;
using XEngine.OrigamiUI;
using XEngine.Quill;
using XEngine.Vector;

using Color = System.Drawing.Color;

namespace XEngine.Editor.Theming;

/// <summary>Procedural game-view notification panel (IP-A3.4) — replaces the extracted nine-slice
/// bitmap. A rounded toast surface with a hairline border that scales to any rect on both themes:
/// dark translucent charcoal keeps the white overlay text legible with its baked shadow rings.</summary>
internal sealed class EditorNotificationPanel : IStableOrigamiIcon
{
    internal static readonly EditorNotificationPanel Instance = new();

    private EditorNotificationPanel() { }

    public object? PaintDependency => null;

    public void Draw(Canvas canvas, Rect rect, Color color, float strokeWidth = 1.5f)
    {
        float master = color.A / 255f;
        float x = (float)rect.Min.X, y = (float)rect.Min.Y;
        float w = (float)rect.Size.X, h = (float)rect.Size.Y;
        if (master <= 0f || w <= 0f || h <= 0f) return;

        float radius = MathF.Min(8f, MathF.Min(w, h) * 0.25f);
        canvas.RoundedRectFilled(x, y, w, h, radius,
            Color32.FromArgb((byte)Math.Round(219 * master), 26, 26, 28));

        canvas.BeginPath();
        float inset = 0.5f;
        canvas.RoundedRect(x + inset, y + inset, w - 2 * inset, h - 2 * inset, MathF.Max(0f, radius - inset));
        canvas.SetStrokeColor(Color32.FromArgb((byte)Math.Round(28 * master), 255, 255, 255));
        canvas.SetStrokeWidth(1f);
        canvas.Stroke();
    }
}
