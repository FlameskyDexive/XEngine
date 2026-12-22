// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Editor.GUI;
using XEngine.OrigamiUI;
using XEngine.Quill;
using XEngine.Vector;

using Color = System.Drawing.Color;

namespace XEngine.Editor.Theming;

/// <summary>Procedural asset-label chip for the Inspector's label strip (IP-A3.5a) — replaces the
/// sliced label-chip bitmap. A flat charcoal lozenge with a hairline border that stretches to any
/// label width at any DPI; the label text is painted on top by the strip itself. The colours are
/// fixed because the label strip keeps its charcoal surface in both themes (same reasoning as
/// <see cref="EditorNotificationPanel"/>), keeping the light chip text legible.</summary>
internal sealed class EditorAssetLabelChipIcon : IStableOrigamiIcon
{
    internal static readonly EditorAssetLabelChipIcon Instance = new();

    private const byte FillAlpha = 255;
    private const byte BorderAlpha = 112;

    private EditorAssetLabelChipIcon() { }

    public object? PaintDependency => null;

    public void Draw(Canvas canvas, Rect rect, Color color, float strokeWidth = 1.5f)
    {
        float master = color.A / 255f;
        float x = (float)rect.Min.X, y = (float)rect.Min.Y;
        float w = (float)rect.Size.X, h = (float)rect.Size.Y;
        if (master <= 0f || w <= 0f || h <= 0f) return;

        float radius = MathF.Min(3f, h * 0.3f);
        canvas.RoundedRectFilled(x, y, w, h, radius,
            Color32.FromArgb((byte)Math.Round(FillAlpha * master), 72, 72, 72));

        canvas.BeginPath();
        float inset = 0.5f;
        canvas.RoundedRect(x + inset, y + inset, w - 2 * inset, h - 2 * inset, MathF.Max(0f, radius - inset));
        canvas.SetStrokeColor(Color32.FromArgb((byte)Math.Round(BorderAlpha * master), 126, 126, 126));
        canvas.SetStrokeWidth(1f);
        canvas.Stroke();
    }
}
