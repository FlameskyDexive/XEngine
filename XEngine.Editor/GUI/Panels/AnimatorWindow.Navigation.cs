using System;
using System.Collections.Generic;
using System.Drawing;
using XEngine.Animation;
using XEngine.Editor.AnimationEditor;
using XEngine.Editor.Core;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Runtime;

namespace XEngine.Editor.GUI.Panels;

public partial class AnimatorWindow
{
    private static long s_nextInspectorIdentity;
    private readonly long _inspectorIdentity = ++s_nextInspectorIdentity;
    private long _inspectorRevision;
    private int _navigationEpoch;
    private bool _sidebarCollapsed, _chromeClosed;
    private object? _navigationMenu;
    private GraphInspectorSelection? _graphInspectorSelection;
    private static readonly Color ToolbarSurface = Color.FromArgb(60, 60, 60), ToolbarLine = Color.FromArgb(35, 35, 35);
    private static readonly Color ToolbarHover = Color.FromArgb(70, 70, 70), ToolbarChecked = Color.FromArgb(80, 80, 80);
    private static readonly Color ToolbarInk = Color.FromArgb(196, 196, 196);

    private sealed class GraphInspectorSelection(AnimatorWindow owner, AnimatorController controller, long revision)
    {
        internal readonly AnimatorWindow Owner = owner;
        internal readonly AnimatorController Controller = controller;
        internal readonly long Revision = revision;
        internal bool IsCurrent => !Owner._chromeClosed && Owner._inspectorRevision == Revision && Controller is { IsDisposed: false }
            && ReferenceEquals(Owner._controller, Controller) && ReferenceEquals(Owner._graphInspectorSelection, this);
    }

    internal static bool ResolveInspectorSelection(object? active, out AnimatorWindow? owner, out string identity)
    {
        if (active is GraphInspectorSelection token)
        {
            owner = token.IsCurrent ? token.Owner : null;
            identity = token.Owner._inspectorIdentity + "_" + token.Revision;
            return true; // Retired tokens must not fall through into a generic object grid.
        }
        owner = ActiveInstance;
        identity = owner == null ? "none" : owner._inspectorIdentity + "_" + owner._inspectorRevision;
        return false;
    }

    private void PublishGraphInspectorSelection()
    {
        if (_chromeClosed || _controller is not { IsDisposed: false } controller) return;
        _graphInspectorSelection = new(this, controller, ++_inspectorRevision);
        Selection.Select(_graphInspectorSelection);
        BumpVisual();
    }

    private void ReleaseGraphInspectorSelection()
    {
        var previous = _graphInspectorSelection; _graphInspectorSelection = null;
        if (previous != null && ReferenceEquals(Selection.ActiveObject, previous)) Selection.Clear();
    }

    private void ClearGraphNavigationSelection()
    {
        _inspectorRevision++; _selectedStateNames.Clear(); _selectedStateName = null;
        _selectedTransitionNames.Clear(); _selectedTransitionName = null; _pinTransitionInspector = false;
        ResetTransitionListSelection();
        _graphSelectionSyncPending = false;
        _editingBlendTreeState = null; _ctrl.ClearSelection(); BumpVisual();
    }

    private void QueueGraphTransitionSelection(IReadOnlyList<string> names)
    {
        if (_graphDirty) RebuildGraphIfNeeded();
        var selected = new HashSet<string>(names);
        var edges = new List<GraphConnection>();
        for (int i = 0; i < _wires.Count; i++)
        {
            var wireNames = new List<string>();
            CollectTransitionNames(_wires[i].UserData, wireNames);
            bool match = false;
            for (int n = 0; n < wireNames.Count; n++)
                if (selected.Contains(wireNames[n])) { match = true; break; }
            if (match) edges.Add(_wires[i]);
        }
        _graphSelectionSyncPending = true;
        _ctrl.SelectEdges(edges);
    }

    public bool SidebarCollapsed
    {
        get => _sidebarCollapsed;
        set { if (_sidebarCollapsed == value) return; RetireNavigation(); _sidebarCollapsed = value; BumpVisual(); PersistLayout(); }
    }

    private void RetireNavigation()
    {
        RetireLayerInteraction(); RetireParameterInteraction();
        _navigationEpoch++;
        if (_navigationMenu != null) ContextMenu.CloseOwned(_navigationMenu);
        _navigationMenu = null;
    }

    private Func<bool> NavigationGuard()
    {
        int epoch = _navigationEpoch, layer = _selectedLayerIndex;
        var controller = _controller;
        return () => !_chromeClosed && epoch == _navigationEpoch && layer == _selectedLayerIndex
            && ReferenceEquals(controller, _controller) && controller is not { IsDisposed: true };
    }

    public override float HeaderWidth => 42;
    public override void OnHeaderContent(Paper paper, float width, float height)
    {
        var live = NavigationGuard();
        float button = Math.Min(20, Math.Max(0, width / 2));
        HeaderAction("anim_header_lock", "Lock", () =>
        { _locked = !_locked; RetireNavigation(); if (!_locked) TryLoadFromSelection(); });
        HeaderAction("anim_header_options", "Animator options", () => OpenNavigationMenu(paper, false));
        void HeaderAction(string id, string tooltip, Action action)
        {
            paper.Box(id).Size(button, Math.Min(20, Math.Max(0, height))).Rounded(3)
                .BackgroundColor(Color.Transparent).Hovered.BackgroundColor(ToolbarSurface).End()
                .Icon(paper, id == "anim_header_lock" ? (_locked ? AnimationIcons.LockClosed : AnimationIcons.LockOpen) : EditorIcons.EllipsisVertical_I, Color.White, size: 16)
                .Tooltip(tooltip)
                .OnClick(_ => { if (live()) action(); });
        }
    }

    private void ToolbarButton(Paper paper, string id, string text, float width, float height, bool active, Action action,
        string? tooltip = null)
    {
        var live = NavigationGuard();
        float buttonHeight = Math.Clamp(height, 0, 20);
        var button = paper.Box(id).Size(Math.Max(0, width), buttonHeight).Padding(5, 5, 1, 3)
            .BackgroundColor(active ? ToolbarChecked : ToolbarSurface).Hovered.BackgroundColor(ToolbarHover).End()
            .Text(text, EditorTheme.DefaultFont!).FontSize(12).TextColor(ToolbarInk)
            .Alignment(TextAlignment.MiddleCenter).TextTruncate().Tooltip(tooltip ?? text)
            .OnClick(_ => { if (live()) action(); });
        using (button.Enter())
        {
            paper.Box("left_line").PositionType(PositionType.SelfDirected).Position(0, 0)
                .Size(Math.Min(1, Math.Max(0, width)), buttonHeight).BackgroundColor(ToolbarLine).IsNotInteractable();
            paper.Box("right_line").PositionType(PositionType.SelfDirected).Position(Math.Max(0, width - 1), 0)
                .Size(Math.Min(1, Math.Max(0, width)), buttonHeight).BackgroundColor(ToolbarLine).IsNotInteractable();
        }
    }

    private void DrawSidebarToolbar(Paper paper, float width, float height)
    {
        using var scope = paper.Row("anim_side_toolbar").Size(width, height).Clip().BackgroundColor(ToolbarSurface).Enter();
        ToolbarButton(paper, "anim_side_layers", "Layers", 49, height, _sidebarTab == 0, () => SelectSidebarTab(0));
        ToolbarButton(paper, "anim_side_parameters", "Parameters", 78, height, _sidebarTab == 1, () => SelectSidebarTab(1));
        paper.Box("anim_side_spring").Size(Math.Max(0, width - 151), height).IsNotInteractable();
        DrawVisibility(paper, "anim_collapse", 24, height, true);
        DrawToolbarBottomLine(paper, width, height);
    }

    private void DrawVisibility(Paper paper, string id, float width, float height, bool visible)
    {
        var live = NavigationGuard();
        paper.Box(id).Size(width, height).BackgroundColor(ToolbarSurface)
            .Hovered.BackgroundColor(ToolbarHover).End().Tooltip(visible ? "Hide sidebar" : "Show sidebar")
            .OnClick(_ => { if (live()) SidebarCollapsed = visible; })
            .Icon(paper, visible ? AnimationIcons.EyeOn : AnimationIcons.EyeOff, Color.White, size: 16);
    }

    private static void DrawToolbarBottomLine(Paper paper, float width, float height)
    {
        paper.Box("bottom_line").PositionType(PositionType.SelfDirected)
            .Position(0, Math.Max(0, height - 1)).Size(width, Math.Min(1, height)).BackgroundColor(ToolbarLine).IsNotInteractable();
    }

    private void DrawToolbar(Paper paper, float width, float height, bool mini)
    {
        using var scope = paper.Row("anim_graph_toolbar").Size(width, height).Clip().BackgroundColor(ToolbarSurface).Enter();
        float restore = mini ? Math.Min(24, width) : 0;
        float liveWidth = Math.Min(width - restore, width < 180 ? 44 : 96);
        if (mini) DrawVisibility(paper, "anim_restore", restore, height, false);
        float crumbs = Math.Max(0, width - restore - liveWidth);
        using (paper.Row("anim_breadcrumbs").Size(crumbs, height).Clip().Enter())
        {
            if (_controller != null) DrawNavigationCrumbs(paper, crumbs, height, mini);
        }
        if (liveWidth > 0) ToolbarButton(paper, "anim_live_link", width < 180 ? "Live" : "Auto Live Link", liveWidth, height,
            _autoLiveLink, () => { AutoLiveLink = !AutoLiveLink; BumpVisual(); },
            "When enabled, auto focus on the current active state.");
        DrawToolbarBottomLine(paper, width, height);
    }

    private void DrawNavigationCrumbs(Paper paper, float width, float height, bool mini)
    {
        float remaining = width;
        string layerName = AnimatorControllerEditGraph.LayerName(_controller!, _selectedLayerIndex);
        int count = _smPath.Count + 1 + (_editingBlendTreeState != null ? 1 : 0);
        for (int i = 0; i < count && remaining > 0; i++)
        {
            int depth = i;
            string label = i == 0 ? layerName : i <= _smPath.Count ? _smPath[i - 1] : _editingBlendTreeState!;
            float measured = (float)paper.MeasureText(label, 12, EditorTheme.DefaultFont!).X + (i == 0 ? 16 : 20);
            float size = Math.Min(remaining, mini && i == 0 ? Math.Clamp(measured, 100, 200) : measured);
            var valid = NavigationGuard();
            var crumb = paper.Row("anim_crumb_" + i).Size(size, Math.Min(20, height)).Tooltip(label)
                .OnClick(_ =>
                {
                    if (!valid()) return;
                    if (mini && depth == 0) OpenNavigationMenu(paper, true);
                    else { CloseBlendTreeEditor(); NavigateToPath(depth); }
                });
            using (crumb.Enter())
            {
                // Native BreadCrumb draws its ordinary background independently of its label toggle.
                float overflowLeft = i == 0 ? 6 : 5;
                paper.Box("background").PositionType(PositionType.SelfDirected).Position(-overflowLeft, 0)
                    .Size(size + overflowLeft + 7, Math.Min(20, height)).IsNotInteractable()
                    .Icon(paper, i == 0 ? AnimationSurfaceIcon.BreadcrumbStart : AnimationSurfaceIcon.BreadcrumbSegment, Color.White);
                paper.Box("label").Size(size, Math.Min(20, height)).Padding(i == 0 ? 5 : 10, 11, 2, 2)
                    .Text(label, EditorTheme.DefaultFont!).FontSize(12).TextColor(Color.FromArgb(210, 210, 210))
                    .Alignment(TextAlignment.MiddleLeft).TextTruncate().IsNotInteractable();
            }
            remaining -= size;
        }
    }

    private void OpenNavigationMenu(Paper paper, bool layers)
    {
        RetireNavigation(); var valid = NavigationGuard(); var token = new object(); _navigationMenu = token;
        Action Guard(Action action) => () =>
        { if (valid() && ReferenceEquals(token, _navigationMenu) && ContextMenu.IsDispatchingFor(token)) action(); };
        ContextMenu.ShowOwned(paper, token, (float)paper.PointerPos.X, (float)paper.PointerPos.Y, menu =>
        {
            if (layers && _controller != null)
            {
                int count = AnimatorControllerEditGraph.EffectiveLayerCount(_controller);
                for (int i = 0; i < count; i++)
                {
                    int index = i; string name = AnimatorControllerEditGraph.LayerName(_controller, i);
                    menu.Item(name, Guard(() =>
                    { if (index < AnimatorControllerEditGraph.EffectiveLayerCount(_controller!) && name == AnimatorControllerEditGraph.LayerName(_controller!, index)) SelectLayer(index); }), on: i == _selectedLayerIndex);
                }
                return;
            }
            menu.Item("Frame All", Guard(_ctrl.FrameAll), enabled: _controller != null);
            menu.Item("Frame Selected", Guard(FrameSelected), enabled: _controller != null);
            menu.Item("Follow Transitions", Guard(() => FollowTransitions = !FollowTransitions), on: FollowTransitions, enabled: _controller != null);
            menu.Item("Save Controller", Guard(SaveController), enabled: _controller != null && !Application.IsPlaying);
        });
    }

    internal string ControllerStatusPath => (_controller?.AssetPath ?? "").Replace('\\', '/') is var path
        && path.StartsWith("Assets/", StringComparison.Ordinal) ? path[7..] : path;

    private void DrawGraphBottomBar(Paper paper, float width, float height)
    {
        using var scope = paper.Row("anim_graph_status").Size(width, height).Clip().Padding(0, 4, 4, 0)
            .BackgroundColor(Color.FromArgb(64, 64, 64)).Enter();
        string liveName = ResolveLiveAnimator()?.GameObject?.Name ?? "";
        float textHeight = Math.Max(0, height - 4);
        float liveWidth = Math.Min(width * .4f, (float)paper.MeasureText(liveName, 10, EditorTheme.DefaultFont!).X);
        paper.Box("anim_live_name").Size(liveWidth, textHeight).Text(liveName, EditorTheme.DefaultFont!).FontSize(10)
            .TextColor(Color.FromArgb(210, 210, 210)).Alignment(TextAlignment.MiddleLeft).TextTruncate().IsNotInteractable();
        paper.Box("anim_controller_path").Size(Math.Max(0, width - 4 - liveWidth), textHeight)
            .Text(ControllerStatusPath, EditorTheme.DefaultFont!).FontSize(10).TextColor(Color.FromArgb(210, 210, 210))
            .Alignment(TextAlignment.MiddleRight).TextTruncate().Tooltip(ControllerStatusPath).IsNotInteractable();
    }
}
