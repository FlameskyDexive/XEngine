using System;
using System.Globalization;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Scribe;
using XEngine.Vector;
using Color = System.Drawing.Color;
using TextAlignment = XEngine.PaperUI.TextAlignment;

namespace XEngine.OrigamiUI;

public sealed partial class NodeGraphBuilder
{
    private void DrawSkinnedNode(NodeLayout layout, GraphState state, GraphNodeFace face, bool selected,
        float x, float y, float width, float height, FontFile? font)
    {
        var node = layout.Node;
        float zoom = state.Zoom, dpi = _paper.DpiScale;
        var box = _paper.Box($"{_id}_n_{node.Id}")
            .PositionType(PositionType.SelfDirected).Left(x).Top(y).Size(width, height)
            .Cursor(PaperCursor.Grab).CursorDragging(PaperCursor.Grabbing);
        WireNodeEvents(box, node, state);
        using (box.Enter())
        {
            float left = face.OverflowLeft * zoom, right = face.OverflowRight * zoom;
            float top = face.OverflowTop * zoom, bottom = face.OverflowBottom * zoom;
            // Explicit non-interactive child extends paint/cull bounds without extending hit bounds.
            using (_paper.Box($"{_id}_n_{node.Id}_face").PositionType(PositionType.SelfDirected)
                .Position(-left, -top).Size(width + left + right, height + top + bottom).IsNotInteractable().Enter())
                _paper.Draw((canvas, rect) => face.Draw(canvas,
                    new Rect(rect.Min.X + left, rect.Min.Y + top, rect.Max.X - right, rect.Max.Y - bottom), selected, zoom, dpi));
            if (node.Progress >= 0)
            {
                float progress = Math.Clamp(node.Progress, 0, 1);
                var color = node.Accent ?? Color.White;
                // Parent custom draws execute before children. Progress must be a later
                // sibling of the face child or the face paints over the entire bar.
                using (_paper.Box($"{_id}_n_{node.Id}_progress").PositionType(PositionType.SelfDirected)
                    .Position(0, 0).Size(width, height).IsNotInteractable().Enter())
                    _paper.Draw((canvas, rect) => face.DrawProgress(canvas, rect, progress, color, zoom, dpi));
            }
            if (font != null)
            {
                // Measure in graph space so the truncation boundary is stable across zoom/DPI.
                float titleWidth = MathF.Min(face.TitleWidth, MathF.Max(0, layout.W - 20));
                if (layout.TitleSource != node.Title || layout.TitleFont != font
                    || layout.TitleSize != face.FontSize || layout.TitleWidth != titleWidth)
                {
                    layout.TitleSource = node.Title; layout.TitleFont = font;
                    layout.TitleSize = face.FontSize; layout.TitleWidth = titleWidth;
                    layout.FittedTitle = FitNodeTitle(node.Title, font, face.FontSize, titleWidth);
                    state.Layouts[node.Id] = layout;
                }
                string title = layout.FittedTitle ?? node.Title;
                _paper.Box($"{_id}_n_{node.Id}_t").Width(width).Height(face.TitleHeight * zoom)
                    .Text(title, font).FontSize(face.FontSize * zoom).TextColor(face.TitleColor)
                    .Alignment(TextAlignment.MiddleCenter).IsNotInteractable();
                if (title != node.Title && _paper.IsElementHovered(box._handle.Data.ID))
                    Origami.ShowTooltip(box._handle.Data.ID, node.Title);
            }
        }
    }

    private string FitNodeTitle(string text, FontFile font, float size, float width)
    {
        if (_paper.MeasureText(text, size, font).X <= width) return text;
        const string suffix = "...";
        if (_paper.MeasureText(suffix, size, font).X > width) return string.Empty;
        // Grapheme boundaries keep surrogate pairs and combining sequences intact.
        int[] starts = StringInfo.ParseCombiningCharacters(text);
        int lo = 0, hi = starts.Length;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            int length = mid == starts.Length ? text.Length : starts[mid];
            if (_paper.MeasureText(text[..length] + suffix, size, font).X <= width) lo = mid;
            else hi = mid - 1;
        }
        int end = lo == starts.Length ? text.Length : starts[lo];
        return text[..end] + suffix;
    }
}
