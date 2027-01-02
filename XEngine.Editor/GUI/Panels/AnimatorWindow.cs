// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;

using XEngine.Animation;
using XEngine.Editor.AnimationEditor;
using XEngine.Editor.Core;
using XEngine.Editor.GUI;
using XEngine.Editor.Theming;
using XEngine.Editor.Utils;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Quill;
using XEngine.Runtime;
using XEngine.Vector;

using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI.Panels;

/// <summary>
/// The Animator Window — a full state-machine editor for an <see cref="AnimatorController"/>. Uses the Origami
/// NodeGraph widget for drag/zoom/pan/connect/context-menu and a left-sidebar Layers|Parameters panel.
/// Graph selection is inspected in the shared Inspector.
/// </summary>
public partial class AnimatorWindow : DockPanel, IScriptReloadCleanup
{
    public override string Title => "Animator";
    public override string Icon => EditorIconBindings.PanelAnimator;

    private const float ToolbarHeight = AnimatorWindowChrome.ToolbarHeight;
    private const float SplitterSize = AnimatorWindowChrome.Splitter;
    private const float MinSidebar = AnimatorWindowChrome.MinSidebar;
    private const float MaxSidebar = 420f;
    private const float MinInspector = 80f;
    private const float MaxInspector = 360f;

    private AnimatorController? _controller;
    private AnimatorController.State? _graphDefaultState;
    private bool _subscribed;
    private bool _graphDirty = true;
    private bool _locked;
    private int _sidebarTab;
    private int _selectedLayerIndex;
    private int _selectedParamIndex = -1;
    private string? _selectedStateName;
    private readonly List<string> _selectedStateNames = new();
    private string? _selectedTransitionName;
    private readonly List<string> _selectedTransitionNames = new();
    private bool _pinTransitionInspector;
    private bool _graphSelectionSyncPending;
    private TransitionTimelineLayout.Hit _tlHit;
    private float _tlLastX;
    private string? _activeStateName;
    private string? _editingBlendTreeState;
    private float _blendPreviewParam;
    private float _blendPreviewParamY;
    private readonly float[] _blendWeightScratch = new float[16];
    private float _sidebarWidth = AnimatorWindowChrome.MinSidebar;
    private float _inspectorHeight = AnimationEditorChrome.InspectorHeight;
    private bool _layoutLoaded;
    private readonly List<string> _smPath = new();
    private bool _behaviourPicker;
    private static List<Type>? _behaviourTypes;

    // The inspector can be closed before reload, so panel cleanup alone is insufficient.
    [OnAssemblyUnload]
    internal static void ClearBehaviourTypes() => _behaviourTypes = null;

    private readonly List<GraphNode> _nodes = new();
    private readonly List<GraphConnection> _wires = new();
    private readonly NodeGraphController _ctrl = new();

    private const string EntryNodeId = "__entry__";
    private const string AnyStateNodeId = "__anystate__";
    private const string ExitNodeId = AnimatorController.ExitStateName;
    private const string UpNodeId = "__up__";
    private const string StateMachinePrefix = "__sm__";
    private const string InPort = "in";
    private const string OutPort = "out";

    private static readonly Color StateAccent = AnimationEditorChrome.StateAccent;
    private static readonly Color DefaultAccent = AnimationEditorChrome.DefaultAccent;
    private static readonly Color EntryAccent = AnimationEditorChrome.EntryAccent;
    private static readonly Color AnyStateAccent = AnimationEditorChrome.AnyStateAccent;
    private static readonly Color ExitAccent = AnimationEditorChrome.ExitAccent;
    private static readonly Color StateMachineAccent = AnimationEditorChrome.StateMachineAccent;
    private static readonly Color FlowColor = AnimationEditorChrome.FlowColor;
    private static readonly Color ActiveAccent = AnimationEditorChrome.ActiveAccent;

    public int SelectedLayerIndex => _selectedLayerIndex;
    public int SidebarTab => _sidebarTab;
    public void SelectSidebarTab(int tab)
    {
        if (_sidebarTab == tab) return;
        RetireNavigation(); _sidebarTab = tab; BumpVisual();
    }

    public void AddLayerNow()
    {
        if (_controller == null) return;
        AnimatorControllerEditGraph.AddLayer(_controller);
        _graphDirty = true;
    }
    public bool Locked => _locked;
    public NodeGraphController GraphController => _ctrl;
    public string? EditingBlendTreeState => _editingBlendTreeState;
    public IReadOnlyList<string> SelectedStateNames => _selectedStateNames;
    public IReadOnlyList<string> StateMachinePath => _smPath;
    public IReadOnlyList<string> SelectedTransitionNames => _selectedTransitionNames;
    public IReadOnlyList<GraphConnection> Wires => _wires;

    public int CountWires(string from, string to)
    {
        int n = 0;
        for (int i = 0; i < _wires.Count; i++)
        {
            if (_wires[i].FromNode == from && _wires[i].ToNode == to)
                n++;
        }
        return n;
    }

    public IReadOnlyList<string> WireTransitionNames(string from, string to)
    {
        var names = new List<string>();
        for (int i = 0; i < _wires.Count; i++)
        {
            GraphConnection w = _wires[i];
            if (w.FromNode != from || w.ToNode != to) continue;
            CollectTransitionNames(w.UserData, names);
        }
        return names;
    }

    public void RebuildGraphNow()
    {
        _graphDirty = true;
        RebuildGraphIfNeeded();
    }

    /// <summary>Selects a named transition so the inspector timeline is shown (tests / live capture).</summary>
    public bool SelectTransitionByName(string name)
    {
        if (FindTransition(name) == null) return false;
        _selectedTransitionNames.Clear();
        _selectedTransitionNames.Add(name);
        _selectedTransitionName = name;
        _selectedStateNames.Clear();
        _selectedStateName = null;
        ResetTransitionListSelection();
        _pinTransitionInspector = true;
        QueueGraphTransitionSelection(_selectedTransitionNames);
        PublishGraphInspectorSelection();
        return true;
    }

    public bool MoveTransition(string stateName, string transitionName, int delta)
    {
        if (_controller == null) return false;
        bool ok = AnimatorControllerEditGraph.MoveTransition(
            _controller, _selectedLayerIndex, _smPath, stateName, transitionName, delta);
        if (ok) _graphDirty = true;
        return ok;
    }
    public float SidebarWidth
    {
        get => _sidebarWidth;
        set => _sidebarWidth = ClampSidebar(value);
    }
    public float InspectorHeight
    {
        get => _inspectorHeight;
        set => _inspectorHeight = ClampInspector(value);
    }

    public override bool SerializeState(JsonObject state)
    {
        state["sidebarWidth"] = _sidebarWidth;
        state["inspectorHeight"] = _inspectorHeight;
        state["sidebarCollapsed"] = _sidebarCollapsed;
        return true;
    }

    public override void RestoreState(JsonObject state)
    {
        if (state.TryGetPropertyValue("sidebarWidth", out JsonNode? sw) && sw is JsonValue sv && sv.TryGetValue(out float sidebar))
            _sidebarWidth = ClampSidebar(sidebar);
        if (state.TryGetPropertyValue("inspectorHeight", out JsonNode? ih) && ih is JsonValue iv && iv.TryGetValue(out float inspector))
            _inspectorHeight = ClampInspector(inspector);
        if (state["sidebarCollapsed"] is JsonValue cv && cv.TryGetValue(out bool collapsed)) _sidebarCollapsed = collapsed;
        _layoutLoaded = true;
    }

    public void OnScriptReloadCleanup()
    {
        if (_subscribed) { Selection.OnSelectionChanged -= TryLoadFromSelection; Undo.OnUndoRedo -= OnAnimatorUndoRedo; _subscribed = false; }
        RetireNavigation(); ReleaseGraphInspectorSelection();
        _behaviourTypes = null;
        _behaviourPicker = false;
        DisposePaintRegions();
        PublishContinuousPresent(false, ref _countedContinuous);
        SetController(null);
    }

    public override void OnClosed()
    {
        _chromeClosed = true; RetireNavigation(); ReleaseGraphInspectorSelection();
        DisposePaintRegions();
        PublishContinuousPresent(false, ref _countedContinuous);
        if (_subscribed) { Selection.OnSelectionChanged -= TryLoadFromSelection; Undo.OnUndoRedo -= OnAnimatorUndoRedo; _subscribed = false; }
        if (ReferenceEquals(ActiveInstance, this)) ActiveInstance = null;
    }

    /// <summary>Live instance for cross-panel hooks (shared Inspector renders graph selection).</summary>
    public static AnimatorWindow? ActiveInstance { get; private set; }

    /// <summary>
    /// Whether the shared Inspector should render THIS window's graph selection (a state,
    /// transition, or multi-selection) instead of the global selection: true when nothing else
    /// is selected, or when the current selection is still this window's own .controller asset —
    /// i.e. the user browsed here through the project grid and is now inspecting nodes.
    /// </summary>
    public bool OwnsInspectorContext(object? active)
    {
        if (active is GraphInspectorSelection token) return token.IsCurrent && ReferenceEquals(token.Owner, this);
        if (_chromeClosed || _controller is { IsDisposed: true }) return false;
        if (_controller == null) return active == null;
        if (active == null) return true;
        if (active is ContentItem ci)
        {
            if (_controller.AssetID != Guid.Empty && ci.Guid == _controller.AssetID) return true;
            if (!string.IsNullOrEmpty(ci.RelativePath) && ci.RelativePath == _controller.AssetPath) return true;
        }
        return false;
    }

    /// <summary>
    /// Draws the current graph-selection inspector Unity-style (state properties / transition /
    /// multi-selection). Returns false when there is no live selection to draw.
    /// </summary>
    public bool TryDrawSelectionInspector(Paper paper, float w)
        => TryDrawSelectionInspector(paper, w, null);

    internal bool TryDrawSelectionInspector(Paper paper, float w, Func<bool>? presentationIsCurrent)
    {
        if (_chromeClosed || _controller is not { IsDisposed: false }) return false;
        Undo.Snapshot(_controller);

        if (_selectedStateNames.Count > 1 && _selectedTransitionName == null)
        {
            Origami.Label(paper, "anim_ins_multi", $"{_selectedStateNames.Count} states selected").Show();
            return true;
        }
        if (_selectedTransitionName != null)
        {
            var t = FindTransition(_selectedTransitionName);
            if (t != null)
            {
                string[]? selectedTransitionSnapshot = _selectedTransitionNames.Count > 1
                    ? _selectedTransitionNames.ToArray()
                    : null;
                using (paper.Column("anim_ins_transition_selection").Width(w).Height(UnitValue.Auto).Enter())
                {
                    if (selectedTransitionSnapshot != null)
                        DrawTransitionGroup(paper, w, presentationIsCurrent, selectedTransitionSnapshot);
                    var target = new TransitionInspectorTarget(this, paper, t.Name, t, presentationIsCurrent, selectedTransitionSnapshot);
                    if (target.IsCurrent) DrawTransitionInspector(paper, w, target);
                }
                return true;
            }
        }
        if (_selectedStateName != null)
        {
            var s = FindStateByName(_selectedStateName);
            if (s != null) { DrawStateInspector(paper, w, s, presentationIsCurrent); return true; }
        }
        return false;
    }

    public void SetController(AnimatorController? controller)
    {
        RetireNavigation(); ReleaseGraphInspectorSelection(); _inspectorRevision++;
        _controller = controller;
        _selectedLayerIndex = 0;
        _selectedParamIndex = -1;
        _selectedStateName = null;
        _selectedStateNames.Clear();
        _selectedTransitionName = null;
        _selectedTransitionNames.Clear();
        ResetTransitionListSelection();
        _graphSelectionSyncPending = false;
        _editingBlendTreeState = null;
        _smPath.Clear();
        _ctrl.ClearSelection();
        _graphDirty = true;
        TrackLayerSelection();
        BumpContent();
        BumpVisual();
    }

    public AnimatorController? Controller => _controller;

    public void SelectLayer(int layer)
    {
        if (_controller == null) return;
        int next = AnimatorControllerEditGraph.ClampLayer(_controller, layer);
        if (next == _selectedLayerIndex) return;
        RetireNavigation(); _inspectorRevision++;
        _selectedLayerIndex = next;
        TrackLayerSelection();
        _selectedStateName = null;
        _selectedStateNames.Clear();
        _selectedTransitionName = null;
        _selectedTransitionNames.Clear();
        ResetTransitionListSelection();
        _graphSelectionSyncPending = false;
        _editingBlendTreeState = null;
        _smPath.Clear();
        _ctrl.ClearSelection();
        _graphDirty = true;
    }

    public bool DrillInto(string stateMachineName)
    {
        if (_controller == null || string.IsNullOrEmpty(stateMachineName)) return false;
        var parent = AnimatorControllerEditGraph.Machine(_controller, _selectedLayerIndex, _smPath);
        if (AnimatorControllerEditGraph.FindChild(parent, stateMachineName) == null)
            return false;
        RetireNavigation(); ClearGraphNavigationSelection();
        _smPath.Add(stateMachineName);
        _graphDirty = true;
        return true;
    }

    public bool NavigateUp()
    {
        if (_smPath.Count == 0) return false;
        RetireNavigation(); ClearGraphNavigationSelection();
        _smPath.RemoveAt(_smPath.Count - 1);
        _graphDirty = true;
        return true;
    }

    public void NavigateToPath(int crumbIndex)
    {
        crumbIndex = Math.Clamp(crumbIndex, 0, _smPath.Count);
        if (crumbIndex == _smPath.Count) return;
        RetireNavigation(); ClearGraphNavigationSelection();
        if (crumbIndex <= 0)
            _smPath.Clear();
        else if (crumbIndex < _smPath.Count)
            _smPath.RemoveRange(crumbIndex, _smPath.Count - crumbIndex);
        _graphDirty = true;
    }

    public AnimatorController.StateMachine? CreateStateMachineAt(Float2 graphPos)
        => CreateStateMachineAt(graphPos.X, graphPos.Y, "New StateMachine");

    public AnimatorController.StateMachine? CreateStateMachineAt(float x, float y, string? name = null)
    {
        if (_controller == null) return null;
        Undo.Snapshot(_controller);
        var sm = AnimatorControllerEditGraph.CreateStateMachine(
            _controller, _selectedLayerIndex, _smPath, name ?? "New StateMachine", x, y);
        _graphDirty = true;
        return sm;
    }

    public bool MoveStateInto(string stateName, string targetMachine)
    {
        if (_controller == null) return false;
        Undo.Snapshot(_controller);
        bool ok = AnimatorControllerEditGraph.MoveStateInto(
            _controller, _selectedLayerIndex, _smPath, stateName, targetMachine);
        if (ok) _graphDirty = true;
        return ok;
    }

    public void OpenBlendTreeEditor(string stateName)
    {
        if (_controller == null) return;
        var state = FindStateByName(stateName);
        if (state == null || !BlendTreeEditorModel.HasTree(state)) return;
        _editingBlendTreeState = stateName;
        _selectedStateName = stateName;
        _selectedStateNames.Clear(); _selectedStateNames.Add(stateName);
        _selectedTransitionNames.Clear(); _selectedTransitionName = null; _pinTransitionInspector = false;
        RetireNavigation(); PublishGraphInspectorSelection();
    }

    public void CloseBlendTreeEditor() { if (_editingBlendTreeState == null) return; RetireNavigation(); _editingBlendTreeState = null; }

    public void CreateBlendTreeState(Float2 graphPos) => CreateStateAt(graphPos, blendTree: true);

    [MenuItem("Window/Animation/Animator", priority: 20)]
    static void Open() => EditorApplication.Instance?.OpenPanel(typeof(AnimatorWindow));

    private void TryLoadFromSelection()
    {
        if (_locked) return;
        if (Selection.ActiveObject is not ContentItem ci || ci.IsFolder || ci.IsSubAsset) return;
        if (!ci.RelativePath.EndsWith(".controller", StringComparison.OrdinalIgnoreCase)) return;

        Guid guid = ci.Guid;
        if (guid == Guid.Empty)
        {
            var entry = EditorAssetBackend.Instance?.GetEntry(ci.RelativePath);
            guid = entry?.Guid ?? Guid.Empty;
        }
        if (guid == Guid.Empty) return;

        var controller = AssetDatabase.Get(guid) as AnimatorController;
        if (controller != null && controller != _controller)
            SetController(controller);
    }

    public override void OnGUI(Paper paper, float width, float height)
    {
        using var profilerScope = EditorProfiler.BeginCpuScope("Animator");
        ActiveInstance = this;
        _chromeClosed = false;
        if (!_subscribed)
        {
            Selection.OnSelectionChanged += TryLoadFromSelection;
            Undo.OnUndoRedo += OnAnimatorUndoRedo;
            _subscribed = true;
            TryLoadFromSelection();
        }

        TrackLayerSelection();
        RebuildGraphIfNeeded();
        UpdateActiveStateHighlight();
        EnsureLayoutLoaded();
        PublishContinuousPresent(IsPreviewPlaying, ref _countedContinuous);

        // Snapshot only when actively interacting with the Animator window (avoids double Echo
        // serialization on every idle repaint frame).
        if (_controller is { IsDisposed: false }) Undo.SnapshotIfInteracting(_controller, paper);
        var fit = AnimatorWindowChrome.Fit(width, height, _sidebarWidth, _sidebarCollapsed);
        float fittedHeight = fit.Toolbar + fit.Canvas + fit.Bottom;
        using (paper.Row("anim_root").Size(fit.Sidebar + fit.Split + fit.Graph, fittedHeight).Clip().Enter())
        {
            if (fit.Sidebar > 0)
            {
                DrawSidebar(paper, fit.Sidebar, fittedHeight);
                DrawVSplitter(paper, fittedHeight);
            }
            using (paper.Column("anim_graph_pane").Size(fit.Graph, fittedHeight).Clip().Enter())
            {
                if (fit.Toolbar > 0) DrawToolbar(paper, fit.Graph, fit.Toolbar, fit.Sidebar == 0);
                if (fit.Canvas > 0 && fit.Graph > 0) DrawCanvas(paper, fit.Graph, fit.Canvas);
                if (fit.Bottom > 0) DrawGraphBottomBar(paper, fit.Graph, fit.Bottom);
            }
        }
    }

    private void EnsureLayoutLoaded()
    {
        if (_layoutLoaded) return;
        _layoutLoaded = true;
        var settings = EditorSettings.Instance;
        _sidebarWidth = ClampSidebar(settings.AnimatorSidebarWidth);
        _sidebarCollapsed = settings.AnimatorSidebarCollapsed;
        _inspectorHeight = ClampInspector(settings.AnimatorInspectorHeight);
    }

    private static float ClampSidebar(float v) => float.IsFinite(v) ? Math.Clamp(v, MinSidebar, MaxSidebar) : MinSidebar;
    private static float ClampInspector(float v) => Math.Clamp(v, MinInspector, MaxInspector);

    private void DrawVSplitter(Paper paper, float h)
    {
        paper.Box("anim_vsplit").Width(SplitterSize).Height(h)
            .BackgroundColor(AnimationEditorChrome.Splitter)
            .Cursor(PaperCursor.ResizeHorizontal)
            .OnDragging(e => _sidebarWidth = ClampSidebar(_sidebarWidth + (float)e.Delta.X))
            .OnDragEnd(_ => PersistLayout());
    }

    private void PersistLayout()
    {
        var settings = EditorSettings.Instance;
        settings.AnimatorSidebarWidth = _sidebarWidth;
        settings.AnimatorSidebarCollapsed = _sidebarCollapsed;
        settings.AnimatorInspectorHeight = _inspectorHeight;
        settings.Save();
    }

    private void SaveController()
    {
        if (_controller == null) return;
        try
        {
            if (!SaveParameterReferencedAssets(_controller)) return;
            var echo = XEngine.Echo.Serializer.Serialize(_controller, XEngine.Echo.TypeMode.Aggressive);
            string? path = _controller.AssetPath;
            if (!string.IsNullOrEmpty(path) && System.IO.File.Exists(path))
            {
                echo.WriteToString(new System.IO.FileInfo(path));
                Runtime.Debug.Log($"[Animator] Saved controller to {path}");
            }
        }
        catch (Exception ex)
        {
            Runtime.Debug.LogError($"[Animator] Save failed: {ex.Message}");
        }
    }

    private void DrawSidebar(Paper paper, float w, float h)
    {
        using (paper.Column("anim_sidebar").Width(w).Height(h)
            .BackgroundColor(AnimationEditorChrome.Raised)
            .Clip().Enter())
        {
            float toolbar = Math.Min(ToolbarHeight, h);
            DrawSidebarToolbar(paper, w, toolbar);
            float body = Math.Max(0, h - toolbar);
            using (paper.Column("anim_side_paint").Width(w).Height(body).Clip().Enter())
            {
                AttachSidebarPaintRegion(paper);
                if (_controller == null)
                {
                    Origami.Label(paper, "anim_side_empty", "Open a .controller").Show();
                    return;
                }

                if (body < 32) return;
                if (_sidebarTab == 0) DrawLayersTab(paper, w, body);
                else DrawParametersTab(paper, w, body);
            }
        }
    }

    private void DrawCanvas(Paper paper, float w, float h)
    {
        using (paper.Column("anim_canvas_paint").Width(w).Height(h).Enter())
        {
            AttachCanvasPaintRegion(paper);
            DrawCanvasBody(paper, w, h);
        }
    }

    private void DrawCanvasBody(Paper paper, float w, float h)
    {
        if (_controller == null)
        {
            paper.Box("anim_canvas_empty").Width(w).Height(h)
                .BackgroundColor(AnimationEditorChrome.Canvas)
                .Text(AnimationEditorChrome.EmptyAnimator, EditorTheme.DefaultFont!)
                .TextColor(AnimationEditorChrome.TextMuted)
                .Alignment(XEngine.PaperUI.TextAlignment.MiddleCenter);
            return;
        }

        if (_editingBlendTreeState != null)
        {
            DrawBlendTreeCanvas(paper, w, h);
            return;
        }

        Origami.NodeGraph(paper, "anim_graph", w, h)
            .KeyboardEnabled(!LayersOwnKeyboard(paper) && !ParametersOwnKeyboard(paper))
            .Nodes(_nodes)
            .Connections(_wires)
            .ConnectionPreviewFace(AnimatorGraphEdgeFace.Preview)
            .Controller(_ctrl)
            .OnExternalDrop(HandleExternalDrop)
            .Grid(true)
            .InitialView(new Float2(20, 20), 0.8f)
            .OnSelectionChanged(sel =>
            {
                if (sel.IsProgrammatic && _graphSelectionSyncPending)
                {
                    _graphSelectionSyncPending = false;
                    BumpVisual();
                    return;
                }
                _graphSelectionSyncPending = false;
                _selectedStateNames.Clear();
                for (int i = 0; i < sel.Nodes.Count; i++)
                {
                    string id = sel.Nodes[i].Id;
                    if (!IsSpecialNode(id))
                        _selectedStateNames.Add(id);
                }
                _selectedStateName = _selectedStateNames.Count > 0 ? _selectedStateNames[0] : null;
                TryCompleteMakeTransition();
                if (sel.Edges.Count > 0)
                {
                    _pinTransitionInspector = false;
                    _selectedTransitionNames.Clear();
                    for (int i = 0; i < sel.Edges.Count; i++)
                        CollectTransitionNames(sel.Edges[i].UserData, _selectedTransitionNames);
                    _selectedTransitionName = _selectedTransitionNames.Count > 0 ? _selectedTransitionNames[0] : null;
                    _selectedStateNames.Clear();
                    _selectedStateName = null;
                    ResetTransitionListSelection();
                }
                else if (sel.Nodes.Count > 0 || !_pinTransitionInspector)
                {
                    _pinTransitionInspector = false;
                    _selectedTransitionNames.Clear();
                    _selectedTransitionName = null;
                    ResetTransitionListSelection();
                }
                else
                {
                    _pinTransitionInspector = false;
                }
                BumpVisual();
                if (!sel.IsProgrammatic && (_selectedStateName != null || _selectedTransitionName != null))
                    PublishGraphInspectorSelection();
            })
            .OnNodesMoved((nodes, delta) =>
            {
                if (_controller == null) return;
                Undo.Snapshot(_controller);
                var childMachines = AnimatorControllerEditGraph.ChildMachines(_controller, _selectedLayerIndex, _smPath);
                for (int i = 0; i < nodes.Count; i++)
                {
                    GraphNode n = nodes[i];
                    n.Position += delta;
                    if (TrySmName(n.Id, out string smName))
                    {
                        for (int c = 0; c < childMachines.Count; c++)
                        {
                            if (childMachines[c].Name == smName)
                            {
                                childMachines[c].PosX = n.Position.X;
                                childMachines[c].PosY = n.Position.Y;
                                break;
                            }
                        }
                        continue;
                    }
                    var state = FindStateByName(n.Id);
                    if (state != null) { state.PosX = n.Position.X; state.PosY = n.Position.Y; }
                }
                for (int i = 0; i < nodes.Count; i++)
                {
                    GraphNode n = nodes[i];
                    if (IsSpecialNode(n.Id)) continue;
                    Float2 center = n.Position + new Float2(n.Width * 0.5f, (n.Face?.Height ?? 36f) * .5f);
                    for (int j = 0; j < _nodes.Count; j++)
                    {
                        GraphNode smNode = _nodes[j];
                        if (!TrySmName(smNode.Id, out string target)) continue;
                        if (center.X >= smNode.Position.X && center.X <= smNode.Position.X + smNode.Width
                            && center.Y >= smNode.Position.Y && center.Y <= smNode.Position.Y + (smNode.Face?.Height ?? 40f))
                        {
                            MoveStateInto(n.Id, target);
                            break;
                        }
                    }
                }
            })
            .OnConnect(req => CreateTransition(req.FromNode, req.ToNode))
            .OnValidateConnection(req => CanConnect(req.FromNode, req.ToNode))
            .OnDeleteSelection(sel =>
            {
                var transitionNames = new List<string>();
                for (int i = 0; i < sel.Edges.Count; i++)
                    CollectTransitionNames(sel.Edges[i].UserData, transitionNames);
                if (DeleteTransitions(transitionNames))
                {
                    _selectedTransitionNames.Clear(); _selectedTransitionName = null;
                    ResetTransitionListSelection();
                    BumpContent(); BumpVisual();
                }
                for (int i = 0; i < sel.Nodes.Count; i++)
                {
                    string id = sel.Nodes[i].Id;
                    if (TrySmName(id, out string smName))
                    {
                        ConfirmDelete($"Delete state machine '{smName}'?", () => DeleteStateMachineNamed(smName));
                        continue;
                    }
                    if (!IsSpecialNode(id))
                        ConfirmDelete($"Delete state '{id}'?", () => DeleteState(id));
                }
            })
            .OnBackgroundContext(gp => OpenBackgroundMenu(gp))
            .OnNodeContext((node, _) => OpenNodeMenu(node))
            .OnCopy(_ => CopySelection())
            .OnPaste(() => PasteClipboard())
            .OnDuplicate(_ => DuplicateSelection())
            .OnNodeDoubleClick(node =>
            {
                if (node.Id == UpNodeId)
                {
                    NavigateUp();
                    return;
                }
                if (TrySmName(node.Id, out string smName))
                {
                    DrillInto(smName);
                    return;
                }
                if (!IsSpecialNode(node.Id))
                    OpenBlendTreeEditor(node.Id);
            })
            .Show();
    }

    private static bool CanConnect(string from, string to)
    {
        if (from == ExitNodeId || from == UpNodeId || to == UpNodeId) return false;
        if (to == EntryNodeId || to == AnyStateNodeId) return false;
        if (!IsSpecialNode(from) && from == to) return false;
        return true;
    }

    private void OpenBackgroundMenu(Float2 graphPos)
        => Origami.ContextMenuAtPointer(builder => BuildBackgroundContextMenu(builder, graphPos));

    internal void BuildBackgroundContextMenu(ContextBuilder builder, Float2 graphPos)
    {
        builder.Submenu("Create State", createState =>
        {
            createState.Item("Empty", () => CreateStateAt(graphPos));
            createState.Item("From Selected Clip", () => CreateStateFromSelectedClip(graphPos));
            createState.Item("From New Blend Tree", () => CreateStateAt(graphPos, blendTree: true));
        });
        builder.Item("Create Sub-State Machine", () => CreateStateMachineAt(graphPos));
        builder.Separator();
        builder.Item("Copy", () => CopySelection());
        if (AnimatorGraphClipboard.TryReadClipboard(out _))
            builder.Item("Paste", () => PasteClipboard());
    }

    private void OpenNodeMenu(GraphNode node)
    {
        if (node.Id == UpNodeId)
        {
            Origami.ContextMenuAtPointer(builder =>
            {
                builder.Item("Go Up", () => NavigateUp());
            });
            return;
        }
        if (TrySmName(node.Id, out string smName))
        {
            Origami.ContextMenuAtPointer(builder =>
            {
                builder.Item("Open State Machine", () => DrillInto(smName));
                builder.Separator();
                builder.Item("Copy", () => CopySelection());
                builder.Item("Delete", () => ConfirmDelete($"Delete state machine '{smName}'?",
                    () => DeleteStateMachineNamed(smName)), danger: true);
            });
            return;
        }
        if (IsSpecialNode(node.Id)) return;
        string name = node.Id;
        var state = FindStateByName(name);
        Origami.ContextMenuAtPointer(builder =>
        {
            builder.Item("Make Transition", () => BeginMakeTransition(name));
            builder.Item("Set as Default", () =>
            {
                if (_controller == null) return;
                Undo.Snapshot(_controller);
                AnimatorControllerEditGraph.SetDefaultStateName(_controller, _selectedLayerIndex, name, _smPath);
                _graphDirty = true;
            });
            if (state != null && BlendTreeEditorModel.HasTree(state))
                builder.Item("Edit Blend Tree", () => OpenBlendTreeEditor(name));
            else
                builder.Item("Create new BlendTree in State", () => CreateBlendTreeInState(name));
            builder.Separator();
            builder.Item("Copy", () => CopySelection());
            builder.Item("Duplicate", () => DuplicateSelection());
            builder.Separator();
            builder.Item("Delete", () => ConfirmDelete($"Delete state '{name}'?", () => DeleteState(name)), danger: true);
        });
    }

    private void CreateStateAt(Float2 graphPos, bool blendTree = false)
    {
        if (_controller == null) return;
        Undo.Snapshot(_controller);
        var states = AnimatorControllerEditGraph.States(_controller, _selectedLayerIndex, _smPath);
        string name = AnimatorControllerEditGraph.UniqueStateName(_controller, _selectedLayerIndex,
            blendTree ? "Blend Tree" : "New State", _smPath);
        var state = new AnimatorController.State
        {
            Name = name, Speed = 1f, IsLooping = true, PosX = graphPos.X, PosY = graphPos.Y
        };
        if (blendTree)
        {
            string param = _controller.Parameters.Count > 0 ? _controller.Parameters[0].Name : string.Empty;
            BlendTreeEditorModel.AttachInline(state, BlendTreeEditorModel.CreateInline(name, param));
        }
        states.Add(state);
        if (string.IsNullOrEmpty(AnimatorControllerEditGraph.GetDefaultStateName(_controller, _selectedLayerIndex, _smPath)))
            AnimatorControllerEditGraph.SetDefaultStateName(_controller, _selectedLayerIndex, name, _smPath);
        _graphDirty = true;
    }

    private void DeleteState(string name)
    {
        if (_controller == null) return;
        Undo.Snapshot(_controller);
        var state = FindStateByName(name);
        if (state == null) return;
        var transitions = AnimatorControllerEditGraph.Transitions(_controller, _selectedLayerIndex, _smPath);
        var any = AnimatorControllerEditGraph.AnyStateTransitions(_controller, _selectedLayerIndex, _smPath);
        var states = AnimatorControllerEditGraph.States(_controller, _selectedLayerIndex, _smPath);

        for (int i = transitions.Count - 1; i >= 0; i--)
        {
            var t = transitions[i];
            if (t.DestinationStateName == name || state.TransitionNames.Contains(t.Name))
                transitions.RemoveAt(i);
        }
        for (int i = any.Count - 1; i >= 0; i--)
        {
            if (any[i].DestinationStateName == name)
                any.RemoveAt(i);
        }
        for (int si = 0; si < states.Count; si++)
        {
            var names = states[si].TransitionNames;
            for (int ti = names.Count - 1; ti >= 0; ti--)
            {
                bool found = false;
                for (int k = 0; k < transitions.Count; k++)
                {
                    if (transitions[k].Name == names[ti]) { found = true; break; }
                }
                if (!found) names.RemoveAt(ti);
            }
        }
        states.Remove(state);
        if (AnimatorControllerEditGraph.GetDefaultStateName(_controller, _selectedLayerIndex, _smPath) == name)
            AnimatorControllerEditGraph.SetDefaultStateName(_controller, _selectedLayerIndex,
                states.Count > 0 ? states[0].Name : string.Empty, _smPath);
        _graphDirty = true;
    }

    private void CreateTransition(string fromNodeId, string toNodeId)
    {
        if (_controller == null) return;
        if (toNodeId == EntryNodeId || toNodeId == AnyStateNodeId || toNodeId == UpNodeId) return;
        Undo.Snapshot(_controller);

        string dest = TrySmName(toNodeId, out string toSm) ? toSm : toNodeId;
        if (fromNodeId == EntryNodeId)
        {
            if (IsSpecialNode(toNodeId) && !TrySmName(toNodeId, out _)) return;
            AnimatorControllerEditGraph.SetDefaultStateName(_controller, _selectedLayerIndex, dest, _smPath);
            _graphDirty = true;
            return;
        }
        if (fromNodeId == AnyStateNodeId)
        {
            if (IsSpecialNode(toNodeId) && toNodeId != ExitNodeId && !TrySmName(toNodeId, out _)) return;
            AnimatorControllerEditGraph.AnyStateTransitions(_controller, _selectedLayerIndex, _smPath).Add(
                new AnimatorController.Transition
                {
                    Name = AnimatorControllerEditGraph.UniqueTransitionName(_controller, _selectedLayerIndex, "Any", dest, _smPath),
                    DestinationStateName = dest, Duration = 0.25f, HasFixedDuration = true, OrderedInterruption = true
                });
            _graphDirty = true;
            return;
        }

        if (TrySmName(fromNodeId, out string fromSm))
        {
            var smT = new AnimatorController.Transition
            {
                Name = AnimatorControllerEditGraph.UniqueTransitionName(_controller, _selectedLayerIndex, fromSm, dest, _smPath),
                DestinationStateName = dest,
                SourceStateMachineName = fromSm,
                Duration = 0.25f, HasFixedDuration = true, OrderedInterruption = true
            };
            AnimatorControllerEditGraph.Machine(_controller, _selectedLayerIndex, _smPath)
                .StateMachineTransitions.Add(smT);
            _graphDirty = true;
            return;
        }

        var source = FindStateByName(fromNodeId);
        if (source == null) return;
        var t = new AnimatorController.Transition
        {
            Name = AnimatorControllerEditGraph.UniqueTransitionName(_controller, _selectedLayerIndex, fromNodeId, dest, _smPath),
            DestinationStateName = dest, Duration = 0.25f, HasFixedDuration = true, OrderedInterruption = true
        };
        AnimatorControllerEditGraph.Transitions(_controller, _selectedLayerIndex, _smPath).Add(t);
        source.TransitionNames.Add(t.Name);
        _graphDirty = true;
    }

    private bool DeleteTransitions(IReadOnlyList<string> transitionNames)
    {
        if (_controller == null || transitionNames.Count == 0) return false;
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < transitionNames.Count; i++)
            if (!string.IsNullOrEmpty(transitionNames[i]) && FindTransition(transitionNames[i]) != null)
                names.Add(transitionNames[i]);
        if (names.Count == 0) return false;

        Undo.Snapshot(_controller);
        var transitions = AnimatorControllerEditGraph.Transitions(_controller, _selectedLayerIndex, _smPath);
        var any = AnimatorControllerEditGraph.AnyStateTransitions(_controller, _selectedLayerIndex, _smPath);
        var states = AnimatorControllerEditGraph.States(_controller, _selectedLayerIndex, _smPath);
        var machine = AnimatorControllerEditGraph.Machine(_controller, _selectedLayerIndex, _smPath);
        for (int i = transitions.Count - 1; i >= 0; i--)
        {
            if (names.Contains(transitions[i].Name)) transitions.RemoveAt(i);
        }
        for (int i = any.Count - 1; i >= 0; i--)
        {
            if (names.Contains(any[i].Name)) any.RemoveAt(i);
        }
        var entries = machine.EntryTransitions;
        for (int i = entries.Count - 1; i >= 0; i--)
        {
            if (names.Contains(entries[i].Name)) entries.RemoveAt(i);
        }
        var smOut = machine.StateMachineTransitions;
        for (int i = smOut.Count - 1; i >= 0; i--)
        {
            if (names.Contains(smOut[i].Name)) smOut.RemoveAt(i);
        }
        for (int i = 0; i < states.Count; i++)
            for (int n = states[i].TransitionNames.Count - 1; n >= 0; n--)
                if (names.Contains(states[i].TransitionNames[n])) states[i].TransitionNames.RemoveAt(n);
        _graphDirty = true;
        return true;
    }

    private Animator? FindLiveAnimator() => ResolveLiveAnimator();

    private void UpdateActiveStateHighlight()
    {
        string? previous = _activeStateName;
        ApplyLiveLink();
        if (!string.Equals(previous, _activeStateName, StringComparison.Ordinal))
            BumpVisual();
    }

    private void ClearActiveAccent() => ClearLiveLinkVisuals();

    private void RebuildGraphIfNeeded()
    {
        if (!_graphDirty || _controller == null) return;
        _graphDirty = false;
        _nodes.Clear();
        _wires.Clear();
        BumpContent();

        _graphDefaultState = AnimatorGraphDefaultAppearance.Resolve(AnimatorControllerEditGraph.EffectiveRoot(_controller, _selectedLayerIndex));
        var activeMachine = AnimatorControllerEditGraph.Machine(_controller, _selectedLayerIndex, _smPath);
        var entry = new GraphNode { Id = EntryNodeId, Title = "Entry", Position = new Float2(-220, 60), Width = 160, Accent = EntryAccent, Face = AnimatorGraphNodeFace.Entry };
        entry.Outputs.Add(new GraphPort(OutPort, "") { Shape = PortShape.Arrow, Color = EntryAccent, Side = PortSide.Right });
        _nodes.Add(entry);

        var anyState = new GraphNode { Id = AnyStateNodeId, Title = "Any State", Position = new Float2(-220, 170), Width = 160, Accent = AnyStateAccent, Face = AnimatorGraphNodeFace.AnyState };
        anyState.Outputs.Add(new GraphPort(OutPort, "") { Shape = PortShape.Arrow, Color = AnyStateAccent, Side = PortSide.Right });
        _nodes.Add(anyState);

        var exit = new GraphNode { Id = ExitNodeId, Title = "Exit", Position = new Float2(-220, 280), Width = 160, Accent = ExitAccent, Face = AnimatorGraphNodeFace.Exit };
        exit.Inputs.Add(new GraphPort(InPort, "") { Shape = PortShape.Arrow, Color = ExitAccent, Side = PortSide.Left });
        _nodes.Add(exit);

        if (_smPath.Count > 0)
        {
            var parent = AnimatorControllerEditGraph.Machine(_controller, _selectedLayerIndex, _smPath.GetRange(0, _smPath.Count - 1));
            bool defaultOutside = AnimatorGraphDefaultAppearance.Contains(parent, _graphDefaultState)
                && !AnimatorGraphDefaultAppearance.Contains(activeMachine, _graphDefaultState);
            var up = new GraphNode { Id = UpNodeId, Title = "(Up) " + parent.Name, Position = new Float2(-220, -30), Width = 200, Accent = StateMachineAccent, Face = AnimatorGraphNodeFace.Machine(defaultOutside) };
            _nodes.Add(up);
        }

        var states = AnimatorControllerEditGraph.States(_controller, _selectedLayerIndex, _smPath);
        string defaultName = AnimatorControllerEditGraph.GetDefaultStateName(_controller, _selectedLayerIndex, _smPath);
        for (int i = 0; i < states.Count; i++)
        {
            var s = states[i];
            bool isDefault = ReferenceEquals(s, _graphDefaultState);
            string title = s.Name;
            var node = new GraphNode
            {
                Id = s.Name, Title = title,
                Position = new Float2(s.PosX, s.PosY),
                Width = 200,
                Face = AnimatorGraphNodeFace.State(isDefault),
                Accent = isDefault ? DefaultAccent : StateAccent,
                UserData = s.Name
            };
            node.Inputs.Add(new GraphPort(InPort, "") { Shape = PortShape.Arrow, Color = FlowColor, Side = PortSide.Left });
            node.Outputs.Add(new GraphPort(OutPort, "") { Shape = PortShape.Arrow, Color = FlowColor, Side = PortSide.Right });
            _nodes.Add(node);
        }

        var children = AnimatorControllerEditGraph.ChildMachines(_controller, _selectedLayerIndex, _smPath);
        for (int i = 0; i < children.Count; i++)
        {
            var sm = children[i];
            var smNode = new GraphNode
            {
                Id = SmNodeId(sm.Name),
                Title = sm.Name,
                Position = new Float2(sm.PosX, sm.PosY),
                Width = 200f,
                Face = AnimatorGraphNodeFace.Machine(AnimatorGraphDefaultAppearance.Contains(sm, _graphDefaultState)),
                Accent = StateMachineAccent,
                UserData = sm.Name
            };
            smNode.Inputs.Add(new GraphPort(InPort, "") { Shape = PortShape.Arrow, Color = FlowColor, Side = PortSide.Left });
            smNode.Outputs.Add(new GraphPort(OutPort, "") { Shape = PortShape.Arrow, Color = FlowColor, Side = PortSide.Right });
            _nodes.Add(smNode);
        }

        var machine = AnimatorControllerEditGraph.Machine(_controller, _selectedLayerIndex, _smPath);

        if (!string.IsNullOrEmpty(defaultName))
            AddOrMergeWire(EntryNodeId, DestNodeId(defaultName), EntryAccent, name: null);

        var entries = machine.EntryTransitions;
        for (int i = 0; i < entries.Count; i++)
        {
            var t = entries[i];
            AddOrMergeWire(EntryNodeId, DestNodeId(t.DestinationStateName), EntryAccent, t.Name, t);
        }

        var any = AnimatorControllerEditGraph.AnyStateTransitions(_controller, _selectedLayerIndex, _smPath);
        for (int i = 0; i < any.Count; i++)
        {
            var t = any[i];
            AddOrMergeWire(AnyStateNodeId, DestNodeId(t.DestinationStateName), AnyStateAccent, t.Name, t, true);
        }

        var transitions = AnimatorControllerEditGraph.Transitions(_controller, _selectedLayerIndex, _smPath);
        for (int i = 0; i < states.Count; i++)
        {
            var s = states[i];
            var names = s.TransitionNames;
            for (int n = 0; n < names.Count; n++)
            {
                string tn = names[n];
                AnimatorController.Transition? t = null;
                for (int k = 0; k < transitions.Count; k++)
                {
                    if (transitions[k].Name == tn) { t = transitions[k]; break; }
                }
                if (t == null) continue;
                AddOrMergeWire(s.Name, DestNodeId(t.DestinationStateName), FlowColor, t.Name, t, true);
            }
        }

        var smOut = machine.StateMachineTransitions;
        for (int i = 0; i < smOut.Count; i++)
        {
            var t = smOut[i];
            AddOrMergeWire(SmNodeId(t.SourceStateMachineName), DestNodeId(t.DestinationStateName), FlowColor, t.Name, t);
        }

    }

    private void AddOrMergeWire(string from, string to, Color color, string? name, AnimatorController.Transition? transition = null, bool stateTransition = false)
    {
        for (int i = 0; i < _wires.Count; i++)
        {
            GraphConnection w = _wires[i];
            if (w.FromNode != from || w.ToNode != to) continue;
            ((AnimatorGraphEdgeFace)w.Face!).Add(transition, stateTransition);
            var names = new List<string>();
            CollectTransitionNames(w.UserData, names);
            if (!string.IsNullOrEmpty(name) && !names.Contains(name))
                names.Add(name);
            w.UserData = names;
            return;
        }
        object? data = string.IsNullOrEmpty(name) ? null : new List<string> { name };
        var face = new AnimatorGraphEdgeFace(); face.Add(transition, stateTransition);
        _wires.Add(new GraphConnection(from, OutPort, to, InPort) { Color = color, UserData = data, Face = face });
    }

    private static void CollectTransitionNames(object? data, List<string> dest)
    {
        if (data is string s)
        {
            if (!string.IsNullOrEmpty(s)) dest.Add(s);
            return;
        }
        if (data is List<string> list)
        {
            dest.AddRange(list);
            return;
        }
        if (data is IEnumerable<string> seq)
        {
            foreach (string n in seq)
                dest.Add(n);
        }
    }

    private void DrawBlendTreeCanvas(Paper paper, float w, float h)
    {
        if (_controller == null || _editingBlendTreeState == null) return;
        var state = FindStateByName(_editingBlendTreeState);
        BlendTree? tree = state != null ? BlendTreeEditorModel.GetTree(state) : null;
        if (tree == null)
        {
            CloseBlendTreeEditor();
            return;
        }

        using (paper.Column("anim_bt").Width(w).Height(h)
            .BackgroundColor(AnimationEditorChrome.Canvas)
            .Padding(8, 8, 8, 8).Enter())
        {
            var parmNames = new List<string>();
            var parms = _controller.Parameters;
            for (int i = 0; i < parms.Count; i++)
                parmNames.Add(parms[i].Name);

            using (paper.Row("anim_bt_param").Width(w).Height(22).ColBetween(8).Enter())
            {
                Origami.Label(paper, "anim_bt_pl", XEngine.Rosetta.Loc.Get("animator.parameter")).Show();
                if (parmNames.Count == 0)
                {
                    Origami.TextField(paper, "anim_bt_pn", tree.ParameterName, v => tree.ParameterName = v ?? "").Show();
                }
                else
                {
                    int sel = Math.Max(0, parmNames.IndexOf(tree.ParameterName));
                    Origami.Dropdown(paper, "anim_bt_pd", sel, si =>
                    {
                        if (si >= 0 && si < parmNames.Count)
                            tree.ParameterName = parmNames[si];
                    }, parmNames).Show();
                }
                Origami.Label(paper, "anim_bt_pvl", XEngine.Rosetta.Loc.Get("animator.preview")).Show();
                Origami.NumericField(paper, "anim_bt_pv", _blendPreviewParam, v => _blendPreviewParam = v).Show();
                if (tree.Type == BlendType.TwoDCartesian || tree.Type == BlendType.TwoDDirectional)
                    Origami.NumericField(paper, "anim_bt_pvy", _blendPreviewParamY, v => _blendPreviewParamY = v).Show();
            }

            using (paper.Row("anim_bt_type").Width(w).Height(22).ColBetween(8).Enter())
            {
                Origami.Label(paper, "anim_bt_tl", XEngine.Rosetta.Loc.Get("animator.type")).Show();
                var types = new List<string> { "1D", "2D Cartesian", "2D Directional", "Direct" };
                Origami.Dropdown(paper, "anim_bt_td", (int)tree.Type, si =>
                {
                    if (si >= 0 && si < 4) tree.Type = (BlendType)si;
                }, types).Show();
                Origami.Toggle(paper, "anim_bt_auto", tree.UseAutomaticThresholds, v =>
                {
                    tree.UseAutomaticThresholds = v;
                    if (v) BlendTreeEditorModel.ApplyAutomaticThresholds(tree);
                }).Show();
                Origami.Label(paper, "anim_bt_autol", XEngine.Rosetta.Loc.Get("animator.auto_thresholds")).Show();
                // Unity's one-shot "Compute Thresholds": evenly respace without turning auto mode on.
                Origami.Button(paper, "anim_bt_compute", XEngine.Rosetta.Loc.Get("animator.compute_thresholds"), () =>
                {
                    if (_controller != null) Undo.Snapshot(_controller);
                    BlendTreeEditorModel.ApplyAutomaticThresholds(tree);
                }).Height(20).Show();
                if (tree.Type == BlendType.TwoDCartesian || tree.Type == BlendType.TwoDDirectional)
                {
                    Origami.Label(paper, "anim_bt_ply", XEngine.Rosetta.Loc.Get("animator.parameter_y")).Show();
                    if (parmNames.Count == 0)
                        Origami.TextField(paper, "anim_bt_pny", tree.ParameterNameY, v => tree.ParameterNameY = v ?? "").Show();
                    else
                    {
                        int selY = Math.Max(0, parmNames.IndexOf(tree.ParameterNameY));
                        Origami.Dropdown(paper, "anim_bt_pdy", selY, si =>
                        {
                            if (si >= 0 && si < parmNames.Count)
                                tree.ParameterNameY = parmNames[si];
                        }, parmNames).Show();
                    }
                }
            }

            BlendTreeEditorModel.SortChildrenByThreshold(tree);
            var children = tree.Children;
            int n = children.Count;
            if (n > _blendWeightScratch.Length)
                n = _blendWeightScratch.Length;
            BlendTreeEditorModel.ComputeWeights(tree, _blendPreviewParam, _blendPreviewParamY, _blendWeightScratch);

            using (paper.Row("anim_bt_wrow").Width(w).Height(18).ColBetween(4).Enter())
            {
                for (int i = 0; i < n; i++)
                {
                    float wt = _blendWeightScratch[i];
                    paper.Box($"anim_bt_wb{i}").Height(14).Width(Math.Max(8f, (w - 32f) * Math.Max(wt, 0.02f)))
                        .BackgroundColor(wt > 0.01f ? AnimationEditorChrome.Selection : AnimationEditorChrome.Raised);
                }
            }

            if (tree.Type == BlendType.TwoDCartesian || tree.Type == BlendType.TwoDDirectional)
            {
                DrawBlendTree2DPlot(paper, tree, children, n, w);
            }
            else
            {
            float trackH = 36f;
            float minT = n > 0 ? children[0].Threshold : 0f;
            float maxT = n > 1 ? children[n - 1].Threshold : minT + 1f;
            float range = maxT - minT;
            if (range <= 0f) range = 1f;
            float trackW = Math.Max(1f, w - 40f);

            using (paper.Row("anim_bt_track").Width(w - 16f).Height(trackH)
                .BackgroundColor(AnimationEditorChrome.Raised)
                .OnClick(e =>
                {
                    _blendPreviewParam = minT + e.NormalizedPosition.X * range;
                })
                .Enter())
            {
                float prev = minT;
                for (int i = 0; i < n; i++)
                {
                    int idx = i;
                    float gap = ((children[i].Threshold - prev) / range) * trackW;
                    paper.Box($"anim_bt_sp{idx}").Width(Math.Max(0f, gap)).Height(1);
                    paper.Box($"anim_bt_tick{idx}").Width(12).Height(20)
                        .BackgroundColor(AnimationEditorChrome.Keyframe32)
                        .OnDragging(idx, (ci, e) =>
                        {
                            children[ci].Threshold += e.Delta.X / trackW * range;
                            BlendTreeEditorModel.SortChildrenByThreshold(tree);
                        });
                    prev = children[i].Threshold;
                }
            }
            }

            Origami.ScrollView(paper, "anim_bt_list", w - 16f, h - 120f).Padding(2).Body(() =>
            {
                for (int i = 0; i < children.Count; i++)
                {
                    int idx = i;
                    BlendTree.Child child = children[idx];
                    using (paper.Row($"anim_bt_c{idx}").Width(w - 24f).Height(24).ColBetween(6).Enter())
                    {
                        Origami.Label(paper, $"anim_bt_cw{idx}", $"{_blendWeightScratch[idx < _blendWeightScratch.Length ? idx : 0]:0.00}").Show();
                        PropertyGridUtils.DrawField(paper, $"anim_bt_cc{idx}", "Motion",
                            typeof(AssetRef<AnimationClip>), child.Clip,
                            v => child.Clip = v is AssetRef<AnimationClip> r ? r : default);
                        Origami.NumericField(paper, $"anim_bt_ct{idx}", child.Threshold, v =>
                        {
                            child.Threshold = v;
                            BlendTreeEditorModel.SortChildrenByThreshold(tree);
                        }).Show();
                        if (tree.Type != BlendType.OneD)
                        {
                            Origami.NumericField(paper, $"anim_bt_cx{idx}", child.Position.X, v =>
                            {
                                child.Position = new Float2(v, child.Position.Y);
                            }).Show();
                            Origami.NumericField(paper, $"anim_bt_cy{idx}", child.Position.Y, v =>
                            {
                                child.Position = new Float2(child.Position.X, v);
                            }).Show();
                        }
                        Origami.Button(paper, $"anim_bt_cd{idx}", "×", () => children.RemoveAt(idx)).Show();
                    }
                }
            });

            Origami.Button(paper, "anim_bt_add", XEngine.Rosetta.Loc.Get("animator.add_motion"), () =>
            {
                Undo.Snapshot(_controller);
                float next = children.Count > 0 ? children[children.Count - 1].Threshold + 0.25f : 0f;
                children.Add(new BlendTree.Child { Threshold = next });
            }).Show();
        }
    }

    private void DrawTransitionGroup(Paper paper, float w, Func<bool>? presentationIsCurrent, string[] selectedTransitionSnapshot)
    {
        using (paper.Column("anim_ins_tg").Width(w).Height(UnitValue.Auto).Enter())
        {
            Origami.Label(paper, "anim_ins_tgh", $"{_selectedTransitionNames.Count} transitions").Show();
            for (int i = 0; i < _selectedTransitionNames.Count; i++)
            {
                int idx = i;
                string name = _selectedTransitionNames[i];
                var t = FindTransition(name);
                if (t == null) continue;
                var target = new TransitionInspectorTarget(this, paper, name, t, presentationIsCurrent, selectedTransitionSnapshot);
                using (paper.Row($"anim_ins_tg{i}").Width(w).Height(22).ColBetween(4).Enter())
                {
                    bool selected = name == _selectedTransitionName;
                    Origami.Button(paper, $"anim_ins_tgs{i}", selected ? "●" : "○", () =>
                    {
                        target.SelectGroupTransition();
                    }).Show();
                    Origami.Label(paper, $"anim_ins_tgn{i}", name).Show();
                    if (t != null)
                    {
                        Origami.Toggle(paper, $"anim_ins_tgso{i}", t.Solo, v => target.Change(() => t.Solo = v)).LabelRight("Solo").Show();
                        Origami.Toggle(paper, $"anim_ins_tgmu{i}", t.Mute, v => target.Change(() => t.Mute = v)).LabelRight("Mute").Show();
                    }
                    Origami.Button(paper, $"anim_ins_tgu{i}", "↑", () =>
                    {
                        if (!target.IsCurrent || Modal.IsOpen) return;
                        string? owner = FindOwnerState(name);
                        if (owner != null)
                        {
                            if (_controller == null) return;
                            Undo.Snapshot(_controller);
                            if (!MoveTransition(owner, name, -1)) return;
                        }
                        if (idx > 0)
                        {
                            _selectedTransitionNames.RemoveAt(idx);
                            _selectedTransitionNames.Insert(idx - 1, name);
                            _transitionBindingEpoch++;
                            BumpContent(); BumpVisual();
                        }
                    }).Show();
                    Origami.Button(paper, $"anim_ins_tgd{i}", "↓", () =>
                    {
                        if (!target.IsCurrent || Modal.IsOpen) return;
                        string? owner = FindOwnerState(name);
                        if (owner != null)
                        {
                            if (_controller == null) return;
                            Undo.Snapshot(_controller);
                            if (!MoveTransition(owner, name, 1)) return;
                        }
                        if (idx + 1 < _selectedTransitionNames.Count)
                        {
                            _selectedTransitionNames.RemoveAt(idx);
                            _selectedTransitionNames.Insert(idx + 1, name);
                            _transitionBindingEpoch++;
                            BumpContent(); BumpVisual();
                        }
                    }).Show();
                }
            }
        }
    }

    private string? FindOwnerState(string transitionName)
    {
        if (_controller == null) return null;
        var states = AnimatorControllerEditGraph.States(_controller, _selectedLayerIndex, _smPath);
        for (int i = 0; i < states.Count; i++)
        {
            var names = states[i].TransitionNames;
            for (int n = 0; n < names.Count; n++)
            {
                if (names[n] == transitionName)
                    return states[i].Name;
            }
        }
        return null;
    }

    private void DrawTransitionTimeline(Paper paper, float w, TransitionInspectorTarget target)
    {
        AnimatorController.Transition t = target.Transition;
        var box = paper.Box("anim_ins_tl")
            .Width(w).Height(TransitionTimelineLayout.Height)
            .BackgroundColor(AnimationEditorChrome.Canvas)
            .OnDragStart(e =>
            {
                if (!target.IsCurrent || Modal.IsOpen)
                {
                    _tlHit = TransitionTimelineLayout.Hit.None;
                    return;
                }
                var layout = TransitionTimelineLayout.Compute(
                    0, 0, (float)e.ElementRect.Size.X, TransitionTimelineLayout.Height,
                    t.Duration, t.Offset, t.ExitTime, t.HasExitTime, t.HasFixedDuration);
                _tlHit = TransitionTimelineLayout.HitTest(layout, (float)e.RelativePosition.X, (float)e.RelativePosition.Y);
                _tlLastX = (float)e.RelativePosition.X;
                if (_tlHit == TransitionTimelineLayout.Hit.None) return;
                Undo.Snapshot(target.Controller);
            })
            .OnDragging(e =>
            {
                if (_tlHit == TransitionTimelineLayout.Hit.None) return;
                if (!target.IsCurrent || Modal.IsOpen)
                {
                    _tlHit = TransitionTimelineLayout.Hit.None;
                    return;
                }
                float x = (float)e.RelativePosition.X;
                float width = (float)e.ElementRect.Size.X;
                var layout = TransitionTimelineLayout.Compute(
                    0, 0, width, TransitionTimelineLayout.Height,
                    t.Duration, t.Offset, t.ExitTime, t.HasExitTime, t.HasFixedDuration);
                float dur = t.Duration, off = t.Offset, exit = t.ExitTime;
                TransitionTimelineLayout.ApplyDrag(_tlHit, x - _tlLastX, width, layout.ViewLength, ref dur, ref off, ref exit);
                target.Change(() =>
                {
                    t.Duration = dur;
                    t.Offset = off;
                    t.ExitTime = exit;
                });
                _tlLastX = x;
            })
            .OnDragEnd(_ => _tlHit = TransitionTimelineLayout.Hit.None)
            .OnPostLayout((handle, _) =>
            {
                PaintTransitionTimeline(paper, ref handle, t);
            });
        using (box.Enter()) { }
    }

    private static void DrawTransitionTimelineContent(Canvas canvas, Rect r, AnimatorController.Transition t)
    {
        float x = (float)r.Min.X, y = (float)r.Min.Y, w = (float)r.Size.X, h = (float)r.Size.Y;
        var layout = TransitionTimelineLayout.Compute(
            x, y, w, h, t.Duration, t.Offset, t.ExitTime, t.HasExitTime, t.HasFixedDuration);
        canvas.RoundedRectFilled(layout.SourceX, layout.SourceY, layout.SourceW, TransitionTimelineLayout.BarH,
            3f, Color32.FromArgb(220, 70, 110, 160));
        canvas.RoundedRectFilled(layout.DestX, layout.DestY, layout.DestW, TransitionTimelineLayout.BarH,
            3f, Color32.FromArgb(220, 90, 140, 90));
        canvas.RoundedRectFilled(layout.CrossX, layout.CrossY, layout.CrossW, TransitionTimelineLayout.BarH,
            2f, Color32.FromArgb(140, 220, 180, 70));
        if (layout.HasExitTime)
        {
            canvas.SetStrokeColor(Color32.FromArgb(255, 240, 200, 80));
            canvas.SetStrokeWidth(2f);
            canvas.BeginPath();
            canvas.MoveTo(layout.ExitX, layout.SourceY - 2f);
            canvas.LineTo(layout.ExitX, layout.SourceY + TransitionTimelineLayout.BarH + 2f);
            canvas.Stroke();
        }
    }

    private void DrawTransitionInspector(Paper paper, float w, TransitionInspectorTarget target)
    {
        AnimatorController.Transition t = target.Transition;
        using (paper.Column("anim_ins_t").Width(w).Height(UnitValue.Auto).Enter())
        {
            using (paper.Row("anim_ins_t1").Width(w).Height(24).ColBetween(8).Enter())
            {
                Origami.Label(paper, "anim_ins_tnl", "→").Show();
                string destLabel = t.DestinationStateName == ExitNodeId ? "Exit" : t.DestinationStateName;
                Origami.Label(paper, "anim_ins_tn", destLabel).Show();
                Origami.Label(paper, "anim_ins_tdl", XEngine.Rosetta.Loc.Get("animator.duration")).Show();
                Origami.NumericField(paper, "anim_ins_td", t.Duration, v => target.Change(() => t.Duration = v)).Show();
                Origami.Label(paper, "anim_ins_tol", XEngine.Rosetta.Loc.Get("animator.offset")).Show();
                Origami.NumericField(paper, "anim_ins_to", t.Offset, v => target.Change(() => t.Offset = v)).Show();
            }
            DrawTransitionTimeline(paper, w, target);
            using (paper.Row("anim_ins_t2").Width(w).Height(24).ColBetween(8).Enter())
            {
                Origami.Toggle(paper, "anim_ins_te", t.HasExitTime, v => target.Change(() => t.HasExitTime = v)).LabelRight(XEngine.Rosetta.Loc.Get("animator.exit_time")).Show();
                if (t.HasExitTime)
                    Origami.NumericField(paper, "anim_ins_tet", t.ExitTime, v => target.Change(() => t.ExitTime = v)).Show();
                Origami.Toggle(paper, "anim_ins_tso", t.Solo, v => target.Change(() => t.Solo = v)).LabelRight("Solo").Show();
                Origami.Toggle(paper, "anim_ins_tmu", t.Mute, v => target.Change(() => t.Mute = v)).LabelRight("Mute").Show();
            }
            using (paper.Row("anim_ins_tfd").Width(w).Height(24).ColBetween(8).Enter())
            {
                Origami.Toggle(paper, "anim_ins_thf", t.HasFixedDuration, v => target.Change(() => t.HasFixedDuration = v)).LabelRight(XEngine.Rosetta.Loc.Get("animator.fixed_duration")).Show();
                Origami.Toggle(paper, "anim_ins_toi", t.OrderedInterruption, v => target.Change(() => t.OrderedInterruption = v)).LabelRight(XEngine.Rosetta.Loc.Get("animator.ordered")).Show();
                Origami.Toggle(paper, "anim_ins_tcs", t.CanTransitionToSelf, v => target.Change(() => t.CanTransitionToSelf = v)).LabelRight(XEngine.Rosetta.Loc.Get("animator.can_transition_to_self")).Show();
            }
            using (paper.Row("anim_ins_tis").Width(w).Height(24).ColBetween(8).Enter())
            {
                Origami.Label(paper, "anim_ins_tisl", XEngine.Rosetta.Loc.Get("animator.interruption")).Show();
                Origami.EnumDropdown(paper, "anim_ins_tisv", t.InterruptionSource, v => target.Change(() => t.InterruptionSource = v)).Show();
            }
            using (paper.Row("anim_ins_t3").Width(w).Height(24).ColBetween(8).Enter())
            {
                Origami.Label(paper, "anim_ins_tcl", $"Conditions: {t.Conditions.Count}").Show();
                Origami.Button(paper, "anim_ins_tca", "+", () => target.Change(() =>
                    t.Conditions.Add(new AnimatorController.Condition { Mode = ConditionMode.If, ParamName = "", Threshold = 0f }))).Show();
            }
            for (int i = 0; i < t.Conditions.Count; i++)
            {
                int idx = i;
                var c = t.Conditions[i];
                ConditionMode modeAtDraw = c.Mode;
                using (paper.Row($"anim_ins_tc{i}").Width(w).Height(22).ColBetween(4).Enter())
                {
                    string[] parmNames = target.ParameterNames;
                    int selIdx = Math.Max(0, Array.IndexOf(parmNames, c.ParamName));
                    Origami.Dropdown(paper, $"anim_ins_tcp{i}", selIdx, si =>
                    {
                        if (si >= 0 && si < target.ParameterCount)
                            target.ChangeConditionParameter(idx, c, modeAtDraw, si);
                    }, parmNames).Show();

                    Origami.EnumDropdown(paper, $"anim_ins_tcm{i}", c.Mode, v =>
                        target.ChangeCondition(idx, c, modeAtDraw, () => c.Mode = v)).Show();

                    if (c.Mode is ConditionMode.Greater or ConditionMode.Less or ConditionMode.Equals or ConditionMode.NotEqual)
                        Origami.NumericField(paper, $"anim_ins_tct{i}", c.Threshold, v =>
                            target.ChangeCondition(idx, c, modeAtDraw, () => c.Threshold = v)).Show();

                    Origami.Button(paper, $"anim_ins_tcd{i}", "×", () =>
                        target.ChangeCondition(idx, c, modeAtDraw, () => t.Conditions.RemoveAt(idx))).Show();
                }
            }
        }
    }

    private static bool IsSpecialNode(string id)
        => id == EntryNodeId || id == AnyStateNodeId || id == ExitNodeId
            || id == UpNodeId || id.StartsWith(StateMachinePrefix, StringComparison.Ordinal);

    private static string SmNodeId(string name) => StateMachinePrefix + name;

    private static bool TrySmName(string id, out string name)
    {
        if (!string.IsNullOrEmpty(id) && id.StartsWith(StateMachinePrefix, StringComparison.Ordinal))
        {
            name = id.Substring(StateMachinePrefix.Length);
            return name.Length > 0;
        }
        name = string.Empty;
        return false;
    }

    private string DestNodeId(string dest)
    {
        if (string.IsNullOrEmpty(dest) || dest == ExitNodeId)
            return dest;
        if (_controller == null) return dest;
        var children = AnimatorControllerEditGraph.ChildMachines(_controller, _selectedLayerIndex, _smPath);
        for (int i = 0; i < children.Count; i++)
        {
            if (children[i].Name == dest)
                return SmNodeId(dest);
        }
        return dest;
    }

    private void DeleteStateMachineNamed(string name)
    {
        if (_controller == null) return;
        Undo.Snapshot(_controller);
        if (AnimatorControllerEditGraph.DeleteStateMachine(_controller, _selectedLayerIndex, _smPath, name))
            _graphDirty = true;
    }

    private AnimatorController.State? FindStateByName(string name)
        => _controller == null ? null : AnimatorControllerEditGraph.FindState(_controller, _selectedLayerIndex, name, _smPath);

    private AnimatorController.Transition? FindTransition(string name)
        => _controller == null ? null : AnimatorControllerEditGraph.FindTransition(_controller, _selectedLayerIndex, name, _smPath);

    public void SelectStates(params string[] names)
    {
        _selectedStateNames.Clear();
        for (int i = 0; i < names.Length; i++)
        {
            if (!string.IsNullOrEmpty(names[i]) && !IsSpecialNode(names[i]))
                _selectedStateNames.Add(names[i]);
        }
        _selectedStateName = _selectedStateNames.Count > 0 ? _selectedStateNames[0] : null;
        _selectedTransitionNames.Clear(); _selectedTransitionName = null; _pinTransitionInspector = false;
        ResetTransitionListSelection();
        _ctrl.SelectNodes(_selectedStateNames);
        if (_selectedStateName != null) PublishGraphInspectorSelection();
    }

    public void SelectAllStates()
    {
        if (_controller == null) return;
        var states = AnimatorControllerEditGraph.States(_controller, _selectedLayerIndex, _smPath);
        var names = new string[states.Count];
        for (int i = 0; i < states.Count; i++)
            names[i] = states[i].Name;
        SelectStates(names);
    }

    public void FrameSelected() => _ctrl.FrameSelection();

    public void CopySelection()
    {
        if (_controller == null || _selectedStateNames.Count == 0) return;
        AnimatorGraphClipboard.Copy(_controller, _selectedLayerIndex, _selectedStateNames, _smPath);
    }

    public List<string> PasteClipboard()
    {
        var created = new List<string>();
        if (_controller == null) return created;
        Undo.Snapshot(_controller);
        created = AnimatorGraphClipboard.Paste(_controller, _selectedLayerIndex, path: _smPath);
        if (created.Count > 0)
        {
            _graphDirty = true;
            SelectStates(created.ToArray());
        }
        return created;
    }

    public List<string> DuplicateSelection()
    {
        var created = new List<string>();
        if (_controller == null || _selectedStateNames.Count == 0) return created;
        Undo.Snapshot(_controller);
        created = AnimatorGraphClipboard.Duplicate(_controller, _selectedLayerIndex, _selectedStateNames, _smPath);
        if (created.Count > 0)
        {
            _graphDirty = true;
            SelectStates(created.ToArray());
        }
        return created;
    }

    public bool AddBehaviourToSelected(string typeName)
    {
        if (string.IsNullOrEmpty(typeName) || _selectedStateName == null) return false;
        var s = FindStateByName(_selectedStateName);
        if (s == null) return false;
        s.Behaviours.Add(StateMachineBehaviourSlot.Create(typeName));
        return true;
    }

    public void ShowBehaviourPicker(bool show)
    {
        _behaviourPicker = show;
        _behaviourPickerState = _selectedStateName == null ? null : FindStateByName(_selectedStateName);
        _behaviourPickerController = _controller;
    }

    internal void ProbeSelectFirstState()
    {
        if (_controller == null) return;
        var states = AnimatorControllerEditGraph.States(_controller, _selectedLayerIndex, _smPath);
        if (states.Count == 0) return;
        _selectedStateName = states[0].Name;
        _selectedStateNames.Clear();
        _selectedStateNames.Add(_selectedStateName);
        _selectedTransitionName = null;
        _selectedTransitionNames.Clear();
        BumpVisual();
    }

    internal void ProbeAddState()
    {
        CreateStateAt(new Float2(80f, 80f));
        BumpContent();
    }
}
