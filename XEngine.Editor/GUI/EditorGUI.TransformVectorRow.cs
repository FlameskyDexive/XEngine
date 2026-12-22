using System;

using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;

namespace XEngine.Editor.GUI;

public static partial class EditorGUI
{
    /// <summary>Draws a three-axis Transform row with Unity 7's narrower vector-control column.</summary>
    public static void TransformVectorRow(Paper paper, string id, string label, Action drawControl)
    {
        if (!UsesCompactInspectorStyle)
        {
            Row(paper, id, label, drawControl);
            return;
        }

        var metrics = Origami.Current.Metrics;
        // Unity's Transform labels use a shorter column than ordinary property fields. The vector
        // control has its own inter-column gap, so reclaim 39 px from the ordinary label column
        // to place the first axis field near x=125 in the 340 px reference.
        float labelWidth = MathF.Max(0f, InspectorLabelWidth(metrics.LabelWidth) - 39f);
        DrawTransformVectorRowLine(paper, id, label, drawControl, metrics, labelWidth);
    }

    private static void DrawTransformVectorRowLine(
        Paper paper, string id, string label, Action drawControl,
        OrigamiMetrics metrics, float labelWidth)
    {
        var font = EditorTheme.DefaultFont;
        float rowHeight = metrics.RowHeight;
        float bottomMargin = metrics.Fields?.RowSpacing ?? metrics.SpacingLarge;
        var labelColor = Origami.Current.Ink.C300;
        float labelSize = metrics.Fields?.FontSize ?? metrics.FontSize;

        using (paper.Row(id).Height(UnitValue.Auto).MinHeight(rowHeight)
            .Padding(metrics.PaddingLarge + CompactInspectorLeftGutterExtra, metrics.PaddingLarge, 0, 0)
            .RowBetween(metrics.Padding)
            .Margin(0, 0, 0, bottomMargin).Enter())
        {
            if (!string.IsNullOrEmpty(label) && font != null)
                paper.Box(UiId.Underscore(id, "l")).Width(labelWidth).Height(rowHeight)
                    .Margin(0, 0, UnitValue.StretchOne, UnitValue.StretchOne).IsNotInteractable()
                    .Text(label, font).TextColor(labelColor).FontSize(labelSize)
                    .Alignment(TextAlignment.MiddleLeft).TextTruncate();

            using (paper.Box(UiId.Underscore(id, "c")).Height(UnitValue.Auto)
                .Margin(0, 0, UnitValue.StretchOne, UnitValue.StretchOne).Enter())
                drawControl();
        }
    }
}
