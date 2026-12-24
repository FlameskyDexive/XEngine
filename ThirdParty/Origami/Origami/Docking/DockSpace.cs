// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.PaperUI;
using XEngine.Quill;
using XEngine.Scribe;
using XEngine.Vector;

using Color = System.Drawing.Color;
using TextAlignment = XEngine.PaperUI.TextAlignment;

namespace XEngine.OrigamiUI;

public partial class DockSpace
{
    private DockNode _root;
    private DockPanel? _maximizedPanel;
    private bool _allowMaximize;
    public DockNode Root
    {
        get => _root;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (!ReferenceEquals(_root, value)) RestoreMaximizedPanel();
            _root = value;
        }
    }

    /// <summary>Host policy: only the main editor window permits panel maximization.</summary>
    public bool AllowMaximize
    {
        get => _allowMaximize;
        set { _allowMaximize = value; if (!value) RestoreMaximizedPanel(); }
    }
    public long PresentationVersion { get; private set; }
    public DockPanel? MaximizedPanel
    {
        get
        {
            if (_maximizedPanel != null && FindPanelLeaf(Root, _maximizedPanel) == null)
                RestoreMaximizedPanel();
            return _maximizedPanel;
        }
    }
    /// <summary>Optional host menu entries following the standard tab actions.</summary>
    public Action<ContextBuilder, DockPanel>? ExtendTabMenu { get; set; }
    /// <summary>Host menu entries anchored to the leaf where the context menu was opened.</summary>
    public Action<ContextBuilder, DockPanel, DockNode>? ExtendTabMenuAtLeaf { get; set; }
    /// <summary>
    /// Host error sink invoked when a <see cref="DockPanel.OnGUI"/> throws a recoverable
    /// exception (throttled per panel to avoid console flooding). Keeping panel errors isolated
    /// matches Unity's EditorWindow boundary so one misbehaving panel/script never crashes the editor.
    /// </summary>
    public static Action<DockPanel, Exception>? OnPanelGuiException { get; set; }

    private static readonly Dictionary<DockPanel, (long LastLogTick, string Message)> s_panelErrorThrottle = new();

    public bool TryMaximizePanel(DockPanel panel)
    {
        if (!AllowMaximize || _isDragging || _isExternalTabDrag) return false;
        DockNode? leaf = FindPanelLeaf(Root, panel);
        if (leaf?.Tabs == null) return false;
        leaf.ActiveTabIndex = FindPanelIndex(leaf, panel);
        _maximizedPanel = panel;
        PresentationVersion++;
        SetFocusedPanel(panel);
        return true;
    }

    public void RestoreMaximizedPanel()
    {
        if (_maximizedPanel == null) return;
        _maximizedPanel = null;
        PresentationVersion++;
    }

    private static DockNode? FindPanelLeaf(DockNode? node, DockPanel panel)
    {
        if (node == null) return null;
        if (node.IsLeaf) return FindPanelIndex(node, panel) >= 0 ? node : null;
        return FindPanelLeaf(node.ChildA, panel) ?? FindPanelLeaf(node.ChildB, panel);
    }

    private static int FindPanelIndex(DockNode node, DockPanel panel)
    {
        if (node.Tabs != null)
            for (int i = 0; i < node.Tabs.Count; i++)
                if (ReferenceEquals(node.Tabs[i], panel)) return i;
        return -1;
    }
    public List<FloatingWindow> FloatingWindows { get; } = new();

    /// <summary>Optional host-level drag transaction used by native multi-window containers.</summary>
    public Func<DockPanel, Float2, bool>? BeginExternalTabDrag { get; set; }
    public Action<Float2>? UpdateExternalTabDrag { get; set; }
    public Action<Float2>? EndExternalTabDrag { get; set; }
    /// <summary>Optional native-host drop preview in this dock space's local coordinates.</summary>
    public Rect? ExternalDropPreview { get; set; }
    /// <summary>Optional native-window controls drawn into the top tab bar.</summary>
    public DockWindowChrome? WindowChrome { get; set; }

    /// <summary>Optional brand mark drawn in the top-left of a leaf tab bar.</summary>
    public static Action<Canvas, Rect>? TabBarLeadingMark { get; set; }

    /// <summary>
    /// When true, <see cref="TabBarLeadingMark"/> is drawn on this dock space's leaf tab bars.
    /// Detached native windows set this; the main window leaves it false so only pulled-out
    /// (and in-process floating) tab bars show the mark.
    /// </summary>
    public bool ShowTabBarLeadingMark { get; set; }

    /// <summary>Ends a native-host drag when its pointer-up was observed outside this dock space.</summary>
    public void CancelExternalTabDrag() => _isExternalTabDrag = false;

    // --- Drag state (one unified mode: dragging a tab) ---
    private bool _isDragging;
    private DockPanel? _draggedPanel;
    private DockNode? _dragSourceNode;
    private FloatingWindow? _dragSourceWindow; // non-null if tab came from a floating window
    private Float2 _dragPos;
    private Float2 _prevDragPos;
    private bool _isExternalTabDrag;

    // --- Dock zone hover ---
    private DockNode? _hoveredLeaf;
    private DockZone _hoveredZone;
    private Rect _hoveredLeafRect;
    private int _hoveredTabIndex;         // insertion index when _hoveredZone == DockZone.Tab
    private float _hoveredTabCaretX;      // absolute X of the insertion caret

    // --- Root docking ---
    private DockZone _rootHoveredZone;
    private Rect _dockSpaceBounds;

    // --- Splitter ---
    private DockNode? _splitterDragNode;

    // --- Layout cache ---
    private readonly Dictionary<DockNode, Rect> _leafRects = new();
    // Per-leaf tab-bar geometry (absolute), for computing tab-insertion drops.
    private readonly Dictionary<DockNode, (Rect Bar, float[] Edges, int FirstTabIndex)> _tabBars = new();
    // Which floating window a leaf belongs to (null = it's in the root tree). For z-ordered hit testing.
    private readonly Dictionary<DockNode, FloatingWindow?> _leafOwner = new();

    // --- Drop preview animation ---
    private Rect _previewRect;
    private float _previewAlpha;
    private bool _previewVisible;

    // --- Cached delta time for methods without paper access ---
    private float _lastDeltaTime;


    public DockSpace(DockNode root) { _root = root ?? throw new ArgumentNullException(nameof(root)); }

    private const float MinDockTabWidth = 42f;
    private const float MaxDockTabWidth = 200f;
    internal const float DockTabLeadingPadding = 9f;
    internal const float DockTabTrailingPadding = 8f;
    internal const float DockTabIconWidth = 15f;
    internal const float DockTabIconGap = 6f;
    internal const float DockTabScrollButtonWidth = 16f;
    internal const float DockTabMenuButtonWidth = 16f;
    internal const float DockTabMenuButtonRightOffset = 20f;
    internal const float DockTabScrollStep = 20f;
    internal const float DockTabScrollSpeed = 500f;
    private const float DockTabHeaderButtonGap = 1f;
    private const float SplitterHitTargetSize = 5f;
    private static DockPanel? s_focusedPanel;

    /// <summary>The docked panel that most recently received window focus.</summary>
    public static DockPanel? FocusedPanel => s_focusedPanel;

    public static void SetFocusedPanel(DockPanel? panel) => s_focusedPanel = panel;

    internal static float ClampDockTabWidth(float width) => Math.Clamp(width, MinDockTabWidth, MaxDockTabWidth);

    internal static float DockTabWidth(float labelWidth, bool hasIcon)
        => ClampDockTabWidth(DockTabLeadingPadding + MathF.Max(0f, labelWidth)
            + (hasIcon ? DockTabIconWidth + DockTabIconGap : 0f)) + DockTabTrailingPadding;

    internal static float DockTabContentWidth(float[] widths, float gap)
    {
        if (widths.Length == 0) return 0f;
        float width = widths[0];
        for (int i = 1; i < widths.Length; i++)
            width += gap + widths[i];
        return width;
    }

    internal static float ClampDockTabScrollOffset(float offset, float contentWidth, float viewportWidth)
        => Math.Clamp(offset, 0f, MathF.Max(0f, contentWidth - MathF.Max(0f, viewportWidth)));

    internal static float StepDockTabScroll(float offset, int delta, float contentWidth, float viewportWidth)
        => StepDockTabScroll(offset, delta * DockTabScrollStep, contentWidth, viewportWidth);

    internal static float StepDockTabScroll(float offset, float deltaPixels, float contentWidth, float viewportWidth)
        => ClampDockTabScrollOffset(offset + deltaPixels, contentWidth, viewportWidth);

    internal static int FirstVisibleDockTabIndex(float[] widths, float scrollOffset, float viewportWidth, float gap)
    {
        if (widths.Length == 0 || viewportWidth <= 0f) return 0;
        float tabStart = 0f;
        for (int i = 0; i < widths.Length; i++)
        {
            if (scrollOffset < tabStart + widths[i] && scrollOffset + viewportWidth > tabStart)
                return i;
            tabStart += widths[i] + gap;
        }
        return widths.Length - 1;
    }

    internal static int CountVisibleDockTabs(float[] widths, float scrollOffset, float viewportWidth, float gap)
    {
        if (widths.Length == 0 || viewportWidth <= 0f) return 0;

        float tabX = -scrollOffset;
        int visible = 0;
        for (int i = 0; i < widths.Length && tabX < viewportWidth; i++)
        {
            if (tabX + widths[i] > 0f)
                visible++;
            tabX += widths[i] + gap;
        }
        return visible;
    }

    internal static float EnsureDockTabVisible(float[] widths, int activeIndex, float scrollOffset,
        float viewportWidth, float gap)
    {
        if (widths.Length == 0 || viewportWidth <= 0f) return 0f;
        activeIndex = Math.Clamp(activeIndex, 0, widths.Length - 1);
        float activeStart = 0f;
        for (int i = 0; i < activeIndex; i++)
            activeStart += widths[i] + gap;
        float activeEnd = activeStart + widths[activeIndex];
        if (widths[activeIndex] >= viewportWidth)
            scrollOffset = activeStart;
        else if (activeStart < scrollOffset)
            scrollOffset = activeStart;
        else if (activeEnd > scrollOffset + viewportWidth)
            scrollOffset = activeEnd - viewportWidth;
        return ClampDockTabScrollOffset(scrollOffset, DockTabContentWidth(widths, gap), viewportWidth);
    }

    /// <summary>Find the screen rect of the leaf that hosts a panel of the given type (searches tabs,
    /// so the panel need not be the active tab). Returns false if no such panel is currently docked.
    /// Rects come from the last <see cref="Draw"/>, so call after the dock space has been drawn.</summary>
    public bool TryGetPanelRect(Type panelType, out Rect rect)
    {
        if (MaximizedPanel is { } maximized)
        {
            rect = _dockSpaceBounds;
            return panelType.IsInstanceOfType(maximized);
        }
        foreach (var (node, r) in _leafRects)
        {
            if (node.Tabs == null) continue;
            foreach (var p in node.Tabs)
                if (panelType.IsInstanceOfType(p)) { rect = r; return true; }
        }
        rect = default;
        return false;
    }

    /// <summary>Finds the topmost rendered leaf at a dock-space position.</summary>
    public bool TryGetVisiblePanelAt(Float2 position, out DockPanel? panel)
    {
        panel = MaximizedPanel;
        if (panel != null) return _dockSpaceBounds.Contains(position);
        if (!TryGetLeafAt(position, out DockNode? leaf, out _) || leaf?.Tabs is not { Count: > 0 } tabs)
            return false;
        panel = tabs[Math.Clamp(leaf.ActiveTabIndex, 0, tabs.Count - 1)];
        return true;
    }

    /// <summary>Finds the topmost rendered leaf at a dock-space position.</summary>
    public bool TryGetLeafAt(Float2 position, out DockNode? leaf, out Rect rect)
    {
        leaf = null;
        rect = default;
        int topmostOrder = int.MinValue;
        foreach (var entry in _leafRects)
        {
            Rect candidate = entry.Value;
            if (position.X < candidate.Min.X || position.X > candidate.Max.X
                || position.Y < candidate.Min.Y || position.Y > candidate.Max.Y)
                continue;

            int order = 0;
            if (_leafOwner.TryGetValue(entry.Key, out FloatingWindow? owner) && owner != null)
                order = FloatingWindows.IndexOf(owner) + 1;
            if (order < topmostOrder) continue;

            topmostOrder = order;
            leaf = entry.Key;
            rect = candidate;
        }
        return leaf != null;
    }

    public void Draw(Paper paper, float x, float y, float w, float h)
    {
        var theme = Origami.Current;
        var m = theme.Metrics;
        var icons = theme.Icons;
        var font = theme.Font;
        _lastDeltaTime = paper.DeltaTime;

        _dockSpaceBounds = new Rect(new Float2(x, y), new Float2(x + w, y + h));

        bool mouseUp = !paper.IsPointerDown(PaperMouseBtn.Left);

        // Handle drag end
        if (_isDragging && mouseUp)
        {
            ExecuteDrop(m);
            _isDragging = false;
            _draggedPanel = null;
            _dragSourceNode = null;
            _dragSourceWindow = null;
        }

        // Clean up any empty leaves from closed tabs
        CleanupTree();
        RefreshMinimumSizes(m.SplitterSize);

        // Clear per-frame state
        _leafRects.Clear();
        _tabBars.Clear();
        _leafOwner.Clear();
        _hoveredLeaf = null;
        _hoveredZone = DockZone.None;
        _rootHoveredZone = DockZone.None;

        // 1. Root dock space
        if (MaximizedPanel is { } maximized)
        {
            if (w <= 0 || h <= 0) return;
            if (FindPanelLeaf(Root, maximized) is { } maxLeaf)
            {
                DrawLeaf(paper, maxLeaf, x, y, w, h, null, theme, m, icons, font, maximized);
                return;
            }
            RestoreMaximizedPanel();
        }
        DrawNodeTree(paper, Root, null, x, y, w, h, null, theme, m, icons, font);

        // 2. Floating windows (z-ordered)
        for (int i = 0; i < FloatingWindows.Count; i++)
            DrawFloatingWindow(paper, FloatingWindows[i], i, theme, m, icons, font);

        DrawWindowChrome(paper, x, y, w, theme, m);

        DrawExternalDropPreview(paper, theme);

        // 3. While dragging: move source floating window, compute hover, draw indicators
        if (_isDragging && _draggedPanel != null)
        {
            Float2 newPos = paper.PointerPos;
            Float2 delta = newPos - _prevDragPos;
            _prevDragPos = newPos;
            _dragPos = newPos;

            // If the dragged tab's source is a floating window with only this one tab,
            // move the whole window to follow the cursor
            if (_dragSourceWindow != null &&
                _dragSourceWindow.Node.IsLeaf &&
                _dragSourceWindow.Node.Tabs != null &&
                _dragSourceWindow.Node.Tabs.Count <= 1)
            {
                _dragSourceWindow.Position += delta;
            }

            ComputeHoveredZone(paper, m);
            if (_hoveredZone == DockZone.Tab)
                DrawTabInsertionCaret(paper, theme);
            else if (_hoveredLeaf != null)
                DrawDockIndicators(paper, m, icons, font);
            DrawRootDockIndicators(paper, m, theme);
        }
    }

    private void DrawExternalDropPreview(Paper paper, OrigamiTheme theme)
    {
        if (ExternalDropPreview is not Rect preview) return;
        float width = preview.Max.X - preview.Min.X;
        float height = preview.Max.Y - preview.Min.Y;
        if (width <= 0f || height <= 0f) return;

        paper.Box("dock_external_drop_preview")
            .PositionType(PositionType.SelfDirected)
            .Position(preview.Min.X, preview.Min.Y)
            .Size(width, height)
            .IsNotInteractable()
            .BackgroundColor(Color.FromArgb(56, theme.Primary.C400))
            .BorderColor(Color.FromArgb(210, theme.Primary.C400))
            .BorderWidth(2f)
            .Rounded(4f);
    }

    // ================================================================
    //  NODE TREE
    // ================================================================

    private void DrawNodeTree(Paper paper, DockNode node, DockNode? parent,
                               float x, float y, float w, float h, FloatingWindow? fw,
                               OrigamiTheme theme, OrigamiMetrics m, OrigamiIcons icons, FontFile? font)
    {
        if (node == null || w <= 0 || h <= 0) return;
        node.Parent = parent;

        if (node.IsLeaf)
        {
            DrawLeaf(paper, node, x, y, w, h, fw, theme, m, icons, font);
            return;
        }

        float sp = MathF.Min(m.SplitterSize, node.Direction == SplitDirection.Horizontal ? w : h);
        if (node.Direction == SplitDirection.Horizontal)
        {
            float available = MathF.Max(0, w - sp);
            float aw = ConstrainedExtent(node, available, node.SplitRatio, true);
            float bw = w - aw - sp;
            DrawNodeTree(paper, node.ChildA!, node, x, y, aw, h, fw, theme, m, icons, font);
            DrawNodeTree(paper, node.ChildB!, node, x + aw + sp, y, bw, h, fw, theme, m, icons, font);
            DrawSplitter(paper, node, x + aw, y, sp, h, true, theme, icons, available, aw);
        }
        else
        {
            float available = MathF.Max(0, h - sp);
            float ah = ConstrainedExtent(node, available, node.SplitRatio, false);
            float bh = h - ah - sp;
            DrawNodeTree(paper, node.ChildA!, node, x, y, w, ah, fw, theme, m, icons, font);
            DrawNodeTree(paper, node.ChildB!, node, x, y + ah + sp, w, bh, fw, theme, m, icons, font);
            DrawSplitter(paper, node, x, y + ah, w, sp, false, theme, icons, available, ah);
        }
    }

    // ================================================================
    //  SPLITTER
    // ================================================================

    private const float SplitterGripLength = 28f;

    private void DrawSplitter(Paper paper, DockNode node, float x, float y, float w, float h, bool horiz,
                               OrigamiTheme theme, OrigamiIcons icons, float available, float firstExtent)
    {
        bool active = _splitterDragNode == node;
        float hitSize = MathF.Max(SplitterHitTargetSize, horiz ? w : h);
        float hitX = horiz ? x - (hitSize - w) * 0.5f : x;
        float hitY = horiz ? y : y - (hitSize - h) * 0.5f;
        float hitW = horiz ? hitSize : w;
        float hitH = horiz ? h : hitSize;

        using (paper.Box($"spl_{node.GetHashCode()}")
            .PositionType(PositionType.SelfDirected).Position(hitX, hitY).Size(hitW, hitH)
            .OnDragStart(node, (n, e) => _splitterDragNode = n)
            .OnDragging(node, (n, e) =>
            {
                if (_splitterDragNode != n) return;
                float delta = horiz ? e.Delta.X : e.Delta.Y;
                if (HasAxisMinimum(n, horiz))
                {
                    if (available > 0) n.SplitRatio = ConstrainedExtent(n, available, (firstExtent + delta) / available, horiz) / available;
                }
                else
                {
                    float total = EstimateSplitSize(n, horiz);
                    if (total > 0) n.SplitRatio = Math.Clamp(n.SplitRatio + delta / total, 0.1f, 0.9f);
                }
            })
            .OnDragEnd(e => _splitterDragNode = null)
            .Cursor(horiz ? PaperCursor.ResizeHorizontal : PaperCursor.ResizeVertical)
            .Enter())
        {
            bool hovered = paper.IsParentHovered || active;
            Float2 pointer = paper.PointerPos;

            // Everything below is plain canvas drawing (no child Boxes) since this repaints every
            // frame regardless and Box elements carry real layout overhead we don't need here.
            paper.Draw((canvas, rect) =>
            {
                // A hairline divider spans the length of the splitter at all times, inset a few
                // pixels at each end with rounded caps.
                const float lineThickness = 1f;
                const float lineInset = 4f;
                float lineW = horiz ? lineThickness : MathF.Max(0f, hitW - lineInset * 2f);
                float lineH = horiz ? MathF.Max(0f, hitH - lineInset * 2f) : lineThickness;
                float lx = rect.Min.X + (hitW - lineW) / 2f;
                float ly = rect.Min.Y + (hitH - lineH) / 2f;
                canvas.RectFilled(lx, ly, lineW, lineH, theme.BorderSoft);

                // The grip only appears while the splitter is hovered or being dragged.
                if (!hovered) return;

                float thickness = MathF.Min(hitW, hitH) / 2f;
                float axisLen = horiz ? hitH : hitW;
                float gripLength = MathF.Min(SplitterGripLength, MathF.Max(0f, axisLen - lineInset * 2f));
                if (gripLength <= 0f) return;
                float gripW = horiz ? thickness : gripLength;
                float gripH = horiz ? gripLength : thickness;

                // Slide the grip along the splitter's long axis to track the pointer, clamped so
                // it stays fully inside the (inset) hairline.
                float gripLenAlong = horiz ? gripH : gripW;
                float localPointer = horiz ? pointer.Y - rect.Min.Y : pointer.X - rect.Min.X;
                float alongPos = Math.Clamp(localPointer - gripLenAlong / 2f,
                    lineInset, axisLen - lineInset - gripLenAlong);

                float gx = rect.Min.X + (horiz ? (hitW - gripW) / 2f : alongPos);
                float gy = rect.Min.Y + (horiz ? alongPos : (hitH - gripH) / 2f);

                var gripColor = active ? theme.Primary.C400 : theme.Primary.C500;
                canvas.RoundedRectFilled(gx, gy, gripW, gripH, thickness / 2f, gripColor);

                var grip = horiz ? icons.GripVertical : icons.GripHorizontal;
                var gripRect = new Rect(new Float2(gx, gy), new Float2(gx + gripW, gy + gripH));
                grip?.Draw(canvas, gripRect, theme.Ink.C300);
            });
        }
    }

    private float EstimateSplitSize(DockNode n, bool horiz)
    {
        var a = FindLeafRect(n.ChildA);
        var b = FindLeafRect(n.ChildB);
        if (a == null || b == null) return 600f;
        return horiz ? b.Value.Max.X - a.Value.Min.X : b.Value.Max.Y - a.Value.Min.Y;
    }

    private Rect? FindLeafRect(DockNode? n)
    {
        if (n == null) return null;
        if (n.IsLeaf && _leafRects.TryGetValue(n, out var r)) return r;
        return FindLeafRect(n.ChildA) ?? FindLeafRect(n.ChildB);
    }

    private void CloseDockTab(DockPanel panel)
    {
        if (MaximizedPanel != null) return;
        DockNode? node = FindPanelLeaf(Root, panel);
        for (int i = 0; node == null && i < FloatingWindows.Count; i++)
            node = FindPanelLeaf(FloatingWindows[i].Node, panel);
        if (node?.Tabs == null || !panel.CanClose(() => CloseDockTab(panel))) return;
        int index = FindPanelIndex(node, panel);
        DockPanel? closed = node.RemoveTab(index);
        if (closed == null) return;
        if (ReferenceEquals(FocusedPanel, closed))
            SetFocusedPanel(node.Tabs is { Count: > 0 } tabs
                ? tabs[Math.Clamp(node.ActiveTabIndex, 0, tabs.Count - 1)]
                : null);
        closed.OnClosed();
    }

    private void ShowTabMenu(DockPanel panel)
    {
        DockNode? sourceLeaf = FindPanelLeaf(Root, panel);
        for (int i = 0; sourceLeaf == null && i < FloatingWindows.Count; i++)
            sourceLeaf = FindPanelLeaf(FloatingWindows[i].Node, panel);
        Origami.ContextMenuAtPointer(menu =>
        {
            bool maximized = ReferenceEquals(MaximizedPanel, panel);
            menu.Toggle("Maximize", () =>
            {
                if (FindPanelLeaf(Root, panel) == null) return;
                if (ReferenceEquals(MaximizedPanel, panel)) RestoreMaximizedPanel();
                else TryMaximizePanel(panel);
            }, () => ReferenceEquals(MaximizedPanel, panel),
                AllowMaximize && FindPanelLeaf(Root, panel) != null);
            menu.Item("Close Tab", () => CloseDockTab(panel), !maximized);
            ExtendTabMenu?.Invoke(menu, panel);
            if (sourceLeaf != null) ExtendTabMenuAtLeaf?.Invoke(menu, panel, sourceLeaf);
        });
    }

    private void DrawTabMenuButton(Paper paper, string id, DockPanel panel,
        float x, float y, float width, float height, OrigamiIcons icons, OrigamiTheme theme)
    {
        Color hover = OrigamiTheme.WithAlpha(Color.White, 18);
        var button = paper.Box(id)
            .PositionType(PositionType.SelfDirected).Position(x, y).Size(width, height)
            .BackgroundColor(Color.FromArgb(0, 0, 0, 0))
            .Hovered.BackgroundColor(hover).End()
            .StopEventPropagation()
            .OnPress(panel, static (cap, e) =>
            {
                e.StopPropagation();
                SetFocusedPanel(cap);
            })
            .OnClick((Dock: this, Panel: panel), static (cap, e) =>
            {
                e.StopPropagation();
                SetFocusedPanel(cap.Panel);
                cap.Dock.ShowTabMenu(cap.Panel);
            })
            .Cursor(PaperCursor.Pointer)
            .Tooltip("Window options");

        button.OnPostLayout((handle, _) => paper.Draw(ref handle, (canvas, rect) =>
        {
            if (icons.More == null) return;
            float size = MathF.Min(12f, MathF.Min((float)rect.Size.X, (float)rect.Size.Y));
            Float2 center = (rect.Min + rect.Max) * 0.5f;
            Float2 halfSize = new(size * 0.5f, size * 0.5f);
            icons.More.Draw(canvas, new Rect(center - halfSize, center + halfSize), theme.Ink.C300);
        }));
    }

    private void DrawMaximizedHeader(Paper paper, DockPanel panel, float w,
        OrigamiTheme theme, OrigamiMetrics metrics, OrigamiIcons icons, FontFile? font)
    {
        const float headerHeight = 24f;
        float headerInnerWidth = MathF.Max(0f, w - 2f);
        float headerWidth = MathF.Min(panel.HeaderWidth, headerInnerWidth);
        // Unity HostView anchors its WindowMenuButton at width - 20. This child is inset one
        // pixel from the panel edge, so convert the source window coordinate into header-local space.
        float menuX = w - 1f - DockTabMenuButtonRightOffset;
        bool showMenu = headerInnerWidth - headerWidth >= DockTabMenuButtonWidth
            && menuX >= headerWidth + (headerWidth > 0f ? DockTabHeaderButtonGap : 0f);
        float menuWidth = showMenu ? DockTabMenuButtonWidth : 0f;
        if (!showMenu)
            menuX = headerInnerWidth;
        float headerGap = showMenu && headerWidth > 0f ? DockTabHeaderButtonGap : 0f;
        float controlsX = menuX - headerGap - headerWidth;
        using (paper.Box("dock_maximized_header").PositionType(PositionType.SelfDirected)
            .Position(1, 0).Size(MathF.Max(0, w - 2), headerHeight)
            .BackgroundColor(theme.TabStrip)
            .OnPress(panel, static (cap, e) => { e.StopPropagation(); SetFocusedPanel(cap); })
            .OnDoubleClick(panel, (cap, e) =>
            {
                e.StopPropagation();
                if (ReferenceEquals(MaximizedPanel, cap)) RestoreMaximizedPanel();
            })
            .OnRightClick(panel, (cap, e) => { e.StopPropagation(); ShowTabMenu(cap); }).Enter())
        {
            float contentX = DockTabLeadingPadding;
            if (font != null && !string.IsNullOrEmpty(panel.Icon))
            {
                paper.Box("dock_maximized_icon").PositionType(PositionType.SelfDirected)
                    .Position(contentX, 0).Size(DockTabIconWidth, headerHeight).IsNotInteractable()
                    .Text(panel.Icon, font).FontSize(metrics.FontSize * .85f)
                    .TextColor(Color.FromArgb(189, 189, 189)).Alignment(TextAlignment.MiddleCenter);
                contentX += DockTabIconWidth + DockTabIconGap;
            }
            if (font != null)
                paper.Box("dock_maximized_title").PositionType(PositionType.SelfDirected)
                    .Position(contentX, 0).Size(MathF.Max(0, controlsX - contentX - 1f), headerHeight)
                    .IsNotInteractable().Clip().Text(panel.Title, font).FontSize(metrics.FontSize)
                    .TextColor(Color.FromArgb(189, 189, 189)).Alignment(TextAlignment.MiddleLeft);
            if (headerWidth > 0)
                using (paper.Row("dock_maximized_controls").PositionType(PositionType.SelfDirected)
                    .Position(controlsX, 0).Size(headerWidth, headerHeight).Enter())
                    panel.OnHeaderContent(paper, headerWidth, headerHeight);
            if (menuWidth > 0)
                DrawTabMenuButton(paper, "dock_maximized_menu", panel,
                    menuX, 0f, menuWidth, headerHeight,
                    icons, theme);
        }
    }

    // ================================================================
    //  LEAF
    // ================================================================

    private void DrawLeaf(Paper paper, DockNode node, float x, float y, float w, float h, FloatingWindow? fw,
                           OrigamiTheme theme, OrigamiMetrics m, OrigamiIcons icons, FontFile? font, DockPanel? maximizedPanel = null)
    {
        if (node.Tabs == null || node.Tabs.Count == 0) return;
        float tabH = maximizedPanel != null ? 24f : m.TabBarHeight;
        float cr = m.ContainerRounding;

        // Floating-window content is drawn in the window's local space (0,0), so offset the cached
        // hit rects by the window position to get absolute (screen) coords. Registering floating leaves
        // makes a floating window a valid drop target too — it behaves like a second root.
        float ox = fw?.Position.X ?? 0f, oy = fw?.Position.Y ?? 0f;
        if (maximizedPanel == null)
        {
        _leafRects[node] = new Rect(new Float2(x + ox, y + oy), new Float2(x + w + ox, y + h + oy));
        _leafOwner[node] = fw;
        }

        var bodyColor = theme.Neutral.C400;
        var tabBarColor = theme.TabStrip;
        var tabActiveColor = theme.TabActive;
        var dockTabs = theme.DockTabs;
        var tabHoverColor = dockTabs?.HoverBackground ?? Color.FromArgb(48, 48, 48);
        var tabFocusColor = dockTabs?.FocusIndicator ?? theme.Primary.C500;
        var tabInactiveTextColor = dockTabs?.InactiveText ?? Color.FromArgb(189, 189, 189);
        var tabHoverTextColor = dockTabs?.HoverText ?? tabInactiveTextColor;
        var tabActiveTextColor = dockTabs?.ActiveText ?? tabInactiveTextColor;
        var borderColor = dockTabs?.Divider ?? theme.BorderSoft;
        int id = node.GetHashCode();

        // Frosted glass: with backdrop blur on, thin the fill slightly so the blurred content behind
        // reads through as frost — but keep the panels dark and solid (they should be a deep glass,
        // not a light purple wash). Without blur the surfaces stay their normal tint.
        float winBlur = m.WindowBackdropBlur;
        if (winBlur > 0f)
        {
            bodyColor = Color.FromArgb(199, bodyColor.R, bodyColor.G, bodyColor.B);
            tabBarColor = Color.FromArgb(217, tabBarColor.R, tabBarColor.G, tabBarColor.B);
        }

        using (paper.Box($"leaf_{id}")
            .PositionType(PositionType.SelfDirected).Position(x, y).Size(w, h)
            .Enter())
        {
            // One shared blur region covers the complete leaf. Body and tab-bar fills remain
            // ordinary UI draws over that resolved texture, avoiding two captures for one leaf.
            if (winBlur > 0f)
            {
                paper.Box($"leaf_blur_{id}")
                    .PositionType(PositionType.SelfDirected).Position(0, 0).Size(w, h)
                    .IsNotInteractable()
                    .BackdropBlur(winBlur)
                    .BackgroundColor(Color.FromArgb(0, 0, 0, 0)).Rounded(cr);
            }

            paper.Box($"leaf_body_{id}")
                .PositionType(PositionType.SelfDirected).Position(0, tabH).Size(w, h - tabH)
                .IsNotInteractable()
                .BackgroundColor(bodyColor).RoundedBottom(cr);

            var activePanel = maximizedPanel ?? (node.ActiveTabIndex < node.Tabs.Count ? node.Tabs[node.ActiveTabIndex] : null);
            float hdrW = activePanel?.HeaderWidth ?? 0f;
            if (maximizedPanel != null)
                DrawMaximizedHeader(paper, maximizedPanel, w, theme, m, icons, font);
            else
            using (paper.Box($"leaf_tab_clip_{id}")
                .PositionType(PositionType.SelfDirected).Position(0, 0).Size(w, tabH).Clip()
                .Enter())
            {
                var tabbar = paper.Box($"leaf_tabbar_{id}")
                    .PositionType(PositionType.SelfDirected).Position(0, 0).Size(w, tabH)
                    .BackgroundColor(tabBarColor).RoundedTop(cr);
                // In a floating window, dragging the tab-bar background (behind the tabs) moves the whole
                // window — the tabs sit on top with StopEventPropagation, so a tab drag still detaches it.
                if (fw != null)
                    tabbar.OnDragging(fw, (cap, e) => cap.Position += e.Delta).Cursor(PaperCursor.Grab).CursorDragging(PaperCursor.Grabbing);
                else if (WindowChrome is { MoveBy: not null } chrome
                    && MathF.Abs(y - _dockSpaceBounds.Min.Y) < 0.5f)
                {
                    tabbar
                        .OnDragStart(chrome, (cap, e) =>
                        {
                            e.StopPropagation();
                            cap.BeginMove?.Invoke();
                        })
                        .OnDragging(chrome, (cap, e) => cap.MoveBy?.Invoke(e.Delta))
                        .OnDoubleClick(chrome, (cap, e) =>
                        {
                            e.StopPropagation();
                            cap.ToggleMaximize?.Invoke();
                        })
                        .Cursor(PaperCursor.Grab)
                        .CursorDragging(PaperCursor.Grabbing);
                }
                else
                    tabbar.IsNotInteractable();

            // DockArea clamps its measured title content before adding the trailing tab padding.
            float tabIconSize = m.FontSize * 0.85f;   // glyph a touch smaller than the label text
            float markSlot = 0f;
            var tabBarMark = TabBarLeadingMark;
            bool showMark = tabBarMark != null && (fw != null || ShowTabBarLeadingMark);
            if (showMark && tabBarMark != null)
            {
                markSlot = tabH;
                float markPad = 3f;
                float markSize = MathF.Max(10f, tabH - markPad * 2f);
                Action<Canvas, Rect> mark = tabBarMark;
                paper.Box($"leaf_mark_{id}")
                    .PositionType(PositionType.SelfDirected)
                    .Position(markPad, (tabH - markSize) * 0.5f)
                    .Size(markSize, markSize)
                    .IsNotInteractable()
                    .OnPostLayout((hnd, rect) => paper.Draw(ref hnd, (canvas, r) => mark(canvas, r)));
                paper.Box($"leaf_markdiv_{id}")
                    .PositionType(PositionType.SelfDirected).Position(markSlot - 1, 0).Size(1, tabH)
                    .IsNotInteractable().BackgroundColor(borderColor);
            }

            float[] tabWidths = new float[node.Tabs.Count];
            float totalTabWidth = 0f;
            for (int i = 0; i < node.Tabs.Count; i++)
            {
                float textW = 60;
                if (font != null)
                    textW = (float)paper.MeasureText(node.Tabs[i].Title, m.FontSize, font, 0).X;
                bool hasIco = !string.IsNullOrEmpty(node.Tabs[i].Icon);
                tabWidths[i] = DockTabWidth(textW, hasIco);
                totalTabWidth += tabWidths[i] + (i == 0 ? 0f : m.TabGap);
            }

            float menuRightEdge = MathF.Max(markSlot,
                w - DockTabMenuButtonRightOffset + DockTabMenuButtonWidth);
            if (fw == null && WindowChrome != null && MathF.Abs(y - _dockSpaceBounds.Min.Y) < 0.5f)
                menuRightEdge = MathF.Max(markSlot, menuRightEdge - tabH * 3f);

            // Unity draws its window menu at the far right, then reserves additional header controls
            // immediately to its left. Keep the scroll viewport before both regions.
            float headerGap = hdrW > 0f ? DockTabHeaderButtonGap : 0f;
            float menuWidth = menuRightEdge - hdrW - headerGap - markSlot >= DockTabMenuButtonWidth
                ? DockTabMenuButtonWidth
                : 0f;
            float menuX = menuRightEdge - menuWidth;
            if (menuWidth <= 0f)
                headerGap = 0f;
            float headerX = menuX - hdrW - headerGap;
            float availableWidth = MathF.Max(0f, headerX - markSlot);
            float viewportWidth = availableWidth;
            float maxScrollOffset = MathF.Max(0f, totalTabWidth - viewportWidth);
            float scrollOffset = ClampDockTabScrollOffset(node.DockTabScrollOffset, totalTabWidth, viewportWidth);

            // When a panel becomes active through selection, restore, or insertion, reveal it.
            // Scrolling the strip itself is independent so the active content may stay open while
            // the user browses other tabs in a crowded dock.
            if ((!ReferenceEquals(node.LastActivePanel, activePanel)
                || node.LastActiveTabIndex != node.ActiveTabIndex) && activePanel != null)
                scrollOffset = EnsureDockTabVisible(tabWidths, node.ActiveTabIndex,
                    scrollOffset, viewportWidth, m.TabGap);

            node.LastActivePanel = activePanel;
            node.LastActiveTabIndex = node.ActiveTabIndex;
            node.DockTabScrollOffset = scrollOffset;
            int firstVisibleTab = FirstVisibleDockTabIndex(tabWidths, scrollOffset, viewportWidth, m.TabGap);
            node.FirstVisibleTabIndex = firstVisibleTab;
            int visibleTabCount = CountVisibleDockTabs(tabWidths, scrollOffset, viewportWidth, m.TabGap);
            bool canScrollLeft = scrollOffset > 0.01f;
            bool canScrollRight = scrollOffset < maxScrollOffset - 0.01f;

            float[] tabPositions = new float[node.Tabs.Count];
            // Unity scrolls the tab strip in logical pixels and clips tabs beneath edge arrows.
            // Keep the arrows over the viewport so scrolling does not change the available tab width.
            float firstTabStart = 0f;
            for (int i = 0; i < firstVisibleTab; i++)
                firstTabStart += tabWidths[i] + m.TabGap;
            float acc = firstTabStart - scrollOffset;
            int endVisibleTab = firstVisibleTab + visibleTabCount;
            for (int i = firstVisibleTab; i < endVisibleTab; i++)
            {
                tabPositions[i] = acc;
                acc += tabWidths[i] + m.TabGap;
            }

            // Cache the tab-bar geometry (absolute) so a drag can compute a between-tabs insertion index.
            if (visibleTabCount > 0)
            {
                var edges = new float[visibleTabCount + 1];
                for (int i = 0; i < visibleTabCount; i++)
                    edges[i] = x + ox + markSlot + tabPositions[firstVisibleTab + i];
                int lastVisibleTab = endVisibleTab - 1;
                edges[visibleTabCount] = x + ox + markSlot + tabPositions[lastVisibleTab] + tabWidths[lastVisibleTab];
                _tabBars[node] = (new Rect(new Float2(x + ox + markSlot, y + oy),
                    new Float2(x + ox + markSlot + viewportWidth, y + tabH + oy)), edges, firstVisibleTab);
            }

            using (paper.Box($"leaf_tabs_viewport_{id}")
                .PositionType(PositionType.SelfDirected).Position(markSlot, 0).Size(viewportWidth, tabH).Clip()
                .IsNotInteractable()
                .Enter())
            {
                for (int i = firstVisibleTab; i < endVisibleTab; i++)
                {
                    bool isActive = i == node.ActiveTabIndex;
                    var tab = node.Tabs[i];
                    int ci = i;
                    float tw = tabWidths[i];
                    float tx = tabPositions[i];

                    var tabEl = paper.Box($"t_{id}_{i}")
                        .PositionType(PositionType.SelfDirected)
                        .Position(tx, 0).Size(tw, tabH)
                        .Rounded(isActive ? cr : (i == firstVisibleTab && markSlot <= 0f ? cr : 0f), isActive ? cr : 0f, 0f, 0f)
                        .BackgroundColor(isActive ? tabActiveColor : Color.FromArgb(0, 0, 0, 0));
                    tabEl.Hovered.BackgroundColor(isActive ? tabActiveColor : tabHoverColor).End();
                    tabEl.Hovered.TextColor(isActive ? tabActiveTextColor : tabHoverTextColor).End();
                    tabEl
                        // Per-event stops (not blanket .StopEventPropagation()) isolate the tab's click and
                        // drag from the tab-bar/window underneath, while letting the wheel bubble to a
                        // parent ScrollView. The drag-start frame also fires a dragging event, so stop that
                        // too or it would reach the floating tab-bar's OnDragging and move the window.
                        .OnPress((node, ci), static (cap, e) =>
                        {
                            e.StopPropagation();
                            // DockArea selects on mouse-down, before release or a possible drag.
                            cap.Item1.ActiveTabIndex = cap.Item2;
                            SetFocusedPanel(cap.Item1.Tabs![cap.Item2]);
                        })
                        .OnClick(ci, (idx, e) =>
                        {
                            e.StopPropagation();
                            if (_isDragging || _isExternalTabDrag) return;
                            node.ActiveTabIndex = idx;
                            SetFocusedPanel(tab);
                        })
                        .OnRightClick(tab, (cap, e) =>
                        {
                            e.StopPropagation();
                            ShowTabMenu(cap);
                        })
                        .OnDoubleClick(tab, (cap, e) =>
                        {
                            e.StopPropagation();
                            // A tab double-click maximizes its pane, never the native host window.
                            if (fw == null) TryMaximizePanel(cap);
                        })
                        .OnDragging(e =>
                        {
                            e.StopPropagation();
                            if (_isExternalTabDrag)
                                UpdateExternalTabDrag?.Invoke(e.PointerPosition);
                        })
                        .OnDragEnd(e =>
                        {
                            e.StopPropagation();
                            if (!_isExternalTabDrag) return;
                            _isExternalTabDrag = false;
                            EndExternalTabDrag?.Invoke(e.PointerPosition);
                        })
                        .OnDragStart((node, ci, fw), (cap, e) =>
                        {
                            e.StopPropagation();
                            var srcNode = cap.Item1;
                            var srcIdx = cap.Item2;
                            var srcFw = cap.Item3;

                            DockPanel sourcePanel = srcNode.Tabs![srcIdx];
                            if (BeginExternalTabDrag?.Invoke(sourcePanel, e.PointerPosition) == true)
                            {
                                _isExternalTabDrag = true;
                                return;
                            }

                            _draggedPanel = sourcePanel;
                            _isDragging = true;
                            _dragPos = e.PointerPosition;
                            _prevDragPos = e.PointerPosition;

                            // Detach the tab immediately into a new floating window that follows the cursor —
                            // uniform whether it came from the root or another floating window. This makes
                            // pulling a tab out remove it right away, and lets it be dropped back onto its own
                            // former leaf (it's no longer the drag source).
                            srcNode.RemoveTab(srcIdx);
                            var newNode = DockNode.Leaf(_draggedPanel);
                            var newFw = new FloatingWindow(newNode,
                                e.PointerPosition - new Float2(100, 15),
                                srcFw?.Size ?? new Float2(400, 300));
                            FloatingWindows.Add(newFw);
                            _dragSourceNode = newNode;
                            _dragSourceWindow = newFw;
                            CleanupTree();
                        })
                        .Cursor(PaperCursor.Pointer).CursorDragging(PaperCursor.Grabbing)
                        .Clip();

                    if (isActive && ReferenceEquals(s_focusedPanel, tab))
                        paper.Box($"t_focus_{id}_{i}")
                            .PositionType(PositionType.SelfDirected).Position(tx, 0).Size(tw, 2f)
                            .IsNotInteractable().BackgroundColor(tabFocusColor);

                    // Subtle separator only beside the active tab (Unity 7.0 Beta tab strip stays clean).
                    if (i > firstVisibleTab && (isActive || i - 1 == node.ActiveTabIndex))
                        paper.Box($"t_div_{id}_{i}")
                            .PositionType(PositionType.SelfDirected).Position(tx, 0).Size(1, tabH)
                            .IsNotInteractable().BackgroundColor(borderColor);

                    bool hasIcon = !string.IsNullOrEmpty(tab.Icon);
                    float contentX = tx + DockTabLeadingPadding;

                    if (hasIcon && font != null)
                    {
                        var iconEl = paper.Box($"t_ico_{id}_{i}")
                            .PositionType(PositionType.SelfDirected)
                            .Position(contentX, 0).Size(DockTabIconWidth, tabH)
                            .IsNotInteractable()
                            .Text(tab.Icon, font)
                            .TextColor(isActive ? tabActiveTextColor : tabInactiveTextColor)
                            .FontSize(tabIconSize)
                            .Alignment(TextAlignment.MiddleCenter);
                        iconEl.Hovered.TextColor(isActive ? tabActiveTextColor : tabHoverTextColor).End();
                        contentX += DockTabIconWidth + DockTabIconGap;
                    }

                    if (font != null)
                    {
                        float lblW = MathF.Max(0f, tw - (contentX - tx) - DockTabTrailingPadding);
                        var labelEl = paper.Box($"t_lbl_{id}_{i}")
                            .PositionType(PositionType.SelfDirected)
                            .Position(contentX, 0).Height(tabH).Width(lblW)
                            .IsNotInteractable().Clip()
                            .Text(tab.Title, font)
                            .TextColor(isActive ? tabActiveTextColor : tabInactiveTextColor)
                            .FontSize(m.FontSize)
                            .Alignment(TextAlignment.MiddleLeft);
                        labelEl.Hovered.TextColor(isActive ? tabActiveTextColor : tabHoverTextColor).End();
                    }
                }

                // Trailing separator after the final visible tab, before the scroll controls.
                if (visibleTabCount > 0)
                {
                    int last = endVisibleTab - 1;
                    float rx = tabPositions[last] + tabWidths[last];
                    paper.Box($"t_div_{id}_end")
                        .PositionType(PositionType.SelfDirected).Position(rx, 0).Size(1, tabH)
                        .IsNotInteractable().BackgroundColor(borderColor);
                }
            }

            float scrollButtonWidth = MathF.Min(DockTabScrollButtonWidth, availableWidth);
            if (scrollButtonWidth > 0f && (canScrollLeft || canScrollRight))
            {
                if (canScrollLeft)
                    DrawTabScrollButton(paper, $"t_scroll_left_{id}", markSlot, 0f,
                        scrollButtonWidth, tabH, node, -1, totalTabWidth, viewportWidth,
                        theme, icons.ChevronLeft);
                if (canScrollRight)
                    DrawTabScrollButton(paper, $"t_scroll_right_{id}", headerX - scrollButtonWidth, 0f,
                        scrollButtonWidth, tabH, node, 1, totalTabWidth, viewportWidth,
                        theme, icons.ChevronRight);
            }

            if (maximizedPanel == null && activePanel != null && menuWidth > 0f)
                DrawTabMenuButton(paper, $"leaf_menu_{id}", activePanel,
                    menuX, 0f, menuWidth, tabH, icons, theme);

            // Panel-supplied header controls, right-aligned in the tab bar (e.g. a refresh button).
            if (maximizedPanel == null && activePanel != null && hdrW > 0f)
            {
                using (paper.Row($"leaf_hdr_{id}")
                    .PositionType(PositionType.SelfDirected).Position(headerX, 0).Size(hdrW, tabH)
                    .Enter())
                    activePanel.OnHeaderContent(paper, hdrW, tabH);
            }
            }

            // Hairline under the tab bar.
            paper.Box($"leaf_tabdiv_{id}")
                .PositionType(PositionType.SelfDirected).Position(0, tabH).Size(w, 1)
                .IsNotInteractable().BackgroundColor(borderColor);

            // Content area (clipped to the panel body).
            float ch = h - tabH;
            if (ch > 0)
            {
                using (paper.Box($"c_{id}")
                    .PositionType(PositionType.SelfDirected).Position(0, tabH).Size(w, ch)
                    .RoundedBottom(cr).Clip()
                    .OnPress(activePanel, static (panel, _) => SetFocusedPanel(panel))
                    .Enter())
                {
                    if (activePanel != null)
                        DrawPanelSafely(paper, activePanel, w, ch, id, theme, font);
                }
            }

            // Outer glass border, drawn last so it sits above the body and content edges.
            paper.Box($"leaf_border_{id}")
                .PositionType(PositionType.SelfDirected).Position(0, 0).Size(w, h)
                .IsNotInteractable()
                .BorderColor(borderColor).BorderWidth(1).Rounded(cr);
        }
    }

    private static void DrawPanelSafely(Paper paper, DockPanel panel, float w, float ch, int leafId,
        OrigamiTheme theme, FontFile? font)
    {
        int depthBefore = paper.ElementStackDepth;
        try
        {
            panel.OnGUI(paper, w, ch);
        }
        catch (Exception ex) when (IsIsolatablePanelException(ex))
        {
            paper.UnwindElementStackTo(depthBefore);

            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            long minInterval = System.Diagnostics.Stopwatch.Frequency; // 1s throttle per panel
            string msg = $"{ex.GetType().Name}: {ex.Message}";
            if (!s_panelErrorThrottle.TryGetValue(panel, out var prev)
                || now - prev.LastLogTick >= minInterval
                || !string.Equals(prev.Message, msg, StringComparison.Ordinal))
            {
                if (s_panelErrorThrottle.Count > 64) s_panelErrorThrottle.Clear();
                s_panelErrorThrottle[panel] = (now, msg);
                OnPanelGuiException?.Invoke(panel, ex);
            }

            if (font != null)
            {
                paper.Box($"c_err_{leafId}")
                    .PositionType(PositionType.SelfDirected).Position(8, 8)
                    .Size(MathF.Max(40f, w - 16f), MathF.Max(28f, MathF.Min(ch - 16f, 96f)))
                    .BackgroundColor(theme.Red.C100)
                    .BorderColor(theme.Red.C500).BorderWidth(1).Rounded(4f)
                    .Padding(8, 8, 6, 6)
                    .Text($"[{panel.Title}] OnGUI error: {msg}", font)
                    .TextColor(theme.Red.C700).FontSize(11f)
                    .Alignment(TextAlignment.MiddleLeft).IsNotInteractable();
            }
        }
    }

    private static bool IsIsolatablePanelException(Exception ex)
    {
        if (ex is OutOfMemoryException or StackOverflowException)
            return false;
        if (ex is InvalidOperationException ioe && (
                ioe.Message.Contains("ErrorDeviceLost", StringComparison.OrdinalIgnoreCase) ||
                ioe.Message.Contains("device loss", StringComparison.OrdinalIgnoreCase)))
            return false;
        return true;
    }

    private void DrawWindowChrome(Paper paper, float x, float y, float width,
        OrigamiTheme theme, OrigamiMetrics metrics)
    {
        DockWindowChrome? chrome = WindowChrome;
        if (chrome == null) return;

        float size = metrics.TabBarHeight;
        float startX = x + width - size * 3f;
        paper.Box("dock_native_chrome_bg")
            .PositionType(PositionType.SelfDirected)
            .Position(startX, y)
            .Size(size * 3f, size)
            .IsNotInteractable()
            .BackgroundColor(theme.Neutral.C300);

        DrawWindowChromeButton(paper, chrome, WindowChromeButton.Minimize,
            "dock_native_minimize", startX, y, size, theme);
        DrawWindowChromeButton(paper, chrome, WindowChromeButton.Maximize,
            "dock_native_maximize", startX + size, y, size, theme);
        DrawWindowChromeButton(paper, chrome, WindowChromeButton.Close,
            "dock_native_close", startX + size * 2f, y, size, theme);
    }

    private static void DrawTabScrollButton(Paper paper, string id, float x, float y,
        float width, float height, DockNode node, int delta, float contentWidth, float viewportWidth,
        OrigamiTheme theme, IOrigamiIcon? icon)
    {
        OrigamiDockTabScrollStyle? style = theme.DockTabScroll;
        var themedIcon = style?.Icons.GetArrow(delta > 0, paper.DpiScale);
        if (themedIcon != null) icon = themedIcon;
        Color iconColor = theme.Ink.C300;
        var button = paper.Box(id)
            .PositionType(PositionType.SelfDirected)
            .Position(x, y)
            .Size(width, height)
            .BackgroundColor(style?.Background ?? Color.FromArgb(0, 0, 0, 0))
            .Hovered.BackgroundColor(style?.HoverBackground ?? OrigamiTheme.WithAlpha(Color.White, 18)).End()
            .OnPress((node, delta, contentWidth, viewportWidth), static (state, e) =>
        {
            e.StopPropagation();
            state.node.DockTabScrollOffset = StepDockTabScroll(
                state.node.DockTabScrollOffset, state.delta, state.contentWidth, state.viewportWidth);
        })
        .OnHeld((node, delta, contentWidth, viewportWidth, paper), static (state, e) =>
        {
            e.StopPropagation();
            // Paper dispatches OnHeld on the mouse-down frame too; the press callback above already
            // applies Unity's immediate 20px step, so begin the 500px/s repeat on the next frame.
            if (!state.paper.IsPointerPressed(PaperMouseBtn.Left))
            {
                float delta = state.delta * DockTabScrollSpeed * state.paper.DeltaTime;
                state.node.DockTabScrollOffset = StepDockTabScroll(
                    state.node.DockTabScrollOffset, delta, state.contentWidth, state.viewportWidth);
            }
        })
        .OnRelease(static e => e.StopPropagation())
        .Cursor(PaperCursor.Pointer);

        button.OnPostLayout((handle, rect) => paper.Draw(ref handle, (canvas, r) =>
        {
            if (style is { } scrollStyle)
                canvas.RectFilled((float)r.Min.X, (float)r.Max.Y - 1f, (float)r.Size.X, 1f,
                    Color32.FromArgb(scrollStyle.BottomBorder.A, scrollStyle.BottomBorder.R,
                        scrollStyle.BottomBorder.G, scrollStyle.BottomBorder.B));
            if (icon == null) return;
            float size = MathF.Min(style?.IconSize ?? 12f, MathF.Min((float)r.Size.X, (float)r.Size.Y));
            var center = (r.Min + r.Max) * 0.5f;
            var halfSize = new Float2(size * 0.5f, size * 0.5f);
            icon.Draw(canvas, new Rect(center - halfSize, center + halfSize),
                themedIcon != null ? Color.White : iconColor);
        }));
    }

    private static void DrawWindowChromeButton(Paper paper, DockWindowChrome chrome,
        WindowChromeButton kind, string id, float x, float y, float size, OrigamiTheme theme)
    {
        Color hover = kind == WindowChromeButton.Close
            ? OrigamiTheme.WithAlpha(theme.Red.C500, 190)
            : OrigamiTheme.WithAlpha(theme.Primary.C500, 58);
        paper.Box(id)
            .PositionType(PositionType.SelfDirected)
            .Position(x, y)
            .Size(size, size)
            .Hovered.BackgroundColor(hover).End()
            .OnClick((chrome, kind), (captured, e) =>
            {
                e.StopPropagation();
                switch (captured.kind)
                {
                    case WindowChromeButton.Minimize: captured.chrome.Minimize?.Invoke(); break;
                    case WindowChromeButton.Maximize: captured.chrome.ToggleMaximize?.Invoke(); break;
                    case WindowChromeButton.Close: captured.chrome.Close?.Invoke(); break;
                }
            })
            .Cursor(PaperCursor.Pointer)
            .OnPostLayout((handle, rect) => paper.Draw(ref handle, (canvas, r) =>
            {
                float cx = (float)(r.Min.X + r.Size.X * 0.5f);
                float cy = (float)(r.Min.Y + r.Size.Y * 0.5f);
                float half = MathF.Max(3.5f, size * 0.15f);
                canvas.SaveState();
                canvas.SetStrokeColor(theme.Ink.C500);
                canvas.SetStrokeWidth(1.25f);
                canvas.SetStrokeCap(EndCapStyle.Round);
                canvas.BeginPath();
                switch (kind)
                {
                    case WindowChromeButton.Minimize:
                        canvas.MoveTo(cx - half, cy + half * 0.55f);
                        canvas.LineTo(cx + half, cy + half * 0.55f);
                        break;
                    case WindowChromeButton.Maximize:
                        if (chrome.IsMaximized?.Invoke() == true)
                        {
                            canvas.Rect(cx - half + 2f, cy - half - 1f, half * 2f - 1f, half * 2f - 1f);
                            canvas.Rect(cx - half - 1f, cy - half + 2f, half * 2f - 1f, half * 2f - 1f);
                        }
                        else
                        {
                            canvas.Rect(cx - half, cy - half, half * 2f, half * 2f);
                        }
                        break;
                    case WindowChromeButton.Close:
                        canvas.MoveTo(cx - half, cy - half);
                        canvas.LineTo(cx + half, cy + half);
                        canvas.MoveTo(cx + half, cy - half);
                        canvas.LineTo(cx - half, cy + half);
                        break;
                }
                canvas.Stroke();
                canvas.RestoreState();
            }));
    }

    private enum WindowChromeButton
    {
        Minimize,
        Maximize,
        Close,
    }

    // ================================================================
    //  FLOATING WINDOWS
    // ================================================================

    private const float ResizeHandleSize = 3f;
    private const float ResizeCornerSize = 8f;
    private const float MinWindowWidth = 150f;
    private const float MinWindowHeight = 80f;

    private void DrawFloatingWindow(Paper paper, FloatingWindow fw, int index,
                                     OrigamiTheme theme, OrigamiMetrics m, OrigamiIcons icons, FontFile? font)
    {
        Float2 declared = NodeMinimum(fw.Node);
        if (declared.X > 0 || declared.Y > 0)
        {
            Float2 minimum = FloatingMinimum(fw.Node);
            fw.Size = new Float2(MathF.Max(minimum.X, fw.Size.X), MathF.Max(minimum.Y, fw.Size.Y));
        }
        using (paper.Box($"fw_{index}")
            .PositionType(PositionType.SelfDirected)
            .Position(fw.Position.X, fw.Position.Y)
            .Size(fw.Size.X, fw.Size.Y)
            .OnClick(index, (idx, e) => BringToFront(idx))
            .Enter())
        {
            DrawNodeTree(paper, fw.Node, null, 0, 0, fw.Size.X, fw.Size.Y, fw, theme, m, icons, font);

            // Resize handles
            float w = fw.Size.X, h = fw.Size.Y;
            float s = ResizeHandleSize;
            float cs = ResizeCornerSize;

            // Edges
            ResizeHandle(paper, $"fw_r_{index}", fw, w - s, cs, s, h - cs * 2, true, false, false, false);
            ResizeHandle(paper, $"fw_b_{index}", fw, cs, h - s, w - cs * 2, s, false, true, false, false);
            ResizeHandle(paper, $"fw_l_{index}", fw, 0, cs, s, h - cs * 2, false, false, true, false);
            ResizeHandle(paper, $"fw_t_{index}", fw, cs, 0, w - cs * 2, s, false, false, false, true);

            // Corners (slightly larger hit area)
            ResizeHandle(paper, $"fw_br_{index}", fw, w - cs, h - cs, cs, cs, true, true, false, false);
            ResizeHandle(paper, $"fw_bl_{index}", fw, 0, h - cs, cs, cs, false, true, true, false);
            ResizeHandle(paper, $"fw_tr_{index}", fw, w - cs, 0, cs, cs, true, false, false, true);
            ResizeHandle(paper, $"fw_tl_{index}", fw, 0, 0, cs, cs, false, false, true, true);
        }
    }

    private void ResizeHandle(Paper paper, string id, FloatingWindow fw,
                               float x, float y, float w, float h,
                               bool right, bool bottom, bool left, bool top)
    {
        paper.Box(id)
            .PositionType(PositionType.SelfDirected)
            .Position(x, y).Size(w, h)
            .Hovered.BackgroundColor(Color.FromArgb(60, 51, 122, 183)).End()
            .OnDragging(fw, (captured, e) =>
            {
                Float2 delta = e.Delta;
                Float2 minimum = FloatingMinimum(captured.Node);

                if (right)
                    captured.Size = new Float2(Math.Max(minimum.X, captured.Size.X + delta.X), captured.Size.Y);

                if (bottom)
                    captured.Size = new Float2(captured.Size.X, Math.Max(minimum.Y, captured.Size.Y + delta.Y));

                if (left)
                {
                    float newW = Math.Max(minimum.X, captured.Size.X - delta.X);
                    float actualDelta = captured.Size.X - newW;
                    captured.Position += new Float2(actualDelta, 0);
                    captured.Size = new Float2(newW, captured.Size.Y);
                }

                if (top)
                {
                    float newH = Math.Max(minimum.Y, captured.Size.Y - delta.Y);
                    float actualDelta = captured.Size.Y - newH;
                    captured.Position += new Float2(0, actualDelta);
                    captured.Size = new Float2(captured.Size.X, newH);
                }
            })
            .Cursor(ResizeCursorFor(right, bottom, left, top));
    }

    // Diagonal cursors: NW-SE runs top-left/bottom-right, NE-SW runs top-right/bottom-left.
    private static PaperCursor ResizeCursorFor(bool right, bool bottom, bool left, bool top)
    {
        bool horiz = left || right, vert = top || bottom;
        if (horiz && vert)
            return ((top && left) || (bottom && right)) ? PaperCursor.ResizeNWSE : PaperCursor.ResizeNESW;
        return horiz ? PaperCursor.ResizeHorizontal : PaperCursor.ResizeVertical;
    }

    private void BringToFront(int index)
    {
        if (index < 0 || index >= FloatingWindows.Count) return;
        var fw = FloatingWindows[index];
        FloatingWindows.RemoveAt(index);
        FloatingWindows.Add(fw);
    }

    // ================================================================
    //  DOCK ZONE
    // ================================================================

    private void ComputeHoveredZone(Paper paper, OrigamiMetrics m)
    {
        Float2 mouse = paper.PointerPos;

        // Floating windows are drawn on top -> check them front-to-back first. A window under the cursor
        // captures the hover, so the root (and any window behind it) is ignored.
        for (int i = FloatingWindows.Count - 1; i >= 0; i--)
        {
            var fw = FloatingWindows[i];
            if (fw == _dragSourceWindow) continue;   // the window we're dragging follows the cursor; ignore it
            if (!Hit(mouse, fw.Position.X, fw.Position.Y, fw.Size.X, fw.Size.Y)) continue;
            HoverLeaves(mouse, m, fw);
            return;   // block fall-through even if the cursor sits on a splitter gap inside the window
        }

        // Root edge zones (dock to the outer edges of the whole space).
        float edgeW = m.IndicatorSize + m.IndicatorGap;
        float bx = _dockSpaceBounds.Min.X, by = _dockSpaceBounds.Min.Y;
        float bw = _dockSpaceBounds.Size.X, bh = _dockSpaceBounds.Size.Y;
        if (mouse.X >= bx && mouse.X <= bx + bw && mouse.Y >= by && mouse.Y <= by + bh)
        {
            if (mouse.Y >= by && mouse.Y <= by + edgeW) { _rootHoveredZone = DockZone.RootTop; return; }
            if (mouse.Y >= by + bh - edgeW && mouse.Y <= by + bh) { _rootHoveredZone = DockZone.RootBottom; return; }
            if (mouse.X >= bx && mouse.X <= bx + edgeW) { _rootHoveredZone = DockZone.RootLeft; return; }
            if (mouse.X >= bx + bw - edgeW && mouse.X <= bx + bw) { _rootHoveredZone = DockZone.RootRight; return; }
        }
        _rootHoveredZone = DockZone.None;

        // Root leaves.
        HoverLeaves(mouse, m, null);
    }

    // Resolve the hovered leaf + zone among the leaves owned by <paramref name="owner"/> (null = root tree):
    // tab-bar insertion takes priority, then the center/edge dock indicators.
    private void HoverLeaves(Float2 mouse, OrigamiMetrics m, FloatingWindow? owner)
    {
        foreach (var (node, tb) in _tabBars)
        {
            if (_leafOwner.GetValueOrDefault(node) != owner || node == _dragSourceNode) continue;
            if (!Hit(mouse, (float)tb.Bar.Min.X, (float)tb.Bar.Min.Y, (float)tb.Bar.Size.X, (float)tb.Bar.Size.Y)) continue;
            var edges = tb.Edges;
            int idx = tb.FirstTabIndex + edges.Length - 1;
            float caret = edges[edges.Length - 1];
            for (int t = 0; t < edges.Length - 1; t++)
            {
                float mid = (edges[t] + edges[t + 1]) / 2f;
                if (mouse.X < mid) { idx = tb.FirstTabIndex + t; caret = edges[t]; break; }
            }
            _hoveredLeaf = node;
            _hoveredLeafRect = _leafRects.TryGetValue(node, out var lr) ? lr : tb.Bar;
            _hoveredZone = DockZone.Tab;
            _hoveredTabIndex = idx;
            _hoveredTabCaretX = caret;
            return;
        }

        foreach (var (node, rect) in _leafRects)
        {
            if (_leafOwner.GetValueOrDefault(node) != owner) continue;
            if (_dragSourceWindow != null && _dragSourceNode == node) continue;
            if (mouse.X < rect.Min.X || mouse.X > rect.Max.X || mouse.Y < rect.Min.Y || mouse.Y > rect.Max.Y) continue;
            _hoveredLeaf = node;
            _hoveredLeafRect = rect;
            float cx = rect.Min.X + rect.Size.X / 2;
            float cy = rect.Min.Y + rect.Size.Y / 2;
            // Floating windows stay single-leaf (tabs only) — offer just the center (add-as-tab), no split.
            _hoveredZone = GetZoneFromIndicator(mouse, cx, cy, m, centerOnly: owner != null);
            return;
        }
    }

    private DockZone GetZoneFromIndicator(Float2 mouse, float cx, float cy, OrigamiMetrics m, bool centerOnly = false)
    {
        float s = m.IndicatorSize, g = m.IndicatorGap, hs = s / 2;
        if (Hit(mouse, cx - hs, cy - hs, s, s)) return DockZone.Center;
        if (centerOnly) return DockZone.None;
        if (Hit(mouse, cx - hs, cy - hs - g - s, s, s)) return DockZone.Top;
        if (Hit(mouse, cx - hs, cy + hs + g, s, s)) return DockZone.Bottom;
        if (Hit(mouse, cx - hs - g - s, cy - hs, s, s)) return DockZone.Left;
        if (Hit(mouse, cx + hs + g, cy - hs, s, s)) return DockZone.Right;
        return DockZone.None;
    }

    private static bool Hit(Float2 p, float x, float y, float w, float h)
        => p.X >= x && p.X <= x + w && p.Y >= y && p.Y <= y + h;

    // A vertical accent caret marking where a dragged tab will be inserted in the hovered tab bar.
    private void DrawTabInsertionCaret(Paper paper, OrigamiTheme theme)
    {
        if (_hoveredLeaf == null || !_tabBars.TryGetValue(_hoveredLeaf, out var tb)) return;
        float barTop = (float)tb.Bar.Min.Y;
        float barH = (float)tb.Bar.Size.Y;
        paper.Box("tab_caret")
            .PositionType(PositionType.SelfDirected)
            .Position(_hoveredTabCaretX - 1.5f, barTop + 2)
            .Size(3, barH - 4)
            .Layer(Layer.Topmost)
            .IsNotInteractable()
            .Rounded(1.5f)
            .BackgroundColor(theme.DockTabs?.DragIndicator ?? theme.Primary.C500);
    }

    // ================================================================
    //  INDICATORS + PREVIEW
    // ================================================================

    private void DrawDockIndicators(Paper paper, OrigamiMetrics m, OrigamiIcons icons, FontFile? font)
    {
        // Animated drop preview runs every frame so fade-out + snap-on-reappear works.
        DrawDropPreview(paper, m);

        if (_hoveredLeaf == null) return;
        var rect = _hoveredLeafRect;
        float cx = rect.Min.X + rect.Size.X / 2, cy = rect.Min.Y + rect.Size.Y / 2;
        float s = m.IndicatorSize, g = m.IndicatorGap, hs = s / 2;

        var theme = Origami.Current;
        var bg = Color.FromArgb(85, theme.Blue.C400);
        var hi = Color.FromArgb(85, theme.Blue.C500);
        var bd = Color.FromArgb(85, theme.Blue.C600);

        Ind(paper, "di_c", cx - hs, cy - hs, s, _hoveredZone == DockZone.Center ? hi : bg, bd, icons.Duplicate, font);

        // Floating windows stay single-leaf (add-as-tab only), so don't offer the split arrows.
        if (_leafOwner.GetValueOrDefault(_hoveredLeaf) != null) return;

        Ind(paper, "di_t", cx - hs, cy - hs - g - s, s, _hoveredZone == DockZone.Top ? hi : bg, bd, icons.ArrowUp, font);
        Ind(paper, "di_b", cx - hs, cy + hs + g, s, _hoveredZone == DockZone.Bottom ? hi : bg, bd, icons.ArrowDown, font);
        Ind(paper, "di_l", cx - hs - g - s, cy - hs, s, _hoveredZone == DockZone.Left ? hi : bg, bd, icons.ArrowLeft, font);
        Ind(paper, "di_r", cx + hs + g, cy - hs, s, _hoveredZone == DockZone.Right ? hi : bg, bd, icons.ArrowRight, font);
    }

    private void DrawRootDockIndicators(Paper paper, OrigamiMetrics m, OrigamiTheme theme)
    {
        if (_rootHoveredZone == DockZone.None) return;

        float bx = _dockSpaceBounds.Min.X, by = _dockSpaceBounds.Min.Y;
        float bw = _dockSpaceBounds.Size.X, bh = _dockSpaceBounds.Size.Y;
        float stripSize = m.IndicatorSize + m.IndicatorGap;

        float hx = bx, hy = by, hw = bw, hh = bh;
        switch (_rootHoveredZone)
        {
            case DockZone.RootTop: hh = stripSize; break;
            case DockZone.RootBottom: hy = by + bh - stripSize; hh = stripSize; break;
            case DockZone.RootLeft: hw = stripSize; break;
            case DockZone.RootRight: hx = bx + bw - stripSize; hw = stripSize; break;
        }

        paper.Box("root_dock_highlight")
            .PositionType(PositionType.SelfDirected)
            .Position(hx, hy).Size(hw, hh)
            .IsNotInteractable()
            .BackgroundColor(Color.FromArgb(60, theme.Blue.C400))
            .BorderColor(Color.FromArgb(120, theme.Blue.C500)).BorderWidth(2);

        // Also run the drop preview animation for root zones
        DrawDropPreview(paper, m);
    }

    private void Ind(Paper paper, string id, float x, float y, float s, Color bg, Color bd, IOrigamiIcon? icon, FontFile? font)
    {
        var inkNearWhite = Origami.Current.Ink.C500;
        var iconCol = Color.FromArgb(230, inkNearWhite.R, inkNearWhite.G, inkNearWhite.B);
        paper.Box(id).PositionType(PositionType.SelfDirected).Position(x, y).Size(s, s)
            .BackgroundColor(bg).BorderColor(bd).BorderWidth(1).Rounded(4)
            .OnPostLayout((h, r) => paper.Draw(ref h, (canvas, rr) =>
            {
                float inset = (float)rr.Size.X * 0.28f;
                var inner = new Rect(new Float2(rr.Min.X + inset, rr.Min.Y + inset), new Float2(rr.Max.X - inset, rr.Max.Y - inset));
                icon?.Draw(canvas, inner, iconCol);
            }));
    }

    private void DrawDropPreview(Paper paper, OrigamiMetrics m)
    {
        // Compute the target rect this frame, or null when no zone is hovered.
        Rect? target = null;

        // Check root zones first
        if (_rootHoveredZone != DockZone.None)
        {
            float bx = _dockSpaceBounds.Min.X, by = _dockSpaceBounds.Min.Y;
            float bw = _dockSpaceBounds.Size.X, bh = _dockSpaceBounds.Size.Y;
            float hx = bx, hy = by, hw = bw, hh = bh;
            switch (_rootHoveredZone)
            {
                case DockZone.RootTop: hh *= 0.25f; break;
                case DockZone.RootBottom: hy += hh * 0.75f; hh *= 0.25f; break;
                case DockZone.RootLeft: hw *= 0.25f; break;
                case DockZone.RootRight: hx += hw * 0.75f; hw *= 0.25f; break;
            }
            target = new Rect(new Float2(hx, hy), new Float2(hx + hw, hy + hh));
        }
        else if (_hoveredLeaf != null && _hoveredZone != DockZone.None)
        {
            var r = _hoveredLeafRect;
            float hx = r.Min.X, hy = r.Min.Y, hw = r.Size.X, hh = r.Size.Y;
            switch (_hoveredZone)
            {
                case DockZone.Top: hh *= 0.5f; break;
                case DockZone.Bottom: hy += hh * 0.5f; hh *= 0.5f; break;
                case DockZone.Left: hw *= 0.5f; break;
                case DockZone.Right: hx += hw * 0.5f; hw *= 0.5f; break;
            }
            target = new Rect(new Float2(hx, hy), new Float2(hx + hw, hy + hh));
        }

        // Exponential smoothing frame-rate independent. `tMove` follows the target rect;
        // `tAlpha` fades the preview in/out. The chosen rates feel snappy (~120ms to settle)
        // without the perceptible lag of a slower interpolation.
        float dt = MathF.Max(0f, _lastDeltaTime);
        float tMove = 1f - MathF.Exp(-dt * 18f);
        float tAlpha = 1f - MathF.Exp(-dt * 20f);

        if (target.HasValue)
        {
            if (!_previewVisible)
            {
                // Fully hidden -> snap to target on first appearance. The user sees the preview
                // arrive at the right zone immediately; subsequent zone changes animate.
                _previewRect = target.Value;
                _previewVisible = true;
            }
            else
            {
                _previewRect = LerpRect(_previewRect, target.Value, tMove);
            }
            _previewAlpha += (1f - _previewAlpha) * tAlpha;
        }
        else
        {
            _previewAlpha += (0f - _previewAlpha) * tAlpha;
            if (_previewAlpha < 0.01f)
            {
                _previewAlpha = 0f;
                _previewVisible = false;
            }
        }

        if (_previewAlpha <= 0.01f) return;

        int fillA = (int)(40f * _previewAlpha);
        int borderA = (int)(120f * _previewAlpha);
        paper.Box("drop_preview")
            .PositionType(PositionType.SelfDirected)
            .Position((float)_previewRect.Min.X, (float)_previewRect.Min.Y)
            .Size((float)_previewRect.Size.X, (float)_previewRect.Size.Y)
            .IsNotInteractable()
            .BackgroundColor(Color.FromArgb(fillA, 51, 122, 183))
            .BorderColor(Color.FromArgb(borderA, 51, 122, 183)).BorderWidth(2);
    }

    private static Rect LerpRect(Rect a, Rect b, float t)
    {
        float minX = (float)(a.Min.X + (b.Min.X - a.Min.X) * t);
        float minY = (float)(a.Min.Y + (b.Min.Y - a.Min.Y) * t);
        float maxX = (float)(a.Max.X + (b.Max.X - a.Max.X) * t);
        float maxY = (float)(a.Max.Y + (b.Max.Y - a.Max.Y) * t);
        return new Rect(new Float2(minX, minY), new Float2(maxX, maxY));
    }

    // ================================================================
    //  DROP
    // ================================================================

    private void ExecuteDrop(OrigamiMetrics m)
    {
        if (_draggedPanel == null || _dragSourceNode == null) return;

        // Handle root-level docking
        if (_rootHoveredZone != DockZone.None)
        {
            // Remove tab from source
            int srcIdx = _dragSourceNode.Tabs!.IndexOf(_draggedPanel);
            if (srcIdx < 0) return;
            _dragSourceNode.RemoveTab(srcIdx);

            // Create new leaf with the panel
            var newLeaf = DockNode.Leaf(_draggedPanel);

            // Split at root level with 25/75 ratio
            SplitDirection dir;
            bool newFirst;
            switch (_rootHoveredZone)
            {
                case DockZone.RootLeft:
                    dir = SplitDirection.Horizontal;
                    newFirst = true;
                    break;
                case DockZone.RootRight:
                    dir = SplitDirection.Horizontal;
                    newFirst = false;
                    break;
                case DockZone.RootTop:
                    dir = SplitDirection.Vertical;
                    newFirst = true;
                    break;
                case DockZone.RootBottom:
                    dir = SplitDirection.Vertical;
                    newFirst = false;
                    break;
                default:
                    return;
            }

            Root = DockNode.Split(dir, newFirst ? 0.25f : 0.75f,
                newFirst ? newLeaf : Root,
                newFirst ? Root : newLeaf);

            CleanupTree();
            return;
        }

        if (_hoveredLeaf != null && _hoveredZone != DockZone.None)
        {
            // Don't dock onto self
            if (_hoveredLeaf == _dragSourceNode) return;

            // Remove from source (which is always a floating window now)
            int srcIdx = _dragSourceNode.Tabs!.IndexOf(_draggedPanel);
            if (srcIdx < 0) return;
            _dragSourceNode.RemoveTab(srcIdx);

            // Dock it
            if (_hoveredZone == DockZone.Center)
                _hoveredLeaf.InsertTab(_draggedPanel);
            else if (_hoveredZone == DockZone.Tab)
                _hoveredLeaf.InsertTab(_draggedPanel, _hoveredTabIndex);   // between-tabs insert / reorder
            else
                SplitLeaf(_hoveredLeaf, _draggedPanel, _hoveredZone);

            CleanupTree();
        }
        // Otherwise: dropped on nothing -> floating window stays where it is
    }

    private void SplitLeaf(DockNode target, DockPanel panel, DockZone zone)
    {
        var newLeaf = DockNode.Leaf(panel);
        var dir = (zone == DockZone.Left || zone == DockZone.Right) ? SplitDirection.Horizontal : SplitDirection.Vertical;
        bool newFirst = zone == DockZone.Left || zone == DockZone.Top;
        var split = DockNode.Split(dir, 0.5f, newFirst ? newLeaf : target, newFirst ? target : newLeaf);
        ReplaceInTree(target, split);
    }

    // ================================================================
    //  TREE
    // ================================================================

    private void ReplaceInTree(DockNode target, DockNode replacement)
    {
        if (target.Parent != null)
        {
            target.Parent.ReplaceChild(target, replacement);
            replacement.Parent = target.Parent;
            return;
        }
        if (Root == target) { Root = replacement; return; }
        for (int i = 0; i < FloatingWindows.Count; i++)
            if (FloatingWindows[i].Node == target) { FloatingWindows[i].Node = replacement; return; }
    }

    private void CleanupTree()
    {
        Root = Cleanup(Root);
        for (int i = FloatingWindows.Count - 1; i >= 0; i--)
        {
            FloatingWindows[i].Node = Cleanup(FloatingWindows[i].Node);
            if (FloatingWindows[i].Node.IsLeaf && (FloatingWindows[i].Node.Tabs == null || FloatingWindows[i].Node.Tabs.Count == 0))
                FloatingWindows.RemoveAt(i);
        }
    }

    private DockNode Cleanup(DockNode node)
    {
        if (node.IsLeaf) return node;
        node.ChildA = Cleanup(node.ChildA!);
        node.ChildB = Cleanup(node.ChildB!);
        bool ae = node.ChildA.IsLeaf && (node.ChildA.Tabs == null || node.ChildA.Tabs.Count == 0);
        bool be = node.ChildB.IsLeaf && (node.ChildB.Tabs == null || node.ChildB.Tabs.Count == 0);
        if (ae && be) return DockNode.Leaf();
        if (ae) return node.ChildB;
        if (be) return node.ChildA;
        return node;
    }
}
