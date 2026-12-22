using System;
using System.Collections.Generic;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Vector;
using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI.SceneView;

public sealed partial class SceneOverlayHost
{
    private readonly List<SceneOverlay> _leftOrder = new(8);
    private float _leftScroll, _leftDragScroll, _leftContentHeight, _leftAvailableHeight, _leftColumnWidth;
    private static readonly IOrigamiIcon VerticalGrip =
        EditorVectorIcon.TryLoad("Chrome.Grip", EditorTheme.Ink400) ?? EditorIcons.GripLines_I;
    private static readonly IOrigamiIcon Dropdown =
        EditorVectorIcon.TryLoad("Chrome.Caret", EditorTheme.Ink400) ?? EditorIcons.CaretDown_I;

    private void LayoutLeftColumn(float height)
    {
        _leftOrder.Clear(); _leftColumnWidth = 0;
        foreach (var overlay in _overlays)
            if (overlay.VerticalToolbar && overlay.DockZone == OverlayDockZone.LeftColumn && overlay.Visible && overlay.Applicable)
            {
                _leftOrder.Add(overlay);
                _leftColumnWidth = MathF.Max(_leftColumnWidth, overlay.MeasuredSize.X + 4);
            }
        _leftOrder.Sort(CompareDockOrder);
        float before = 0, after = 0;
        foreach (var overlay in _leftOrder)
            if (overlay.DockSection == OverlayDockSection.Before) before += overlay.MeasuredSize.Y + 4;
            else after += overlay.MeasuredSize.Y + 4;
        // Leave the existing bottom overlay bar reachable without covering column controls.
        _leftAvailableHeight = MathF.Max(0, height - TopToolbarHeight - 42);
        _leftContentHeight = _leftOrder.Count == 0 ? 0 : MathF.Max(_leftAvailableHeight, before + after + 4);
        _leftScroll = Math.Clamp(_leftScroll, 0, MathF.Max(0, _leftContentHeight - _leftAvailableHeight));
        float top = 2, bottom = _leftContentHeight - after - 2;
        foreach (var overlay in _leftOrder)
        {
            overlay.DockX = 2;
            overlay.DockY = overlay.DockSection == OverlayDockSection.Before ? top : bottom;
            if (overlay.DockSection == OverlayDockSection.Before) top += overlay.MeasuredSize.Y + 4;
            else bottom += overlay.MeasuredSize.Y + 4;
        }
    }

    private void DrawLeftColumnScrollbar(Paper paper)
    {
        if (_leftColumnWidth <= 0 || _leftContentHeight <= _leftAvailableHeight || _leftAvailableHeight <= 0) return;
        float thumb = MathF.Min(_leftAvailableHeight, MathF.Max(16, _leftAvailableHeight * _leftAvailableHeight / _leftContentHeight));
        float travel = _leftAvailableHeight - thumb, maximum = _leftContentHeight - _leftAvailableHeight;
        if (travel <= 0) return;
        paper.Box("ov_left_scroll_thumb").PositionType(PositionType.SelfDirected)
            .Position(_leftColumnWidth, TopToolbarHeight + _leftScroll / maximum * travel).Size(2, thumb)
            .BackgroundColor(EditorTheme.InkDim).Hovered.BackgroundColor(EditorTheme.Ink400).End()
            .OnDragging(e => _leftScroll = Math.Clamp(_leftScroll + e.Delta.Y / travel * maximum, 0, maximum));
    }

    private void EndLeftColumnDrag(SceneOverlay overlay, Float2 local, float width, float height)
    {
        // LeftColumn is the left half of the overlay canvas, not the narrow LeftToolbar rail.
        if (local.X < 0 || local.X >= width * .5f || local.Y < TopToolbarHeight || local.Y >= height - 42)
        { Reanchor(overlay, width, height); return; }
        float contentY = local.Y - TopToolbarHeight + _leftScroll;
        overlay.DockSection = local.Y - TopToolbarHeight < _leftAvailableHeight * .5f
            ? OverlayDockSection.Before : OverlayDockSection.After;
        foreach (var other in _leftOrder)
            if (contentY >= other.DockY && contentY < other.DockY + other.MeasuredSize.Y)
            { overlay.DockSection = other.DockSection; break; }
        SceneOverlay? previous = null, next = null;
        foreach (var other in _leftOrder)
            if (other != overlay && other.DockSection == overlay.DockSection)
            {
                if (other.DockY + other.MeasuredSize.Y * .5f < contentY) previous = other;
                else { next = other; break; }
            }
        _leftOrder.Clear();
        foreach (var other in _overlays)
            if (other != overlay && other.VerticalToolbar && other.DockZone == OverlayDockZone.LeftColumn) _leftOrder.Add(other);
        _leftOrder.Sort(CompareDockOrder);
        int before = 0, after = 0;
        foreach (var other in _leftOrder)
            other.DockIndex = other.DockSection == OverlayDockSection.Before ? before++ : after++;
        int index = next?.DockIndex ?? (previous != null ? previous.DockIndex + 1 : 0);
        foreach (var other in _leftOrder)
            if (other.DockSection == overlay.DockSection && other.DockIndex >= index) other.DockIndex++;
        overlay.DockIndex = index;
        overlay.DockZone = OverlayDockZone.LeftColumn;
    }

    private void DrawVerticalOverlay(Paper paper, Scribe.FontFile font, SceneOverlay overlay, float width, float height)
    {
        var size = overlay.MeasuredSize;
        float x = overlay.Corner is OverlayCorner.TopLeft or OverlayCorner.BottomLeft ? overlay.Offset.X : width - overlay.Offset.X - size.X;
        float y = overlay.Corner is OverlayCorner.TopLeft or OverlayCorner.TopRight ? overlay.Offset.Y : height - overlay.Offset.Y - size.Y;
        x = Math.Clamp(x, 2, MathF.Max(2, width - size.X - 2));
        y = Math.Clamp(y, 2, MathF.Max(2, height - HandleHeight - 4));
        bool docked = overlay.DockZone == OverlayDockZone.LeftColumn;
        float clipTop = docked ? TopToolbarHeight : 0;
        if (docked) { x = overlay.DockX; y = TopToolbarHeight + overlay.DockY - _leftScroll; }
        // The wrapper, root and header stay in the same ID hierarchy during dock/float drags.
        using (paper.Box($"ov_{overlay.Id}_clip").PositionType(PositionType.SelfDirected).Position(0, clipTop)
            .Size(width, docked ? _leftAvailableHeight : MathF.Max(0, height - clipTop)).Clip().IsNotInteractable()
            .OnPostLayout((_, bounds) => overlay.VisibleBounds = bounds).Enter())
        using (paper.Column($"ov_{overlay.Id}").PositionType(PositionType.SelfDirected).Position(x, y - clipTop)
            .Width(overlay.Width > 0 ? overlay.Width : UnitValue.Auto).MinWidth(43).Height(UnitValue.Auto)
            .BackgroundColor(Color.FromArgb(204, 0, 0, 0)).Rounded(3).Clip()
            .OnPostLayout((handle, rect) =>
            {
                overlay.MeasuredSize = new Float2((float)rect.Size.X, (float)rect.Size.Y);
                overlay.ToolbarElementId = handle.Data.ID;
            }).Enter())
        {
            var header = paper.Row($"ov_{overlay.Id}_hdr").Size(UnitValue.Stretch(), 16)
                .Cursor(_dragging == overlay.Id ? PaperCursor.Grabbing : PaperCursor.Grab)
                .Tooltip(overlay.Title).DragEditSession(() => BeginToolbarDrag(paper, overlay, x, y))
                .OnDragging(e => { if (_toolbarDrag == overlay) overlay.Offset = _toolbarDragPosition + e.TotalDelta; })
                .OnDragEnd(e =>
                {
                    if (_toolbarDrag == overlay) overlay.Offset = _toolbarDragPosition + e.TotalDelta;
                    EndToolbarDrag(overlay, e.PointerPosition, width, height);
                }).OnRightClick(_ => ShowOverlayMenu(paper, overlay));
            bool hovered = paper.HoveredElementId == header._handle.Data.ID;
            using (header.Enter())
                paper.Box($"ov_{overlay.Id}_grip").Size(16, 10).IsNotInteractable()
                    .Margin(UnitValue.StretchOne, UnitValue.StretchOne, 3, 3)
                    .Icon(paper, VerticalGrip, hovered ? Color.FromArgb(170, 170, 170) : Color.FromArgb(88, 88, 88));
            if (!overlay.Collapsed)
            {
                using (paper.Column($"ov_{overlay.Id}_body").Size(UnitValue.Auto, UnitValue.Auto)
                    .Padding(3, 3, 1.5f, 3).ColBetween(1).Enter()) overlay.Body(paper, font);
            }
            else
            {
                using (paper.Column($"ov_{overlay.Id}_collapsed_body").Size(UnitValue.Auto, UnitValue.Auto)
                    .Padding(3, 3, 1.5f, 3).Enter())
                {
                    var trigger = paper.Row($"ov_{overlay.Id}_collapsed").Size(37, 20)
                        .Hovered.BackgroundColor(Color.FromArgb(103, 103, 103)).End()
                        .Tooltip(overlay.Title).OnClick(overlay, static (owner, _) => owner.ToggleCollapsedPopup?.Invoke())
                        .OnRightClick(_ => ShowOverlayMenu(paper, overlay));
                    overlay.ObserveCollapsedTrigger?.Invoke(paper, trigger);
                    using (trigger.Enter())
                    {
                        paper.Box("icon").Size(23, 20).IsNotInteractable()
                            .Icon(paper, overlay.CollapsedIconProvider?.Invoke(paper.DpiScale) ?? overlay.IconDraw, Color.White, size: 16);
                        paper.Box("arrow").Size(14, 20).IsNotInteractable()
                            .Icon(paper, paper.DpiScale > 1 ? Dropdown : Dropdown, Color.White, size: 12);
                    }
                }
            }
        }
    }
}
