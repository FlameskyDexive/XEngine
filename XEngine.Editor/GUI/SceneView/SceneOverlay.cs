using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;

using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Rosetta;
using XEngine.Vector;

using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI.SceneView;

/// <summary>Which viewport corner an overlay's stored offset is measured from.</summary>
public enum OverlayCorner
{
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight,
}

public enum OverlayDockZone { Floating, TopToolbar, LeftColumn }
public enum OverlayDockSection { Before, After }

/// <summary>
/// A small floating panel inside the Scene view viewport: the transform tools column, grid and snap
/// settings, the camera preview, and so on. Overlays are dragged by their handle, collapse to just
/// the handle, and remember which corner they were parked in across sessions.
/// </summary>
public sealed class SceneOverlay
{
    public SceneOverlay(string id, string title, string icon, Action<Paper, Scribe.FontFile> body)
    {
        Id = id;
        Title = title;
        Icon = icon;
        Body = body;
    }

    public string Id { get; }
    public string Title { get; set; }
    public string Icon { get; set; }
    public IOrigamiIcon? IconDraw { get; set; }
    public Action<Paper, Scribe.FontFile> Body { get; }

    public OverlayCorner Corner = OverlayCorner.TopLeft;

    /// <summary>Distance from <see cref="Corner"/> to the overlay's nearest two edges, in logical px.</summary>
    public Float2 Offset = new(12, 12);

    public bool Visible = true;
    public bool Collapsed;

    /// <summary>Fixed width, or 0 to size to the body content.</summary>
    public float Width;

    /// <summary>Hide the title text and shrink the handle — for narrow overlays like the tool column.</summary>
    public bool CompactHandle;

    /// <summary>A compact horizontal floating toolbar, with its own drag grip and fold action.</summary>
    public bool HorizontalToolbar;
    /// <summary>Compact vertical button strip; custom editor content may size intrinsically.</summary>
    public bool VerticalToolbar;
    /// <summary>Optional collapsed toolbar button. Opening its popup preserves Collapsed.</summary>
    internal Func<float, IOrigamiIcon>? CollapsedIconProvider;
    internal Action<Paper, ElementBuilder>? ObserveCollapsedTrigger;
    internal Action? ToggleCollapsedPopup;
    public OverlayDockZone DockZone;
    public OverlayDockSection DockSection;
    public int DockIndex;

    /// <summary>Extra menu entries appended to this overlay's right-click menu.</summary>
    public Action<ContextBuilder>? ContextMenu;

    /// <summary>When set and returning false, the overlay is skipped entirely (not just hidden).</summary>
    public Func<bool>? IsAvailable;

    /// <summary>Whether the user can toggle this overlay from the overlay bar.</summary>
    public bool ShowInOverlayBar = true;

    // Measured last frame so the anchored corners can be resolved without a layout pass.
    internal Float2 MeasuredSize = new(120, 40);
    internal float DockX;
    internal float DockY;
    internal Rect VisibleBounds;
    internal int ToolbarElementId;

    internal bool Applicable => IsAvailable?.Invoke() ?? true;
}

/// <summary>
/// Draws and manages a Scene view's <see cref="SceneOverlay"/> set: positioning against the viewport
/// corners, dragging (with re-anchoring to whichever corner the overlay ends up nearest), the bottom
/// overlay bar of toggle buttons, and layout persistence.
/// </summary>
public sealed partial class SceneOverlayHost
{
    private const float HandleHeight = 16f;
    private const float ToolbarRowHeight = 26f;
    private const float EdgeMargin = 8f;
    // Unity 7 Beta OverlayCommon toggle states (DefaultCommonDark / DefaultCommonLight aligned).
    private static Color OverlayToggleNormal => EditorTheme.SceneViewChrome.ButtonNormal;
    private static Color OverlayToggleHover => EditorTheme.SceneViewChrome.ButtonHover;
    private static Color OverlayToggleChecked => EditorTheme.SceneViewChrome.ButtonChecked;
    private static Color OverlayToggleCheckedHover => EditorTheme.SceneViewChrome.ButtonCheckedHover;

    private readonly List<SceneOverlay> _overlays = new();
    private string? _dragging;
    private readonly List<SceneOverlay> _toolbarOrder = new(8);
    private Float2 _toolbarOrigin;
    private float _toolbarScroll;
    private float _toolbarContentWidth;
    private SceneOverlay? _toolbarDrag;
    private Paper? _toolbarDragPaper;
    private Float2 _toolbarDragPosition;
    private float _toolbarDragScroll;
    private (OverlayDockZone zone, OverlayDockSection section, int index, OverlayCorner corner, Float2 offset) _toolbarDragStart;

    public float TopToolbarHeight
    {
        get
        {
            int rowCount = 0;
            foreach (var overlay in _overlays)
                if (overlay.HorizontalToolbar && overlay.DockZone == OverlayDockZone.TopToolbar && overlay.Visible && overlay.Applicable)
                    rowCount = Math.Max(rowCount, TopToolbarLane(overlay) + 1);
            if (_toolbarDrag?.HorizontalToolbar == true)
                rowCount = Math.Max(rowCount, TopToolbarLane(_toolbarDrag) + 1);
            return rowCount * ToolbarRowHeight;
        }
    }

    public IReadOnlyList<SceneOverlay> Overlays => _overlays;

    public SceneOverlay Add(SceneOverlay overlay)
    {
        _overlays.Add(overlay);
        return overlay;
    }

    public SceneOverlay? Find(string id)
    {
        foreach (var overlay in _overlays)
            if (overlay.Id == id) return overlay;
        return null;
    }

    /// <summary>Draw every applicable overlay plus the overlay bar. Call inside the viewport element.</summary>
    public void Draw(Paper paper, Scribe.FontFile font, float viewWidth, float viewHeight)
    {
        if (_toolbarDrag != null && (!ReferenceEquals(_toolbarDragPaper, paper) || paper.IsKeyPressed(PaperKey.Escape) || !_toolbarDrag.Visible || !_toolbarDrag.Applicable))
            CancelToolbarDrag();
        foreach (var overlay in _overlays)
        {
            if (!overlay.Visible || !overlay.Applicable || (overlay.HorizontalToolbar || overlay.VerticalToolbar)) continue;
            DrawOverlay(paper, font, overlay, viewWidth, viewHeight);
        }

        // Both toolbar layouts use this same parent. Reparenting during a drag changes Paper IDs
        // and would lose pointer capture when a group leaves the dock.
        using (paper.Box("ov_toolbar_canvas").PositionType(PositionType.SelfDirected).Position(0, 0)
            .Size(viewWidth, viewHeight).Clip().IsNotInteractable()
            .OnPostLayout((_, rect) => _toolbarOrigin = new Float2((float)rect.Min.X, (float)rect.Min.Y))
            .OnScroll(e =>
            {
                float y = e.PointerPosition.Y - _toolbarOrigin.Y;
                if (TopToolbarHeight > 0 && y >= 0 && y < TopToolbarHeight && _toolbarContentWidth > viewWidth)
                {
                    _toolbarScroll = Math.Clamp(_toolbarScroll - e.Delta * 40f, 0, _toolbarContentWidth - viewWidth);
                    e.StopPropagation();
                }
                else if (_leftColumnWidth > 0 && e.PointerPosition.X - _toolbarOrigin.X <= _leftColumnWidth + 4
                    && y >= TopToolbarHeight && _leftContentHeight > _leftAvailableHeight)
                {
                    _leftScroll = Math.Clamp(_leftScroll - e.Delta * 40f, 0, _leftContentHeight - _leftAvailableHeight);
                    e.StopPropagation();
                }
            }).Enter())
        {
            LayoutTopToolbar(viewWidth);
            LayoutLeftColumn(viewHeight);
            if (TopToolbarHeight > 0)
                paper.Box("ov_top_toolbar").PositionType(PositionType.SelfDirected).Position(0, 0).Size(viewWidth, TopToolbarHeight)
                    .BackgroundColor(EditorTheme.SceneViewChrome.ToolbarBackground);
            // Floating groups paint/hit above the dock without changing their parent or ID.
            for (int pass = 0; pass < 2; pass++)
                foreach (var overlay in _overlays)
                    if (overlay.Visible && overlay.Applicable && overlay.HorizontalToolbar &&
                        (overlay.DockZone == OverlayDockZone.TopToolbar ? 0 : 1) == pass)
                        DrawToolbarOverlay(paper, font, overlay, viewWidth, viewHeight);
            for (int pass = 0; pass < 2; pass++)
                foreach (var overlay in _overlays)
                    if (overlay.Visible && overlay.Applicable && overlay.VerticalToolbar &&
                        (overlay.DockZone == OverlayDockZone.LeftColumn ? 0 : 1) == pass)
                        DrawVerticalOverlay(paper, font, overlay, viewWidth, viewHeight);
            DrawToolbarScrollbar(paper, viewWidth);
            DrawLeftColumnScrollbar(paper);
        }

        DrawOverlayBar(paper, font, viewWidth, viewHeight);
    }

    private void LayoutTopToolbar(float width)
    {
        _toolbarOrder.Clear();
        foreach (var overlay in _overlays)
            if (overlay.Visible && overlay.Applicable && overlay.HorizontalToolbar && overlay.DockZone == OverlayDockZone.TopToolbar)
                _toolbarOrder.Add(overlay);
        _toolbarOrder.Sort(CompareDockOrder);
        float topBefore = 0, topAfter = 0, bottomBefore = 0, bottomAfter = 0;
        foreach (var overlay in _toolbarOrder)
        {
            bool top = TopToolbarLane(overlay) == 0;
            if (top)
            {
                if (overlay.DockSection == OverlayDockSection.Before) topBefore += overlay.MeasuredSize.X + 3;
                else topAfter += overlay.MeasuredSize.X + 3;
            }
            else
            {
                if (overlay.DockSection == OverlayDockSection.Before) bottomBefore += overlay.MeasuredSize.X + 3;
                else bottomAfter += overlay.MeasuredSize.X + 3;
            }
        }
        float topWidth = topBefore + topAfter + 6;
        float bottomWidth = bottomBefore + bottomAfter + 6;
        _toolbarContentWidth = MathF.Max(width, MathF.Max(topWidth, bottomWidth));
        _toolbarScroll = Math.Clamp(_toolbarScroll, 0, MathF.Max(0, _toolbarContentWidth - width));
        float topLeft = 3, bottomLeft = 3;
        float topRight = _toolbarContentWidth - topAfter;
        float bottomRight = _toolbarContentWidth - bottomAfter;
        foreach (var overlay in _toolbarOrder)
        {
            bool top = TopToolbarLane(overlay) == 0;
            if (overlay.DockSection == OverlayDockSection.Before)
            {
                overlay.DockX = top ? topLeft : bottomLeft;
                if (top) topLeft += overlay.MeasuredSize.X + 3;
                else bottomLeft += overlay.MeasuredSize.X + 3;
            }
            else
            {
                if (top)
                {
                    overlay.DockX = topRight;
                    topRight += overlay.MeasuredSize.X + 3;
                }
                else
                {
                    overlay.DockX = bottomRight;
                    bottomRight += overlay.MeasuredSize.X + 3;
                }
            }
        }
    }

    private static int CompareDockOrder(SceneOverlay a, SceneOverlay b)
    {
        int lane = TopToolbarLane(a) - TopToolbarLane(b);
        if (lane != 0) return lane;
        int section = (int)a.DockSection - (int)b.DockSection;
        if (section != 0) return section;
        int index = a.DockIndex.CompareTo(b.DockIndex);
        return index != 0 ? index : string.CompareOrdinal(a.Id, b.Id);
    }

    // Unity's TopToolbar zone has separate top and bottom lanes. These IDs are the editor's
    // built-in Scene overlays; custom toolbar groups retain the original top-lane behavior.
    private static int TopToolbarLane(SceneOverlay overlay)
        => overlay.HorizontalToolbar && (overlay.Id is "view-options" or "draw-modes") ? 1 : 0;

    private void DrawToolbarScrollbar(Paper paper, float width)
    {
        if (TopToolbarHeight == 0 || _toolbarContentWidth <= width || width <= 0) return;
        float thumbWidth = MathF.Min(width, MathF.Max(16, width * width / _toolbarContentWidth));
        float travel = width - thumbWidth, maximum = _toolbarContentWidth - width;
        if (travel <= 0) return;
        paper.Box("ov_top_scroll_thumb").PositionType(PositionType.SelfDirected)
            .Position(_toolbarScroll / maximum * travel, TopToolbarHeight - 2).Size(thumbWidth, 2)
            .BackgroundColor(EditorTheme.InkDim).Hovered.BackgroundColor(EditorTheme.Ink400).End()
            .OnDragging(e => _toolbarScroll = Math.Clamp(_toolbarScroll + e.Delta.X / travel * maximum, 0, maximum));
    }

    private IInputEditSession BeginToolbarDrag(Paper paper, SceneOverlay overlay, float x, float y)
    {
        _toolbarDragStart = (overlay.DockZone, overlay.DockSection, overlay.DockIndex, overlay.Corner, overlay.Offset);
        _toolbarDrag = overlay;
        _toolbarDragPaper = paper;
        _toolbarDragPosition = new Float2(x, y);
        _toolbarDragScroll = _toolbarScroll;
        _leftDragScroll = _leftScroll;
        overlay.DockZone = OverlayDockZone.Floating;
        overlay.Corner = OverlayCorner.TopLeft;
        overlay.Offset = new Float2(x, y);
        _dragging = overlay.Id;
        return new ToolbarDragSession(this);
    }

    private void CancelToolbarDrag()
    {
        var paper = _toolbarDragPaper;
        _toolbarDragPaper = null;
        paper?.CancelDragEdit();
        RestoreToolbarDragStart();
    }

    private void RestoreToolbarDragStart()
    {
        if (_toolbarDrag == null) return;
        var overlay = _toolbarDrag;
        overlay.DockZone = _toolbarDragStart.zone;
        overlay.DockSection = _toolbarDragStart.section;
        overlay.DockIndex = _toolbarDragStart.index;
        overlay.Corner = _toolbarDragStart.corner;
        overlay.Offset = _toolbarDragStart.offset;
        _toolbarScroll = _toolbarDragScroll;
        _leftScroll = _leftDragScroll;
        _toolbarDrag = null;
        _toolbarDragPaper = null;
        _dragging = null;
    }

    private sealed class ToolbarDragSession(SceneOverlayHost host) : IInputEditSession
    {
        public void Apply(Action mutation) => mutation();
        public void Complete(bool cancel)
        {
            // A disappearing owner completes without OnDragEnd: restore rather than leaving
            // a stale floating group/capture. Normal release already finalized its placement.
            if (host._toolbarDrag != null) host.RestoreToolbarDragStart();
        }
    }

    internal void CancelInput() => CancelToolbarDrag();

    private void EndToolbarDrag(SceneOverlay overlay, Float2 pointer, float width, float height)
    {
        if (_toolbarDrag != overlay) return;
        Float2 local = pointer - _toolbarOrigin;
        if (overlay.VerticalToolbar)
        {
            EndLeftColumnDrag(overlay, local, width, height);
        }
        else if (local.X >= 0 && local.X < width && local.Y >= 0 && local.Y < TopToolbarHeight)
        {
            int lane = TopToolbarLane(overlay);
            overlay.DockSection = local.X < width * .5f ? OverlayDockSection.Before : OverlayDockSection.After;
            float dropX = local.X + _toolbarScroll;
            // Detaching an After group shifts remaining After groups right by its width while dragging,
            // so dropping in the vacated slot immediately to the left of an After neighbor still targets After.
            float afterLead = _toolbarDragStart.zone == OverlayDockZone.TopToolbar
                && _toolbarDragStart.section == OverlayDockSection.After
                ? overlay.MeasuredSize.X + 3f : 0f;
            foreach (var other in _toolbarOrder)
                if (other != overlay && TopToolbarLane(other) == lane)
                {
                    float left = other.DockSection == OverlayDockSection.After ? other.DockX - afterLead : other.DockX;
                    if (dropX >= left && dropX < other.DockX + other.MeasuredSize.X)
                    {
                        overlay.DockSection = other.DockSection;
                        break;
                    }
                }
            SceneOverlay? previous = null, next = null;
            foreach (var other in _toolbarOrder)
                if (other != overlay && TopToolbarLane(other) == lane && other.DockSection == overlay.DockSection)
                {
                    if (other.DockX + other.MeasuredSize.X * .5f < local.X + _toolbarScroll) previous = other;
                    else { next = other; break; }
                }
            // Removing the dragged group can leave sparse saved indices. Normalize those
            // ranks before inserting at a visible slot, otherwise a move to the end can tie
            // with the previous last group and sort back in front of it.
            _toolbarOrder.Clear();
            foreach (var other in _overlays)
                if (other != overlay && other.HorizontalToolbar && other.DockZone == OverlayDockZone.TopToolbar &&
                    TopToolbarLane(other) == lane)
                    _toolbarOrder.Add(other);
            _toolbarOrder.Sort(CompareDockOrder);
            int before = 0, after = 0;
            foreach (var other in _toolbarOrder)
                other.DockIndex = other.DockSection == OverlayDockSection.Before ? before++ : after++;
            // Map visible neighbors to the complete saved order, including hidden groups.
            int index = next?.DockIndex ?? (previous != null ? previous.DockIndex + 1 : 0);
            foreach (var other in _overlays)
                if (other != overlay && other.HorizontalToolbar && other.DockZone == OverlayDockZone.TopToolbar &&
                    TopToolbarLane(other) == lane && other.DockSection == overlay.DockSection && other.DockIndex >= index) other.DockIndex++;
            overlay.DockIndex = index;
            overlay.DockZone = OverlayDockZone.TopToolbar;
        }
        else Reanchor(overlay, width, height);
        _toolbarDrag = null;
        _toolbarDragPaper = null;
        _dragging = null;
    }

    private void DrawOverlay(Paper paper, Scribe.FontFile font, SceneOverlay overlay,
        float viewWidth, float viewHeight)
    {
        if (overlay.HorizontalToolbar)
        {
            DrawToolbarOverlay(paper, font, overlay, viewWidth, viewHeight);
            return;
        }

        Float2 size = overlay.MeasuredSize;
        float x = overlay.Corner is OverlayCorner.TopLeft or OverlayCorner.BottomLeft
            ? overlay.Offset.X
            : viewWidth - overlay.Offset.X - size.X;
        float y = overlay.Corner is OverlayCorner.TopLeft or OverlayCorner.TopRight
            ? overlay.Offset.Y
            : viewHeight - overlay.Offset.Y - size.Y;

        // Keep at least a sliver of the handle reachable no matter how the panel was resized.
        x = Math.Clamp(x, EdgeMargin - size.X + 30f, MathF.Max(EdgeMargin, viewWidth - 30f));
        y = Math.Clamp(y, EdgeMargin, MathF.Max(EdgeMargin, viewHeight - HandleHeight - 4f));

        using (paper.Column($"ov_{overlay.Id}")
            .PositionType(PositionType.SelfDirected)
            .Position(x, y)
            .Width(overlay.Width > 0 ? overlay.Width : UnitValue.Auto)
            .MinWidth(overlay.VerticalToolbar ? 43 : 0)
            .Height(UnitValue.Auto)
            .Rounded(overlay.VerticalToolbar ? 3 : 8).Clip()
            .BackgroundColor(overlay.VerticalToolbar ? Color.FromArgb(204, 0, 0, 0) : EditorTheme.Glass)
            .BorderColor(_dragging == overlay.Id ? EditorTheme.Accent : EditorTheme.BorderSoft)
            .BorderWidth(overlay.VerticalToolbar ? 0 : 1)
            .OnPostLayout((_, rect) =>
                overlay.MeasuredSize = new Float2((float)rect.Size.X, (float)rect.Size.Y))
            .Enter())
        {
            DrawHandle(paper, font, overlay, viewWidth, viewHeight);

            if (!overlay.Collapsed)
            {
                var body = paper.Column($"ov_{overlay.Id}_body").Height(UnitValue.Auto)
                    .Padding(overlay.VerticalToolbar ? 3 : 5, overlay.VerticalToolbar ? 3 : 5,
                        overlay.VerticalToolbar ? 1.5f : 4, overlay.VerticalToolbar ? 3f : 5)
                    .ColBetween(overlay.VerticalToolbar ? 1 : 3);
                if (overlay.VerticalToolbar) body.Width(UnitValue.Auto);
                using (body.Enter())
                    overlay.Body(paper, font);
            }
        }
    }

    private void DrawToolbarOverlay(Paper paper, Scribe.FontFile font, SceneOverlay overlay,
        float viewWidth, float viewHeight)
    {
        Float2 size = overlay.MeasuredSize;
        float x = overlay.Corner is OverlayCorner.TopLeft or OverlayCorner.BottomLeft
            ? overlay.Offset.X : viewWidth - overlay.Offset.X - size.X;
        float y = overlay.Corner is OverlayCorner.TopLeft or OverlayCorner.TopRight
            ? overlay.Offset.Y : viewHeight - overlay.Offset.Y - size.Y;
        // Keep the complete control group reachable after a Scene pane resize.
        x = Math.Clamp(x, EdgeMargin, MathF.Max(EdgeMargin, viewWidth - size.X - EdgeMargin));
        y = Math.Clamp(y, EdgeMargin, MathF.Max(EdgeMargin, viewHeight - 26f - EdgeMargin));
        if (overlay.DockZone == OverlayDockZone.TopToolbar)
        {
            x = overlay.DockX - _toolbarScroll;
            y = TopToolbarLane(overlay) * ToolbarRowHeight;
        }

        using (paper.Row($"ov_{overlay.Id}").PositionType(PositionType.SelfDirected).Position(x, y)
            .Width(UnitValue.Auto).Height(26).Rounded(3).Clip().Padding(3, 3, 3, 3).RowBetween(3)
            .BackgroundColor(Color.FromArgb(60, 60, 60))
            .OnPostLayout((handle, rect) =>
            {
                overlay.MeasuredSize = new Float2((float)rect.Size.X, (float)rect.Size.Y);
                overlay.ToolbarElementId = handle.Data.ID;
                overlay.VisibleBounds = new Rect(MathF.Max(rect.Min.X, _toolbarOrigin.X), MathF.Max(rect.Min.Y, _toolbarOrigin.Y),
                    MathF.Min(rect.Max.X, _toolbarOrigin.X + viewWidth), MathF.Min(rect.Max.Y, _toolbarOrigin.Y + viewHeight));
            })
            .Enter())
        {
            paper.Box($"ov_{overlay.Id}_grip").Size(10, 20)
                .Icon(paper, SceneViewIcons.Grip, EditorTheme.Ink300, size: 8f)
                .Hovered.BackgroundColor(EditorTheme.Hover).End()
                .Tooltip(overlay.Title).Cursor(_dragging == overlay.Id ? PaperCursor.Grabbing : PaperCursor.Grab)
                .DragEditSession(() => BeginToolbarDrag(paper, overlay, x, y))
                .OnDragging(e => { if (_toolbarDrag == overlay) overlay.Offset = _toolbarDragPosition + e.TotalDelta; })
                .OnDragEnd(e =>
                {
                    if (_toolbarDrag == overlay) overlay.Offset = _toolbarDragPosition + e.TotalDelta;
                    EndToolbarDrag(overlay, e.PointerPosition, viewWidth, viewHeight);
                })
                .OnRightClick(_ => ShowOverlayMenu(paper, overlay));

            if (!overlay.Collapsed)
                using (paper.Row($"ov_{overlay.Id}_body").Width(UnitValue.Auto).Height(20).RowBetween(3).Enter())
                    overlay.Body(paper, font);

            if (overlay.Collapsed && overlay.ToggleCollapsedPopup != null)
            {
                var collapsed = paper.Row($"ov_{overlay.Id}_collapsed").Size(37, 20).RowBetween(0)
                    .Hovered.BackgroundColor(Color.FromArgb(103, 103, 103)).End()
                    .Tooltip(overlay.Title).OnClick(overlay, static (owner, _) => owner.ToggleCollapsedPopup?.Invoke())
                    .OnRightClick(_ => ShowOverlayMenu(paper, overlay));
                overlay.ObserveCollapsedTrigger?.Invoke(paper, collapsed);
                using (collapsed.Enter())
                {
                    paper.Box("icon").Size(23, 20).IsNotInteractable()
                        .Icon(paper, overlay.CollapsedIconProvider?.Invoke(paper.DpiScale)
                            ?? overlay.IconDraw ?? SceneViewIcons.Glyph(overlay.Icon), Color.White, size: 16);
                    paper.Box("arrow").Size(14, 20).IsNotInteractable()
                        .Icon(paper, SceneViewIcons.Caret, EditorTheme.Ink300, size: 12);
                }
            }
            else paper.Box($"ov_{overlay.Id}_fold").Size(12, 20).Rounded(2)
                .Icon(paper, overlay.Collapsed ? SceneViewIcons.ChevronDown : SceneViewIcons.ChevronUp,
                    EditorTheme.Ink300, size: 8f)
                .Hovered.BackgroundColor(EditorTheme.Hover).End()
                .Tooltip(Loc.Get(overlay.Collapsed ? "overlay.expand" : "overlay.collapse"))
                .OnClick(0, (_, _) => overlay.Collapsed = !overlay.Collapsed)
                .OnRightClick(_ => ShowOverlayMenu(paper, overlay));
        }
    }

    private void DrawHandle(Paper paper, Scribe.FontFile font, SceneOverlay overlay,
        float viewWidth, float viewHeight)
    {
        bool active = _dragging == overlay.Id;

        using (paper.Row($"ov_{overlay.Id}_hdr").Height(HandleHeight)
            .Padding(5, 4, 0, 0).RowBetween(4)
            .BackgroundColor(active ? EditorTheme.ToolbarActive : Color.Transparent)
            .Hovered.BackgroundColor(EditorTheme.Hover).End()
            .Cursor(active ? PaperCursor.Grabbing : PaperCursor.Grab)
            .OnDragStart(_ => _dragging = overlay.Id)
            .OnDragging(e => Move(overlay, (float)e.Delta.X, (float)e.Delta.Y))
            .OnDragEnd(_ =>
            {
                _dragging = null;
                Reanchor(overlay, viewWidth, viewHeight);
            })
            .OnRightClick(_ => ShowOverlayMenu(paper, overlay))
            .Enter())
        {
            paper.Box($"ov_{overlay.Id}_grip").Width(10).Height(HandleHeight).IsNotInteractable()
                .Icon(paper, SceneViewIcons.Grip, EditorTheme.InkDim, size: 8f);

            if (!overlay.CompactHandle)
                paper.Box($"ov_{overlay.Id}_title").Height(HandleHeight).Width(UnitValue.Stretch())
                    .IsNotInteractable()
                    .Text(overlay.Title, font).TextColor(EditorTheme.Ink300)
                    .FontSize(EditorTheme.FontSizeSmall - 1f).Alignment(TextAlignment.MiddleLeft)
                    .TextTruncate();

            paper.Box($"ov_{overlay.Id}_fold").Width(12).Height(HandleHeight).Rounded(3)
                .Hovered.BackgroundColor(EditorTheme.Hover).End()
                .Icon(paper, overlay.Collapsed ? SceneViewIcons.ChevronDown : SceneViewIcons.ChevronUp,
                    EditorTheme.InkDim, size: 8f)
                .Tooltip(Loc.Get(overlay.Collapsed ? "overlay.expand" : "overlay.collapse"))
                .OnClick(0, (_, _) => overlay.Collapsed = !overlay.Collapsed);
        }
    }

    private static void Move(SceneOverlay overlay, float dx, float dy)
    {
        // Offsets grow inward from the anchored corner, so the sign flips on the far edges.
        overlay.Offset = new Float2(
            overlay.Offset.X + (overlay.Corner is OverlayCorner.TopLeft or OverlayCorner.BottomLeft ? dx : -dx),
            overlay.Offset.Y + (overlay.Corner is OverlayCorner.TopLeft or OverlayCorner.TopRight ? dy : -dy));
    }

    /// <summary>
    /// Re-home an overlay to whichever corner it was dropped nearest, so it keeps its visual position
    /// when the panel is later resized (a tool column parked bottom-right stays bottom-right).
    /// </summary>
    private static void Reanchor(SceneOverlay overlay, float viewWidth, float viewHeight)
    {
        if (viewWidth <= 1 || viewHeight <= 1) return;

        Float2 size = overlay.MeasuredSize;
        float left = overlay.Corner is OverlayCorner.TopLeft or OverlayCorner.BottomLeft
            ? overlay.Offset.X
            : viewWidth - overlay.Offset.X - size.X;
        float top = overlay.Corner is OverlayCorner.TopLeft or OverlayCorner.TopRight
            ? overlay.Offset.Y
            : viewHeight - overlay.Offset.Y - size.Y;

        bool right = left + size.X * 0.5f > viewWidth * 0.5f;
        bool bottom = top + size.Y * 0.5f > viewHeight * 0.5f;

        overlay.Corner = (right, bottom) switch
        {
            (false, false) => OverlayCorner.TopLeft,
            (true, false) => OverlayCorner.TopRight,
            (false, true) => OverlayCorner.BottomLeft,
            _ => OverlayCorner.BottomRight,
        };
        overlay.Offset = new Float2(
            MathF.Max(EdgeMargin, right ? viewWidth - left - size.X : left),
            MathF.Max(EdgeMargin, bottom ? viewHeight - top - size.Y : top));
    }

    private void ShowOverlayMenu(Paper paper, SceneOverlay overlay)
        => Origami.ContextMenu((float)paper.PointerPos.X, (float)paper.PointerPos.Y, menu =>
        {
            menu.Title(overlay.Title, overlay.Icon);
            if (overlay.VerticalToolbar)
                menu.Item(Loc.Get(overlay.Collapsed ? "overlay.expand" : "overlay.collapse"), () => overlay.Collapsed = !overlay.Collapsed);
            else menu.Toggle(Loc.Get("overlay.collapse"), () => overlay.Collapsed = !overlay.Collapsed, () => overlay.Collapsed);
            if (overlay.HorizontalToolbar)
                menu.Item(Loc.Get(overlay.DockZone == OverlayDockZone.TopToolbar ? "overlay.float" : "overlay.dock_top"), () =>
                {
                    CancelToolbarDrag();
                    overlay.DockZone = overlay.DockZone == OverlayDockZone.TopToolbar ? OverlayDockZone.Floating : OverlayDockZone.TopToolbar;
                });
            if (overlay.VerticalToolbar)
                menu.Item(Loc.Get(overlay.DockZone == OverlayDockZone.LeftColumn ? "overlay.float" : "overlay.dock_left_column"), () =>
                {
                    CancelToolbarDrag();
                    if (overlay.DockZone == OverlayDockZone.LeftColumn)
                    {
                        overlay.Corner = OverlayCorner.TopLeft;
                        overlay.Offset = new Float2(overlay.DockX, TopToolbarHeight + overlay.DockY - _leftScroll);
                        overlay.DockZone = OverlayDockZone.Floating;
                    }
                    else overlay.DockZone = OverlayDockZone.LeftColumn;
                });
            overlay.ContextMenu?.Invoke(menu);
            menu.Separator();
            menu.Item(Loc.Get("overlay.hide"), () => overlay.Visible = false, icon: EditorIcons.EyeSlash);
        });

    // ================================================================
    //  Overlay bar (bottom-left strip of per-overlay toggles)
    // ================================================================

    private void DrawOverlayBar(Paper paper, Scribe.FontFile font, float viewWidth, float viewHeight)
    {
        const float barHeight = 26f;

        using (paper.Row("ov_bar")
            .PositionType(PositionType.SelfDirected)
            .Position(12, viewHeight - barHeight - 12)
            .Width(UnitValue.Auto).Height(barHeight)
            .Rounded(8).Padding(4, 4, 0, 0).RowBetween(3)
            .BackgroundColor(EditorTheme.Glass)
            .BorderColor(EditorTheme.BorderSoft).BorderWidth(1)
            .Enter())
        {
            foreach (var overlay in _overlays)
            {
                if (!overlay.ShowInOverlayBar) continue;
                bool applicable = overlay.Applicable;
                bool on = overlay.Visible && applicable;
                var captured = overlay;

                IOrigamiIcon overlayIcon = overlay.IconDraw ?? SceneViewIcons.Glyph(overlay.Icon);
                Color iconColor = !applicable ? EditorTheme.InkFaint : SceneViewToolbar.ButtonInk(on);
                paper.Box($"ov_bar_{overlay.Id}").Width(32).Height(20).Rounded(2)
                    .Margin(0, 0, UnitValue.StretchOne, UnitValue.StretchOne)
                    .BackgroundColor(on ? OverlayToggleChecked : OverlayToggleNormal)
                    .Hovered.BackgroundColor(on ? OverlayToggleCheckedHover : OverlayToggleHover).End()
                    .Icon(paper, overlayIcon, iconColor, size: 16f)
                    .Tooltip(overlay.Title)
                    .OnClick(0, (_, _) =>
                    {
                        if (!captured.Applicable) return;
                        captured.Visible = !captured.Visible;
                    });
            }

            paper.Box("ov_bar_div").Width(1).Height(14).Margin(2, 2, UnitValue.StretchOne, UnitValue.StretchOne)
                .BackgroundColor(EditorTheme.BorderSoft).IsNotInteractable();

            paper.Box("ov_bar_menu").Width(32).Height(20).Rounded(2)
                .Margin(0, 0, UnitValue.StretchOne, UnitValue.StretchOne)
                .Hovered.BackgroundColor(EditorTheme.Hover).End()
                .Icon(paper, SceneViewIcons.Ellipsis, EditorTheme.Ink300, size: 16f)
                .Tooltip(Loc.Get("overlay.menu"))
                .OnClick(0, (_, _) => Origami.ContextMenu(
                    (float)paper.PointerPos.X, (float)paper.PointerPos.Y, BuildOverlayMenu));
        }
    }

    private void BuildOverlayMenu(ContextBuilder menu)
    {
        menu.Header(Loc.Get("overlay.menu"));
        foreach (var overlay in _overlays)
        {
            var captured = overlay;
            menu.Toggle(overlay.Title, () => captured.Visible = !captured.Visible,
                () => captured.Visible, enabled: overlay.Applicable);
        }
        menu.Separator();
        menu.Item(Loc.Get("overlay.reset_layout"), ResetLayout, icon: EditorIcons.RotateLeft);
    }

    /// <summary>Send every overlay back to its default corner, offset, and visibility.</summary>
    public void ResetLayout()
    {
        CancelToolbarDrag();
        _toolbarScroll = 0;
        _leftScroll = 0;
        foreach (var overlay in _overlays)
        {
            if (_defaults.TryGetValue(overlay.Id, out var def))
            {
                overlay.Corner = def.corner;
                overlay.Offset = def.offset;
                overlay.Visible = def.visible;
                overlay.DockZone = def.dock;
                overlay.DockSection = def.section;
                overlay.DockIndex = def.index;
            }
            overlay.Collapsed = false;
        }
    }

    private readonly Dictionary<string, (OverlayCorner corner, Float2 offset, bool visible,
        OverlayDockZone dock, OverlayDockSection section, int index)> _defaults = new();

    /// <summary>Record the current placement of every overlay as the layout <see cref="ResetLayout"/> returns to.</summary>
    public void CaptureDefaults()
    {
        _defaults.Clear();
        foreach (var overlay in _overlays)
            _defaults[overlay.Id] = (overlay.Corner, overlay.Offset, overlay.Visible, overlay.DockZone, overlay.DockSection, overlay.DockIndex);
    }

    // ================================================================
    //  Persistence
    // ================================================================

    public JsonArray Serialize()
    {
        var array = new JsonArray();
        foreach (var overlay in _overlays)
            array.Add(new JsonObject
            {
                ["id"] = overlay.Id,
                ["corner"] = (int)overlay.Corner,
                ["x"] = overlay.Offset.X,
                ["y"] = overlay.Offset.Y,
                ["visible"] = overlay.Visible,
                ["collapsed"] = overlay.Collapsed,
                ["dock"] = (int)overlay.DockZone,
                ["section"] = (int)overlay.DockSection,
                ["dockIndex"] = overlay.DockIndex,
            });
        return array;
    }

    public void Restore(JsonArray? array)
    {
        if (array == null) return;
        CancelToolbarDrag();
        foreach (var node in array)
        {
            if (node is not JsonObject entry) continue;
            string? id = entry["id"]?.GetValue<string>();
            if (id == null) continue;
            var overlay = Find(id);
            if (overlay == null) continue;

            if (entry["corner"]?.GetValue<int>() is int corner && corner is >= 0 and <= 3)
                overlay.Corner = (OverlayCorner)corner;
            float x = entry["x"]?.GetValue<float>() ?? overlay.Offset.X;
            float y = entry["y"]?.GetValue<float>() ?? overlay.Offset.Y;
            overlay.Offset = new Float2(x, y);
            overlay.Visible = entry["visible"]?.GetValue<bool>() ?? overlay.Visible;
            overlay.Collapsed = entry["collapsed"]?.GetValue<bool>() ?? overlay.Collapsed;
            // Panel-only overlays never enter a toolbar. Pre-dock entries describe floating layouts.
            int dock = entry["dock"]?.GetValue<int>() ?? 0;
            overlay.DockZone = overlay.HorizontalToolbar && dock == 1 ? OverlayDockZone.TopToolbar
                : overlay.VerticalToolbar && dock == 2 ? OverlayDockZone.LeftColumn : OverlayDockZone.Floating;
            if (entry["section"]?.GetValue<int>() is int section && section is 0 or 1)
                overlay.DockSection = (OverlayDockSection)section;
            overlay.DockIndex = Math.Clamp(entry["dockIndex"]?.GetValue<int>() ?? 0, 0, _overlays.Count);
        }
    }
}
