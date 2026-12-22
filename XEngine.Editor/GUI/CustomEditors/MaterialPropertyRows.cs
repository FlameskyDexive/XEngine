using System;

using XEngine.Editor.GUI;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;

namespace XEngine.Editor.Inspector;

/// <summary>
/// Row geometry shared by the Unity 7 material property fields: a label column and a field column
/// in the Inspector's proportion, inside the Inspector gutters, with Unity's small gap between rows.
/// </summary>
internal static class MaterialPropertyRows
{
    /// <summary>Unity's Inspector label column takes a little under half of the row.</summary>
    internal const float LabelShare = 0.43f;
    internal const float FieldShare = 0.57f;

    /// <summary>Horizontal indent of one nesting level (Unity's <c>EditorGUI.indentLevel</c>).</summary>
    internal const float Indent = 15f;

    /// <summary>Unity's <c>[Header]</c> decorator reserves this height and offsets its text 8px.</summary>
    internal const float HeaderHeight = 24f;

    /// <summary>Width of the value box at the right end of a range slider, and its gap to the track.</summary>
    internal const float SliderValueWidth = 48f;
    internal const float SliderValueGap = 6f;

    internal static float RowHeight => Origami.Current.Metrics.RowHeight;

    private static float RowGap => Origami.Current.Metrics.Fields?.RowSpacing ?? Origami.Current.Metrics.SpacingLarge;

    private static float LeftGutter(float indent)
        => Origami.Current.Metrics.PaddingLarge + EditorGUI.CompactInspectorLeftGutterExtra + indent;

    private static float RightGutter => Origami.Current.Metrics.PaddingLarge + EditorGUI.CompactInspectorRightGutterExtra;

    /// <summary>A label on the left and the caller's control in the field column. An empty label
    /// leaves the label column blank so stacked rows keep the same field edge.</summary>
    internal static void LabelField(Paper paper, string id, string label, Action drawField,
        float indent = 0f, string? tooltip = null, float height = 0f)
    {
        var metrics = Origami.Current.Metrics;
        var font = EditorTheme.DefaultFont;
        if (font == null) return;
        float rowHeight = height > 0f ? height : metrics.RowHeight;
        var row = paper.Row(id).Height(rowHeight).Padding(LeftGutter(indent), RightGutter, 0, 0)
            .RowBetween(metrics.Padding).Margin(0, 0, 0, RowGap).Clip();
        if (!string.IsNullOrEmpty(tooltip)) row.Tooltip(tooltip);
        using (row.Enter())
        {
            paper.Box(id + "_l").Width(UnitValue.Stretch(LabelShare)).Height(rowHeight).IsNotInteractable()
                .Text(label, font).FontSize(metrics.Fields?.FontSize ?? metrics.FontSize)
                .TextColor(Origami.Current.Ink.C300).Alignment(TextAlignment.MiddleLeft).TextTruncate();
            using (paper.Box(id + "_f").Width(UnitValue.Stretch(FieldShare)).Height(UnitValue.Auto)
                .Margin(0, 0, UnitValue.StretchOne, UnitValue.StretchOne).Enter())
                drawField();
        }
    }

    /// <summary>Unity's <c>[Space(n)]</c>: an empty band across the property area.</summary>
    internal static void Space(Paper paper, string id, float height)
        => paper.Box(id).Width(UnitValue.Stretch()).Height(MathF.Max(0f, height)).IsNotInteractable();

    /// <summary>Unity's <c>[Header(text)]</c>: a bold line, offset 8px inside a 24px band.</summary>
    internal static void Header(Paper paper, string id, string text)
    {
        var metrics = Origami.Current.Metrics;
        var font = EditorTheme.FontBold;
        if (font == null) return;
        using (paper.Row(id).Height(HeaderHeight)
            .Padding(LeftGutter(0f), RightGutter, 8f, 0f).Clip().Enter())
        {
            paper.Box(id + "_t").Width(UnitValue.Stretch()).Height(16f).IsNotInteractable()
                .Text(text, font).FontSize(metrics.Fields?.FontSize ?? metrics.FontSize)
                .TextColor(Origami.Current.Ink.C200).Alignment(TextAlignment.MiddleLeft).TextTruncate();
        }
    }
}
