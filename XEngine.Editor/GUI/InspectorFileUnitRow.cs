// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;

namespace XEngine.Editor.GUI;

/// <summary>Inspector-only source-unit presentation; never changes the public row API.</summary>
internal static class InspectorFileUnitRow
{
    [ThreadStatic] private static float s_width;
    internal static float CurrentWidth => s_width;

    internal static WidthScope PushWidth(float width)
    {
        float previous = s_width;
        s_width = width;
        return new WidthScope(previous);
    }

    internal readonly struct WidthScope : IDisposable
    {
        private readonly float _previous;
        internal WidthScope(float previous) => _previous = previous;
        public void Dispose() => s_width = _previous;
    }

    internal static void Draw(Paper paper, string id, string label, bool value,
        Action<bool> setter, string caption, string? tooltip)
    {
        bool narrow = s_width > 0f && s_width <= 330f;
        float rowHeight = Origami.Current.Metrics.RowHeight;
        var font = EditorTheme.DefaultFont;
        void Caption(string captionId, bool rightAligned)
        {
            if (font == null) return;
            paper.Box(captionId).Width(UnitValue.Stretch()).Height(rowHeight).IsNotInteractable()
                .Text(caption, font).TextColor(value ? EditorTheme.Ink300 : EditorTheme.Ink200)
                .FontSize(Origami.Current.Metrics.Fields?.FontSize ?? Origami.Current.Metrics.FontSize)
                .Alignment(rightAligned ? TextAlignment.MiddleRight : TextAlignment.MiddleLeft).TextTruncate();
        }

        var host = paper.Column(UiId.Underscore(id, "tooltip_host"))
            .Width(UnitValue.Stretch()).Height(UnitValue.Auto);
        if (!string.IsNullOrWhiteSpace(tooltip)) host.Tooltip(tooltip);
        using (host.Enter())
        {
            EditorGUI.Row(paper, id, label, () =>
            {
                using (paper.Row(UiId.Underscore(id, "tw")).Width(UnitValue.Stretch()).Height(rowHeight)
                    .RowBetween(4).Margin(0, 0, UnitValue.StretchOne, UnitValue.StretchOne).Enter())
                {
                    Origami.Checkbox(paper, UiId.Underscore(id, "sw"), value, setter).NoLabel().Show();
                    if (!narrow) Caption(UiId.Underscore(id, "unit"), false);
                }
            }, separator: false);
        }
        if (narrow)
            EditorGUI.Row(paper, UiId.Underscore(id, "unitrow"), "",
                () => Caption(UiId.Underscore(id, "unit"), true), separator: false);
    }
}
