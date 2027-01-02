using System;
using System.Collections.Generic;
using System.Linq;

using XEngine.OrigamiUI;
using XEngine.Editor.GUI;
using XEngine.Editor.GUI.Popups;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Runtime.SceneManagement;
using XEngine.Rosetta;
using XEngine.Vector;

using Color = System.Drawing.Color;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.Core;
using XEngine.Editor.Theming;
using XEngine.Editor.Utils;
using XEngine.Editor.UI;
using XEngine.Editor.UI.Rendering;

namespace XEngine.Editor.GUI.Panels;

public class HierarchyPanel : DockPanel, IScriptReloadCleanup
{
    [MenuItem("Window/General/Hierarchy", priority: 2)]
    static void Open() => EditorApplication.Instance?.OpenPanel(typeof(HierarchyPanel));

    public override string Title => Loc.Get("panel.hierarchy");
    public override string Icon => EditorIconBindings.PanelHierarchy;

    // The drag-hover targets are scene GameObjects; drop them before a hot-reload unload so they
    // don't pin the script AssemblyLoadContext. (Normally null outside an active drag.)
    public void OnScriptReloadCleanup()
    {
        CloseColumnVisibilityMenu();
        DetachSearchWindowOwner();
        _assetStyles.Dispose();
        _pingedGameObjects.Clear();
        _lastHierarchyPingGuid = Guid.Empty;
        _dragHoverTarget = null;
        _dragHoverTargetNext = null;
        _dragHoverSceneTarget = null;
        _dragHoverSceneTargetNext = null;
        _isolationRootId = Guid.Empty;
        ClearTreeCache();
        _sceneMarkCacheScene = null;
        _sceneMarkCacheStructureVersion = long.MinValue;
        _sceneMarkCacheVisibilityVersion = int.MinValue;
        _sceneMarkTraversal.Clear();
    }

    private void ClearTreeCache()
    {
        _treePaintRegion?.Dispose(); _treePaintRegion = null; _treePaintPaper = null;
        _treeBuilder?.Dispose();
        _treeBuilder = null; _treeBuilderPaper = null; _treeBuilderTheme = null;
        _treeCacheKey = default;
        _rowIndex = null;
        _hasTreeCache = false;
        _horizontalLayout.Clear();
        _treeNodes.Clear();
        _treeNodePool.Clear();
        _flatObjects.Clear();
        _displayRoots.Clear();
        _goStyles.Clear();
        _expandState.Clear();
        _lastSelectionVersion = long.MinValue;
    }

    public override void OnClosed()
    {
        OnScriptReloadCleanup();
        _paper = null;
        _expandStore.Clear();
        _forceExpandedIds.Clear();
    }

    private string _searchText = "";
    private string? _parsedSearchText; // reference identity of the last parsed _searchText
    private HierarchySearchMode _searchMode;
    private HierarchySearchMode _parsedSearchMode;
    private HierarchySearchQuery _searchQuery;
    private HierarchySearchWindow? _searchWindow;
    private readonly List<int> _visibleIndices = new();
    private bool _sceneExpanded = true;
    private Scene? _dragHoverSceneTarget;
    private Scene? _dragHoverSceneTargetNext;
    private string? _dragHoverSceneNodeId;
    private string? _dragHoverSceneNodeIdNext;

    private sealed class HierarchySceneRowData
    {
        public EditorSceneSlot? Slot;
        public Scene? Scene;
        public string DisplayName = "";
        public bool IsLoaded;
        public bool IsActive;
        public bool IsDirty;
        public bool IsDontDestroyOnLoad;
        public string NodeId = "";
    }
    // Alphabetical display sort (Unity's optional hierarchy sort); off = transform sibling order.
    private bool _alphaSort;
    // Unity's Hierarchy Isolation mode is scene-local: retain only the selected object and its
    // descendants in the tree until the user exits the mode or the object disappears.
    private Guid _isolationRootId;
    private bool _visibilityColumnVisible = true;
    private bool _pickingColumnVisible = true;
    private object? _columnVisibilityMenuToken;
    private Paper? _paper;
    private readonly HierarchyHorizontalLayout _horizontalLayout = new();
    private readonly HierarchyAssetStyleObserver _assetStyles = new();
    private TreeBuilder? _treeBuilder;
    private Paper? _treeBuilderPaper;
    private OrigamiTheme? _treeBuilderTheme;
    private UiPaperSubtreeRegion? _treePaintRegion;
    private Paper? _treePaintPaper;
    private readonly UiMemoryBudget _treeGeometryBudget = new(8 * 1024 * 1024);
    private readonly UiMemoryBudget _treeAtlasBudget = new(16 * 1024 * 1024);

    private void AttachTreePaintReference(Paper paper)
    {
        if (!Program.HierarchyPaintReference || !paper.Renderer.SupportsRenderLayers) return;
        if (_treePaintRegion == null || !ReferenceEquals(_treePaintPaper, paper))
        {
            _treePaintRegion?.Dispose();
            if (Program.HierarchyPaintSharedAtlas)
            {
                paper.StabilizeFontAtlasBeforeRender = true;
                paper.Canvas.EnableFontAtlasRetirement();
            }
            int atlasSize = Program.HierarchyPaintMatchAtlas ? paper.Renderer.GetTextureSize(paper.Canvas.FontAtlasTexture).X : 512;
            _treePaintRegion = new UiPaperSubtreeRegion(paper, _treeGeometryBudget, _treeAtlasBudget, atlasSize,
                shareHostFonts: Program.HierarchyPaintSharedAtlas, compareVisualState: Program.HierarchyPaintIncremental);
            _treePaintPaper = paper;
        }
        // Production integration reference: never reuse unversioned visual state.
        // Incremental reuse is gated on the subsequent visual-dependency implementation.
        if (!Program.HierarchyPaintIncremental) _treePaintRegion.Invalidate();
        _treePaintRegion.Attach(paper.CurrentParent);
    }

    private TreeBuilder GetTreeBuilder(Paper paper, float width, float height)
    {
        if (!Program.IncrementalHierarchy)
            return Origami.Tree(paper, "hier_tree", width, height).RowHeight(HierarchyTableLayout.RowHeight);
        if (_treeBuilder == null || !ReferenceEquals(_treeBuilderPaper, paper) || !ReferenceEquals(_treeBuilderTheme, Origami.Current))
        {
            _treeBuilder?.Dispose();
            _treeBuilder = Origami.Tree(paper, "hier_tree", width, height);
            _treeBuilderPaper = paper; _treeBuilderTheme = Origami.Current;
        }
        return _treeBuilder.Size(width, height).RowHeight(HierarchyTableLayout.RowHeight);
    }
    // Rename state is managed by RenameOverlay

    private const float ToolbarHeight = EditorToolbar.HierarchyHeight;
    private float LeadingColumnWidth
        => (_visibilityColumnVisible ? HierarchyTableLayout.ColumnWidth : 0)
            + (_pickingColumnVisible ? HierarchyTableLayout.ColumnWidth : 0);

    // Drag-drop state
    private bool _assetDropTarget;
    internal enum DropPosition { Into, Above, Below }
    // Double-buffered drag hover state: deferred callbacks write to *Next,
    // promoted to current at frame start so layout reads the resolved value.
    private GameObject? _dragHoverTarget;
    private string? _dragHoverTargetId;
    private float _dragHoverNormalizedY;
    private GameObject? _dragHoverTargetNext;
    private string? _dragHoverTargetIdNext;
    private float _dragHoverNormalizedYNext;

    // Ping state which GOs in the hierarchy match the pinged GUID
    private static Guid _lastHierarchyPingGuid;
    private static readonly HashSet<GameObject> _pingedGameObjects = new();

    // IDs of nodes that need force-expanding (parents of pinged GOs)
    private readonly HashSet<string> _forceExpandedIds = new();
    // Filled by the tree each frame with each node's resolved expanded state, so drag-drop can turn a
    // "below" drop on an expanded node into a "first child" drop (where its first child visually sits).
    private readonly Dictionary<string, bool> _expandState = new();
    // Panel-owned source of truth for raw per-node expand flags (keyed by GameObject identifier).
    // Paper element storage is wiped for any element not drawn that frame (inactive dock tab,
    // collapsed scene section, hot reload), so the tree's expand state must live here instead.
    private readonly Dictionary<string, bool> _expandStore = new();
    // Identity hash of the scene the expand store belongs to; a scene switch clears stale entries.
    private int _expandStoreSceneId;
    private EditorThemeMode _cachedThemeMode = EditorTheme.Mode;
    // Set by RestoreState: the next scene to load adopts the restored expand entries instead of
    // clearing them (the runtime scene hash is never stable across sessions).
    private bool _adoptRestoredExpandStore;
    private Scene? _sceneMarkCacheScene;
    private long _sceneMarkCacheStructureVersion = long.MinValue;
    private int _sceneMarkCacheVisibilityVersion = int.MinValue;
    private HierarchySceneMarkState _sceneMarkCache;
    private readonly List<GameObject> _sceneMarkTraversal = new();
    // Last Selection.ChangeVersion processed by reveal-on-selection.
    private long _lastSelectionVersion = long.MinValue;
    private readonly List<TreeNode> _treeNodes = new();
    private readonly List<TreeNode> _collapsedTreeNodes = new();
    private readonly List<object> _flatObjects = new();
    private readonly List<TreeNode> _treeNodePool = new();
    private readonly List<GameObject> _displayRoots = new();
    private readonly Dictionary<string, (IOrigamiIcon icon, Color color)> _goStyles = new();
    private HierarchyTreeKey _treeCacheKey;
    private bool _hasTreeCache;
    private bool _treeCacheIndexed;
    private HierarchyRowIndex? _rowIndex;
    private bool _rowIndexOverflow;
    internal long TreeModelBuilds { get; private set; }

    public override void OnGUI(Paper paper, float width, float height)
    {
        // Named like the SceneView/GameView scopes so live captures can attribute the Hierarchy
        // model rebuild + row build separately from the rest of UI.Base.
        using var profilerScope = EditorProfiler.BeginCpuScope("Hierarchy");
        _paper = paper;
        var font = EditorTheme.DefaultFont;
        if (font == null) return;
        if (!string.IsNullOrEmpty(Program.HierarchySearch) && _searchText.Length == 0)
            _searchText = Program.HierarchySearch;
        if (!ReferenceEquals(_parsedSearchText, _searchText) || _parsedSearchMode != _searchMode)
        {
            _searchQuery = HierarchySearch.Parse(_searchText, _searchMode);
            _parsedSearchText = _searchText;
            _parsedSearchMode = _searchMode;
        }

        // Promote deferred hover state then clear the next slot. OnHover callbacks
        // fire every frame the mouse is over a node, so clearing is safe - the callback
        // will re-set it if still hovering. On the drop frame keep the current value.
        if (DragDrop.IsDropFrame)
        {
            // Drop frame: _dragHoverTarget already has the right value
        }
        else
        {
            _dragHoverTarget = _dragHoverTargetNext;
            _dragHoverTargetId = _dragHoverTargetIdNext;
            _dragHoverNormalizedY = _dragHoverNormalizedYNext;
            _dragHoverSceneTarget = _dragHoverSceneTargetNext;
            _dragHoverSceneNodeId = _dragHoverSceneNodeIdNext;
            _dragHoverTargetNext = null;
            _dragHoverTargetIdNext = null;
            _dragHoverNormalizedYNext = 0f;
            _dragHoverSceneTargetNext = null;
            _dragHoverSceneNodeIdNext = null;
        }

        var scene = Scene.Current;
        _assetStyles.Bind(EditorAssetBackend.Instance);

        if (_cachedThemeMode != EditorTheme.Mode)
        {
            _cachedThemeMode = EditorTheme.Mode;
            ClearTreeCache();
        }

        // A scene switch invalidates every stored expand flag (identifiers belong to the old scene).
        int sceneIdentity = scene != null ? System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(scene) : 0;
        if (sceneIdentity != _expandStoreSceneId)
        {
            ClearTreeCache();
            _expandStoreSceneId = sceneIdentity;
            // Entries restored from layout state belong to the scene now loading for the first
            // time this session; identifiers are persistent Guids, so stale ones just never match.
            if (_adoptRestoredExpandStore && sceneIdentity != 0)
                _adoptRestoredExpandStore = false;
            else
                _expandStore.Clear();
        }

        using (paper.Column("hier_root")
            .Size(width, height)
            .OnClick(0, (_, _) => Selection.Clear())
            //.OnRightClick(0, (_, _) => Selection.Clear())
            .Enter())
        {
            // Multi-level Prefab Stage breadcrumb + Auto Save
            if (PrefabEditingMode.IsEditing)
            {
                using (paper.Row("hier_prefab_breadcrumb")
                    .Height(24)
                    .BackgroundColor(Color.FromArgb(40, EditorHierarchyStyle.PrefabText))
                    .Rounded(3).Margin(4, 4, 4, 0)
                    .ChildLeft(6).RowBetween(4)
                    .Enter())
                {
                    paper.Box("hier_prefab_back")
                        .Width(UnitValue.Auto).Height(24)
                        .Text($"{EditorIcons.ArrowLeft}  {Loc.Get("hierarchy.back")}", font)
                        .TextColor(EditorTheme.IsLight ? EditorTheme.Blue300 : EditorHierarchyStyle.PrefabText)
                        .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleLeft)
                        .Hovered.TextColor(EditorTheme.Ink500).End()
                        .OnClick(0, (_, _) => PrefabEditingMode.Exit());

                    paper.Box("hier_prefab_sep_scene")
                        .Width(UnitValue.Auto).Height(24)
                        .Text(EditorIcons.ChevronRight, font)
                        .TextColor(EditorTheme.Ink400)
                        .FontSize(8f).Alignment(TextAlignment.MiddleCenter);

                    string sceneName = PrefabEditingMode.OriginalSceneName ?? Loc.Get("panel.scene");
                    paper.Box("hier_prefab_scene")
                        .Width(UnitValue.Auto).Height(24)
                        .Text(sceneName, font)
                        .TextColor(EditorTheme.Ink400)
                        .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleLeft)
                        .Hovered.TextColor(EditorTheme.Ink500).End()
                        .OnClick(0, (_, _) => PrefabEditingMode.ExitAll());

                    var stages = PrefabEditingMode.StageStack;
                    for (int s = 0; s < stages.Count; s++)
                    {
                        int targetDepth = s + 1;
                        bool isActiveStage = s == stages.Count - 1;
                        var stage = stages[s];

                        paper.Box(UiId.Cat("hier_pf_sep_", s))
                            .Width(UnitValue.Auto).Height(24)
                            .Text(EditorIcons.ChevronRight, font)
                            .TextColor(EditorTheme.Ink400)
                            .FontSize(8f).Alignment(TextAlignment.MiddleCenter);

                        string stageLabel = stage.IsVariant ? $"{stage.DisplayName} (Variant)" : stage.DisplayName;
                        var stageBox = paper.Box(UiId.Cat("hier_pf_stage_", s))
                            .Width(UnitValue.Auto).Height(24)
                            .Text(stageLabel, font)
                            .TextColor(isActiveStage
                                ? (EditorTheme.IsLight ? EditorTheme.Blue300 : EditorHierarchyStyle.PrefabText)
                                : EditorTheme.Ink400)
                            .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleLeft);
                        if (!isActiveStage)
                            stageBox.Hovered.TextColor(EditorTheme.Ink500).End()
                                .OnClick(targetDepth, (depth, _) => PrefabEditingMode.PopToDepth(depth));
                    }

                    if (PrefabEditingMode.IsEditingVariant && PrefabEditingMode.EditingBasePrefabGuid != Guid.Empty)
                    {
                        Guid baseGuid = PrefabEditingMode.EditingBasePrefabGuid;
                        if (AssetDatabase.Get(baseGuid) is PrefabAsset { IsReadOnly: false })
                        {
                            Origami.Button(paper, "hier_pf_open_base", "Open Base", () => PrefabEditingMode.Enter(baseGuid))
                                .Width(68).Height(20).Show();
                        }
                    }

                    paper.Box("hier_prefab_spacer").Width(UnitValue.Stretch());

                    Origami.Checkbox(paper, "hier_pf_autosave", PrefabEditingMode.AutoSave, v => PrefabEditingMode.AutoSave = v)
                        .Small().Label("Auto Save").Show();

                    if (!PrefabEditingMode.AutoSave)
                    {
                        Origami.Button(paper, "hier_prefab_save", EditorIcons.FloppyDisk, () => PrefabEditingMode.Save())
                            .Width(26).Height(20).Tooltip("Save Prefab").Show();
                    }

                    Origami.Button(paper, "hier_prefab_save_exit", $"{EditorIcons.FloppyDisk}  {Loc.Get("hierarchy.save_and_exit")}", () => PrefabEditingMode.SaveAndExit()).Width(96).Show();
                }
            }

            // Toolbar
            DrawToolbar(paper, font, width);
            DrawColumnHeader(paper, font);

            if (scene == null)
            {
                EditorGUI.EmptyState(paper, "hier_empty", Loc.Get("hierarchy.no_scene_loaded"), font);
                Origami.Button(paper, "hier_create_scene", $"{EditorIcons.Plus}  {Loc.Get("hierarchy.new_scene")}", SceneFileCommands.New).Width(120).Show();
                return;
            }

            IReadOnlyList<EditorSceneSlot> openSlots = EditorSceneManager.OpenScenes;
            Scene? ddolScene = SceneManager.GetDontDestroyOnLoadScene();
            bool hasDdol = ddolScene is { IsDisposed: false, IsEmpty: false };
            bool isManagedCurrent = SceneManager.IsSceneLoaded(scene);
            bool isMultiScene = !PrefabEditingMode.IsEditing && isManagedCurrent
                && (openSlots.Count > 1 || (openSlots.Count == 1 && !openSlots[0].IsLoaded) || hasDdol);

            if (!isMultiScene)
            {
                // Single-scene section header (collapsible, open by default)
                var sceneMarkState = GetSceneMarkState(scene);
                bool singleDirty = EditorSceneManager.IsSceneDirty(scene);
                string singleLabel = singleDirty ? $"{scene.Name}*" : scene.Name;
                var boldFont = EditorTheme.FontSemiBold ?? EditorTheme.FontBold ?? font;
                using (paper.Row("hier_scene_hdr")
                    .Height(HierarchyTableLayout.RowHeight)
                    .BackgroundColor(EditorHierarchyStyle.SceneRow).Rounded(0f).Margin(0)
                    .Hovered.BackgroundColor(EditorHierarchyStyle.HoverRow).End()
                    .StopEventPropagation()
                    .OnClick(0, (_, _) => _sceneExpanded = !_sceneExpanded)
                    .Enter())
                {
                    DrawSceneLeadingColumns(paper, scene, sceneMarkState);

                    paper.Box("hier_scene_indent")
                        .Width(HierarchyTableLayout.SceneIndent).Height(HierarchyTableLayout.RowHeight).IsNotInteractable();

                    paper.Box("hier_scene_caret")
                        .Width(HierarchyTableLayout.CaretWidth).Height(HierarchyTableLayout.RowHeight).IsNotInteractable()
                        .Text(_sceneExpanded ? EditorIcons.ChevronDown : EditorIcons.ChevronRight, font)
                        .TextColor(EditorTheme.Ink300)
                        .FontSize(9f).Alignment(TextAlignment.MiddleCenter);

                    paper.Box("hier_scene_icon")
                        .Width(HierarchyTableLayout.IconWidth).Height(HierarchyTableLayout.RowHeight).IsNotInteractable()
                        .Icon(paper, EditorHierarchyIcons.Instance.Scene, Color.White, size: 16f);

                    paper.Box("hier_scene_name_text")
                        .Width(UnitValue.StretchOne).Height(HierarchyTableLayout.RowHeight).ChildLeft(HierarchyTableLayout.NameInset)
                        .Text(singleLabel, boldFont)
                        .TextColor(EditorTheme.Ink500)
                        .FontSize(EditorTheme.FontSizeSmall)
                        .Alignment(TextAlignment.MiddleLeft);

                    // Expose scene-level commands from the scene row itself. Keep this
                    // menu attached to the row so right-clicking the header does not fall through
                    // to the empty-space Create menu.
                    BuildSceneContextMenu(paper, scene, sceneMarkState);
                }

                if (!_sceneExpanded)
                {
                    // A collapsed scene still occupies a table viewport. Keep the empty-row
                    // paint and release row bindings without rebuilding the scene model.
                    GetTreeBuilder(paper, width, TreeViewportHeight(height, hasTopSceneHeader: true))
                        .Nodes(_collapsedTreeNodes).RowIndex(null).ContentWidth(null)
                        .Padding(0).TopPadding(0).EmptyMessage(string.Empty)
                        .StripeColors(EditorHierarchyStyle.FirstObjectRow, EditorHierarchyStyle.NextObjectRow)
                        .ZebraStripes(fillViewport: true).Show();
                    return;
                }
            }

            using (paper.Box("hier_bg").Enter())
            {
                // Background right-click create menu only
                BuildBackgroundContextMenu(paper);

                // Track if the background (hier_bg) is hovered for drop-on-empty-space
                bool bgHovered = paper.IsParentHovered;
                if (DragDrop.IsDragging && bgHovered)
                {
                    var mode = DragVisualMode.Rejected;
                    if (DragDrop.Payload is GameObjectDragPayload draggedObjects)
                    {
                        if (_dragHoverSceneTarget != null && !_dragHoverSceneTarget.IsDisposed && _dragHoverSceneTarget.IsLoaded)
                        {
                            mode = DragVisualMode.Link;
                        }
                        else
                        {
                            bool into = _dragHoverNormalizedY >= .25f && _dragHoverNormalizedY <= .75f
                                || _dragHoverTarget != null && _dragHoverTargetId != null && _dragHoverNormalizedY > .75f
                                && IsTargetExpanded(_dragHoverTarget, _dragHoverTargetId);
                            if (EditorDragFeedback.CanHierarchyDrop(draggedObjects, _dragHoverTarget, into)) mode = DragVisualMode.Link;
                        }
                    }
                    else if (DragDrop.Payload is AssetDragPayload asset)
                    {
                        mode = EditorDragFeedback.HierarchyAssetMode(asset.AssetType);
                    }
                    DragDrop.SetVisualMode(paper, mode);
                }

                // Hierarchy keyboard shortcuts
                if (bgHovered && !ShortcutManager.IsRebinding)
                {
                    if (ShortcutManager.IsPressed("Hierarchy/Delete"))
                    {
                        DeleteGameObjects(ExcludeNestedSelections(Selection.GetSelected<GameObject>().ToList()));
                    }
                    else if (ShortcutManager.IsPressed("Hierarchy/Duplicate"))
                    {
                        var dupes = GameObjectClipboard.Duplicate(Selection.GetSelected<GameObject>().ToList());
                        if (dupes.Count > 0) Undo.RegisterCreatedObjectGroup(dupes, "Duplicate");
                    }
                    else if (ShortcutManager.IsPressed("Hierarchy/Copy"))
                    {
                        GameObjectClipboard.Copy(Selection.GetSelected<GameObject>().ToList());
                    }
                    else if (ShortcutManager.IsPressed("Hierarchy/Cut"))
                    {
                        GameObjectClipboard.Cut(Selection.GetSelected<GameObject>().ToList());
                    }
                    else if (ShortcutManager.IsPressed("Hierarchy/PasteAsChild"))
                    {
                        PasteFromClipboard(Selection.GetSelected<GameObject>().FirstOrDefault());
                    }
                    else if (ShortcutManager.IsPressed("Hierarchy/Paste"))
                    {
                        // Unity: paste as sibling of the selection (root when nothing is selected).
                        PasteFromClipboard(ValidParentOf(Selection.GetSelected<GameObject>().FirstOrDefault()));
                    }
                    else if (ShortcutManager.IsPressed("Hierarchy/SelectAll"))
                    {
                        Selection.Clear();
                        foreach (var obj in _flatObjects)
                            if (obj is GameObject goObj) Selection.AddToSelection(goObj);
                    }
                    else if (ShortcutManager.IsPressed("Hierarchy/Rename"))
                    {
                        var first = Selection.GetSelected<GameObject>().FirstOrDefault();
                        if (first != null)
                            StartRenameGO(first, Selection.GetSelected<GameObject>());
                    }
                    else if (ShortcutManager.IsPressed("Hierarchy/ToggleActive"))
                    {
                        var selected = new List<GameObject>();
                        foreach (var go in Selection.GetSelected<GameObject>()) selected.Add(go);
                        if (selected.Count > 0)
                            ToggleSelectedActiveState(selected);
                    }
                }

                // Handle ping search for the pinged GUID among GameObjects and their component AssetRefs.
                bool pingIsNew = false;
                if (Selection.PingedGuid != Guid.Empty && Selection.PingedGuid != _lastHierarchyPingGuid)
                {
                    _lastHierarchyPingGuid = Selection.PingedGuid;
                    _pingedGameObjects.Clear();
                    if (isMultiScene)
                    {
                        for (int s = 0; s < openSlots.Count; s++)
                            if (openSlots[s].IsLoaded && openSlots[s].Scene is { IsDisposed: false } sc)
                                FindGameObjectsWithGuid(sc, Selection.PingedGuid, _pingedGameObjects);
                        if (hasDdol && ddolScene != null)
                            FindGameObjectsWithGuid(ddolScene, Selection.PingedGuid, _pingedGameObjects);
                    }
                    else
                    {
                        FindGameObjectsWithGuid(scene, Selection.PingedGuid, _pingedGameObjects);
                    }

                    // Collect parent IDs to force-expand so pinged GOs are visible
                    _forceExpandedIds.Clear();
                    foreach (var pinged in _pingedGameObjects)
                    {
                        var parent = pinged.Parent;
                        while (parent.IsValid())
                        {
                            _forceExpandedIds.Add(parent.Identifier.ToString());
                            parent = parent.Parent;
                        }
                    }
                    pingIsNew = _pingedGameObjects.Count > 0;
                }
                if (Selection.PingedGuid == Guid.Empty)
                {
                    _lastHierarchyPingGuid = Guid.Empty;
                    _pingedGameObjects.Clear();
                    _forceExpandedIds.Clear();
                }

                // Reveal-on-selection (Unity parity): when the selection changes, expand the ancestor
                // chain of every selected GameObject so its row is visible.
                bool selectionRevealPending = false;
                if (Selection.ChangeVersion != _lastSelectionVersion)
                {
                    _lastSelectionVersion = Selection.ChangeVersion;
                    foreach (var selectedGo in Selection.GetSelected<GameObject>())
                    {
                        if (!selectedGo.IsValid()) continue;
                        if (!isMultiScene && selectedGo.Scene != scene) continue;
                        var ancestor = selectedGo.Parent;
                        while (ancestor.IsValid())
                        {
                            string ancestorId = ancestor.Identifier.ToString();
                            if (!_expandStore.TryGetValue(ancestorId, out bool wasExpanded) || !wasExpanded)
                            {
                                _expandStore[ancestorId] = true;
                                _rowIndex?.SetExpanded(ancestorId, true);
                                selectionRevealPending = true;
                            }
                            ancestor = ancestor.Parent;
                        }
                    }
                }

                float scrollHeight = TreeViewportHeight(height, hasTopSceneHeader: !isMultiScene);
                var treeNodes = _treeNodes;
                var flatObjects = _flatObjects;
                var treeKey = ComputeTreeKey(_searchText, _sceneExpanded, _alphaSort,
                    selectionDependent: !Program.IncrementalHierarchy || _rowIndexOverflow,
                    assetSource: _assetStyles.Source, assetStyleRevision: _assetStyles.Revision,
                    iconMode: (int)HierarchyGameObjectIconModeState.Current);
                if (!_hasTreeCache || _treeCacheIndexed != Program.IncrementalHierarchy || !treeKey.Equals(_treeCacheKey))
                {
                    RecycleTreeNodes();
                    if (isMultiScene)
                    {
                        BuildMultiSceneNodes(openSlots, hasDdol ? ddolScene : null, treeNodes, flatObjects);
                    }
                    else
                    {
                        var roots = GetDisplayRoots(scene);
                        for (int r = 0; r < roots.Count; r++)
                            BuildNodeList(roots[r], 0, treeNodes, flatObjects);
                    }
                    if (Program.IncrementalHierarchy)
                    {
                        bool fits = treeNodes.Count <= HierarchyRowIndex.MaxNodes;
                        if (!fits && !_rowIndexOverflow)
                            Runtime.Debug.LogWarning($"Hierarchy: {treeNodes.Count:N0} rows exceed the indexed tree limit ({HierarchyRowIndex.MaxNodes:N0}); using the whole-list tree.");
                        _rowIndexOverflow = !fits;
                        _rowIndex = fits ? new HierarchyRowIndex(treeNodes, _expandStore, _expandState) : null;
                    }
                    else
                    {
                        _rowIndex = null;
                        _rowIndexOverflow = false;
                    }
                    _treeCacheKey = treeKey;
                    _treeCacheIndexed = Program.IncrementalHierarchy;
                    _hasTreeCache = true;
                    TreeModelBuilds++;
                }
                else
                    RefreshDropIndicators();

                if (_rowIndex != null && font != null)
                    _horizontalLayout.Update(paper.Canvas, font, EditorTheme.FontSizeSmall, treeNodes,
                        TreeModelBuilds, LeadingColumnWidth, HierarchyTableLayout.NavigationWidth);

                // Scroll-to-ping
                if (pingIsNew)
                {
                    int pingIndex = -1;
                    if (_rowIndex != null)
                    {
                        foreach (var pinged in _pingedGameObjects)
                        {
                            int rank = _rowIndex.GetVisibleRank(pinged.Identifier.ToString());
                            if (rank >= 0 && (pingIndex < 0 || rank < pingIndex)) pingIndex = rank;
                        }
                    }
                    else for (int i = 0; i < treeNodes.Count; i++)
                    {
                        if (treeNodes[i].UserData is GameObject go && _pingedGameObjects.Contains(go)) { pingIndex = i; break; }
                    }
                    if (pingIndex >= 0)
                    {
                        float rowTotal = HierarchyTableLayout.RowHeight;
                        float targetY = pingIndex * rowTotal - (scrollHeight * 0.5f) + rowTotal * 0.5f;
                        float targetX = _rowIndex != null ? _horizontalLayout.RevealX(_rowIndex.GetNodeIndex(pingIndex), width) : 0;
                        Origami.ScrollTo("hier_tree_scroll", new Float2(targetX, targetY));
                    }
                }

                // Scroll active selected row into view on reveal
                if (selectionRevealPending && Selection.GetActiveAs<GameObject>() is { } revealGo)
                {
                    int revealIndex = _rowIndex?.GetVisibleRank(revealGo.Identifier.ToString()) ?? -1;
                    if (_rowIndex == null) for (int i = 0; i < treeNodes.Count; i++)
                    {
                        if (ReferenceEquals(treeNodes[i].UserData, revealGo)) { revealIndex = i; break; }
                    }
                    if (revealIndex >= 0)
                    {
                        float rowTotal = HierarchyTableLayout.RowHeight;
                        float targetY = revealIndex * rowTotal - (scrollHeight * 0.5f) + rowTotal * 0.5f;
                        float targetX = _rowIndex != null ? _horizontalLayout.RevealX(_rowIndex.GetNodeIndex(revealIndex), width) : 0;
                        Origami.ScrollTo("hier_tree_scroll", new Float2(targetX, targetY));
                    }
                }

                // Tree view
                using (paper.Column("hier_paint_body").Size(width, scrollHeight).Enter())
                {
                bool selectionFocused = EditorSelectionPresentation.IsFocused(paper);
                AttachTreePaintReference(paper);
                GetTreeBuilder(paper, width, scrollHeight)
                    .RowHeight(HierarchyTableLayout.RowHeight)
                    .BaseIndent(isMultiScene ? HierarchyTableLayout.SceneIndent : HierarchyTableLayout.ObjectIndent)
                    .IndentSize(HierarchyTableLayout.IndentSize)
                    .Padding(0).TopPadding(0)
                    .LeadingRowContent(LeadingColumnWidth, DrawLeadingColumns)
                    .ContentWidth(_rowIndex != null && font != null ? _horizontalLayout.ContentWidth : null)
                    .Nodes(treeNodes)
                    .RowIndex(_rowIndex)
                    .MultiSelect()
                    .SelectionFocused(selectionFocused)
                    .Reorderable()
                    .StripeColors(EditorHierarchyStyle.FirstObjectRow, EditorHierarchyStyle.NextObjectRow)
                    .ZebraStripes(fillViewport: true)
                    .IsSelected(n => n.UserData is GameObject selGo && Selection.IsSelected(selGo))
                    .OnSelectModified((e, ctrl, shift) =>
                    {
                        if (DragDrop.IsDragging || DragDrop.IsDropFrame) return;
                        if (e.Node.UserData is GameObject go)
                            Selection.HandleListClick(go, (IReadOnlyList<object>)flatObjects, e.Index, ctrl, shift);
                    })
                    .OnDoubleClick(e =>
                    {
                        if (e.Node.UserData is HierarchySceneRowData sceneRow)
                        {
                            if (!sceneRow.IsLoaded && !string.IsNullOrEmpty(sceneRow.Slot?.Path))
                                EditorSceneManager.OpenScene(sceneRow.Slot!.Path!, OpenSceneMode.Additive);
                            return;
                        }
                        if (e.Node.UserData is GameObject go)
                        {
                            Selection.Select(go);
                            SceneViewPanel.FrameActiveSelection(focusPanel: true);
                            // Reveal the Scene tab without handing it the next arrow key.
                            DockSpace.SetFocusedPanel(this);
                        }
                    })
                    .OnRightClick(e =>
                    {
                        if (e.Node.UserData is GameObject go && !Selection.IsSelected(go))
                            Selection.AddToSelection(go);
                    })
                    .OnDragStart(n =>
                    {
                        if (DragDrop.IsDragging || n.UserData is not GameObject go) return;
                        var selected = Selection.GetSelected<GameObject>().ToArray();
                        if (selected.Length > 0 && Selection.IsSelected(go))
                            DragDrop.StartDrag(new GameObjectDragPayload(selected));
                        else
                            DragDrop.StartDrag(new GameObjectDragPayload(go));
                    })
                    .OnHover((n, normY) =>
                    {
                        if (!DragDrop.IsDragging || DragDrop.Payload is not GameObjectDragPayload) return;
                        if (n.UserData is HierarchySceneRowData sceneRow)
                        {
                            if (sceneRow.IsLoaded && sceneRow.Scene != null && !sceneRow.Scene.IsDisposed && !sceneRow.IsDontDestroyOnLoad)
                            {
                                _dragHoverSceneTargetNext = sceneRow.Scene;
                                _dragHoverSceneNodeIdNext = n.Id;
                            }
                            return;
                        }
                        if (n.UserData is GameObject go)
                        {
                            _dragHoverTargetNext = go;
                            _dragHoverTargetIdNext = go.Identifier.ToString();
                            _dragHoverNormalizedYNext = normY;
                        }
                    })
                    .CustomRowContent((paper, node, isSel, isExp) =>
                    {
                        if (font == null) return;
                        if (node.UserData is HierarchySceneRowData sceneRow)
                        {
                            DrawMultiSceneRowContent(paper, font, sceneRow, isExp);
                            return;
                        }
                        var go = (GameObject)node.UserData!;
                        string goId = node.Id;
                        var iconMode = HierarchyGameObjectIconModeState.Current;
                        var editorSettings = EditorSettings.Instance;

                        if (editorSettings.HierarchyShowLines)
                            DrawHierarchyLines(paper, go, goId, LeadingColumnWidth);

                        // Authored Unity7 object/type image, or the user-assigned label/custom icon.
                        if (!_goStyles.TryGetValue(goId, out var style))
                            style = GetGoStyle(go, iconMode);
                        var (goIcon, goColor) = style;
                        if (!go.EnabledInHierarchy) goColor = Color.FromArgb(128, goColor);
                        var prefabStyle = EditorHierarchyIcons.Instance.PrefabStyle(go);
                        bool hasUserIcon = HierarchyGameObjectIconPolicy.For(iconMode).ShowUserDefinedIcons
                            && prefabStyle.UseAssignedIcon && GUI.GameObjectIcons.HasIcon(go);
                        // Added child GO inside a prefab instance gets a crisp blue "+" badge.
                        bool isAddedPrefabChild = !go.IsPrefabInstance && go.Parent != null && go.Parent.IsPrefabInstance;
                        bool isRenaming = RenameOverlay.IsRenaming(goId);
                        bool hideDefaultIcon = editorSettings.HierarchyMinimalMode
                            && !hasUserIcon && !prefabStyle.IsRoot && !isAddedPrefabChild && !isRenaming;

                        if (hasUserIcon)
                            GUI.GameObjectIcons.Draw(paper, UiId.Cat("hier_lico_", goId), go, size: 12f,
                                slot: HierarchyTableLayout.IconWidth, height: HierarchyTableLayout.RowHeight,
                                opacity: go.EnabledInHierarchy ? (byte)255 : (byte)128);
                        else if (!hideDefaultIcon)
                            paper.Box(UiId.Cat("hier_ico_", goId))
                                .Width(HierarchyTableLayout.IconWidth).Height(HierarchyTableLayout.RowHeight).IsNotInteractable()
                                .Icon(paper, goIcon, goColor, size: 16f);

                        if (isAddedPrefabChild)
                        {
                            paper.Box(UiId.Cat("hier_addbadge_", goId))
                                .Width(10).Height(HierarchyTableLayout.RowHeight).IsNotInteractable()
                                .Text("+", font).TextColor(EditorHierarchyStyle.PrefabText)
                                .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleCenter);
                        }

                        // Name or rename field
                        if (isRenaming)
                        {
                            RenameOverlay.Draw(paper, UiId.Cat("hier_rename_", goId));
                        }
                        else
                        {
                            paper.Box(UiId.Cat("hier_name_", goId))
                                .Height(HierarchyTableLayout.RowHeight).ChildLeft(HierarchyTableLayout.NameInset)
                                .Text(go.Name, font)
                                .TextColor(isSel && go.EnabledInHierarchy
                                    ? Origami.Current.SelectionText(selectionFocused) : node.LabelColor ?? EditorTheme.Ink500)
                                .FontSize(EditorTheme.FontSizeSmall)
                                .Alignment(TextAlignment.MiddleLeft);
                        }

                        // Hover-only activation toggle placed after the existing Visibility/Picking leading columns.
                        if (editorSettings.HierarchyShowActivationToggle && paper.IsParentHovered)
                            DrawHoverActivationToggle(paper, font, go, goId, LeadingColumnWidth);

                        // Per-GameObject right-click menu
                        BuildGameObjectContextMenu(paper, UiId.Cat("hier_go_ctx_", goId));
                    })
                    .TrailingRowContent(HierarchyTableLayout.NavigationWidth, (paper, node, _, _, _) =>
                    {
                        if (node.UserData is not GameObject go) return;
                        var prefabStyle = EditorHierarchyIcons.Instance.PrefabStyle(go);
                        // Prefab instance roots get Unity's right-edge ">" arrow into prefab mode.
                        if (!prefabStyle.ShowNavigation) return;
                        var font = EditorTheme.DefaultFont;
                        if (font == null) return;
                        paper.Box(UiId.Cat("hier_pfopen_", node.Id))
                            .Width(HierarchyTableLayout.NavigationWidth).Height(HierarchyTableLayout.RowHeight)
                            .Text(EditorIcons.ChevronRight, font)
                            .TextColor(prefabStyle.TextColor(go.EnabledInHierarchy))
                            .FontSize(9f).Alignment(TextAlignment.MiddleCenter)
                            .StopEventPropagation()
                            .OnClick(go, (g, _) => PrefabEditingMode.Enter(g.PrefabAssetId));
                    })
                    .IsPinged(n => n.UserData is GameObject pingGo && _pingedGameObjects.Contains(pingGo) && Selection.PingedGuid != Guid.Empty)
                    .PingAlpha(() => Selection.GetPingAlpha())
                    .ExpandStateStore(_expandStore)
                    .ExpandStateSink(_expandState)
                    .EmptyMessage(Loc.Get("hierarchy.scene_empty"))
                    .Show();
                }

                HandleArrowNavigation(paper, treeNodes, flatObjects);

                // --- All drop handling uses hier_bg (the stable outer background) ---

                // Asset drops show visual indicator and spawn at root (or open .scene additively)
                if (DragDrop.IsDraggingType<AssetDragPayload>() && bgHovered
                    && EditorDragFeedback.HierarchyRowAssetMode((AssetDragPayload)DragDrop.Payload!, _dragHoverTarget) != DragVisualMode.Rejected)
                {
                    _assetDropTarget = true;
                    string dropText = ((AssetDragPayload)DragDrop.Payload!).AssetType == typeof(Runtime.Resources.Scene)
                        ? "Drop to Open Scene Additively"
                        : Loc.Get("hierarchy.drop_to_spawn");
                    EditorGUI.DropBanner(paper, "hier_drop_zone", dropText);
                }
                else if (DragDrop.IsDraggingType<AssetDragPayload>())
                {
                    _assetDropTarget = false;
                }

                if (DragDrop.IsDropFrameFor(paper) && _assetDropTarget && DragDrop.Payload is AssetDragPayload assetDrop)
                {
                    if (assetDrop.AssetType == typeof(Runtime.Resources.Scene))
                    {
                        var entry = EditorAssetBackend.Instance?.GetEntry(assetDrop.AssetGuid);
                        if (entry != null)
                            SceneFileCommands.OpenAdditive(entry.Path);
                    }
                    else if (_dragHoverTarget != null && _dragHoverTarget.IsValid() && assetDrop.AssetType == typeof(Material)
                        && Runtime.AssetDatabase.Get(assetDrop.AssetGuid) is Material droppedMat)
                    {
                        MaterialDropHandler.ApplyToGameObject(_dragHoverTarget, droppedMat);
                    }
                    else if (_dragHoverTarget != null && _dragHoverTarget.IsValid()
                        && ScriptAssetDropHelper.IsScriptPayload(assetDrop))
                    {
                        ScriptAssetDropHelper.TryAttachToGameObject(_dragHoverTarget, assetDrop);
                    }
                    else
                    {
                        SpawnAssetInScene(assetDrop, null, Float3.Zero);
                    }
                    DragDrop.EndDrag();
                    _assetDropTarget = false;
                }

                // GO drop process using hover target tracked by OnHover callback
                if (DragDrop.IsDropFrameFor(paper) && bgHovered && DragDrop.Payload is GameObjectDragPayload goDrop)
                {
                    if (_dragHoverSceneTarget != null && !_dragHoverSceneTarget.IsDisposed && _dragHoverSceneTarget.IsLoaded)
                    {
                        // Dropped onto a loaded scene header row -> move dragged objects into that scene!
                        foreach (var dragged in ExcludeNestedSelections(goDrop.GameObjects))
                            EditorSceneManager.MoveGameObjectToScene(dragged, _dragHoverSceneTarget);
                        DragDrop.EndDrag();
                    }
                    else if (_dragHoverTarget != null && _dragHoverTargetId != null)
                    {
                        DropPosition dropPos;
                        if (_dragHoverNormalizedY < 0.25f)
                            dropPos = DropPosition.Above;
                        else if (_dragHoverNormalizedY > 0.75f)
                            dropPos = DropPosition.Below;
                        else
                            dropPos = DropPosition.Into;

                        if (dropPos == DropPosition.Below && IsTargetExpanded(_dragHoverTarget, _dragHoverTargetId))
                            ProcessGODrop(goDrop, _dragHoverTarget, _dragHoverTargetId, DropPosition.Into, 0);
                        else
                            ProcessGODrop(goDrop, _dragHoverTarget, _dragHoverTargetId, dropPos);
                    }
                    else if (bgHovered)
                    {
                        // Dropped on empty background unparent to root
                        foreach (var dragged in goDrop.GameObjects)
                        {
                            if (dragged.Parent != null && dragged.Parent.IsValid())
                            {
                                var oldParentId = dragged.Parent.Identifier;
                                var oldSibIdx = dragged.GetSiblingIndex() ?? -1;
                                var dId = dragged.Identifier;
                                Scene? ownerScene = dragged.Scene;
                                Undo.RegisterAction("Unparent",
                                    undo: () => { var d = Undo.FindGO(dId); var p = Undo.FindGO(oldParentId); if (d != null && p != null) { d.SetParent(p); if (oldSibIdx >= 0) d.SetSiblingIndex(oldSibIdx); } },
                                    redo: () => { var d = Undo.FindGO(dId); if (d != null) d.SetParent(default); });
                                dragged.SetParent(default);
                                EditorSceneManager.MarkSceneDirty(ownerScene);
                            }
                        }
                        DragDrop.EndDrag();
                    }

                    _dragHoverTarget = null;
                    _dragHoverTargetId = null;
                    _dragHoverSceneTarget = null;
                    _dragHoverSceneNodeId = null;
                }
            }
        }
    }

    internal void HandleArrowNavigation(Paper paper, List<TreeNode> nodes, List<object> flat)
    {
        if (nodes.Count == 0) return;

        bool up = paper.IsKeyPressedOrRepeating(PaperKey.Up);
        bool down = paper.IsKeyPressedOrRepeating(PaperKey.Down);
        bool left = paper.IsKeyPressed(PaperKey.Left);
        bool right = paper.IsKeyPressed(PaperKey.Right);
        if (!up && !down && !left && !right) return;
        if (!ShortcutManager.CanHandleArrowKeys(paper, this)) return;

        var activeGo = Selection.GetActiveAs<GameObject>();
        if (activeGo != null && RenameOverlay.IsRenaming(activeGo.Identifier.ToString()))
            return;

        bool shift = paper.IsKeyDown(PaperKey.LeftShift) || paper.IsKeyDown(PaperKey.RightShift);
        if (_rowIndex != null)
        {
            HandleIndexedArrowNavigation(nodes, flat, activeGo, up, down, left, shift);
            return;
        }
        HierarchyKeyboard.CollectVisibleIndices(nodes, _expandState, _visibleIndices);
        if (_visibleIndices.Count == 0) return;

        int vis = HierarchyKeyboard.IndexOfVisible(_visibleIndices, flat, Selection.ActiveObject);
        if (up || down)
        {
            int next = HierarchyKeyboard.StepVisible(vis, down ? 1 : -1, _visibleIndices.Count);
            if (next < 0) return;
            int flatIndex = _visibleIndices[next];
            if (flat[flatIndex] is GameObject nextGo)
                Selection.HandleListClick(nextGo, flat, flatIndex, ctrl: false, shift);
            return;
        }

        if (vis < 0) return;
        int currentFlat = _visibleIndices[vis];
        TreeNode node = nodes[currentFlat];
        bool expanded = node.HasChildren && (!_expandState.TryGetValue(node.Id, out bool exp) || exp);
        int parentVis = HierarchyKeyboard.FindParentVisibleIndex(_visibleIndices, nodes, vis);
        var action = HierarchyKeyboard.ResolveFold(left, node.HasChildren, expanded, parentVis >= 0);
        switch (action)
        {
            case HierarchyFoldAction.Collapse:
                _expandStore[node.Id] = false;
                _rowIndex?.SetExpanded(node.Id, false);
                break;
            case HierarchyFoldAction.Expand:
                _expandStore[node.Id] = true;
                _rowIndex?.SetExpanded(node.Id, true);
                break;
            case HierarchyFoldAction.SelectParent:
                if (flat[_visibleIndices[parentVis]] is GameObject parentGo)
                    Selection.HandleListClick(parentGo, flat, _visibleIndices[parentVis], false, false);
                break;
            case HierarchyFoldAction.SelectFirstChild:
                int childVis = vis + 1;
                if (childVis < _visibleIndices.Count && nodes[_visibleIndices[childVis]].Depth > node.Depth
                    && flat[_visibleIndices[childVis]] is GameObject childGo)
                    Selection.HandleListClick(childGo, flat, _visibleIndices[childVis], false, false);
                break;
        }
    }

    private void HandleIndexedArrowNavigation(List<TreeNode> nodes, List<object> flat,
        GameObject? active, bool up, bool down, bool left, bool shift)
    {
        var index = _rowIndex!;
        int rank = active == null ? -1 : index.GetVisibleRank(active.Identifier.ToString());
        if (up || down)
        {
            int next = HierarchyKeyboard.StepVisible(rank, down ? 1 : -1, index.Count);
            if (next < 0) return;
            int slot = index.GetNodeIndex(next);
            if (flat[slot] is GameObject nextGo)
                Selection.HandleListClick(nextGo, flat, slot, ctrl: false, shift);
            return;
        }
        if (rank < 0) return;
        int current = index.GetNodeIndex(rank), parent = index.GetParentIndex(current);
        var node = nodes[current];
        var action = HierarchyKeyboard.ResolveFold(left, node.HasChildren, index.IsExpanded(current), parent >= 0);
        switch (action)
        {
            case HierarchyFoldAction.Collapse:
            case HierarchyFoldAction.Expand:
                bool expanded = action == HierarchyFoldAction.Expand;
                _expandStore[node.Id] = expanded; index.SetExpanded(node.Id, expanded);
                break;
            case HierarchyFoldAction.SelectParent:
                if (flat[parent] is GameObject parentGo)
                    Selection.HandleListClick(parentGo, flat, parent, false, false);
                break;
            case HierarchyFoldAction.SelectFirstChild:
                if (rank + 1 >= index.Count) break;
                int child = index.GetNodeIndex(rank + 1);
                if (nodes[child].Depth > node.Depth && flat[child] is GameObject childGo)
                    Selection.HandleListClick(childGo, flat, child, false, false);
                break;
        }
    }

    private static float TreeViewportHeight(float height, bool hasTopSceneHeader = true)
    {
        float usedHeight = ToolbarHeight + HierarchyTableLayout.HeaderHeight
            + HierarchyTableLayout.HeaderDividerHeight
            + (hasTopSceneHeader ? HierarchyTableLayout.RowHeight : 0f);
        if (PrefabEditingMode.IsEditing) usedHeight += 28;
        return MathF.Max(0, height - usedHeight);
    }

    private void BuildMultiSceneNodes(IReadOnlyList<EditorSceneSlot> slots, Scene? ddolScene,
        List<TreeNode> nodes, List<object> flatObjects)
    {
        for (int s = 0; s < slots.Count; s++)
        {
            EditorSceneSlot slot = slots[s];
            string nodeId = $"__scene_{s}_{(string.IsNullOrEmpty(slot.Path) ? slot.DisplayName : slot.Path)}";
            _expandStore.TryAdd(nodeId, true);

            Scene? loadedScene = slot.IsLoaded && slot.Scene is { IsDisposed: false } sc ? sc : null;
            List<GameObject>? roots = loadedScene != null ? GetDisplayRoots(loadedScene) : null;

            var rowData = new HierarchySceneRowData
            {
                Slot = slot,
                Scene = loadedScene,
                DisplayName = slot.DisplayName,
                IsLoaded = loadedScene != null,
                IsActive = slot.IsActive,
                IsDirty = slot.IsDirty,
                IsDontDestroyOnLoad = false,
                NodeId = nodeId,
            };

            var sceneNode = RentTreeNode();
            sceneNode.Id = nodeId;
            sceneNode.Label = rowData.IsLoaded
                ? (rowData.IsDirty ? $"{rowData.DisplayName}*" : rowData.DisplayName)
                : $"{rowData.DisplayName} (not loaded)";
            sceneNode.Icon = EditorIcons.Shapes;
            sceneNode.IconColor = rowData.IsLoaded ? null : EditorTheme.Ink300;
            sceneNode.LabelColor = rowData.IsLoaded ? EditorTheme.Ink500 : EditorTheme.Ink300;
            sceneNode.CaretOpacity = rowData.IsLoaded ? 1f : 0.35f;
            sceneNode.HasChildren = roots != null && roots.Count > 0;
            sceneNode.Depth = 0;
            sceneNode.UserData = rowData;
            sceneNode.DropIndicator = _dragHoverSceneNodeId == nodeId ? TreeDropPosition.Into : null;
            sceneNode.OverrideExpanded = !_searchQuery.IsEmpty && roots != null && roots.Count > 0 ? true : null;

            nodes.Add(sceneNode);
            flatObjects.Add(rowData);

            if (roots != null)
            {
                for (int r = 0; r < roots.Count; r++)
                    BuildNodeList(roots[r], 1, nodes, flatObjects);
            }
        }

        if (ddolScene != null && !ddolScene.IsDisposed)
        {
            string ddolId = "__scene_dontdestroyonload";
            _expandStore.TryAdd(ddolId, true);
            List<GameObject> ddolRoots = GetDisplayRoots(ddolScene);
            if (ddolRoots.Count > 0)
            {
                var ddolRow = new HierarchySceneRowData
                {
                    Slot = null,
                    Scene = ddolScene,
                    DisplayName = "DontDestroyOnLoad",
                    IsLoaded = true,
                    IsActive = false,
                    IsDirty = false,
                    IsDontDestroyOnLoad = true,
                    NodeId = ddolId,
                };
                var ddolNode = RentTreeNode();
                ddolNode.Id = ddolId;
                ddolNode.Label = "DontDestroyOnLoad";
                ddolNode.Icon = EditorIcons.Shapes;
                ddolNode.IconColor = EditorTheme.Ink400;
                ddolNode.LabelColor = EditorTheme.Ink400;
                ddolNode.CaretOpacity = 1f;
                ddolNode.HasChildren = true;
                ddolNode.Depth = 0;
                ddolNode.UserData = ddolRow;
                ddolNode.DropIndicator = null;
                ddolNode.OverrideExpanded = !_searchQuery.IsEmpty ? true : null;

                nodes.Add(ddolNode);
                flatObjects.Add(ddolRow);

                for (int r = 0; r < ddolRoots.Count; r++)
                    BuildNodeList(ddolRoots[r], 1, nodes, flatObjects);
            }
        }
    }

    private void DrawMultiSceneRowContent(Paper paper, Scribe.FontFile font, HierarchySceneRowData row, bool expanded)
    {
        Color iconTint = row.IsLoaded ? Color.White : Color.FromArgb(115, Color.White);
        paper.Box(UiId.Cat("hier_ms_ico_", row.NodeId))
            .Width(HierarchyTableLayout.IconWidth).Height(HierarchyTableLayout.RowHeight).IsNotInteractable()
            .Icon(paper, EditorHierarchyIcons.Instance.Scene, iconTint, size: 16f);

        string label = row.IsLoaded
            ? (row.IsDirty ? $"{row.DisplayName}*" : row.DisplayName)
            : $"{row.DisplayName} (not loaded)";

        var textFont = row.IsActive
            ? (EditorTheme.FontBold ?? EditorTheme.FontSemiBold ?? font)
            : (row.IsDontDestroyOnLoad ? (EditorTheme.FontSemiBold ?? font) : font);
        Color textColor = !row.IsLoaded
            ? EditorTheme.Ink300
            : (row.IsDontDestroyOnLoad ? EditorTheme.Ink400 : EditorTheme.Ink500);

        paper.Box(UiId.Cat("hier_ms_name_", row.NodeId))
            .Width(UnitValue.StretchOne).Height(HierarchyTableLayout.RowHeight).ChildLeft(HierarchyTableLayout.NameInset)
            .Text(label, textFont)
            .TextColor(textColor)
            .FontSize(EditorTheme.FontSizeSmall)
            .Alignment(TextAlignment.MiddleLeft);

        BuildMultiSceneContextMenu(paper, row, expanded);
    }

    private void DrawSceneLeadingColumns(Paper paper, Scene scene, HierarchySceneMarkState state)
    {
        if (_visibilityColumnVisible)
        {
            bool allVisible = state.Visibility == HierarchySceneMarkValue.AllEnabled;
            bool allHidden = state.Visibility == HierarchySceneMarkValue.AllDisabled;
            bool visibilityMixed = state.Visibility == HierarchySceneMarkValue.Mixed;
            Color visibilityColor = allHidden || visibilityMixed ? EditorTheme.Ink300 : Color.Transparent;
            var visibility = paper.Box("hier_scene_visibility")
                .Size(HierarchyTableLayout.ColumnWidth, HierarchyTableLayout.RowHeight)
                .TextColor(visibilityColor).Hovered.TextColor(EditorTheme.Ink500).End()
                .FontSize(9f).Alignment(TextAlignment.MiddleCenter)
                .Tooltip(Loc.Get(allVisible ? "hierarchy.hide_in_scene" : "hierarchy.show_in_scene"))
                .StopEventPropagation()
                .OnClick((Scene: scene, State: state.Visibility), static (value, _) =>
                    ToggleSceneVisibility(value.Scene, value.State));
            visibility.Icon(paper, EditorHierarchyIcons.Instance.Visibility(allHidden,
                paper.IsElementHovered(visibility._handle.Data.ID)),
                visibilityMixed ? Color.FromArgb(160, 255, 255, 255) : Color.White, size: 16);
        }

        if (_pickingColumnVisible)
        {
            bool allPickable = state.Picking == HierarchySceneMarkValue.AllEnabled;
            bool allUnpickable = state.Picking == HierarchySceneMarkValue.AllDisabled;
            bool pickingMixed = state.Picking == HierarchySceneMarkValue.Mixed;
            Color pickingColor = allUnpickable || pickingMixed ? EditorTheme.Ink300 : Color.Transparent;
            var picking = paper.Box("hier_scene_picking")
                .Size(HierarchyTableLayout.ColumnWidth, HierarchyTableLayout.RowHeight)
                .TextColor(pickingColor).Hovered.TextColor(EditorTheme.Ink500).End()
                .FontSize(9f).Alignment(TextAlignment.MiddleCenter)
                .Tooltip(Loc.Get(allPickable ? "hierarchy.disable_picking" : "hierarchy.enable_picking"))
                .StopEventPropagation()
                .OnClick((Scene: scene, State: state.Picking), static (value, _) =>
                    ToggleScenePicking(value.Scene, value.State));
            picking.Icon(paper, EditorHierarchyIcons.Instance.Picking(!allUnpickable,
                paper.IsElementHovered(picking._handle.Data.ID)),
                pickingMixed ? Color.FromArgb(160, 255, 255, 255) : Color.White, size: 16);
        }
    }

    private HierarchySceneMarkState GetSceneMarkState(Scene scene)
    {
        long structureVersion = scene.StructureVersion;
        int visibilityVersion = SceneVisibilityManager.Version;
        if (ReferenceEquals(_sceneMarkCacheScene, scene)
            && _sceneMarkCacheStructureVersion == structureVersion
            && _sceneMarkCacheVisibilityVersion == visibilityVersion)
            return _sceneMarkCache;

        _sceneMarkTraversal.Clear();
        foreach (var root in scene.RootObjects)
            if (root.IsValid()) _sceneMarkTraversal.Add(root);

        int totalCount = 0;
        int visibleCount = 0;
        int pickableCount = 0;
        for (int i = 0; i < _sceneMarkTraversal.Count; i++)
        {
            var go = _sceneMarkTraversal[i];
            if (!go.IsValid()) continue;
            totalCount++;
            if (SceneVisibilityManager.IsVisibleInHierarchy(go)) visibleCount++;
            // The Hand column edits the object's explicit picking mark independently from
            // inherited visibility. Aggregating effective pickability here would pin the
            // Scene row to "disabled" while a parent is hidden, making the Hand toggle a no-op.
            if (SceneVisibilityManager.IsPickingEnabled(go)) pickableCount++;
            foreach (var child in go.Children)
                if (child.IsValid()) _sceneMarkTraversal.Add(child);
        }

        _sceneMarkCache = new HierarchySceneMarkState(
            AggregateSceneMark(visibleCount, totalCount),
            AggregateSceneMark(pickableCount, totalCount));
        _sceneMarkTraversal.Clear();
        _sceneMarkCacheScene = scene;
        _sceneMarkCacheStructureVersion = structureVersion;
        _sceneMarkCacheVisibilityVersion = visibilityVersion;
        return _sceneMarkCache;
    }

    private static HierarchySceneMarkValue AggregateSceneMark(int enabledCount, int totalCount)
        => totalCount == 0 || enabledCount == totalCount ? HierarchySceneMarkValue.AllEnabled
            : enabledCount == 0 ? HierarchySceneMarkValue.AllDisabled
            : HierarchySceneMarkValue.Mixed;

    private static void ToggleSceneVisibility(Scene scene, HierarchySceneMarkValue state)
    {
        // Mixed scene visibility resolves to Show All; only an all-visible scene toggles hidden.
        bool hide = state == HierarchySceneMarkValue.AllEnabled;
        ApplySceneVisibilityState(scene.RootObjects.ToArray(), hidden: hide, includeDescendants: true);
    }

    private static void ToggleScenePicking(Scene scene, HierarchySceneMarkValue state)
    {
        // Mixed and all-disabled picking states resolve to Enable All.
        bool enable = state != HierarchySceneMarkValue.AllEnabled;
        ApplyScenePickingState(scene.RootObjects.ToArray(), enabled: enable, includeDescendants: true);
    }

    private enum HierarchySceneMarkValue { AllEnabled, AllDisabled, Mixed }
    private readonly record struct HierarchySceneMarkState(
        HierarchySceneMarkValue Visibility, HierarchySceneMarkValue Picking);

    private void DrawColumnHeader(Paper paper, Scribe.FontFile font)
    {
        using (paper.Row("hier_columns").Height(HierarchyTableLayout.HeaderHeight)
            .BackgroundColor(EditorHierarchyStyle.ColumnHeader).StopEventPropagation().Clip().Enter())
        {
            if (_visibilityColumnVisible)
                paper.Box("hier_column_visibility").Size(HierarchyTableLayout.ColumnWidth, HierarchyTableLayout.HeaderHeight)
                    .Icon(paper, EditorHierarchyIcons.Instance.Visibility(false, true), Color.White, size: 16)
                    .IsNotInteractable();
            if (_pickingColumnVisible)
                paper.Box("hier_column_picking").Size(HierarchyTableLayout.ColumnWidth, HierarchyTableLayout.HeaderHeight)
                    .Icon(paper, EditorHierarchyIcons.Instance.Picking(true, true), Color.White, size: 16)
                    .IsNotInteractable();
            paper.Box("hier_column_name").Width(UnitValue.StretchOne).Height(HierarchyTableLayout.HeaderHeight).ChildLeft(6)
                .Text(Loc.Get("inspector.name"), font).TextColor(EditorTheme.Ink500)
                .FontSize(12).Alignment(TextAlignment.MiddleLeft).IsNotInteractable();
            var options = paper.Box("hier_column_options")
                .Size(HierarchyTableLayout.HeaderOptionsWidth, HierarchyTableLayout.HeaderHeight)
                .Margin(0, HierarchyTableLayout.HeaderOptionsRightInset, 0, 0)
                .BackgroundColor(Color.Transparent)
                .Tooltip(Loc.Get("hierarchy.column_visibility"))
                .Hovered.BackgroundColor(EditorTheme.Hover).End();
            options.OnClick(0, (_, _) => OpenColumnVisibilityMenu(paper, options._handle.Data));
            // Unity 7's Hierarchy header uses a vertical three-dot menu; the gear artwork is
            // reserved for settings panels and does not match this per-view column menu.
            options.Icon(paper, EditorIcons.EllipsisVertical_I, EditorTheme.Ink500, size: 16);
        }
        paper.Box("hier_column_divider").Height(HierarchyTableLayout.HeaderDividerHeight)
            .BackgroundColor(EditorHierarchyStyle.HeaderDivider).IsNotInteractable();
    }

    private void DrawLeadingColumns(Paper paper, TreeNode node, bool selected, bool expanded, bool hovered)
    {
        if (node.UserData is HierarchySceneRowData sceneRow)
        {
            if (sceneRow.IsLoaded && sceneRow.Scene is { IsDisposed: false } rowScene)
                DrawSceneLeadingColumnsForRow(paper, rowScene, GetSceneMarkState(rowScene), sceneRow.NodeId);
            return;
        }
        if (node.UserData is not GameObject go) return;
        var font = EditorTheme.DefaultFont;
        if (font == null) return;
        bool hidden = SceneVisibilityManager.IsHidden(go);
        bool visible = SceneVisibilityManager.IsVisibleInHierarchy(go);
        bool pickable = SceneVisibilityManager.IsPickingEnabled(go);
        // Unity shows the visibility / picking controls on row hover, even when the row remains
        // selected after focus moves elsewhere. Keep disabled state indicators visible so users
        // can still identify hidden or non-pickable objects without hovering.
        bool show = hovered;
        if (_visibilityColumnVisible)
        {
            var visibility = paper.Box(UiId.Cat("hier_vis_", node.Id))
                .Size(HierarchyTableLayout.ColumnWidth, HierarchyTableLayout.RowHeight)
                .TextColor(hidden || !visible ? EditorTheme.Ink300 : show ? EditorTheme.Ink400 : Color.Transparent)
                .Hovered.TextColor(EditorTheme.Ink500).End()
                .FontSize(9f).Alignment(TextAlignment.MiddleCenter)
                .Tooltip(Loc.Get(hidden ? "hierarchy.show_in_scene" : "hierarchy.hide_in_scene"))
                .StopEventPropagation().OnClick(go, static (g, _) => ToggleSceneVisibility(g, Input.IsAltPressed));
            visibility.Icon(paper, EditorHierarchyIcons.Instance.Visibility(hidden,
                paper.IsElementHovered(visibility._handle.Data.ID)), hidden || !visible || show ? Color.White : Color.Transparent, size: 16);
        }
        if (_pickingColumnVisible)
        {
            var picking = paper.Box(UiId.Cat("hier_pick_", node.Id))
                .Size(HierarchyTableLayout.ColumnWidth, HierarchyTableLayout.RowHeight)
                .TextColor(!pickable ? EditorTheme.Ink300 : show ? EditorTheme.Ink400 : Color.Transparent)
                .Hovered.TextColor(EditorTheme.Ink500).End()
                .FontSize(9f).Alignment(TextAlignment.MiddleCenter)
                .Tooltip(Loc.Get(pickable ? "hierarchy.disable_picking" : "hierarchy.enable_picking"))
                .StopEventPropagation().OnClick(go, static (g, _) => ToggleScenePicking(g, Input.IsAltPressed));
            picking.Icon(paper, EditorHierarchyIcons.Instance.Picking(pickable,
                paper.IsElementHovered(picking._handle.Data.ID)), !pickable || show ? Color.White : Color.Transparent, size: 16);
        }
    }

    private void DrawSceneLeadingColumnsForRow(Paper paper, Scene scene, HierarchySceneMarkState state, string idSuffix)
    {
        if (_visibilityColumnVisible)
        {
            bool allVisible = state.Visibility == HierarchySceneMarkValue.AllEnabled;
            bool allHidden = state.Visibility == HierarchySceneMarkValue.AllDisabled;
            bool visibilityMixed = state.Visibility == HierarchySceneMarkValue.Mixed;
            Color visibilityColor = allHidden || visibilityMixed ? EditorTheme.Ink300 : Color.Transparent;
            var visibility = paper.Box(UiId.Cat("hier_ms_vis_", idSuffix))
                .Size(HierarchyTableLayout.ColumnWidth, HierarchyTableLayout.RowHeight)
                .TextColor(visibilityColor).Hovered.TextColor(EditorTheme.Ink500).End()
                .FontSize(9f).Alignment(TextAlignment.MiddleCenter)
                .Tooltip(Loc.Get(allVisible ? "hierarchy.hide_in_scene" : "hierarchy.show_in_scene"))
                .StopEventPropagation()
                .OnClick((Scene: scene, State: state.Visibility), static (value, _) =>
                    ToggleSceneVisibility(value.Scene, value.State));
            visibility.Icon(paper, EditorHierarchyIcons.Instance.Visibility(allHidden,
                paper.IsElementHovered(visibility._handle.Data.ID)),
                visibilityMixed ? Color.FromArgb(160, 255, 255, 255) : Color.White, size: 16);
        }

        if (_pickingColumnVisible)
        {
            bool allPickable = state.Picking == HierarchySceneMarkValue.AllEnabled;
            bool allUnpickable = state.Picking == HierarchySceneMarkValue.AllDisabled;
            bool pickingMixed = state.Picking == HierarchySceneMarkValue.Mixed;
            Color pickingColor = allUnpickable || pickingMixed ? EditorTheme.Ink300 : Color.Transparent;
            var picking = paper.Box(UiId.Cat("hier_ms_pick_", idSuffix))
                .Size(HierarchyTableLayout.ColumnWidth, HierarchyTableLayout.RowHeight)
                .TextColor(pickingColor).Hovered.TextColor(EditorTheme.Ink500).End()
                .FontSize(9f).Alignment(TextAlignment.MiddleCenter)
                .Tooltip(Loc.Get(allPickable ? "hierarchy.disable_picking" : "hierarchy.enable_picking"))
                .StopEventPropagation()
                .OnClick((Scene: scene, State: state.Picking), static (value, _) =>
                    ToggleScenePicking(value.Scene, value.State));
            picking.Icon(paper, EditorHierarchyIcons.Instance.Picking(!allUnpickable,
                paper.IsElementHovered(picking._handle.Data.ID)),
                pickingMixed ? Color.FromArgb(160, 255, 255, 255) : Color.White, size: 16);
        }
    }

    private void OpenColumnVisibilityMenu(Paper paper, ElementData anchor)
    {
        if (_columnVisibilityMenuToken is { } current && ContextMenu.IsOpenFor(current))
        {
            CloseColumnVisibilityMenu();
            return;
        }

        CloseColumnVisibilityMenu();
        var token = new object();
        _columnVisibilityMenuToken = token;
        ContextMenu.ShowOwned(paper, token, anchor.X, anchor.Y + anchor.LayoutHeight,
            menu => BuildColumnVisibilityMenu(menu, token));
    }

    private void BuildColumnVisibilityMenu(ContextBuilder menu, object token)
    {
        Action Guard(Action action) => () =>
        {
            if (!ReferenceEquals(_columnVisibilityMenuToken, token) || !ContextMenu.IsDispatchingFor(token)) return;
            try { action(); }
            finally
            {
                if (ReferenceEquals(_columnVisibilityMenuToken, token)) _columnVisibilityMenuToken = null;
            }
        };

        // Name is the non-hideable primary column and stretches to fill the header.
        // Unity enables Resize To Fit only if no visible stretchable column is in GrowAndFill.
        menu.Item(Loc.Get("hierarchy.resize_to_fit"), static () => { },
            enabled: IsResizeToFitEnabled(hasVisibleStretchableColumn: true, growAndFill: true));
        menu.Toggle($"{Loc.Get("project.sort_by")} A→Z",
            Guard(() => _alphaSort = !_alphaSort), () => _alphaSort);
        menu.Separator();
        menu.Toggle(Loc.Get("hierarchy.visibility"), Guard(() => _visibilityColumnVisible = !_visibilityColumnVisible),
            () => _visibilityColumnVisible);
        menu.Toggle(Loc.Get("hierarchy.picking"), Guard(() => _pickingColumnVisible = !_pickingColumnVisible),
            () => _pickingColumnVisible);
        menu.Toggle(Loc.Get("inspector.name"), static () => { }, static () => true, enabled: false);
    }

    private static bool IsResizeToFitEnabled(bool hasVisibleStretchableColumn, bool growAndFill)
        => !hasVisibleStretchableColumn || !growAndFill;

    private void CloseColumnVisibilityMenu()
    {
        if (_columnVisibilityMenuToken is { } token) ContextMenu.CloseOwned(token);
        _columnVisibilityMenuToken = null;
    }

    private readonly record struct HierarchyMarkChange(Guid Id, bool Value);

    private static void ToggleSceneVisibility(GameObject go, bool altOnlySelf)
    {
        if (!go.IsValid()) return;
        var roots = GetSceneMarkRoots(go);
        // Unity's value editor starts from the clicked row's value and applies that
        // resulting value to the selected targets. A mixed multi-selection must not
        // reverse the clicked row's direction.
        ApplySceneVisibilityState(roots, hidden: !SceneVisibilityManager.IsHidden(go), includeDescendants: !altOnlySelf);
    }

    private static void ToggleScenePicking(GameObject go, bool altOnlySelf)
    {
        if (!go.IsValid()) return;
        var roots = GetSceneMarkRoots(go);
        ApplyScenePickingState(roots, enabled: !SceneVisibilityManager.IsPickingEnabled(go), includeDescendants: !altOnlySelf);
    }

    private static GameObject[] GetSceneMarkRoots(GameObject clicked)
    {
        if (!Selection.IsSelected(clicked)) return [clicked];
        var selected = new List<GameObject>();
        foreach (var go in Selection.GetSelected<GameObject>())
            if (go.IsValid()) selected.Add(go);
        return selected.Count > 0 ? selected.ToArray() : [clicked];
    }

    private static bool AreAllSceneRootsVisible(IReadOnlyList<GameObject> roots)
    {
        if (roots.Count == 0) return false;
        for (int i = 0; i < roots.Count; i++)
            if (SceneVisibilityManager.IsHidden(roots[i])) return false;
        return true;
    }

    private static bool AreAllSceneRootsPickable(IReadOnlyList<GameObject> roots)
    {
        if (roots.Count == 0) return false;
        for (int i = 0; i < roots.Count; i++)
            if (!SceneVisibilityManager.IsPickingEnabled(roots[i])) return false;
        return true;
    }

    private static GameObject[] CollectSceneMarkTargets(IReadOnlyList<GameObject> roots, bool includeDescendants)
    {
        var targets = new List<GameObject>(roots.Count);
        var seen = new HashSet<Guid>();
        if (!includeDescendants)
        {
            for (int i = 0; i < roots.Count; i++)
            {
                var root = roots[i];
                if (root.IsValid() && seen.Add(root.Identifier)) targets.Add(root);
            }
            return targets.ToArray();
        }

        var pending = new Stack<GameObject>(roots.Count);
        for (int i = roots.Count - 1; i >= 0; i--)
            if (roots[i].IsValid()) pending.Push(roots[i]);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (!current.IsValid() || !seen.Add(current.Identifier)) continue;
            targets.Add(current);
            var children = current.Children;
            for (int i = children.Count - 1; i >= 0; i--)
                if (children[i].IsValid()) pending.Push(children[i]);
        }
        return targets.ToArray();
    }

    private static void ApplySceneVisibilityState(IReadOnlyList<GameObject> roots, bool hidden, bool includeDescendants)
    {
        var targets = CollectSceneMarkTargets(roots, includeDescendants);
        if (targets.Length == 0) return;

        var before = new HierarchyMarkChange[targets.Length];
        var after = new HierarchyMarkChange[targets.Length];
        var desired = new bool[targets.Length];
        bool changed = false;
        for (int i = 0; i < targets.Length; i++)
        {
            var target = targets[i];
            bool previous = SceneVisibilityManager.IsHidden(target);
            before[i] = new HierarchyMarkChange(target.Identifier, previous);
            after[i] = new HierarchyMarkChange(target.Identifier, hidden);
            desired[i] = hidden;
            changed |= previous != hidden;
        }
        if (!changed) return;

        Undo.RegisterAction("Toggle Scene Visibility",
            undo: () => ApplySceneVisibilityChanges(before),
            redo: () => ApplySceneVisibilityChanges(after));
        SceneVisibilityManager.SetHidden(targets, desired);
    }

    private static void ApplyScenePickingState(IReadOnlyList<GameObject> roots, bool enabled, bool includeDescendants)
    {
        var targets = CollectSceneMarkTargets(roots, includeDescendants);
        if (targets.Length == 0) return;

        var before = new HierarchyMarkChange[targets.Length];
        var after = new HierarchyMarkChange[targets.Length];
        var desired = new bool[targets.Length];
        bool changed = false;
        for (int i = 0; i < targets.Length; i++)
        {
            var target = targets[i];
            bool previous = SceneVisibilityManager.IsPickingEnabled(target);
            before[i] = new HierarchyMarkChange(target.Identifier, previous);
            after[i] = new HierarchyMarkChange(target.Identifier, enabled);
            desired[i] = enabled;
            changed |= previous != enabled;
        }
        if (!changed) return;

        Undo.RegisterAction("Toggle Scene Picking",
            undo: () => ApplyScenePickingChanges(before),
            redo: () => ApplyScenePickingChanges(after));
        SceneVisibilityManager.SetPickingEnabled(targets, desired);
    }

    private static void ApplySceneVisibilityChanges(IReadOnlyList<HierarchyMarkChange> changes)
    {
        var targets = new List<GameObject>(changes.Count);
        var values = new List<bool>(changes.Count);
        for (int i = 0; i < changes.Count; i++)
        {
            var change = changes[i];
            if (Undo.FindGO(change.Id) is not { } go || !go.IsValid()) continue;
            targets.Add(go);
            values.Add(change.Value);
        }
        SceneVisibilityManager.SetHidden(targets, values);
    }

    private static void ApplyScenePickingChanges(IReadOnlyList<HierarchyMarkChange> changes)
    {
        var targets = new List<GameObject>(changes.Count);
        var values = new List<bool>(changes.Count);
        for (int i = 0; i < changes.Count; i++)
        {
            var change = changes[i];
            if (Undo.FindGO(change.Id) is not { } go || !go.IsValid()) continue;
            targets.Add(go);
            values.Add(change.Value);
        }
        SceneVisibilityManager.SetPickingEnabled(targets, values);
    }

    private void DrawToolbar(Paper paper, Scribe.FontFile font, float width)
    {
        using (paper.Row("hier_toolbar")
            .Height(ToolbarHeight)
            .BackgroundColor(EditorHierarchyStyle.ColumnHeader)
            .StopEventPropagation()
            .ChildLeft(1).ChildRight(1)
            .Enter())
        {
            // Keep the create dropdown and query controls in Unity's toolbar order. The
            // XEngine-only A→Z sort toggle lives in the pane-options menu to preserve search width.
            EditorToolbar.IconButton(paper, "hier_create_btn", EditorHierarchyIcons.Instance.Create, () =>
                    Origami.ContextMenuAtPointer(b => BuildCreateMenu(b, null)),
                    height: EditorToolbar.HierarchyButtonHeight).Show();

            using (paper.Row("hier_search_wrap")
                .Width(UnitValue.StretchOne).Height(EditorToolbar.HierarchySearchHeight)
                .Margin(0, 2, UnitValue.StretchOne, UnitValue.StretchOne)
                .Enter())
                EditorToolbar.Search(paper, "hier_search", _searchText, v => _searchText = v,
                    UnitValue.StretchOne, height: EditorToolbar.HierarchySearchHeight, fontSize: 12)
                    .SearchIconClick(() => Origami.ContextMenuAtPointer(BuildSearchModeMenu))
                    .Show();

            EditorToolbar.IconButton(paper, "hier_search_window_btn",
                    HierarchySearchJumpIcons.Get(paper.DpiScale, EditorTheme.BackgroundColorA),
                    OpenSearchWindow, height: EditorToolbar.HierarchyButtonHeight)
                .Width(28).Tooltip("Open query in Search Window").Show();

            if (_isolationRootId != Guid.Empty)
            {
                EditorToolbar.IconButton(paper, "hier_exit_isolation", EditorIcons.Bullseye_I,
                        ExitIsolation, height: EditorToolbar.HierarchyButtonHeight)
                    .Width(28).Tooltip("Exit Isolation Mode").Show();
            }
        }
    }

    private void BuildSearchModeMenu(ContextBuilder menu)
    {
        foreach (HierarchySearchMode mode in Enum.GetValues<HierarchySearchMode>())
        {
            HierarchySearchMode selectedMode = mode;
            string label = mode switch
            {
                HierarchySearchMode.Name => Loc.Get("inspector.name"),
                HierarchySearchMode.Type => Loc.Get("inspector.type"),
                _ => Loc.Get("project.scope_all"),
            };
            menu.Item(label, () => _searchMode = selectedMode, on: selectedMode == _searchMode);
        }
    }

    private void OpenSearchWindow()
    {
        if (EditorApplication.Instance is not { } app) return;
        EditorWorkspace workspace = app.Workspace;

        if (_searchWindow is { } existing)
        {
            if (workspace.FindOwner(existing) is { } owner)
            {
                FocusSearchWindow(app, existing, owner);
                return;
            }

            _searchWindow = null;
            existing.DetachOwner();
        }

        var window = new HierarchySearchWindow(
            () => _searchText,
            value => _searchText = value,
            OnSearchWindowClosed);
        _searchWindow = window;
        app.OpenPanelInstance(window, 420, 120);

        if (workspace.FindOwner(window) is not { } host)
        {
            _searchWindow = null;
            window.DetachOwner();
            return;
        }

        window.RememberHost(host.Id);
        FocusSearchWindow(app, window, host);
    }

    private void OnSearchWindowClosed(HierarchySearchWindow window)
    {
        if (ReferenceEquals(_searchWindow, window)) _searchWindow = null;
    }

    internal void DetachSearchWindowOwner()
    {
        HierarchySearchWindow? window = _searchWindow;
        _searchWindow = null;
        if (window == null) return;

        // SearchJump opens an independent editor window. Preserve its query and host when its
        // Hierarchy owner closes or reloads; only break the live link to this panel instance.
        window.DetachOwner();
    }

    private static void FocusSearchWindow(EditorApplication app, HierarchySearchWindow window, EditorSurfaceHost host)
    {
        if (app.Workspace.FindPanelLeaf(window) is { Tabs: { } tabs } leaf)
        {
            for (int i = 0; i < tabs.Count; i++)
                if (ReferenceEquals(tabs[i], window)) { leaf.ActiveTabIndex = i; break; }
        }
        DockSpace.SetFocusedPanel(window);
        app.Workspace.BringToFront(host.Id);
        host.FrameScheduler.Invalidate(EditorSurfaceDirtyReason.Layout);
        app.InvalidateSurface(EditorSurfaceDirtyReason.Layout);
    }

    private void BuildNodeList(GameObject go, int depth, List<TreeNode> nodes, List<object> flatObjects)
    {
        if (go.HideFlags.HasFlag(HideFlags.Hide) || go.HideFlags.HasFlag(HideFlags.HideAndDontSave))
            return;

        if (!_searchQuery.IsEmpty && !HierarchySearch.MatchesSelfOrDescendant(go, _searchQuery))
            return;

        string goId = go.Identifier.ToString();
        bool hasVisibleChildren = HasVisibleHierarchyChildren(go);

        // Determine drop indicator for this node
        TreeDropPosition? dropInd = null;
        if (_dragHoverTargetId == goId && CanShowHierarchyDrop())
        {
            if (_dragHoverNormalizedY < 0.25f) dropInd = TreeDropPosition.Above;
            else if (_dragHoverNormalizedY > 0.75f) dropInd = IsTargetExpanded(go, goId) ? TreeDropPosition.IntoFirst : TreeDropPosition.Below;
            else dropInd = TreeDropPosition.Into;
        }

        var node = RentTreeNode();
        node.Id = goId;
        node.Label = go.Name;
        node.Icon = GetGameObjectIcon(go);
        node.IconColor = go.EnabledInHierarchy ? null : EditorTheme.Ink300;
        node.LabelColor = GetPrefabTextColor(go);
        node.CaretOpacity = go.EnabledInHierarchy ? 1f : 0.5f;
        node.HasChildren = hasVisibleChildren;
        node.Depth = depth;
        node.UserData = go;
        node.DropIndicator = dropInd;
        node.OverrideExpanded = null;
        _goStyles[goId] = GetGoStyle(go, HierarchyGameObjectIconModeState.Current);

        // Force expand parents of pinged nodes and search ancestors. (Keyboard folds write the
        // panel-owned expand store directly - no per-node override needed.)
        if (_forceExpandedIds.Contains(goId))
            node.OverrideExpanded = true;
        else if (!_searchQuery.IsEmpty && !HierarchySearch.Matches(go, _searchQuery)
                 && HierarchySearch.MatchesSelfOrDescendant(go, _searchQuery))
            node.OverrideExpanded = true;

        // A pending cut dims the row until its moving paste lands (Unity grays cut objects).
        if (GameObjectClipboard.IsCut(go.Identifier))
            node.LabelColor = EditorTheme.Ink300;

        nodes.Add(node);
        flatObjects.Add(go);

        // Recurse children (the tree widget handles skipping collapsed children internally)
        if (_alphaSort)
        {
            var sortedKids = new List<GameObject>(go.Children);
            sortedKids.Sort(static (a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            foreach (var child in sortedKids)
                BuildNodeList(child, depth + 1, nodes, flatObjects);
        }
        else
            foreach (var child in go.Children)
                BuildNodeList(child, depth + 1, nodes, flatObjects);
    }

    // ================================================================
    //  Drag & Drop for reparenting/reordering
    // ================================================================

    // True when the target node is expanded and actually has children (its first-child slot is visible).
    private static GameObject? ValidParentOf(GameObject? go)
        => go?.Parent is { } p && p.IsValid() ? p : null;

    /// <summary>
    /// Paste into <paramref name="parent"/> (null = scene root). A pending Cut MOVES the original
    /// objects (with drag-drop's prefab guards and undo shape); otherwise the serialized clipboard
    /// payload is instantiated.
    /// </summary>
    public static void PasteFromClipboard(GameObject? parent)
    {
        if (GameObjectClipboard.HasCutObjects)
        {
            var scene = Scene.Current;
            if (scene == null) return;
            var moved = new List<GameObject>();
            foreach (var id in GameObjectClipboard.TakeCutIds())
            {
                var go = FindGOById(scene, id);
                if (go == null || go == parent) continue;
                if (parent != null && IsDescendantOf(parent, go)) continue;
                if (MoveGameObjectTo(go, parent)) moved.Add(go);
            }
            if (moved.Count > 0)
            {
                Selection.Clear();
                foreach (var m in moved) Selection.AddToSelection(m);
                EditorSceneManager.MarkDirty();
            }
            return;
        }

        var pasted = GameObjectClipboard.Paste(parent);
        if (pasted.Count > 0) Undo.RegisterCreatedObjectGroup(pasted, "Paste");
    }

    /// <summary>Cut-paste reparent: same prefab-structure guards and undo record as drag-drop.</summary>
    private static bool MoveGameObjectTo(GameObject go, GameObject? newParent)
    {
        if (go.Parent != null && go.Parent.IsPrefabInstance && go.IsPrefabInstance && go.SourceIdentifier != Guid.Empty)
        {
            Toasts.Show(Loc.Get("toast.prefab_structure"), Loc.Get("toast.prefab_cant_move"), ToastType.Warning, 3f);
            return false;
        }

        var scene = Scene.Current;
        if (scene == null) return false;
        var goId = go.Identifier;
        var oldParentId = go.Parent?.Identifier ?? Guid.Empty;
        var oldSiblingIdx = go.GetSiblingIndex() ?? -1;
        var oldRootIdx = oldParentId == Guid.Empty ? scene.GetRootIndex(go) : -1;

        if (newParent == null) go.SetParent(default);
        else go.SetParent(newParent);

        var newParentId = newParent?.Identifier ?? Guid.Empty;
        Undo.RegisterAction("Move",
            undo: () =>
            {
                var s = Scene.Current;
                if (s == null) return;
                var d = FindGOById(s, goId);
                if (d == null) return;
                if (oldParentId == Guid.Empty)
                {
                    d.SetParent(default);
                    if (oldRootIdx >= 0) s.SetRootIndex(d, oldRootIdx);
                }
                else
                {
                    var p = FindGOById(s, oldParentId);
                    if (p != null) { d.SetParent(p); if (oldSiblingIdx >= 0) d.SetSiblingIndex(oldSiblingIdx); }
                }
            },
            redo: () =>
            {
                var s = Scene.Current;
                if (s == null) return;
                var d = FindGOById(s, goId);
                if (d == null) return;
                if (newParentId == Guid.Empty) d.SetParent(default);
                else
                {
                    var p = FindGOById(s, newParentId);
                    if (p != null) d.SetParent(p);
                }
            });
        return true;
    }

    private bool IsTargetExpanded(GameObject target, string targetId)
        => target.Children.Count > 0 && _expandState.TryGetValue(targetId, out var e) && e;

    internal bool DropGameObjects(GameObjectDragPayload goDrop, GameObject target, DropPosition dropPos, int insertIndex = -1)
    {
        var targetParent = target.Parent;
        bool targetIsRoot = targetParent == null || !targetParent.IsValid();
        var moves = new List<(Guid DraggedId, Guid OldParentId, int OldSiblingIdx, int OldRootIdx, Guid NewParentId, int NewSiblingIdx, int NewRootIdx)>();

        // A descendant dragged alongside its own ancestor moves implicitly with it; reparenting it
        // again here would yank it out from under the ancestor and flatten it as a sibling instead.
        foreach (var dragged in ExcludeNestedSelections(goDrop.GameObjects))
        {
            if (dragged == target || IsDescendantOf(target, dragged))
                continue;

            // Cross-scene drag onto a GameObject in another scene: move first, then reparent/reorder.
            if (target.Scene != null && dragged.Scene != null && !ReferenceEquals(dragged.Scene, target.Scene))
            {
                EditorSceneManager.MoveGameObjectToScene(dragged, target.Scene);
            }

            // Block moving a prefab child out of its parent
            if (dragged.Parent != null && dragged.Parent.IsPrefabInstance && dragged.Parent.PrefabChildCount >= 0)
            {
                int dragChildIdx = dragged.Parent.Children.IndexOf(dragged);
                if (dragChildIdx >= 0 && dragChildIdx < dragged.Parent.PrefabChildCount)
                {
                    Toasts.Show(Loc.Get("toast.prefab_structure"), Loc.Get("toast.prefab_cant_move"), ToastType.Warning, 3f);
                    continue;
                }
            }

            // Capture state for undo (BEFORE the move)
            var oldParentId = dragged.Parent?.Identifier ?? Guid.Empty;
            var oldSiblingIdx = dragged.GetSiblingIndex() ?? -1;
            var oldRootIdx = oldParentId == Guid.Empty ? (Scene.Current?.GetRootIndex(dragged) ?? -1) : -1;
            var draggedId = dragged.Identifier;

            switch (dropPos)
            {
                case DropPosition.Into:
                    if (target.IsPrefabInstance && target.PrefabChildCount >= 0)
                    {
                        Toasts.Show(Loc.Get("toast.prefab_structure"), Loc.Get("toast.prefab_cant_add"), ToastType.Warning, 3f);
                        continue;
                    }
                    dragged.SetParent(target);
                    if (insertIndex >= 0)
                        dragged.SetSiblingIndex(insertIndex);
                    break;

                case DropPosition.Above:
                case DropPosition.Below:
                    if (targetIsRoot)
                    {
                        var scene = Scene.Current;
                        if (scene == null) break;

                        // Unparent if needed
                        if (dragged.Parent != null && dragged.Parent.IsValid())
                            dragged.SetParent(default);

                        // Root reorder via Scene list
                        int targetRootIdx = scene.GetRootIndex(target);
                        if (dropPos == DropPosition.Below) targetRootIdx++;
                        int dragRootIdx = scene.GetRootIndex(dragged);
                        if (dragRootIdx >= 0 && dragRootIdx < targetRootIdx) targetRootIdx--;
                        scene.SetRootIndex(dragged, Math.Max(0, targetRootIdx));
                    }
                    else
                    {
                        // Child reorder reparent to target's parent, then set sibling index
                        if (dragged.Parent != targetParent)
                            dragged.SetParent(targetParent!);

                        int targetIdx = target.GetSiblingIndex() ?? 0;
                        if (dropPos == DropPosition.Below) targetIdx++;
                        int dragIdx = dragged.GetSiblingIndex() ?? 0;
                        if (dragIdx < targetIdx) targetIdx--;
                        dragged.SetSiblingIndex(Math.Max(0, targetIdx));
                    }
                    break;
            }

            var newParentId = dragged.Parent?.Identifier ?? Guid.Empty;
            var newSiblingIdx = dragged.GetSiblingIndex() ?? -1;
            var newRootIdx = newParentId == Guid.Empty ? (Scene.Current?.GetRootIndex(dragged) ?? -1) : -1;

            bool changed = oldParentId != newParentId || oldSiblingIdx != newSiblingIdx
                || (oldParentId == Guid.Empty && newParentId == Guid.Empty && oldRootIdx != newRootIdx);
            if (changed)
                moves.Add((draggedId, oldParentId, oldSiblingIdx, oldRootIdx, newParentId, newSiblingIdx, newRootIdx));
        }

        if (moves.Count > 0)
        {
            Undo.RegisterAction("Reparent",
                undo: () =>
                {
                    var scene = Scene.Current;
                    if (scene == null) return;
                    for (int i = moves.Count - 1; i >= 0; i--)
                    {
                        var m = moves[i];
                        var d = FindGOById(scene, m.DraggedId);
                        if (d == null) continue;
                        if (m.OldParentId == Guid.Empty)
                        {
                            d.SetParent(default);
                            if (m.OldRootIdx >= 0) scene.SetRootIndex(d, m.OldRootIdx);
                        }
                        else
                        {
                            var p = FindGOById(scene, m.OldParentId);
                            if (p != null) { d.SetParent(p); if (m.OldSiblingIdx >= 0) d.SetSiblingIndex(m.OldSiblingIdx); }
                        }
                    }
                    EditorSceneManager.MarkDirty();
                },
                redo: () =>
                {
                    var scene = Scene.Current;
                    if (scene == null) return;
                    for (int i = 0; i < moves.Count; i++)
                    {
                        var m = moves[i];
                        var d = FindGOById(scene, m.DraggedId);
                        if (d == null) continue;
                        if (m.NewParentId == Guid.Empty)
                        {
                            d.SetParent(default);
                            if (m.NewRootIdx >= 0) scene.SetRootIndex(d, m.NewRootIdx);
                        }
                        else
                        {
                            var p = FindGOById(scene, m.NewParentId);
                            if (p != null) { d.SetParent(p); if (m.NewSiblingIdx >= 0) d.SetSiblingIndex(m.NewSiblingIdx); }
                        }
                    }
                    EditorSceneManager.MarkDirty();
                });
            EditorSceneManager.MarkDirty();
        }

        return moves.Count > 0;
    }

    private void ProcessGODrop(GameObjectDragPayload goDrop, GameObject target, string targetId, DropPosition dropPos, int insertIndex = -1)
    {
        DropGameObjects(goDrop, target, dropPos, insertIndex);
        DragDrop.EndDrag();
    }

    private static bool IsDescendantOf(GameObject potentialChild, GameObject potentialParent)
    {
        var current = potentialChild.Parent;
        while (current != null && current.IsValid())
        {
            if (current == potentialParent) return true;
            current = current.Parent;
        }
        return false;
    }

    /// <summary>
    /// Filters out any GameObject whose ancestor is also present in the same collection. A
    /// per-item operation (delete, reparent) applied to an ancestor already cascades to its
    /// descendants structurally, so re-applying it to a separately-selected descendant corrupts
    /// undo (double-serializes it) or flattens it out of its parent during a reparent.
    /// </summary>
    internal static List<GameObject> ExcludeNestedSelections(IReadOnlyCollection<GameObject> selection)
    {
        var result = new List<GameObject>(selection.Count);
        foreach (var go in selection)
        {
            bool hasSelectedAncestor = false;
            foreach (var other in selection)
            {
                if (!ReferenceEquals(other, go) && IsDescendantOf(go, other))
                {
                    hasSelectedAncestor = true;
                    break;
                }
            }
            if (!hasSelectedAncestor)
                result.Add(go);
        }
        return result;
    }

    // ================================================================
    //  Context Menus
    // ================================================================

    private void BuildSceneContextMenu(Paper paper, Scene scene, HierarchySceneMarkState state)
    {
        Origami.RightClickMenu(paper, "hier_scene_ctx", builder =>
        {
            builder.Title(scene.Name, iconDraw: EditorHierarchyIcons.Instance.Scene);

            bool editable = !Application.IsPlaying;
            builder.Item(Loc.Get("menu.file.save_scene"), () => SceneFileCommands.SaveScene(scene),
                enabled: editable, icon: EditorIcons.FloppyDisk);
            builder.Item(Loc.Get("menu.file.save_scene_as"), () => SceneFileCommands.SaveScene(scene, saveAs: true),
                enabled: SceneFileCommands.CanSwitch, icon: EditorIcons.FloppyDisk);
            builder.Item("Save All", SceneFileCommands.SaveAll,
                enabled: editable, icon: EditorIcons.FloppyDisk);
            builder.Item(Loc.Get("menu.file.new_scene"), SceneFileCommands.New,
                enabled: SceneFileCommands.CanSwitch, icon: EditorIcons.Plus);
            builder.Item("Add New Scene", SceneFileCommands.NewAdditive,
                enabled: SceneFileCommands.CanSwitch, icon: EditorIcons.Plus);

            builder.Separator();

            builder.Item(Loc.Get("hierarchy.select_all"), () =>
            {
                var allObjects = new List<GameObject>();
                foreach (var root in scene.RootObjects)
                    CollectHierarchyObjects(root, allObjects);
                Selection.Clear();
                foreach (var go in allObjects)
                    if (go.IsValid()) Selection.AddToSelection(go);
            }, enabled: SceneHasObjects(scene), icon: EditorIcons.ObjectGroup);

            bool allVisible = state.Visibility == HierarchySceneMarkValue.AllEnabled;
            builder.Item(Loc.Get(allVisible ? "hierarchy.hide_all" : "hierarchy.show_all"),
                () => ToggleSceneVisibility(scene, state.Visibility),
                enabled: SceneHasObjects(scene),
                icon: allVisible ? EditorIcons.EyeSlash : EditorIcons.Eye);

            bool allPickable = state.Picking == HierarchySceneMarkValue.AllEnabled;
            builder.Item(Loc.Get(allPickable ? "hierarchy.disable_picking" : "hierarchy.enable_picking"),
                () => ToggleScenePicking(scene, state.Picking),
                enabled: SceneHasObjects(scene),
                icon: allPickable ? EditorIcons.Ban : EditorIcons.Hand);

            builder.Separator();
            builder.Item(Loc.Get(_sceneExpanded ? "hierarchy.collapse_scene" : "hierarchy.expand_scene"),
                () => _sceneExpanded = !_sceneExpanded,
                icon: _sceneExpanded ? EditorIcons.ChevronDown : EditorIcons.ChevronRight);
        });
    }

    private void BuildMultiSceneContextMenu(Paper paper, HierarchySceneRowData row, bool expanded)
    {
        Origami.RightClickMenu(paper, UiId.Cat("hier_ms_ctx_", row.NodeId), builder =>
        {
            builder.Title(row.DisplayName, iconDraw: EditorHierarchyIcons.Instance.Scene);

            if (row.IsDontDestroyOnLoad)
            {
                if (row.Scene != null)
                {
                    builder.Item(Loc.Get("hierarchy.select_all"), () =>
                    {
                        var allObjects = new List<GameObject>();
                        foreach (var root in row.Scene.RootObjects)
                            CollectHierarchyObjects(root, allObjects);
                        Selection.Clear();
                        foreach (var go in allObjects)
                            if (go.IsValid()) Selection.AddToSelection(go);
                    }, enabled: SceneHasObjects(row.Scene), icon: EditorIcons.ObjectGroup);
                }
                return;
            }

            bool editMode = !Application.IsPlaying && !PrefabEditingMode.IsEditing;
            if (!row.IsLoaded)
            {
                string? stubPath = row.Slot?.Path;
                builder.Item("Load Scene", () =>
                {
                    if (!string.IsNullOrEmpty(stubPath))
                        EditorSceneManager.OpenScene(stubPath, OpenSceneMode.Additive);
                }, enabled: editMode && !string.IsNullOrEmpty(stubPath), icon: EditorIcons.FolderOpen);

                builder.Item("Remove Scene", () =>
                {
                    if (row.Slot != null) EditorSceneManager.RemoveUnloadedScene(row.Slot);
                }, enabled: editMode && row.Slot != null, icon: EditorIcons.Trash);
                return;
            }

            Scene sc = row.Scene!;
            var state = GetSceneMarkState(sc);
            bool canClose = editMode && EditorSceneManager.LoadedSceneCount > 1;
            bool hasPath = !string.IsNullOrEmpty(row.Slot?.Path);

            builder.Item("Set Active Scene", () => EditorSceneManager.SetActiveScene(sc),
                enabled: !row.IsActive, icon: EditorIcons.Check);
            builder.Separator();

            builder.Item(Loc.Get("menu.file.save_scene"), () => SceneFileCommands.SaveScene(sc),
                enabled: !Application.IsPlaying, icon: EditorIcons.FloppyDisk);
            builder.Item(Loc.Get("menu.file.save_scene_as"), () => SceneFileCommands.SaveScene(sc, saveAs: true),
                enabled: editMode, icon: EditorIcons.FloppyDisk);
            builder.Item("Save All", SceneFileCommands.SaveAll,
                enabled: !Application.IsPlaying, icon: EditorIcons.FloppyDisk);

            builder.Separator();
            builder.Item("Unload Scene", () => SceneFileCommands.RequestClose(sc, removeScene: false),
                enabled: canClose && hasPath, icon: EditorIcons.EyeSlash);
            builder.Item("Remove Scene", () => SceneFileCommands.RequestClose(sc, removeScene: true),
                enabled: canClose, icon: EditorIcons.Trash);
            builder.Item("Discard Changes", () => EditorSceneManager.DiscardSceneChanges(sc),
                enabled: editMode && row.IsDirty && hasPath, icon: EditorIcons.ArrowsRotate);

            builder.Separator();
            builder.Item("Add New Scene", SceneFileCommands.NewAdditive,
                enabled: editMode, icon: EditorIcons.Plus);
            builder.Item(Loc.Get("hierarchy.select_all"), () =>
            {
                var allObjects = new List<GameObject>();
                foreach (var root in sc.RootObjects)
                    CollectHierarchyObjects(root, allObjects);
                Selection.Clear();
                foreach (var go in allObjects)
                    if (go.IsValid()) Selection.AddToSelection(go);
            }, enabled: SceneHasObjects(sc), icon: EditorIcons.ObjectGroup);

            bool allVisible = state.Visibility == HierarchySceneMarkValue.AllEnabled;
            builder.Item(Loc.Get(allVisible ? "hierarchy.hide_all" : "hierarchy.show_all"),
                () => ToggleSceneVisibility(sc, state.Visibility),
                enabled: SceneHasObjects(sc),
                icon: allVisible ? EditorIcons.EyeSlash : EditorIcons.Eye);

            bool allPickable = state.Picking == HierarchySceneMarkValue.AllEnabled;
            builder.Item(Loc.Get(allPickable ? "hierarchy.disable_picking" : "hierarchy.enable_picking"),
                () => ToggleScenePicking(sc, state.Picking),
                enabled: SceneHasObjects(sc),
                icon: allPickable ? EditorIcons.Ban : EditorIcons.Hand);

            builder.Separator();
            builder.Item(Loc.Get(expanded ? "hierarchy.collapse_scene" : "hierarchy.expand_scene"), () =>
            {
                _expandStore[row.NodeId] = !expanded;
                _rowIndex?.SetExpanded(row.NodeId, !expanded);
            }, icon: expanded ? EditorIcons.ChevronDown : EditorIcons.ChevronRight);
        });
    }

    private static void CollectHierarchyObjects(GameObject root, List<GameObject> destination)
    {
        if (!root.IsValid()) return;
        destination.Add(root);
        foreach (var child in root.Children)
            CollectHierarchyObjects(child, destination);
    }

    private static bool SceneHasObjects(Scene scene)
    {
        foreach (var root in scene.RootObjects)
            if (root.IsValid()) return true;
        return false;
    }

    private void BuildBackgroundContextMenu(Paper paper)
    {
        Origami.RightClickMenu(paper, "hier_bg_ctx", builder =>
        {
            builder.Header("Create");
            BuildCreateMenu(builder, null);
        });
    }

    private void BuildGameObjectContextMenu(Paper paper, string id)
    {
        Origami.RightClickMenu(paper, id, builder =>
        {
            var selectedGOs = Selection.GetSelected<GameObject>().ToList();
            var firstSelected = selectedGOs.FirstOrDefault();
            if (selectedGOs.Count == 0) return;

            bool multiSelect = selectedGOs.Count > 1;

            builder.Title(multiSelect ? Loc.Get("project.item_count", new { count = Selection.Count }) : firstSelected.Name,
                iconDraw: GetGoStyle(firstSelected, HierarchyGameObjectIconModeState.Current).icon);

            // Create parent to first selected
            builder.Submenu("Create", (b) => { BuildCreateMenu(b, firstSelected); }, EditorIcons.Plus);

            if (!multiSelect)
            {
                bool isolated = _isolationRootId == firstSelected.Identifier;
                builder.Item(isolated ? "Exit Isolation Mode" : "Isolate Selection", () =>
                {
                    if (isolated) ExitIsolation();
                    else EnterIsolation(firstSelected);
                }, icon: EditorIcons.Bullseye);
            }

            builder.Separator();

            // Clipboard group (Unity order: Cut / Copy / Paste / Paste As Child).
            string countSuffix = multiSelect ? $" ({selectedGOs.Count})" : "";
            builder.Item($"Cut{countSuffix}", () => GameObjectClipboard.Cut(selectedGOs), icon: EditorIcons.Scissors);
            builder.Item($"Copy{countSuffix}", () => GameObjectClipboard.Copy(selectedGOs), icon: EditorIcons.Copy);
            builder.Item("Paste", () => PasteFromClipboard(ValidParentOf(firstSelected)),
                enabled: GameObjectClipboard.CanPaste, icon: EditorIcons.Paste);
            builder.Item("Paste As Child", () => PasteFromClipboard(firstSelected),
                enabled: GameObjectClipboard.CanPaste, icon: EditorIcons.Paste);

            BuildTagLayerStaticMenu(builder, selectedGOs);

            bool anyChildren = selectedGOs.Any(g => g.Children.Count > 0);
            builder.Item("Select Children", () =>
            {
                var kids = new List<GameObject>();
                foreach (var s in selectedGOs)
                    foreach (var c in s.Children)
                        kids.Add(c);
                if (kids.Count == 0) return;
                Selection.Clear();
                foreach (var k in kids) Selection.AddToSelection(k);
            }, enabled: anyChildren, icon: EditorIcons.ObjectGroup);

            builder.Separator();

            if (multiSelect)
            {
                builder.Item($"{Loc.Get("hierarchy.duplicate")} ({selectedGOs.Count})", () =>
                {
                    var dupes = GameObjectClipboard.Duplicate(selectedGOs);
                    if (dupes.Count > 0) Undo.RegisterCreatedObjectGroup(dupes, "Duplicate");
                }, icon: EditorIcons.Copy);

                builder.Item($"{Loc.Get("hierarchy.rename")} ({selectedGOs.Count})", () =>
                {
                    StartRenameGO(firstSelected!, selectedGOs);
                }, icon: EditorIcons.PenToSquare);

                builder.Separator();

                bool anyEnabled = selectedGOs.Any(g => g.Enabled);
                builder.Item(anyEnabled ? Loc.Get("hierarchy.disable_all") : Loc.Get("hierarchy.enable_all"), () =>
                {
                    ToggleSelectedActiveState(selectedGOs);
                }, icon: anyEnabled ? EditorIcons.EyeSlash : EditorIcons.Eye);

                bool allVisible = AreAllSceneRootsVisible(selectedGOs);
                builder.Item(allVisible ? Loc.Get("hierarchy.hide_in_scene") : Loc.Get("hierarchy.show_in_scene"),
                    () => ApplySceneVisibilityState(selectedGOs, hidden: allVisible, includeDescendants: true),
                    icon: allVisible ? EditorIcons.EyeSlash : EditorIcons.Eye);

                bool allPickable = AreAllSceneRootsPickable(selectedGOs);
                builder.Item(allPickable ? Loc.Get("hierarchy.disable_picking") : Loc.Get("hierarchy.enable_picking"),
                    () => ApplyScenePickingState(selectedGOs, enabled: !allPickable, includeDescendants: true),
                    icon: allPickable ? EditorIcons.Ban : EditorIcons.Hand);
            }
            else
            {
                var go = firstSelected!;
                builder.Item(Loc.Get("hierarchy.duplicate"), () =>
                {
                    var dupes = GameObjectClipboard.Duplicate([go]);
                    if (dupes.Count > 0) Undo.RegisterCreatedObjectGroup(dupes, "Duplicate");
                }, icon: EditorIcons.Copy);
                builder.Item(Loc.Get("hierarchy.rename"), () =>
                {
                    StartRenameGO(go, [go]);
                }, icon: EditorIcons.PenToSquare);
                builder.Separator();
                builder.Item(go.Enabled ? Loc.Get("hierarchy.disable") : Loc.Get("hierarchy.enable"), () =>
                {
                    ToggleSelectedActiveState([go]);
                }, icon: go.Enabled ? EditorIcons.EyeSlash : EditorIcons.Eye);

                bool hidden = SceneVisibilityManager.IsHidden(go);
                builder.Item(hidden ? Loc.Get("hierarchy.show_in_scene") : Loc.Get("hierarchy.hide_in_scene"), () =>
                {
                    ApplySceneVisibilityState([go], hidden: !hidden, includeDescendants: true);
                }, icon: hidden ? EditorIcons.Eye : EditorIcons.EyeSlash);

                bool pickable = SceneVisibilityManager.IsPickingEnabled(go);
                builder.Item(pickable ? Loc.Get("hierarchy.disable_picking") : Loc.Get("hierarchy.enable_picking"), () =>
                {
                    ApplyScenePickingState([go], enabled: !pickable, includeDescendants: true);
                }, icon: pickable ? EditorIcons.Ban : EditorIcons.Hand);
            }

            // Multi-scene "Move To Scene…" submenu (enabled whenever >1 loaded scenes exist).
            var moveTargets = new List<Scene>();
            for (int s = 0; s < SceneManager.SceneCount; s++)
            {
                Scene candidate = SceneManager.GetSceneAt(s);
                if (candidate.IsDisposed || !candidate.IsLoaded || candidate.IsDontDestroyOnLoadScene) continue;
                bool allAlreadyInCandidate = true;
                for (int k = 0; k < selectedGOs.Count; k++)
                    if (!ReferenceEquals(selectedGOs[k].Scene, candidate)) { allAlreadyInCandidate = false; break; }
                if (!allAlreadyInCandidate)
                    moveTargets.Add(candidate);
            }
            if (moveTargets.Count > 0)
            {
                builder.Submenu("Move To Scene…", sub =>
                {
                    for (int m = 0; m < moveTargets.Count; m++)
                    {
                        Scene dest = moveTargets[m];
                        sub.Item(dest.Name, () =>
                        {
                            EditorSceneManager.MoveGameObjectsToScene(ExcludeNestedSelections(selectedGOs), dest);
                        }, icon: EditorIcons.Shapes);
                    }
                }, EditorIcons.FolderTree);
            }
            else
            {
                builder.Item("Move To Scene…", static () => { }, enabled: false, icon: EditorIcons.FolderTree);
            }

            builder.Separator();

            // Focused Properties window (Unity 6 Properties / Alt+P).
            builder.Item(Loc.Get("context.properties"), () =>
            {
                Panels.PropertiesPanel.Open(firstSelected);
            }, icon: EditorIcons.Sliders);

            // Move to View / Move View To
            var cam = SceneViewPanel.ActiveCamera;
            if (cam != null)
            {
                builder.Item(Loc.Get("hierarchy.move_to_view"), () =>
                {
                    Float3 targetPos = cam.Position;
                    Quaternion targetRot = cam.Camera.GameObject.Transform.Rotation;
                    var actions = new List<(Action undo, Action redo)>(selectedGOs.Count);
                    foreach (var go in selectedGOs)
                    {
                        Guid id = go.Identifier;
                        Float3 oldPos = go.Transform.Position;
                        Quaternion oldRot = go.Transform.Rotation;
                        actions.Add((
                            undo: () =>
                            {
                                var live = Undo.FindGO(id);
                                if (live == null) return;
                                live.Transform.Position = oldPos;
                                live.Transform.Rotation = oldRot;
                                EditorSceneManager.MarkSceneDirty(live.Scene);
                            },
                            redo: () =>
                            {
                                var live = Undo.FindGO(id);
                                if (live == null) return;
                                live.Transform.Position = targetPos;
                                live.Transform.Rotation = targetRot;
                                EditorSceneManager.MarkSceneDirty(live.Scene);
                            }));
                        go.Transform.Position = targetPos;
                        go.Transform.Rotation = targetRot;
                        EditorSceneManager.MarkSceneDirty(go.Scene);
                    }
                    if (actions.Count > 0)
                        Undo.RegisterActionGroup("Move To View", actions);
                }, icon: EditorIcons.ArrowRight);

                builder.Item(Loc.Get("hierarchy.move_view_to"), () =>
                {
                    cam.MoveViewTo(firstSelected!.Transform.Position, firstSelected!.Transform.Forward);
                }, icon: EditorIcons.Eye);

                builder.Separator();
            }

            // Prefab operations
            if (!multiSelect && firstSelected!.IsPrefabInstance)
            {
                builder.Item(Loc.Get("hierarchy.select_prefab_asset"), () =>
                {
                    Selection.Ping(firstSelected.PrefabAssetId);
                }, icon: EditorIcons.Cubes);

                bool hasOverrides = Prefabs.PrefabUtility.HasAnyOverrides(firstSelected);

                builder.Item(Loc.Get("hierarchy.apply_prefab_overrides"), () =>
                {
                    var root = Prefabs.PrefabUtility.GetPrefabInstanceRoot(firstSelected);
                    if (root != null) Prefabs.PrefabUtility.ApplyOverrides(root);
                }, enabled: hasOverrides, icon: EditorIcons.Check);

                builder.Item(Loc.Get("hierarchy.revert_to_prefab"), () =>
                {
                    var root = Prefabs.PrefabUtility.GetPrefabInstanceRoot(firstSelected);
                    if (root != null) Prefabs.PrefabUtility.RevertOverrides(root);
                }, enabled: hasOverrides, icon: EditorIcons.ArrowsRotate);

                // Unity's two-level unpack: "Unpack Prefab" keeps nested prefab roots as instances,
                // "Unpack Completely" clears prefab tracking recursively.
                builder.Item("Unpack Prefab", () =>
                {
                    Prefabs.PrefabUtility.UnpackPrefabInstance(firstSelected);
                }, icon: EditorIcons.LinkSlash);
                builder.Item("Unpack Completely", () =>
                {
                    Prefabs.PrefabUtility.BreakPrefabInstance(firstSelected);
                }, icon: EditorIcons.LinkSlash);

                builder.Separator();
            }

            if (multiSelect)
            {
                builder.Item($"{Loc.Get("hierarchy.delete")} ({selectedGOs.Count})", () =>
                {
                    DeleteGameObjects(ExcludeNestedSelections(selectedGOs));
                }, icon: EditorIcons.Trash, danger: true);
            }
            else
            {
                var go = firstSelected!;
                builder.Item(Loc.Get("hierarchy.delete"), () => DeleteGameObject(go), icon: EditorIcons.Trash, danger: true);
            }

        });
    }

    // ================================================================
    //  Create Menu
    // ================================================================

    internal static GameObject[] ResolveToggleTargets(GameObject clickedGo)
    {
        if (Selection.IsSelected(clickedGo))
        {
            var selected = Selection.GetSelected<GameObject>().ToArray();
            if (selected.Length > 0) return selected;
        }
        return [clickedGo];
    }

    internal static bool SetActiveStateWithUndo(IReadOnlyList<GameObject> targets, bool newState)
    {
        if (targets == null || targets.Count == 0) return false;
        var oldStates = new (Guid Id, bool Enabled)[targets.Count];
        for (int i = 0; i < targets.Count; i++)
            oldStates[i] = (targets[i].Identifier, targets[i].Enabled);
        string actionName = targets.Count == 1
            ? "Toggle Active State"
            : (newState ? "Enable All" : "Disable All");
        Undo.RegisterAction(actionName,
            undo: () =>
            {
                for (int i = 0; i < oldStates.Length; i++)
                    if (Undo.FindGO(oldStates[i].Id) is { } r) r.Enabled = oldStates[i].Enabled;
                EditorSceneManager.MarkDirty();
            },
            redo: () =>
            {
                for (int i = 0; i < oldStates.Length; i++)
                    if (Undo.FindGO(oldStates[i].Id) is { } r) r.Enabled = newState;
                EditorSceneManager.MarkDirty();
            });
        for (int i = 0; i < targets.Count; i++)
            targets[i].Enabled = newState;
        EditorSceneManager.MarkDirty();
        return true;
    }

    internal static bool ToggleSelectedActiveState(IReadOnlyList<GameObject> selectedGOs)
    {
        if (selectedGOs == null || selectedGOs.Count == 0) return false;
        bool anyEnabled = false;
        for (int i = 0; i < selectedGOs.Count; i++)
            if (selectedGOs[i].Enabled) { anyEnabled = true; break; }
        return SetActiveStateWithUndo(selectedGOs, !anyEnabled);
    }

    private static void DrawHoverActivationToggle(Paper paper, Scribe.FontFile font, GameObject go,
        string goId, float leadingWidth)
    {
        const float size = 12f;
        float x = leadingWidth + 2f;
        float y = (HierarchyTableLayout.RowHeight - size) * 0.5f;
        bool active = go.Enabled;
        Color fill = active ? EditorTheme.Accent : Color.FromArgb(180, EditorTheme.Neutral700);
        Color border = active ? EditorTheme.Accent : EditorTheme.BorderStrong;

        paper.Box(UiId.Cat("hier_act_", goId))
            .PositionType(PositionType.SelfDirected)
            .Position(x, y)
            .Size(size, size)
            .Rounded(2f)
            .BackgroundColor(fill)
            .BorderColor(border).BorderWidth(1f)
            .Hovered.BorderColor(Color.White).End()
            .Text(active ? EditorIcons.Check : string.Empty, font)
            .TextColor(Color.White)
            .FontSize(8f)
            .Alignment(TextAlignment.MiddleCenter)
            .Cursor(PaperCursor.Pointer)
            .StopEventPropagation()
            .OnClick(go, static (clicked, _) =>
            {
                var targets = ResolveToggleTargets(clicked);
                SetActiveStateWithUndo(targets, !clicked.Enabled);
            });
    }

    private static void DrawHierarchyLines(Paper paper, GameObject go, string goId, float leadingWidth)
    {
        int depth = 0;
        var cursor = go.Parent;
        while (cursor != null)
        {
            depth++;
            cursor = cursor.Parent;
        }
        if (depth == 0) return;

        const float thickness = 1f;
        const float halfH = HierarchyTableLayout.RowHeight * 0.5f;
        Color lineColor = EditorTheme.Mode == EditorThemeMode.Light
            ? Color.FromArgb(58, 0, 0, 0)
            : Color.FromArgb(42, 255, 255, 255);

        // Immediate parent connector (vertical half/full + horizontal branch)
        float baseX = leadingWidth + HierarchyTableLayout.ObjectIndent + HierarchyTableLayout.CaretWidth * 0.5f;
        bool isLast = IsLastChildInParent(go);
        float branchX = baseX + (depth - 1) * HierarchyTableLayout.IndentSize;
        float horizWidth = go.Children.Count > 0 ? 7f : 12f;

        paper.Box(UiId.Cat("hier_ln_v_", goId))
            .PositionType(PositionType.SelfDirected)
            .Position(branchX - thickness * 0.5f, 0f)
            .Size(thickness, isLast ? halfH + thickness * 0.5f : HierarchyTableLayout.RowHeight)
            .BackgroundColor(lineColor)
            .IsNotInteractable();

        paper.Box(UiId.Cat("hier_ln_h_", goId))
            .PositionType(PositionType.SelfDirected)
            .Position(branchX, halfH - thickness * 0.5f)
            .Size(horizWidth, thickness)
            .BackgroundColor(lineColor)
            .IsNotInteractable();

        // Ancestor vertical continuation lines
        var ancestor = go.Parent;
        for (int level = depth - 2; level >= 0 && ancestor != null; level--)
        {
            if (!IsLastChildInParent(ancestor))
            {
                float ancestorX = baseX + level * HierarchyTableLayout.IndentSize;
                paper.Box($"{goId}_ln_a_{level}")
                    .PositionType(PositionType.SelfDirected)
                    .Position(ancestorX - thickness * 0.5f, 0f)
                    .Size(thickness, HierarchyTableLayout.RowHeight)
                    .BackgroundColor(lineColor)
                    .IsNotInteractable();
            }
            ancestor = ancestor.Parent;
        }
    }

    private static bool IsLastChildInParent(GameObject go)
    {
        var parent = go.Parent;
        if (parent == null) return true;
        var children = parent.Children;
        return children.Count == 0 || ReferenceEquals(children[children.Count - 1], go);
    }

    private static void BuildTagLayerStaticMenu(ContextBuilder builder, IReadOnlyList<GameObject> targets)
    {
        if (targets.Count == 0) return;

        builder.Submenu("Tag", tags =>
        {
            for (int i = 0; i < TagLayerManager.tags.Count; i++)
            {
                int tagIndex = i;
                string tag = TagLayerManager.tags[i];
                bool current = targets.All(g => g.TagIndex == tagIndex);
                tags.Item(tag, () => ApplyGameObjectIndexChange(targets, "Change Tag", tagIndex,
                    static (go, value) => go.TagIndex = value,
                    static go => go.TagIndex), on: current);
            }
        }, EditorIcons.Tags);

        builder.Submenu("Layer", layers =>
        {
            for (int i = 0; i < TagLayerManager.layers.Length; i++)
            {
                if (string.IsNullOrWhiteSpace(TagLayerManager.layers[i])) continue;
                int layerIndex = i;
                string layer = TagLayerManager.layers[i];
                bool current = targets.All(g => g.LayerIndex == layerIndex);
                layers.Item(layer, () => ApplyGameObjectIndexChange(targets, "Change Layer", layerIndex,
                    static (go, value) => go.LayerIndex = value,
                    static go => go.LayerIndex), on: current);
            }
        }, EditorIcons.LayerGroup);

        bool allStatic = targets.All(static go => go.IsStatic);
        builder.Submenu("Static", statics =>
        {
            statics.Item("On", () => ApplyGameObjectBoolChange(targets, "Enable Static", true), on: allStatic);
            statics.Item("Off", () => ApplyGameObjectBoolChange(targets, "Disable Static", false), on: !allStatic);
        }, EditorIcons.Lock);
    }

    private static void ApplyGameObjectIndexChange(IReadOnlyList<GameObject> targets, string label, int value,
        Action<GameObject, int> assign, Func<GameObject, int> read)
    {
        var before = new (Guid Id, int Value)[targets.Count];
        bool changed = false;
        for (int i = 0; i < targets.Count; i++)
        {
            before[i] = (targets[i].Identifier, read(targets[i]));
            changed |= before[i].Value != value;
        }
        if (!changed) return;
        Undo.RegisterAction(label,
            undo: () => { for (int i = 0; i < before.Length; i++) if (Undo.FindGO(before[i].Id) is { } go) assign(go, before[i].Value); },
            redo: () => { for (int i = 0; i < before.Length; i++) if (Undo.FindGO(before[i].Id) is { } go) assign(go, value); });
        for (int i = 0; i < targets.Count; i++) assign(targets[i], value);
        EditorSceneManager.MarkDirty(label, "editor");
    }

    private static void ApplyGameObjectBoolChange(IReadOnlyList<GameObject> targets, string label, bool value)
    {
        var before = new (Guid Id, bool Value)[targets.Count];
        bool changed = false;
        for (int i = 0; i < targets.Count; i++)
        {
            before[i] = (targets[i].Identifier, targets[i].IsStatic);
            changed |= before[i].Value != value;
        }
        if (!changed) return;
        Undo.RegisterAction(label,
            undo: () => { for (int i = 0; i < before.Length; i++) if (Undo.FindGO(before[i].Id) is { } go) go.IsStatic = before[i].Value; },
            redo: () => { for (int i = 0; i < before.Length; i++) if (Undo.FindGO(before[i].Id) is { } go) go.IsStatic = value; });
        for (int i = 0; i < targets.Count; i++) targets[i].IsStatic = value;
        EditorSceneManager.MarkDirty(label, "editor");
    }

    private void BuildCreateMenu(ContextBuilder builder, GameObject? parent)
    {
        MenuContext.Set(parent);
        MenuItemAttribute.BuildContextMenu(builder, "GameObject");
    }

    /// <summary>
    /// Creates a GameObject in the current scene and registers it for undo.
    /// </summary>
    /// <param name="select">When true, the new object becomes the current selection.</param>
    /// <param name="beginRename">When true, the inline rename overlay opens on the new object.
    /// Pass false for objects created as a side effect (e.g. an auto-generated parent Canvas)
    /// so they don't steal selection / rename focus from the object the user actually asked for.</param>
    public static GameObject CreateGameObject(string name, GameObject? parent, bool select = true, bool beginRename = true, bool registerUndo = true)
    {
        var scene = parent?.Scene ?? Scene.Current;
        if (scene == null) return new GameObject(name);

        var go = new GameObject(name);
        scene.Add(go);
        if (parent != null)
            go.SetParent(parent);
        if (select)
            Selection.Select(go);

        // registerUndo: false lets compound creations (e.g. XGUI templates) register ONE grouped
        // undo step for the whole batch instead of one step per node.
        if (registerUndo)
            Undo.RegisterCreatedObject(go, "Create GameObject");

        // Creating an object dirties the owning scene.
        EditorSceneManager.MarkSceneDirty(scene);

        if (beginRename)
        {
            // Enter rename via global overlay
            string goIdStr = go.Identifier.ToString();
            var goGuid = go.Identifier;
            RenameOverlay.Begin(goIdStr, go.Name, newName =>
            {
                var oldName = go.Name;
                Undo.RegisterAction("Rename",
                    () => { var r = Undo.FindGO(goGuid); if (r != null) r.Name = oldName; },
                    () => { var r = Undo.FindGO(goGuid); if (r != null) r.Name = newName; });
                go.Name = newName;
                EditorSceneManager.MarkDirty();
            });
        }

        return go;
    }

    private void StartRenameGO(GameObject primary, IEnumerable<GameObject> allTargets)
    {
        var targets = allTargets.ToList();
        var oldNames = targets.Select(g => (g.Identifier, g.Name)).ToList();
        string goId = primary.Identifier.ToString();
        RenameOverlay.Begin(goId, primary.Name, newName =>
        {
            Undo.RegisterAction("Rename",
                undo: () => { foreach (var (id, old) in oldNames) { var r = Undo.FindGO(id); if (r != null) r.Name = old; } },
                redo: () => { foreach (var (id, _) in oldNames) { var r = Undo.FindGO(id); if (r != null) r.Name = newName; } });
            foreach (var go in targets)
                go.Name = newName;
            EditorSceneManager.MarkDirty();
        });
    }

    /// <summary>
    /// Deletes one or more GameObjects as a single grouped Undo step (preserving prefab structural-child
    /// overrides and normal scene object destruction).
    /// </summary>
    internal static void DeleteGameObjects(IReadOnlyList<GameObject> gos)
    {
        if (gos == null || gos.Count == 0) return;
        if (gos.Count == 1)
        {
            DeleteGameObject(gos[0]);
            return;
        }

        var actions = new List<(Action undo, Action redo)>(gos.Count);
        for (int i = 0; i < gos.Count; i++)
        {
            GameObject go = gos[i];
            if (go == null || go.IsDisposed) continue;
            var scene = go.Scene ?? Scene.Current;
            if (scene == null) continue;

            if (go.Parent != null && go.IsPrefabInstance && !Prefabs.PrefabUtility.IsInstanceRoot(go) && go.SourceIdentifier != Guid.Empty)
            {
                GameObject? instRoot = Prefabs.PrefabUtility.GetPrefabInstanceRoot(go);
                if (instRoot != null && !ReferenceEquals(instRoot, go))
                {
                    Guid rootId = instRoot.Identifier;
                    Guid removedSourceId = go.SourceIdentifier;
                    Guid goId = go.Identifier;

                    if (Selection.IsSelected(go))
                        Selection.RemoveFromSelection(go);

                    actions.Add((
                        undo: () =>
                        {
                            var r = Undo.FindGO(rootId);
                            if (r != null) Prefabs.PrefabUtility.RevertRemovedGameObject(r, removedSourceId);
                        },
                        redo: () =>
                        {
                            var r = Undo.FindGO(rootId);
                            if (r == null) return;
                            GameObject? target = r.FindChildByIdentifier(goId, deep: true);
                            if (target == null)
                            {
                                foreach (var c in r.GetChildrenDeep())
                                    if (c.SourceIdentifier == removedSourceId) { target = c; break; }
                            }
                            if (target != null) Prefabs.PrefabUtility.RemoveGameObjectFromPrefabInstance(target);
                        }));

                    Prefabs.PrefabUtility.RemoveGameObjectFromPrefabInstance(go);
                    continue;
                }
            }

            var destroyPair = Undo.CreateDestroyObjectActions(go);
            if (destroyPair.HasValue)
                actions.Add(destroyPair.Value);

            if (Selection.IsSelected(go))
                Selection.RemoveFromSelection(go);

            foreach (var child in go.GetChildrenDeep().ToList())
                scene.Remove(child);

            scene.Remove(go);
            go.Dispose();
            EditorSceneManager.MarkSceneDirty(scene);
        }

        if (actions.Count > 0)
            Undo.RegisterActionGroup(actions.Count == 1 ? "Delete GameObject" : $"Delete {actions.Count} GameObjects", actions);
    }

    /// <summary>Delete a GameObject, blocking deletion of prefab-structural children (with a toast)
    /// and registering proper undo. Shared with SceneViewPanel's in-viewport Delete shortcut so both
    /// entry points enforce the same rules instead of the viewport bypassing them.</summary>
    internal static void DeleteGameObject(GameObject go)
    {
        var scene = go.Scene ?? Scene.Current;
        if (scene == null) return;

        // Inherited child inside a prefab instance: record as a PrefabRemovedGameObjects structural
        // override with full Undo support instead of blocking deletion.
        if (go.Parent != null && go.IsPrefabInstance && !Prefabs.PrefabUtility.IsInstanceRoot(go) && go.SourceIdentifier != Guid.Empty)
        {
            GameObject? instRoot = Prefabs.PrefabUtility.GetPrefabInstanceRoot(go);
            if (instRoot != null && !ReferenceEquals(instRoot, go))
            {
                Guid rootId = instRoot.Identifier;
                Guid removedSourceId = go.SourceIdentifier;
                Guid goId = go.Identifier;

                if (Selection.IsSelected(go))
                    Selection.RemoveFromSelection(go);

                Undo.RegisterAction("Delete Prefab Child",
                    undo: () =>
                    {
                        var r = Undo.FindGO(rootId);
                        if (r != null) Prefabs.PrefabUtility.RevertRemovedGameObject(r, removedSourceId);
                    },
                    redo: () =>
                    {
                        var r = Undo.FindGO(rootId);
                        if (r == null) return;
                        GameObject? target = r.FindChildByIdentifier(goId, deep: true);
                        if (target == null)
                        {
                            foreach (var c in r.GetChildrenDeep())
                                if (c.SourceIdentifier == removedSourceId) { target = c; break; }
                        }
                        if (target != null) Prefabs.PrefabUtility.RemoveGameObjectFromPrefabInstance(target);
                    });

                Prefabs.PrefabUtility.RemoveGameObjectFromPrefabInstance(go);
                return;
            }
        }

        Undo.RegisterDestroyObject(go, "Delete GameObject");

        if (Selection.IsSelected(go))
            Selection.RemoveFromSelection(go);

        foreach (var child in go.GetChildrenDeep().ToList())
            scene.Remove(child);

        scene.Remove(go);
        go.Dispose();

        // Deleting an object dirties the owning scene; see CreateGameObject.
        EditorSceneManager.MarkSceneDirty(scene);
    }

    // ================================================================
    //  Helpers
    // ================================================================

    /// <summary>Restrict the hierarchy to <paramref name="go"/> and its descendants.</summary>
    internal void EnterIsolation(GameObject go)
    {
        if (!go.IsValid() || Scene.Current == null || go.Scene != Scene.Current) return;
        _isolationRootId = go.Identifier;
        _sceneExpanded = true;
        _hasTreeCache = false;
        Selection.Select(go);
    }

    /// <summary>Leave hierarchy isolation and restore the complete current scene tree.</summary>
    internal void ExitIsolation()
    {
        if (_isolationRootId == Guid.Empty) return;
        _isolationRootId = Guid.Empty;
        _hasTreeCache = false;
        _rowIndex = null;
    }

    internal bool IsIsolationActive => _isolationRootId != Guid.Empty;
    internal Guid IsolationRootId => _isolationRootId;

    private static GameObject? FindGOById(Scene scene, Guid id)
    {
        foreach (var root in scene.RootObjects)
        {
            var found = root.FindChildByIdentifier(id);
            if (found != null) return found;
        }
        return null;
    }

    private List<GameObject> GetDisplayRoots(Scene scene)
    {
        _displayRoots.Clear();
        if (_isolationRootId != Guid.Empty)
        {
            var isolated = scene.AllObjects.FirstOrDefault(go => go.Identifier == _isolationRootId && go.IsValid());
            if (isolated != null && !isolated.HideFlags.HasFlag(HideFlags.Hide)
                && !isolated.HideFlags.HasFlag(HideFlags.HideAndDontSave))
            {
                _displayRoots.Add(isolated);
                return _displayRoots;
            }

            // Do not leave a stale isolation mode showing a blank hierarchy after deletion.
            _isolationRootId = Guid.Empty;
        }
        foreach (var go in scene.RootObjects)
        {
            if (go.HideFlags.HasFlag(HideFlags.Hide) || go.HideFlags.HasFlag(HideFlags.HideAndDontSave))
                continue;
            _displayRoots.Add(go);
        }
        if (_alphaSort)
            _displayRoots.Sort(static (a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return _displayRoots;
    }

    internal static bool HasVisibleHierarchyChildren(GameObject go)
    {
        var children = go.Children;
        for (int i = 0; i < children.Count; i++)
        {
            var c = children[i];
            if (!c.HideFlags.HasFlag(HideFlags.Hide) && !c.HideFlags.HasFlag(HideFlags.HideAndDontSave))
                return true;
        }
        return false;
    }

    internal static HierarchyTreeKey ComputeTreeKey(string searchText, bool sceneExpanded, bool alphaSort = false,
        bool selectionDependent = true, object? assetSource = null, long assetStyleRevision = 0,
        int iconMode = (int)HierarchyGameObjectIconMode.ComponentsAndGizmos, Guid isolationRoot = default)
    {
        var scene = Scene.Current;
        long structureVersion = scene?.StructureVersion ?? 0;
        if (!PrefabEditingMode.IsEditing)
        {
            for (int i = 0; i < SceneManager.SceneCount; i++)
            {
                Scene loaded = SceneManager.GetSceneAt(i);
                if (!loaded.IsDisposed && loaded.IsLoaded)
                    structureVersion = (structureVersion * 31L) ^ loaded.StructureVersion;
            }
            if (SceneManager.GetDontDestroyOnLoadScene() is { IsDisposed: false } ddol)
                structureVersion = (structureVersion * 31L) ^ (ddol.StructureVersion + 17L);
            structureVersion = (structureVersion * 31L) ^ ((long)EditorSceneManager.SceneCount << 8 | (uint)EditorSceneManager.LoadedSceneCount);
        }
        return new HierarchyTreeKey(scene, structureVersion, EditorSceneManager.ChangeVersion,
            selectionDependent ? Selection.ChangeVersion : 0, searchText, PrefabEditingMode.IsEditing, SceneVisibilityManager.Version,
            Selection.PingedGuid, sceneExpanded, alphaSort, GameObjectClipboard.CutVersion, assetSource, assetStyleRevision, iconMode,
            isolationRoot);
    }

    private TreeNode RentTreeNode()
    {
        int last = _treeNodePool.Count - 1;
        if (last < 0)
            return new TreeNode();
        var node = _treeNodePool[last];
        _treeNodePool.RemoveAt(last);
        return node;
    }

    /// <summary>Pooled nodes keep only their allocation, never the scene: a pooled node still holding
    /// its GameObject in UserData pinned every object of a removed 100k subtree (~120 MiB managed
    /// live after a forced GC). The pool is also capped so one huge scene does not size it forever.</summary>
    private const int TreeNodePoolCapacity = 4096;

    private void RecycleTreeNodes()
    {
        for (int i = 0; i < _treeNodes.Count && _treeNodePool.Count < TreeNodePoolCapacity; i++)
        {
            var node = _treeNodes[i];
            node.UserData = null; node.Id = ""; node.Label = ""; node.Badge = null; node.IconDraw = null;
            _treeNodePool.Add(node);
        }
        _treeNodes.Clear();
        _flatObjects.Clear();
        _goStyles.Clear();
    }

    private void RefreshDropIndicators()
    {
        if (_rowIndex != null)
        {
            _rowIndex.UpdateDropIndicator(CanShowHierarchyDrop() ? _dragHoverTargetId : null, _dragHoverNormalizedY);
            return;
        }
        for (int i = 0; i < _treeNodes.Count; i++)
        {
            var node = _treeNodes[i];
            if (node.UserData is not GameObject go)
                continue;
            string goId = node.Id;
            TreeDropPosition? dropInd = null;
            if (_dragHoverTargetId == goId && CanShowHierarchyDrop())
            {
                if (_dragHoverNormalizedY < 0.25f) dropInd = TreeDropPosition.Above;
                else if (_dragHoverNormalizedY > 0.75f) dropInd = IsTargetExpanded(go, goId) ? TreeDropPosition.IntoFirst : TreeDropPosition.Below;
                else dropInd = TreeDropPosition.Into;
            }
            node.DropIndicator = dropInd;
        }
    }

    private bool CanShowHierarchyDrop()
    {
        if (!DragDrop.IsDragging || DragDrop.Payload is not GameObjectDragPayload payload || _dragHoverTarget == null) return false;
        bool into = _dragHoverNormalizedY >= .25f && _dragHoverNormalizedY <= .75f
            || _dragHoverNormalizedY > .75f && _dragHoverTargetId != null && IsTargetExpanded(_dragHoverTarget, _dragHoverTargetId);
        return EditorDragFeedback.CanHierarchyDrop(payload, _dragHoverTarget, into);
    }

    private static Color GetPrefabTextColor(GameObject go)
        => EditorHierarchyIcons.Instance.PrefabStyle(go).TextColor(go.EnabledInHierarchy);

    private static string GetGameObjectIcon(GameObject go)
    {
        if (go.GetComponent<Camera>() != null) return EditorIcons.Camera;
        if (go.GetComponent<Light>() != null) return EditorIcons.Sun;
        if (go.GetComponent<MeshRenderer>() != null) return EditorIcons.Cube;
        if (go.GetComponent<SkinnedMeshRenderer>() != null) return EditorIcons.Cubes;
        return EditorIcons.Circle;
    }

    // Unity7 uses the first component after Transform; explicit custom icons win above.
    private static (IOrigamiIcon icon, Color color) GetGoStyle(GameObject go, HierarchyGameObjectIconMode mode)
        => EditorHierarchyIcons.Instance.ForObject(go, mode);

    private GameObject? FindGOByIdentifier(string id)
    {
        var scene = Scene.Current;
        if (scene == null) return null;
        return scene.AllObjects.FirstOrDefault(g => g.Identifier.ToString() == id);
    }

    /// <summary>
    /// Search all GameObjects in the scene for any that reference the given GUID.
    /// Checks each component's AssetID and all AssetRef fields.
    /// </summary>
    private static void FindGameObjectsWithGuid(Scene scene, Guid guid, HashSet<GameObject> results)
    {
        foreach (var go in scene.AllObjects)
        {
            // Direct GO match (e.g. scene-view click -> Ping(go.Identifier))
            if (go.Identifier == guid)
            {
                results.Add(go);
                continue;
            }

            foreach (var comp in go.GetComponents<MonoBehaviour>())
            {
                if (comp.AssetID == guid)
                {
                    results.Add(go);
                    break;
                }

                // Search fields for AssetRef<T> that reference this GUID
                bool found = false;
                var type = comp.GetType();
                foreach (var field in type.GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance))
                {
                    var fieldType = field.FieldType;
                    if (!fieldType.IsGenericType) continue;
                    if (fieldType.GetGenericTypeDefinition() != typeof(AssetRef<>)) continue;

                    var assetRef = field.GetValue(comp);
                    if (assetRef == null) continue;

                    var assetIdProp = fieldType.GetProperty("AssetID");
                    if (assetIdProp?.GetValue(assetRef) is Guid refGuid && refGuid == guid)
                    {
                        results.Add(go);
                        found = true;
                        break;
                    }
                }
                if (found) break;
            }
        }
    }

    // ================================================================
    //  Asset Drop -> Spawn in Scene
    // ================================================================

    public static void SpawnAssetInScene(AssetDragPayload payload, GameObject? parent, Float3 position)
    {
        var scene = Scene.Current;
        if (scene == null) return;

        var asset = Runtime.AssetDatabase.Get(payload.AssetGuid);
        if (asset == null) return;

        if (asset is Texture2D && payload.TryResolveReference(typeof(Sprite), out Guid spriteGuid)
            && Runtime.AssetDatabase.Get(spriteGuid) is Sprite singleSprite)
            asset = singleSprite;

        string name = System.IO.Path.GetFileNameWithoutExtension(payload.AssetName);

        // Model files import as PrefabAsset (prowl-sync M4.1) — the PrefabAsset branch below
        // covers them, routing through PrefabUtility.InstantiatePrefab.

        if (asset is Mesh mesh)
        {
            var go = new GameObject(name);
            go.Transform.Position = position;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.Mesh = mesh;
            renderer.Material = new Material(Shader.LoadDefault(DefaultShader.Standard));
            scene.Add(go);
            if (parent != null) go.SetParent(parent);
            Selection.Select(go);
            Undo.RegisterCreatedObject(go, "Spawn Mesh");
        }
        else if (asset is Sprite sprite)
        {
            var go = new GameObject(string.IsNullOrEmpty(sprite.Name) ? name : sprite.Name);
            go.Transform.Position = position;
            var renderer = go.AddComponent<SpriteRenderer>();
            renderer.Sprite = sprite;
            renderer.DrawMode = sprite.HasBorder ? SpriteDrawMode.Sliced : SpriteDrawMode.Simple;
            scene.Add(go);
            if (parent != null) go.SetParent(parent);
            Selection.Select(go);
            Undo.RegisterCreatedObject(go, "Spawn Sprite");
        }
        else if (asset is AudioClip audioClip)
        {
            var go = new GameObject(string.IsNullOrEmpty(audioClip.ClipName) ? name : audioClip.ClipName);
            go.Transform.Position = position;
            var source = go.AddComponent<AudioSource>();
            source.Clip = audioClip;
            scene.Add(go);
            if (parent != null) go.SetParent(parent);
            Selection.Select(go);
            Undo.RegisterCreatedObject(go, "Spawn AudioSource");
        }
        else if (asset is Texture2D texture)
        {
            var go = new GameObject(string.IsNullOrEmpty(texture.Name) ? name : texture.Name);
            go.Transform.Position = position;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.Mesh = new AssetRef<Mesh>(BuiltInAssets.GuidForMesh(DefaultModel.Plane));
            var mat = new Material(Shader.LoadDefault(DefaultShader.Standard)) { Name = go.Name };
            mat.SetTexture("_MainTex", texture);
            renderer.Material = mat;
            scene.Add(go);
            if (parent != null) go.SetParent(parent);
            Selection.Select(go);
            Undo.RegisterCreatedObject(go, "Spawn Texture Quad");
        }
        else if (asset is PrefabAsset)
        {
            var instance = Prefabs.PrefabUtility.InstantiatePrefab(payload.AssetGuid);
            if (instance != null)
            {
                instance.Transform.Position = position;
                scene.Add(instance);
                if (parent != null) instance.SetParent(parent);
                Selection.Select(instance);
                Undo.RegisterCreatedObject(instance, "Spawn Prefab");
            }
        }
        else
        {
            Runtime.Debug.LogWarning($"Cannot spawn asset of type {asset.GetType().Name} in scene.");
        }
    }

    /// <summary>Unity turns a Material dropped on empty Scene space into a sphere primitive that
    /// carries it, selected and undoable like any other spawned object.</summary>
    public static void SpawnMaterialInScene(Scene scene, Material material, Float3 position)
    {
        ArgumentNullException.ThrowIfNull(material);
        var go = new GameObject("Sphere");
        go.Transform.Position = position;
        var renderer = go.AddComponent<MeshRenderer>();
        renderer.Mesh = new AssetRef<Mesh>(BuiltInAssets.GuidForMesh(DefaultModel.Sphere));
        renderer.Material = material;
        scene.Add(go);
        Selection.Select(go);
        Undo.RegisterCreatedObject(go, "Spawn Material");
    }

    public override bool SerializeState(System.Text.Json.Nodes.JsonObject state)
    {
        state["search"] = _searchText;
        state["sceneExpanded"] = _sceneExpanded;
        state["alphaSort"] = _alphaSort;
        state["visibilityColumn"] = _visibilityColumnVisible;
        state["pickingColumn"] = _pickingColumnVisible;
        var expand = new System.Text.Json.Nodes.JsonObject();
        foreach (var kv in _expandStore)
            expand[kv.Key] = kv.Value;
        state["expand"] = expand;
        return true;
    }

    public override void RestoreState(System.Text.Json.Nodes.JsonObject state)
    {
        _hasTreeCache = false;
        _rowIndex = null;
        _searchText = state["search"]?.GetValue<string>() ?? _searchText;
        _sceneExpanded = state["sceneExpanded"]?.GetValue<bool>() ?? _sceneExpanded;
        _alphaSort = state["alphaSort"]?.GetValue<bool>() ?? _alphaSort;
        _visibilityColumnVisible = state["visibilityColumn"]?.GetValue<bool>() ?? _visibilityColumnVisible;
        _pickingColumnVisible = state["pickingColumn"]?.GetValue<bool>() ?? _pickingColumnVisible;
        if (state["expand"] is System.Text.Json.Nodes.JsonObject expand)
        {
            _expandStore.Clear();
            foreach (var kv in expand)
                if (kv.Value is System.Text.Json.Nodes.JsonValue v && v.TryGetValue(out bool b))
                    _expandStore[kv.Key] = b;
            _adoptRestoredExpandStore = _expandStore.Count > 0;
        }
    }
}
