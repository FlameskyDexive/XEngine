using System;
using System.Drawing;

using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Scribe;

using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI;

/// <summary>Unity-style text toolbar toggle with persistent selected paint.</summary>
internal static class EditorTextToolbarToggle
{
    private const float MinWidth = 80f;
    private const float Height = 22f;
    private const float HorizontalPadding = 28f;
    private static readonly Color HoverBackground = Color.FromArgb(70, 70, 70);
    private static readonly Color ActiveBackground = Color.FromArgb(80, 80, 80);

    internal static float Draw(Paper paper, string id, string label, bool active,
        Action<bool> onChanged, string tooltip, FontFile font, float fontSize)
    {
        ArgumentNullException.ThrowIfNull(paper);
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(label);
        ArgumentNullException.ThrowIfNull(onChanged);
        ArgumentNullException.ThrowIfNull(font);

        float labelWidth = (float)paper.MeasureText(label, fontSize, font).X;
        float width = MathF.Max(MinWidth, MathF.Ceiling(labelWidth + HorizontalPadding));

        paper.Box(id).Width(width).Height(Height)
            .BackgroundColor(active ? ActiveBackground : Color.Transparent)
            .Hovered.BackgroundColor(HoverBackground).End()
            .Text(label, font).TextColor(active ? EditorTheme.Ink500 : EditorTheme.Ink300)
            .FontSize(fontSize).Alignment(XEngine.PaperUI.TextAlignment.MiddleCenter)
            .Tooltip(tooltip)
            .OnClick((active, onChanged), static (state, _) => state.onChanged(!state.active));

        return width;
    }
}
