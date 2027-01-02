using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using XEngine.OrigamiUI;
using XEngine.Editor.GUI;
using XEngine.Editor.GUI.Registries;
using static XEngine.Editor.GUI.EditorGUI;
using XEngine.Editor.GUI.Popups;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Rosetta;
using XEngine.Runtime;
using XEngine.Vector;

using Color = System.Drawing.Color;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.Utils;
using XEngine.Editor.Core;
using XEngine.Editor.AnimationEditor;
using XEngine.Editor.Theming;
using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Packages;
using XEngine.Editor.UI;
using XEngine.Editor.UI.Rendering;
using Canvas = XEngine.Quill.Canvas;

namespace XEngine.Editor.GUI.Panels;

public partial class ProjectPanel : DockPanel, IScriptReloadCleanup
{
    public override Float2 MinimumSize => new(230, 250);

    [MenuItem("Window/General/Project", priority: 4)]
    static void Open() => EditorApplication.Instance?.OpenPanel(typeof(ProjectPanel));

    // ── Incremental paint (Program.ProjectPaintIncremental) ─────────────────────────────
    // Two compared subtree regions: the folder tree and the content area (list table or thumbnail
    // grid). Both share one geometry/atlas budget pair. Regions are recreated when the host Paper
    // changes (panel moved between hosts) and released on close / before a script reload so the
    // cached geometry never outlives the panel or pins the collectible assembly context.
    private UiPaperSubtreeRegion? _treePaintRegion;
    private UiPaperSubtreeRegion? _contentPaintRegion;
    private Paper? _paintRegionPaper;
    private readonly UiMemoryBudget _paintGeometryBudget = new(8 * 1024 * 1024);
    private readonly UiMemoryBudget _paintAtlasBudget = new(16 * 1024 * 1024);
    // Grid rows are banded (only rows intersecting the viewport are built) once a folder holds at
    // least this many entries; below it the full flow layout is cheap and stays pixel-exact. The
    // band's row offsets come from one full layout of the folder (see ProjectGridRowTable).
    internal const int GridVirtualizeThreshold = 64;
    private readonly ProjectGridRowTable _gridRows = new();
    private readonly List<float> _gridRowScratch = new();
    private int _gridRowsBuilt, _gridCardsBuilt;
    private readonly List<object> _gridItemObjects = new();
    private long _gridItemObjectsStamp = long.MinValue;
    private readonly Dictionary<Guid, List<object>> _subObjectsCache = new();

    internal static bool PaintIncremental => Program.ProjectPaintIncremental;
    internal long TreeRegionCaptures => _treePaintRegion?.CaptureCount ?? -1;
    internal long ContentRegionCaptures => _contentPaintRegion?.CaptureCount ?? -1;
    internal int GridRowsBuilt => _gridRowsBuilt;
    internal int GridCardsBuilt => _gridCardsBuilt;
    internal int GridRowMeasurements => _gridRows.Measurements;
    internal int GridRowMismatches => _gridRows.Mismatches;
    internal string? GridRowLastMismatch => _gridRows.LastMismatch;

    public void OnScriptReloadCleanup()
    {
        ClearTypeFilterToolbar();
        ClearLabelFilterToolbar();
        ClearImportLogToolbar();
        CancelSavedSearchRename();
        _selectedSavedSearchProject = null; _selectedSavedSearch = Guid.Empty;
        _saveSearchToolbarHandle = default;
        _savedSearchPaper = null;
        _visibilityProject = null; _visibilityPackages = null; _packageVisibilityPaper = null;
        _packageVisibilityHandle = default;
        _optionalHiddenPackages.Clear(); _alwaysHiddenPackages.Clear();
        CancelPendingAssetCreation?.Invoke();
        _treePaintRegion?.Dispose(); _treePaintRegion = null;
        _contentPaintRegion?.Dispose(); _contentPaintRegion = null;
        _paintRegionPaper = null;
        _gridItemObjects.Clear(); _gridItemObjectsStamp = long.MinValue;
        _subObjectsCache.Clear();
        _gridRows.Reset(); _gridRowsBuilt = 0;
        _dragHoverFolder = null; _dragHoverFolderNext = null;
        ClearFavoriteReorderState();
        _folderTreeBackend = null; _folderTreeProject = null; _folderTreeStamp = long.MinValue;
        _folderTreeNodeSet.Clear();
        _emptyFolderTreePaths.Clear();
        ClearFooterAssetCache();
        _breadcrumbFolder = null;
        _breadcrumbItems.Clear();
        _visibleBreadcrumbs.Clear();
        _breadcrumbLayout = default;
        _footerLayout = default;
        _footerText = "";
        ClearOneColumnCache();
        _createToolbarHandle = default;
        _searchResultFocusRequested = false;
        _toolbarSearchFocused = false;
        _listNavigationEntries.Clear();
        _gridCharacterEntries.Clear();
    }

    public override void OnClosed()
    {
        if (ReferenceEquals(Instance, this)) Instance = null;
        OnScriptReloadCleanup();
        _paper = null;
        _cachedEntries.Clear(); _entriesStamp = long.MinValue;
        _folderTreeNodes.Clear(); _folderTreeItems.Clear(); _folderTreeStamp = long.MinValue;
        _visibleRows.Clear(); _flatSelectionObjects.Clear(); _listNavigationEntries.Clear(); _gridCharacterEntries.Clear();
        _folderSelectableItems.Clear(); _folderTreeBackend = null; _folderTreeProject = null;
    }

    /// <summary>Attach (creating on demand) one of the panel's paint regions to the current parent.
    /// No-op unless the incremental flag is set and the renderer can paint to a separate layer.</summary>
    private void AttachPaintRegion(Paper paper, ref UiPaperSubtreeRegion? region)
    {
        if (!Program.ProjectPaintIncremental || !paper.Renderer.SupportsRenderLayers) return;
        if (!ReferenceEquals(_paintRegionPaper, paper))
        {
            _treePaintRegion?.Dispose(); _treePaintRegion = null;
            _contentPaintRegion?.Dispose(); _contentPaintRegion = null;
            _paintRegionPaper = paper;
        }
        if (region == null)
        {
            paper.StabilizeFontAtlasBeforeRender = true;
            paper.Canvas.EnableFontAtlasRetirement();
            region = new UiPaperSubtreeRegion(paper, _paintGeometryBudget, _paintAtlasBudget, 512,
                shareHostFonts: true, compareVisualState: true);
        }
        region.Attach(paper.CurrentParent);
    }

    public static ProjectPanel Instance;
    internal void UpdateCommandTarget()
    {
        if (Instance == null || ReferenceEquals(DockSpace.FocusedPanel, this)) Instance = this;
    }
    public override string Title => Loc.Get("panel.project");
    public override string Icon => EditorIconBindings.PanelProject;

    // Refresh control lives in the leaf's tab-bar header (right side), matching the Nebula design.
    public override float HeaderWidth => 28f;
    public override void OnHeaderContent(Paper paper, float width, float height)
    {
        EditorGUI.HeaderIconButton(paper, "proj_hdr_refresh", EditorIcons.ArrowRotateRight, () =>
        {
            if (EditorAssetBackend.Instance != null)
            {
                Runtime.Debug.Log("Refreshing asset database...");
                var db = new EditorAssetBackend(Project.Current!);
                db.Initialize();
            }
        });
    }

    // Handled Virtual (Placeholder) content to be displayed with normal objects
    public List<ContentItem> VirtualContentItems = new();

    public string CurrentFolder => _currentFolder;
    private string _currentFolder = ""; // Relative to Assets/, empty = Assets root
    private string _searchText = "";
    private float _thumbnailSize = 64f;
    private Paper? _paper; // Cached for modifier key checks in callbacks

    // Drag-hover tracking the mouse's current drop target while a drag is active. Tree
    // nodes and folder items in the grid/list set this via OnHover (same pattern the
    // HierarchyPanel uses). Reset each frame before the body draws.
    //   null   -> mouse not over any folder drop target
    //   ""     -> over the Assets root (represented by an empty relative path)
    //   "Foo"  -> over folder 'Foo' (assets-relative)
    private string? _dragHoverFolder;      // current frame's resolved hover target (from last frame's callbacks)
    private string? _dragHoverFolderNext;  // written by deferred callbacks, promoted next frame
    private string? _dragDwellFolder;     // folder being dwelled on for auto-open
    private float _dragDwellTimer;        // seconds spent hovering the dwell folder
    private const float DragDwellOpenDelay = 0.75f;
    // True while the mouse is over the content-area background (not just a folder item) -
    // lets "drop on empty space" fall back to the currently-open folder.
    private bool _contentBgHovered;
    private bool _contentSelectionFocused;
    // Rename state is managed by RenameOverlay
    private static readonly HashSet<Guid> _expandedAssets = new(); // files with sub-assets expanded
    private static readonly List<string> _assetClipboard = new();
    private static bool _assetClipboardCut;
    private static Guid _pendingPingNavigate; // Navigate to pinged asset's folder on next frame
    private static Guid _lastPingedGuid; // Track when a new ping starts
    private const float MinThumbSize = 20f;  // Below this = list mode
    private const float MaxThumbSize = 128f;
    private const float ListThreshold = 32f; // Below this = list view

    private static void ToggleSubAssetExpansion(Guid assetGuid)
        => ToggleSubAssetExpansion(_expandedAssets, assetGuid);

    internal static void ToggleSubAssetExpansion(HashSet<Guid> expandedAssets, Guid assetGuid)
    {
        if (!expandedAssets.Remove(assetGuid)) expandedAssets.Add(assetGuid);
    }

    /// <summary>Returns true when a Project item is one of the assets currently cut to the
    /// clipboard. Sub-assets inherit the state from their source file so both Project layouts stay
    /// visually consistent with Unity's faded cut selection.</summary>
    internal static bool IsClipboardCutItem(IReadOnlyList<string> clipboard, bool clipboardCut, ContentItem item)
    {
        if (!clipboardCut || clipboard.Count == 0 || item == null) return false;
        string path = item.RelativePath.Replace('\\', '/');
        int subSeparator = path.IndexOf('#');
        if (subSeparator >= 0) path = path[..subSeparator];
        path = path.TrimEnd('/');
        for (int i = 0; i < clipboard.Count; i++)
        {
            string source = clipboard[i].Replace('\\', '/').TrimEnd('/');
            if (source.Equals(path, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static bool IsClipboardCutItem(ContentItem item)
        => IsClipboardCutItem(_assetClipboard, _assetClipboardCut, item);

    /// <summary>ProjectBrowser ObjectListArea grid-cell treatment. The installed 7000.0.0a8
    /// source uses a flat preview/label cell, a fixed label band, and a small blue image tint for
    /// selected items. Its grid uses 12px minimum horizontal and 15px vertical spacing.</summary>
    internal static class GridCellStyle
    {
        internal const float MinimumHorizontalSpacing = 12f;
        internal const float VerticalSpacing = 15f;
        // Unity 7000.0.0a8 Inspector and Scene built-in skins report
        // ProjectBrowserGridLabel.fixedHeight=14, fontSize=10, MiddleCenter.
        internal const float LabelHeight = 14f;

        internal static Color32 ImageTint(bool selected)
            => selected ? new Color32(217, 230, 255, 255) : new Color32(255, 255, 255, 255);

        internal static Color32 ImageTint(bool selected, bool cut)
        {
            Color32 tint = ImageTint(selected);
            return cut ? new Color32(tint.R, tint.G, tint.B, 145) : tint;
        }

        internal static Color AssetIconTint(Color color, bool selected)
            => selected
                ? Color.FromArgb(color.A, (int)MathF.Round(color.R * .85f),
                    (int)MathF.Round(color.G * .9f), color.B)
                : color;

        internal static Color AssetIconTint(Color color, bool selected, bool cut)
        {
            Color tinted = AssetIconTint(color, selected);
            return cut ? Color.FromArgb((byte)Math.Min((int)tinted.A, 150), tinted.R, tinted.G, tinted.B) : tinted;
        }

        internal static ulong ImagePaintVersion(bool selected)
        {
            var tint = ImageTint(selected);
            return tint.R | ((ulong)tint.G << 8) | ((ulong)tint.B << 16) | ((ulong)tint.A << 24);
        }
    }

    private float ContentHeaderHeight => EditorToolbar.Height * (HasSearch ? 2 : 1);
    private const float FooterHeight = EditorToolbar.Height;
    private const float FolderTreeWidth = 172f; // default; the live width is draggable
    private const float TreeSplitterW = 4f;
    private float _treeWidth = FolderTreeWidth;

    // -- asset-browser view state --
    private enum SortMode { Name, Type, Size, Modified }
    private SortMode _sortBy = SortMode.Name;
    private bool _showExtensions;
    private bool _showHidden;
    private bool _groupByType;
    private readonly Stack<string> _navBack = new();
    private readonly Stack<string> _navForward = new();
    private readonly List<ContentItem> _cachedEntries = new();
    private long _entriesStamp = long.MinValue;
    private readonly List<OrigamiUI.TreeNode> _folderTreeNodes = new();
    private readonly List<object> _folderTreeItems = new();
    private long _folderTreeStamp = long.MinValue;
    private readonly Dictionary<string, string> _packageTooltips = new(StringComparer.OrdinalIgnoreCase);

    private bool IsListView => _thumbnailSize < ListThreshold;

    internal void NavigateTo(string folder)
    {
        folder = RevealProjectPackageFolder(folder);
        _searchText = "";
        _selectedSavedSearch = Guid.Empty;
        _selectedFavorite = Guid.Empty;
        if (folder == _currentFolder) return;
        _navBack.Push(_currentFolder);
        _navForward.Clear();
        _currentFolder = folder;
    }

    /// <summary>Closest ancestor of <paramref name="folder"/> the folder index still knows ("" = Assets root).</summary>
    internal static string NearestExistingAncestor(EditorAssetBackend db, string folder)
    {
        while (folder.Length > 0)
        {
            int slash = folder.LastIndexOf('/');
            folder = slash < 0 ? "" : folder[..slash];
            if (folder.Length == 0 || db.FolderExists(folder)) return folder;
        }
        return "";
    }

    private void NavBack()
    {
        if (_navBack.Count == 0) return;
        _navForward.Push(_currentFolder);
        _currentFolder = _navBack.Pop();
    }

    private void NavForward()
    {
        if (_navForward.Count == 0) return;
        _navBack.Push(_currentFolder);
        _currentFolder = _navForward.Pop();
    }

    public override void OnGUI(Paper paper, float width, float height)
    {
        using var profilerScope = EditorProfiler.BeginCpuScope("Project");
        _paper = paper;
        var font = EditorTheme.DefaultFont;
        if (font == null || Project.Current == null) return;

        // Drawing another visible Project must not redirect commands away from the focused one.
        UpdateCommandTarget();

        // Detect new ping and navigate to the pinged asset's folder
        if (Selection.PingedGuid != Guid.Empty && Selection.PingedGuid != _lastPingedGuid)
        {
            _lastPingedGuid = Selection.PingedGuid;
            _pendingPingNavigate = Selection.PingedGuid;
        }
        if (Selection.PingedGuid == Guid.Empty)
            _lastPingedGuid = Guid.Empty;

        if (_pendingPingNavigate != Guid.Empty)
        {
            var pingGuid = _pendingPingNavigate;
            _pendingPingNavigate = Guid.Empty;
            var db = EditorAssetBackend.Instance;
            if (db != null)
            {
                string? path = db.GuidToPath(pingGuid);
                if (path != null)
                {
                    // Navigate to the folder containing this asset
                    string folder = System.IO.Path.GetDirectoryName(path)?.Replace('\\', '/') ?? "";
                    _currentFolder = RevealProjectPackageFolder(folder);

                    // Reset the content scroll so the pinged item lands in view stored scroll
                    // from a previous folder can otherwise leave the row off-screen.
                    Origami.ScrollTo("proj_content", new Float2(0, 0));
                }
            }
        }

        // Promote deferred hover target to current, then always clear the next slot.
        // Hover callbacks will re-set it this frame if the mouse is still over a folder.
        // On the drop frame, we keep the last promoted value (don't null it out).
        if (DragDrop.IsDropFrame)
        {
            // Drop frame: _dragHoverFolder already has the right value from last promotion
        }
        else
        {
            _dragHoverFolder = _dragHoverFolderNext;
            _dragHoverFolderNext = null;
        }
        _contentBgHovered = false;
        BeginFavoriteReorderFrame();

        // Drag-dwell auto-open: if hovering the same folder for DragDwellOpenDelay, navigate into it
        if (DragDrop.IsDragging && _dragHoverFolder != null)
        {
            if (_dragHoverFolder == _dragDwellFolder)
            {
                _dragDwellTimer += (float)Runtime.Time.UnscaledDeltaTime;
                if (_dragDwellTimer >= DragDwellOpenDelay)
                {
                    _currentFolder = _dragDwellFolder;
                    if (_layout == ProjectLayout.OneColumn && !HasSearch) ExpandOneColumnFolder(_dragDwellFolder);
                    _dragDwellFolder = null;
                    _dragDwellTimer = 0f;
                }
            }
            else
            {
                _dragDwellFolder = _dragHoverFolder;
                _dragDwellTimer = 0f;
            }
        }
        else
        {
            _dragDwellFolder = null;
            _dragDwellTimer = 0f;
        }

        var assetDb = EditorAssetBackend.Instance;
        var entries = assetDb != null ? GetContentEntries(assetDb) : new List<ContentItem>();

        DrawProjectLayout(paper, font, entries, width, height);

        // Process drops at the end of the frame after every OnHover callback from the
        // tree and content panels has fired. Uses the captured drop target (_dragHoverFolder)
        // or falls back to the currently-open folder when the drop lands on empty space in
        // the content area.
        if (!FinishFavoriteReorderDrop(paper) && DragDrop.IsDropFrameFor(paper) && DragDrop.Payload != null)
        {
            string? target = _dragHoverFolder;
            if (target == null && _contentBgHovered) target = _currentFolder;
            if (target != null) DispatchProjectDrop(target, DragDrop.Payload);
        }
    }

    private void DrawProjectLayout(Paper paper, Scribe.FontFile font, List<ContentItem> entries, float width, float height)
    {
        ValidateSavedSearchProject();
        using (paper.Column("proj_root").Size(width, height).Clip().Enter())
        {
            DrawToolbar(paper, font, width);
            DrawNarrowSavedSearchRename(paper, width);
            float bodyHeight = Math.Max(0, height - EditorToolbar.Height);
            if (_layout == ProjectLayout.OneColumn)
            {
                DrawOneColumnLayout(paper, font, entries, width, bodyHeight);
                return;
            }
            // Below two-pane minimum, breadcrumbs and their ancestor menu provide navigation.
            // Keep the user's preferred tree width so enlarging restores the previous layout.
            float treeWidth = width < 280 ? 0 : Math.Min(_treeWidth, width - 124);
            float mainW = width - (treeWidth > 0 ? treeWidth + TreeSplitterW : 0);
            using (paper.Row("proj_body").Size(width, bodyHeight).Enter())
            {
                if (treeWidth > 0)
                {
                    DrawFolderTree(paper, font, treeWidth, bodyHeight);
                    paper.Box("proj_tree_split").Width(TreeSplitterW).Height(bodyHeight)
                        .BackgroundColor(EditorTheme.BorderSoft)
                        .Cursor(PaperCursor.ResizeHorizontal)
                        .OnDragging(e => _treeWidth = Math.Clamp(treeWidth + (float)e.Delta.X, 120f, Math.Min(400f, width - 124)));
                }

                using (paper.Column("proj_main").Width(mainW).Height(bodyHeight).Clip().Enter())
                {
                    DrawContentHeader(paper, font, mainW);
                    DrawContent(paper, font, entries, mainW, Math.Max(0, bodyHeight - ContentHeaderHeight - FooterHeight));
                    DrawFooter(paper, font, entries, mainW);
                }
                if (DragDrop.IsDragging && paper.IsParentHovered)
                {
                    string target = _dragHoverFolder ?? _currentFolder;
                    DragDrop.SetVisualMode(paper, DragDrop.Payload switch
                    {
                        AssetDragPayload => CanAcceptAssetDropInto(target) ? DragVisualMode.Move : DragVisualMode.Rejected,
                        GameObjectDragPayload => IsPackagesTreePath(target) ? DragVisualMode.Rejected : DragVisualMode.Copy,
                        _ => DragVisualMode.Rejected
                    });
                }
            }
        }
    }

    private void DispatchProjectDrop(string targetFolder, DragPayload payload)
    {
        switch (payload)
        {
            case AssetDragPayload ap when CanAcceptAssetDropInto(targetFolder):
                PerformAssetMove(ap, targetFolder);
                DragDrop.EndDrag();
                break;
            case GameObjectDragPayload gp when !IsPackagesTreePath(targetFolder):
                foreach (var go in gp.GameObjects)
                    if (go != null) CreatePrefabInFolder(go, targetFolder);
                DragDrop.EndDrag();
                break;
        }
    }

    // ================================================================
    //  Toolbar
    // ================================================================

    private void DrawToolbar(Paper paper, Scribe.FontFile font, float width)
    {
        // Unity7 keeps Create at the left and search/filter controls at the right.
        // Retain an emergency fallback for docks narrower than the pending230px policy.
        bool showPackageVisibility = width >= 230;
        float searchWidth = Math.Clamp(width - (_layout == ProjectLayout.TwoColumns ? 136 : 110) - (showPackageVisibility ? 78 : 0),
            _layout == ProjectLayout.TwoColumns ? 16 : 40, 300);
        using (paper.Column("proj_toolbar_col").Height(EditorToolbar.Height).Enter())
        {
            using (paper.Row("proj_toolbar")
                .Height(EditorToolbar.Height - 1)
                .ChildLeft(1).ChildRight(1).RowBetween(2)
                .Enter())
            {
                DrawCreateToolbarButton(paper);
                paper.Box("proj_tb_spacer");

                DrawToolbarSearch(paper, searchWidth);

                DrawTypeFilterToolbar(paper);

                DrawLabelFilterToolbar(paper);

                if (showPackageVisibility) DrawImportLogToolbar(paper);
                else HideImportLogToolbar();
                DrawSaveSearchButton(paper);

                if (showPackageVisibility) DrawPackageVisibilityButton(paper);
                else _packageVisibilityHandle = default;

                EditorToolbar.IconButton(paper, "proj_opts", EditorIcons.EllipsisVertical_I,
                    () => Origami.ContextMenu((float)paper.PointerPos.X, (float)paper.PointerPos.Y, BuildOptionsMenu)).Rounding(0).Show();
            }
            paper.Box("proj_tb_div").Height(1).BackgroundColor(EditorTheme.BorderSoft).IsNotInteractable();
        }
    }

    private void DrawContentHeader(Paper paper, Scribe.FontFile font, float width)
    {
        using (paper.Column("proj_content_header").Height(ContentHeaderHeight).Enter())
        {
            using (paper.Row("proj_path_row").Height(EditorToolbar.ButtonHeight).RowBetween(2).Enter())
            {
                DrawCrumbs(paper, font, width);
                EditorToolbar.IconButton(paper, "proj_path_menu", EditorIcons.ChevronDown_I,
                    () => Origami.ContextMenu((float)paper.PointerPos.X, (float)paper.PointerPos.Y, BuildBreadcrumbMenu))
                    .Rounding(0).Tooltip(CurrentSearchFolderLabel()).Show();
            }
            if (HasSearch) DrawSearchScopeToolbar(paper, width);
            paper.Box("proj_path_div").Height(1).BackgroundColor(EditorTheme.BorderSoft).IsNotInteractable();
        }
    }

    private void BuildBreadcrumbMenu(ContextBuilder menu)
    {
        menu.Item("Assets", () => NavigateTo(""), on: _currentFolder.Length == 0);
        menu.Item("Packages", () => NavigateTo("Packages"), on: _currentFolder == "Packages");
        var items = BuildBreadcrumbItems();
        if (items.Count <= 1) return;
        menu.Separator();
        for (int i = 1; i < items.Count; i++)
        {
            string path = (string)items[i].UserData!;
            menu.Item(path, () => NavigateTo(path), on: path == _currentFolder);
        }
    }

    // View / sort / filter menu, built with Origami's ContextMenu so it uses the theme's default fonts.
    private void BuildOptionsMenu(ContextBuilder b)
    {
        b.Item(Loc.Get("project.back"), NavBack, enabled: _navBack.Count > 0);
        b.Item(Loc.Get("project.forward"), NavForward, enabled: _navForward.Count > 0);
        b.Separator();
        b.Header(Loc.Get("project.menu_view"));
        b.Item(Loc.Get("project.one_column"), () => SetLayout(ProjectLayout.OneColumn), on: _layout == ProjectLayout.OneColumn);
        b.Item(Loc.Get("project.two_columns"), () => SetLayout(ProjectLayout.TwoColumns), on: _layout == ProjectLayout.TwoColumns);
        b.Separator();
        b.Toggle(Loc.Get("project.show_extensions"), () => _showExtensions = !_showExtensions, () => _showExtensions);
        if (ShowThumbnailSlider)
            b.Item(IsListView ? Loc.Get("project.grid_view") : Loc.Get("project.list_view"), () => _thumbnailSize = IsListView ? 64f : 24f);

        b.Header(Loc.Get("project.sort_by"));
        foreach (SortMode s in Enum.GetValues<SortMode>())
        {
            var sc = s;
            b.Item(s.ToString(), () => _sortBy = sc, on: _sortBy == s);
        }

        b.Header(Loc.Get("project.filter"));
        if (!_importLogHandle.IsValid)
        {
            b.Item(Loc.Get("project.import_errors"), () => ToggleImportLogFilter(AssetImportLogFlags.Error, false),
                on: (_importLogChecks & AssetImportLogFlags.Error) != 0);
            b.Item(Loc.Get("project.import_warnings"), () => ToggleImportLogFilter(AssetImportLogFlags.Warning, false),
                on: (_importLogChecks & AssetImportLogFlags.Warning) != 0);
        }
        b.Toggle(Loc.Get("project.show_hidden"), () => _showHidden = !_showHidden, () => _showHidden);
        b.Toggle(Loc.Get("project.hidden_packages"), () => SetSkipHiddenPackages(!_skipHiddenPackages), () => !_skipHiddenPackages);
        b.Toggle(Loc.Get("project.group_by_type"), () => _groupByType = !_groupByType, () => _groupByType);
    }

    private readonly List<BreadcrumbItem> _breadcrumbItems = new();
    private readonly List<BreadcrumbItem> _visibleBreadcrumbs = new();
    private string? _breadcrumbFolder;
    private long _breadcrumbPackageRevision;
    private (float Width, float Dpi, Scribe.FontFile? Font, float Size, float Padding, float Icon) _breadcrumbLayout;
    private (string? Path, float Width, float Dpi, Scribe.FontFile? Font) _footerLayout;
    private string _footerText = "";

    private void DrawCrumbs(Paper paper, Scribe.FontFile font, float width)
    {
        // Leave room for the ancestor dropdown, its gap and the left inset.
        var items = VisibleBreadcrumbs(paper, font, Math.Max(0, width - 28));
        using (paper.Row("proj_crumbs").Width(UnitValue.StretchOne).Height(EditorToolbar.ButtonHeight)
            .Clip().Margin(2, 0, UnitValue.StretchOne, UnitValue.StretchOne).Enter())
        {
            if (items.Count == 1 && _breadcrumbItems.Count > 1)
                paper.Box("proj_current_folder").Width(UnitValue.StretchOne).Height(EditorToolbar.ButtonHeight)
                    .Text(items[0].Label, font).FontSize(Origami.Current.Metrics.FontSize)
                    .TextColor(Origami.Current.Primary.C700).Alignment(TextAlignment.MiddleLeft)
                    .TextTruncate().Tooltip(_currentFolder).OnClick(_currentFolder, (folder, _) => NavigateTo(folder));
            else
                Origami.Breadcrumb(paper, "proj_crumbs_bc", items, it => NavigateTo((string)it.UserData!))
                    .Width(UnitValue.Auto).Height(EditorToolbar.ButtonHeight).Show();
        }
    }

    internal IReadOnlyList<BreadcrumbItem> VisibleBreadcrumbs(Paper paper, Scribe.FontFile font, float available)
    {
        var items = BuildBreadcrumbItems();
        var m = Origami.Current.Metrics;
        var key = (available, paper.DpiScale, font, m.FontSize, m.PaddingSmall, m.IconWidth);
        if (_breadcrumbLayout == key) return _visibleBreadcrumbs;
        _breadcrumbLayout = key;
        _visibleBreadcrumbs.Clear();
        // Keep the largest fitting suffix. Hidden ancestors remain in BuildBreadcrumbMenu.
        int first = items.Count;
        while (first > 0)
        {
            var item = items[first - 1];
            float size = MathF.Ceiling(paper.MeasureText(item.Label, m.FontSize, font).X)
                + 2 * m.PaddingSmall + (item.IconDraw == null ? 0 : m.IconWidth)
                + (first == items.Count ? 0 : 14);
            if (first < items.Count && available < size) break;
            available -= size;
            first--;
        }
        for (int i = first; i < items.Count; i++) _visibleBreadcrumbs.Add(items[i]);
        return _visibleBreadcrumbs;
    }

    private List<BreadcrumbItem> BuildBreadcrumbItems()
    {
        if (IsPackagesTreePath(_currentFolder)) RefreshPackageVisibility();
        var items = _breadcrumbItems;
        if (_breadcrumbFolder == _currentFolder && _breadcrumbPackageRevision == _packageVisibilityRevision) return items;
        _breadcrumbFolder = _currentFolder;
        _breadcrumbPackageRevision = _packageVisibilityRevision;
        _breadcrumbLayout = default;
        items.Clear();
        bool inPackages = IsPackagesTreePath(_currentFolder);
        if (inPackages)
        {
            items.Add(new BreadcrumbItem("Packages", EditorIcons.BoxOpen_I, (object)"Packages"));
            if (!_currentFolder.Equals("Packages", StringComparison.OrdinalIgnoreCase))
            {
                string rest = _currentFolder["Packages/".Length..];
                string acc = "Packages";
                bool first = true;
                foreach (var seg in rest.Split('/'))
                {
                    acc = acc + "/" + seg;
                    string label = first ? PackageDisplayName(seg) : seg;
                    first = false;
                    items.Add(new BreadcrumbItem(label, "", acc));
                }
            }
        }
        else
        {
            items.Add(new BreadcrumbItem("Assets", EditorIcons.Folder_I, (object)""));
            if (!string.IsNullOrEmpty(_currentFolder))
            {
                string acc = "";
                foreach (var seg in _currentFolder.Split('/'))
                {
                    acc = acc.Length > 0 ? acc + "/" + seg : seg;
                    items.Add(new BreadcrumbItem(seg, "", acc));
                }
            }
        }

        return items;
    }

    // ================================================================
    //  Footer (selection path + thumbnail size slider)
    // ================================================================

    internal string FooterText(Paper paper, Scribe.FontFile font, string path, float available)
    {
        var key = (path, available, paper.DpiScale, font);
        if (_footerLayout == key) return _footerText;
        _footerLayout = key;
        _footerText = path;
        if (paper.MeasureText(path, 11f, font).X > available)
        {
            string file = Path.GetFileName(path);
            _footerText = path == file || paper.MeasureText("…/" + file, 11f, font).X > available
                ? file : "…/" + file;
        }
        return _footerText;
    }

    private void DrawFooter(Paper paper, Scribe.FontFile font, List<ContentItem> entries, float width)
    {
        var asset = GetFooterAsset();
        bool showSlider = ShowThumbnailSlider;

        using (paper.Row("proj_footer").Height(FooterHeight)
            .Padding(2, showSlider ? 16 : 2, 0, 0)
            .BackgroundColor(Color.FromArgb(36, 0, 0, 0))
            .Enter())
        {
            paper.Box("proj_foot_div").PositionType(PositionType.SelfDirected).Position(0, 0).Size(width, 1)
                .BackgroundColor(EditorTheme.BorderSoft).IsNotInteractable();

            using (paper.Row("proj_foot_status").Width(UnitValue.StretchOne).Height(FooterHeight).RowBetween(2).Clip().Tooltip(asset.Path).Enter())
            {
                if (asset.Path.Length > 0)
                {
                    if (asset.Style.Icon != null)
                        paper.Box("proj_foot_icon").Width(16).Height(FooterHeight).IsNotInteractable()
                            .Icon(paper, asset.Style.Icon, asset.Style.IconColor, size: 16f);
                    paper.Box("proj_foot_path").Width(UnitValue.StretchOne).Height(FooterHeight).IsNotInteractable()
                        .Text(FooterText(paper, font, asset.Path, width - (showSlider ? 73 : 4)
                            - (asset.Style.Icon != null ? 18 : 0)), font)
                        .TextColor(EditorTheme.Ink300).FontSize(11f).Alignment(TextAlignment.MiddleLeft).TextTruncate();
                }
            }
            // Unity7 BottomBar reserves a55px slider with16px right inset, without endpoint glyphs.
            if (showSlider)
            using (paper.Row("proj_foot_sld_wrap").Width(55).Height(FooterHeight).Enter())
            using (paper.Column("proj_foot_sld_position").PositionType(PositionType.SelfDirected)
                .Position(0, 1.5f).Width(55).Height(FooterHeight).Enter())
                Origami.Slider(paper, "proj_thumb_slider", _thumbnailSize, v => _thumbnailSize = v, MinThumbSize, MaxThumbSize)
                    .ShowValue(false).Width(55f).Height(FooterHeight).Skin(ProjectThumbnailSliderSkin.Instance).Show();
        }
    }

    // ================================================================
    //  Drag & Drop helpers
    // ================================================================

    /// <summary>
    /// Build an <see cref="AssetDragPayload"/> for starting a drag from <paramref name="item"/>.
    /// If the item is part of the current selection, the payload includes every selected
    /// item so a multi-select drag moves the whole set. Returns null for undraggable items
    /// (sub-assets they live inside a parent asset and can't be moved independently).
    /// </summary>
    private static AssetDragPayload? BuildAssetDragPayload(ContentItem item)
    {
        if (item.IsSubAsset) return null;

        // Primary lookup the item the user actually grabbed.
        Type? primaryType = null;
        if (!item.IsFolder && item.Guid != Guid.Empty)
            primaryType = EditorAssetBackend.Instance?.GetEntry(item.RelativePath)?.MainAssetType;

        // Expand to the full selection ONLY if the grabbed item is inside it. That matches
        // how Explorer / Finder behave: clicking-and-dragging an unselected item drags just
        // that item, not the prior selection.
        var bundle = new List<ContentItem>();
        if (Selection.IsSelected(item))
        {
            foreach (var s in Selection.GetSelected<ContentItem>())
                if (!s.IsSubAsset) bundle.Add(s);
            // Ensure the grabbed item is first (payload.AssetGuid/Name reflect primary).
            bundle.Remove(item);
            bundle.Insert(0, item);
        }
        else
        {
            bundle.Add(item);
        }

        var guids = bundle.Select(b => b.Guid).ToArray();
        var paths = bundle.Select(b => b.RelativePath).ToArray();
        return new AssetDragPayload(item.Guid, item.Name, primaryType, guids, paths);
    }

    /// <summary>
    /// Move every asset/folder in <paramref name="payload"/> into <paramref name="destRelFolder"/>
    /// (assets-relative; empty = root). Skips no-ops and self-containment cycles, resolves
    /// name collisions with " (N)" suffixes, and refreshes thumbnails after the move.
    /// </summary>
    private void PerformAssetMove(AssetDragPayload payload, string destRelFolder)
    {
        var db = EditorAssetBackend.Instance;
        if (db == null || Project.Current == null) return;

        destRelFolder = (destRelFolder ?? "").Replace('\\', '/').TrimEnd('/');
        if (IsPackagesTreePath(destRelFolder)) return;
        string destAbs = string.IsNullOrEmpty(destRelFolder)
            ? Project.Current.AssetsPath
            : Path.Combine(Project.Current.AssetsPath, destRelFolder);
        if (!Directory.Exists(destAbs)) return;

        int moved = 0;
        foreach (var rawSrc in payload.AssetPaths)
        {
            if (string.IsNullOrEmpty(rawSrc)) continue;
            string src = rawSrc.Replace('\\', '/').TrimEnd('/');
            if (IsPackagePath(src)) continue;
            string srcName = Path.GetFileName(src);
            string srcDir = Path.GetDirectoryName(src)?.Replace('\\', '/') ?? "";

            // Already in target folder nothing to do.
            if (srcDir.Equals(destRelFolder, StringComparison.OrdinalIgnoreCase)) continue;

            string srcAbs = Path.Combine(Project.Current.AssetsPath, src);
            bool isFolder = Directory.Exists(srcAbs) && !File.Exists(srcAbs);

            if (isFolder)
            {
                // Can't drop a folder on itself or into one of its descendants that would
                // delete the folder mid-move.
                string srcWithSlash = src + "/";
                if (destRelFolder.Equals(src, StringComparison.OrdinalIgnoreCase)
                    || destRelFolder.StartsWith(srcWithSlash, StringComparison.OrdinalIgnoreCase))
                {
                    Runtime.Debug.LogWarning($"Skipped: can't move folder '{src}' into itself.");
                    continue;
                }

                string unique = AssetCreateMenu.FindUniqueName(destAbs, srcName, "");
                string newRel = string.IsNullOrEmpty(destRelFolder) ? unique : destRelFolder + "/" + unique;
                if (AssetUndo.MoveFolder(src, newRel)) moved++;
            }
            else if (File.Exists(srcAbs))
            {
                string ext = Path.GetExtension(srcName);
                string baseName = Path.GetFileNameWithoutExtension(srcName);
                string unique = AssetCreateMenu.FindUniqueName(destAbs, baseName, ext);
                string newRel = string.IsNullOrEmpty(destRelFolder) ? unique : destRelFolder + "/" + unique;
                if (AssetUndo.MoveAsset(src, newRel)) moved++;
            }
        }

        if (moved > 0)
        {
            // Thumbnails are keyed by GUID, not path, so a move/rename doesn't invalidate them.
            Runtime.Debug.Log($"Moved {moved} item(s) to '{(string.IsNullOrEmpty(destRelFolder) ? "Assets" : destRelFolder)}'.");
        }
    }

    /// <summary>
    /// Create a prefab for <paramref name="go"/> inside <paramref name="destRelFolder"/>
    /// (assets-relative; empty = root). Uniquifies the filename against what's already there.
    /// </summary>
    private static void CreatePrefabInFolder(GameObject go, string destRelFolder)
    {
        if (Project.Current == null) return;
        if (IsPackagesTreePath(destRelFolder)) return;
        string absFolder = string.IsNullOrEmpty(destRelFolder)
            ? Project.Current.AssetsPath
            : Path.Combine(Project.Current.AssetsPath, destRelFolder);
        if (!Directory.Exists(absFolder)) return;

        string uniqueName = AssetCreateMenu.FindUniqueName(absFolder, go.Name, ".prefab");
        string relPath = string.IsNullOrEmpty(destRelFolder) ? uniqueName : destRelFolder + "/" + uniqueName;

        if (go.IsPrefabInstance)
        {
            var capturedGo = go;
            var capturedRelPath = relPath;
            var capturedAbsFolder = absFolder;
            var capturedDestRel = destRelFolder;
            Origami.Modal("Create Prefab")
                .Width(390)
                .Message($"'{go.Name}' is already a Prefab instance. Would you like to create a new Original Prefab or a Prefab Variant inheriting from its base?")
                .PrimaryButton("Prefab Variant", () =>
                {
                    string variantUnique = AssetCreateMenu.FindUniqueName(capturedAbsFolder, capturedGo.Name + " Variant", ".prefab");
                    string variantRel = string.IsNullOrEmpty(capturedDestRel) ? variantUnique : capturedDestRel + "/" + variantUnique;
                    Guid created = Prefabs.PrefabUtility.CreatePrefabVariant(capturedGo, variantRel);
                    if (created != Guid.Empty)
                        Selection.Ping(created);
                })
                .Button("Original Prefab", () =>
                {
                    Prefabs.PrefabUtility.CreatePrefab(capturedGo, capturedRelPath);
                })
                .Button("Cancel", () => { })
                .Show();
            return;
        }

        Prefabs.PrefabUtility.CreatePrefab(go, relPath);
    }

    private static bool CanCreatePrefabVariantFrom(ContentItem item, EditorAssetBackend? db)
    {
        if (item.IsFolder || item.IsSubAsset || item.Guid == Guid.Empty || db == null)
            return false;
        AssetEntry? entry = db.GetEntry(item.Guid);
        if (entry == null || entry.IsFolder) return false;
        return entry.ImporterType == nameof(Importers.PrefabImporter)
            || entry.ImporterType == nameof(Importers.EditorModelImporter)
            || entry.MainAssetType == typeof(Runtime.Resources.PrefabAsset);
    }

    private void CreatePrefabVariantFromItem(ContentItem item)
    {
        if (Project.Current == null || item.Guid == Guid.Empty) return;

        string targetRelFolder = IsPackagesTreePath(item.RelativePath)
            ? ""
            : (Path.GetDirectoryName(item.RelativePath)?.Replace('\\', '/') ?? "");
        string absFolder = string.IsNullOrEmpty(targetRelFolder)
            ? Project.Current.AssetsPath
            : Path.Combine(Project.Current.AssetsPath, targetRelFolder);
        Directory.CreateDirectory(absFolder);

        string baseName = Path.GetFileNameWithoutExtension(item.Name);
        string uniqueName = AssetCreateMenu.FindUniqueName(absFolder, baseName + " Variant", ".prefab");
        string relPath = string.IsNullOrEmpty(targetRelFolder) ? uniqueName : targetRelFolder + "/" + uniqueName;

        Guid variantGuid = Prefabs.PrefabUtility.CreatePrefabVariant(item.Guid, relPath);
        if (variantGuid != Guid.Empty)
        {
            InvalidateContentCache();
            Selection.Ping(variantGuid);
        }
    }

    /// <summary>
    /// True when an <see cref="AssetDragPayload"/> could meaningfully land in
    /// <paramref name="destRelFolder"/> used to gate the hover highlight so folders that
    /// would no-op (already the parent) or cycle (self/descendant) don't light up.
    /// </summary>
    private static bool CanAcceptAssetDropInto(string destRelFolder)
    {
        // Use HasPayloadType (not IsDraggingType) so this works on the drop frame
        // when IsDragging is already false but the payload is still available.
        if (!DragDrop.HasPayloadType<AssetDragPayload>()) return false;
        if (IsPackagesTreePath(destRelFolder)) return false;
        var payload = (AssetDragPayload)DragDrop.Payload!;

        foreach (var rawSrc in payload.AssetPaths)
        {
            if (string.IsNullOrEmpty(rawSrc)) continue;
            string src = rawSrc.Replace('\\', '/').TrimEnd('/');
            if (IsPackagePath(src)) return false;
            string srcDir = Path.GetDirectoryName(src)?.Replace('\\', '/') ?? "";

            if (srcDir.Equals(destRelFolder, StringComparison.OrdinalIgnoreCase)) continue;

            // Self / descendant cycle check (folders only).
            string srcWithSlash = src + "/";
            if (destRelFolder.Equals(src, StringComparison.OrdinalIgnoreCase)
                || destRelFolder.StartsWith(srcWithSlash, StringComparison.OrdinalIgnoreCase))
                continue;

            return true;
        }
        return false;
    }

    // ================================================================
    //  Body: Folder Tree + Content
    // ================================================================

    // ================================================================
    //  Folder Tree (left)
    // ================================================================

    private void DrawFolderTree(Paper paper, Scribe.FontFile font, float width, float height)
    {
        using (paper.Box("proj_tree_bg")
            .Size(width, height)
            .BackgroundColor(Color.FromArgb(26, 0, 0, 0))
            .OnClick(0, (_, _) => Selection.Clear())
            .Enter())
        {
            // Right-edge divider (a2 tree border-right).
            paper.Box("proj_tree_div").PositionType(PositionType.SelfDirected).Position(width - 1, 0)
                .Size(1, height).BackgroundColor(EditorTheme.BorderSoft).IsNotInteractable();

            // Right-click background show create/explorer menu
            BuildBackgroundContextMenu(paper, "proj_tree_bg_ctx");

            RebuildFolderTreeIfNeeded();
            if (_pendingSavedSearch != null) Origami.ScrollTo("proj_tree_scroll", new Float2(0, 0));
            var nodes = _folderTreeNodes;
            var folderItems = _folderTreeItems;

            using var treeBody = paper.Column("proj_tree_paint_body").Size(width, height).Enter();
            bool treeFocused = EditorSelectionPresentation.IsFocused(paper);
            AttachPaintRegion(paper, ref _treePaintRegion);
            Origami.Tree(paper, "proj_tree", width, height)
                .Nodes(nodes)
                .RowHeight(ProjectTreeStyle.RowHeight).BaseIndent(ProjectTreeStyle.BaseIndent)
                .IndentSize(ProjectTreeStyle.Indent).ArrowWidth(ProjectTreeStyle.ArrowWidth)
                .TopPadding(0).Padding(4).LeadingSpaceBefore("", ProjectTreeStyle.SectionGap)
                .ThemeFoldoutIcons()
                .MultiSelect()
                .SelectionFocused(treeFocused)
                .IsSelected(IsFolderNodeSelected)
                .OnSelectModified((e, ctrl, shift) => SelectFolderNode(e.Node, e.Index, ctrl, shift))
                .OnDoubleClick(e => { /* tree handles expand toggle internally */ })
                .OnDragStart(StartFavoriteReorder)
                .OnRightClick(e =>
                {
                    // Shortcut menus only remove the shortcut, including unavailable ones.
                    if (e.Node.UserData is FavoriteNode or Projects.ProjectSavedSearches.Search) return;
                    if (!TryResolveFolderNode(e.Node, out _) || folderItems[e.Index] is not ContentItem item) return;
                    SelectContextTarget(item);
                })
                .OnHover((n, normY) =>
                {
                    HoverFavoriteReorder(paper, n, normY);
                    if ((DragDrop.IsDragging || DragDrop.IsDropFrame)
                        && DragDrop.Payload is not FavoriteReorderPayload
                        && TryResolveFolderNode(n, out string path))
                        _dragHoverFolderNext = path;
                })
                .CustomRowContent((p, node, isSel, isExp) =>
                {
                    bool available = TryResolveFolderNode(node, out string relativePath);
                    bool savedSearch = node.UserData is Projects.ProjectSavedSearches.Search;
                    bool header = node.UserData == null;
                    IOrigamiIcon icon = FolderTreeIcon(node, isExp) ?? (header ? EditorIcons.Star_I
                        : IsPackagesTreePath(relativePath) ? (IsPackageRoot(relativePath) ? EditorIcons.Box_I : EditorIcons.BoxOpen_I)
                        : EditorIcons.Folder_I);
                    Color iconTint = FolderTreeIconTint(node, available);
                    p.Box(UiId.Cat("proj_fi_", node.Id.GetHashCode()))
                        .Width(16).Height(ProjectTreeStyle.RowHeight).Margin(ProjectTreeStyle.ContentInset, 0, 0, 0)
                        .Icon(p, icon, iconTint, size: 16f);

                    // Name (inline rename or label)
                    if (node.UserData is Projects.ProjectSavedSearches.Search search && _savedSearchRenameId != null
                        && _savedSearchRenameId.EndsWith(search.Id.ToString("N"), StringComparison.Ordinal)
                        && RenameOverlay.IsRenaming(_savedSearchRenameId))
                    {
                        using (p.Box(UiId.Cat("proj_saved_name_", node.Id.GetHashCode()))
                            .Width(UnitValue.StretchOne).Height(ProjectTreeStyle.RowHeight)
                            .Margin(ProjectTreeStyle.NameInset, 0, 0, 0).Enter())
                            RenameOverlay.Draw(p, UiId.Cat("proj_ft_rename_", node.Id.GetHashCode()));
                    }
                    else if (node.UserData is string && RenameOverlay.IsRenaming(UiId.Cat("proj_folder_", relativePath)))
                    {
                        RenameOverlay.Draw(p, UiId.Cat("proj_ft_rename_", node.Id.GetHashCode()));
                    }
                    else
                    {
                        var label = p.Box(UiId.Cat("proj_fl_", node.Id.GetHashCode()))
                            .Height(ProjectTreeStyle.RowHeight)
                            .Margin(ProjectTreeStyle.NameInset, 0, 0, 0)
                            .Text(node.Label, node.Depth == 0 ? EditorTheme.FontBold ?? font : font)
                            .TextColor(isSel ? Origami.Current.SelectionText(treeFocused) : node.LabelColor ?? EditorTheme.Ink500)
                            .FontSize(EditorTheme.FontSize)
                            .Alignment(TextAlignment.MiddleLeft);
                        if (_packageTooltips.TryGetValue(relativePath, out string? tip))
                            label.Tooltip(tip);
                    }

                    // Right-click context menu on folder tree
                    if (node.UserData is FavoriteNode favorite)
                        FavoriteContextMenu(p, UiId.Cat("proj_ft_ctx_", node.Id.GetHashCode()), favorite);
                    else if (node.UserData is Projects.ProjectSavedSearches.Search saved)
                        SavedSearchContextMenu(p, UiId.Cat("proj_ft_ctx_", node.Id.GetHashCode()), saved);
                    else if (node.UserData is string)
                        BuildFolderTreeContextMenu(p, UiId.Cat("proj_ft_ctx_", node.Id.GetHashCode()), relativePath);

                    // Drop-target highlight
                    if (available && _dragHoverFolder == relativePath
                        && (DragDrop.IsDraggingType<GameObjectDragPayload>()
                            || (DragDrop.IsDraggingType<AssetDragPayload>() && CanAcceptAssetDropInto(relativePath))))
                    {
                        p.Box(UiId.Cat("proj_fn_drop_", node.Id.GetHashCode()))
                            .PositionType(PositionType.SelfDirected)
                            .Position(0, 0).Size(UnitValue.Stretch(), UnitValue.Stretch())
                            .Rounded(3).IsNotInteractable()
                            .BackgroundColor(Color.FromArgb(40, EditorTheme.Purple400))
                            .BorderColor(EditorTheme.Purple400).BorderWidth(1);
                    }
                })
                .Show();
            _favoriteReorderTreeDrawnThisFrame = true;
        }
    }

    private void BuildFolderNodes(List<OrigamiUI.TreeNode> nodes, string relativePath, string displayName, int depth)
    {
        // Read the folder structure from the asset database's cached index instead of walking the
        // filesystem every frame.
        var db = EditorAssetBackend.Instance;
        if (Project.Current == null || db?.IsForProject(Project.Current) != true) db = null;
        var subDirs = db != null
            ? db.GetSubFolders(relativePath)
                .Where(f => !f.Name.StartsWith('.') && IsProjectPackagePathVisible(f.RelativePath))
                .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
                .ToList()
            : new List<EditorAssetBackend.FolderRecord>();

        var (glyph, iconColor) = FolderNodeIcon(relativePath);
        nodes.Add(new OrigamiUI.TreeNode
        {
            Id = relativePath,
            Label = displayName,
            Icon = glyph,
            IconColor = iconColor,
            HasChildren = subDirs.Count > 0,
            DefaultExpanded = depth < 2,
            Depth = depth,
            UserData = relativePath
        });

        foreach (var subDir in subDirs)
            BuildFolderNodes(nodes, subDir.RelativePath, subDir.Name, depth + 1);
    }

    // ================================================================
    //  Content Area (right)
    // ================================================================

    private void DrawContent(Paper paper, Scribe.FontFile font, List<ContentItem> entries, float width, float height)
    {
        bool isList = IsListView;
        var contentStyle = Origami.Current.ProjectContent;
        _gridCardsBuilt = 0;
        if (isList) _gridRowsBuilt = 0;

        // Transparent background so the dock panel's glass (over the nebula) shows through.
        using (paper.Box("proj_content_bg")
            .Size(width, height)
            .BackgroundColor(contentStyle?.Background ?? Color.Transparent)
            .TabIndex(0)
            .OnClick(0, (_, _) => Selection.Clear())
            .Enter())
        {
            var navigationEntries = isList ? BuildListNavigationEntries(entries) : entries;
            bool searchHandoff = AcceptSearchResultFocus(paper, navigationEntries);
            // Remember that the mouse is over the content background the central drop
            // dispatcher uses this as a fallback ("drop on empty content area" means drop
            // into the currently-open folder).
            if (DragDrop.IsDragging || DragDrop.IsDropFrame)
                _contentBgHovered = paper.IsParentHovered;

            // Right-click background show create/explorer menu
            BuildBackgroundContextMenu(paper, "proj_content_bg_ctx");

            // Project keyboard shortcuts
            if (!searchHandoff && !paper.WantsCaptureKeyboard
                && (paper.IsParentHovered || paper.IsParentFocusWithin) && !ShortcutManager.IsRebinding)
            {
                if (ShortcutManager.IsPressed("Project/Delete"))
                    DeleteSelectedItems();
                else if (ShortcutManager.IsPressed("Project/Rename"))
                {
                    var first = Selection.GetSelected<ContentItem>().FirstOrDefault();
                    if (first != null) StartRename(first);
                }
                else if (ShortcutManager.IsPressed("Project/Duplicate"))
                    DuplicateSelectedItems();
                else if (ShortcutManager.IsPressed("Project/Cut"))
                    CopySelectedItems(cut: true);
                else if (ShortcutManager.IsPressed("Project/Copy"))
                    CopySelectedItems(cut: false);
                else if (ShortcutManager.IsPressed("Project/Paste"))
                    PasteClipboard(_currentFolder);
                else if (ShortcutManager.IsPressed("Project/SelectAll"))
                {
                    Selection.Clear();
                    foreach (var it in entries) Selection.AddToSelection(it);
                }
                else
                {
                    HandleArrowNavigation(paper, navigationEntries, width, isList);
                    if (paper.InputString.Count > 0)
                    {
                        var characterEntries = isList ? navigationEntries : BuildGridCharacterEntries(entries);
                        HandleCharacterOffsetSelection(paper, characterEntries, entries, width, isList);
                    }
                }
            }

            // While any drag is active, show a banner at the top of the content area
            // summarizing what the user will get by dropping on the background. This is a
            // visual hint only the actual Accept runs AFTER the items are drawn so per-item
            // drop targets (folders in the grid) can win before the background fallback.
            if (DragDrop.IsDraggingType<GameObjectDragPayload>() && paper.IsParentHovered)
            {
                DropBanner(paper, "proj_prefab_drop",
                    Loc.Get("project.drop_create_prefab", new { folder = string.IsNullOrEmpty(_currentFolder) ? "Assets" : _currentFolder }));
            }
            else if (DragDrop.IsDraggingType<AssetDragPayload>() && paper.IsParentHovered
                && CanAcceptAssetDropInto(_currentFolder))
            {
                DropBanner(paper, "proj_asset_drop_hint",
                    Loc.Get("project.drop_move", new { folder = string.IsNullOrEmpty(_currentFolder) ? "Assets" : _currentFolder }));
            }

            // The list table / thumbnail grid is the panel's second paint region. Everything above
            // (banner, shortcuts, background context menu) stays on the host so the region's visual
            // state only tracks the rows themselves.
            using (paper.Column("proj_content_paint_body").Size(width, height).Enter())
            {
                _contentSelectionFocused = EditorSelectionPresentation.IsFocused(paper);
                AttachPaintRegion(paper, ref _contentPaintRegion);
                if (isList)
                {
                    // List mode uses the tree widget which has its own scroll
                    DrawListView(paper, font, entries, width, height);
                }
                else
                {
                    // Grid mode uses a plain scroll view. Large folders band their rows against the
                    // live viewport (incremental mode only); the callback receives the offset.
                    bool virtualizeGrid = Program.ProjectPaintIncremental && entries.Count >= GridVirtualizeThreshold;
                    var scroll = Origami.ScrollView(paper, "proj_content", width, height);
                    if (virtualizeGrid) scroll.SmoothScroll(false);
                    scroll.Body(vp =>
                    {
                        using (paper.Column("proj_content_inner")
                            .Margin(9, 9, 9, 9)
                            .Height(UnitValue.Auto)
                            .Enter())
                        {
                            if (entries.Count == 0)
                            {
                                paper.Box("proj_empty")
                                    .Height(60)
                                    .Text(Loc.Get("project.folder_empty"), font)
                                    .TextColor(contentStyle?.EmptyText ?? EditorTheme.Ink300)
                                    .FontSize(EditorTheme.FontSizeSmall)
                                    .Alignment(TextAlignment.MiddleCenter);
                            }
                            else if (virtualizeGrid)
                            {
                                DrawGridViewBanded(paper, font, entries, width, vp);
                            }
                            else
                            {
                                DrawGridView(paper, font, entries, width);
                            }
                        }
                    });
                }
            }
        }
    }

    // ================================================================
    //  List View
    // ================================================================

    private static float TableRowH => EditorTheme.RowHeight;

    private void DrawListView(Paper paper, Scribe.FontFile font, List<ContentItem> entries, float width, float height)
    {
        var mono = EditorTheme.FontMono ?? font;
        var semi = EditorTheme.FontSemiBold ?? font;
        // Flat visible list (top-level rows + the sub-asset rows of any expanded parent). The
        // buffers are reused: this runs per presented frame and the LINQ variant
        // (new List + Select(...).ToList()) was a standing churn source on every draw.
        _visibleRows.Clear();
        foreach (var e in entries)
        {
            _visibleRows.Add((e, false));
            if (e.Subs.Count > 0 && _expandedAssets.Contains(e.Guid))
                foreach (var s in e.Subs) _visibleRows.Add((s, true));
        }
        List<(ContentItem item, bool isSub)> visible = _visibleRows;
        _flatSelectionObjects.Clear();
        foreach (var row in visible) _flatSelectionObjects.Add(row.item);
        List<object> flatObjects = _flatSelectionObjects;

        int activeCol = _sortBy switch { SortMode.Name => 0, SortMode.Type => 1, SortMode.Size => 2, _ => -1 };

        Origami.Table(paper, "proj_table", -1, _ => { })
            .Bordered(false)
            .Scroll(width, height)
            // Incremental mode builds only the rows intersecting the viewport (fixed row stride);
            // the legacy path keeps every row live so its layout/scroll behaviour is unchanged.
            .Virtualize(Program.ProjectPaintIncremental)
            .RowHeight(TableRowH)
            .Column("Name", 2f, sortable: true)
            .Column("Type", 1f, sortable: true)
            .Column("Size", 0.7f, sortable: true, align: TextAlignment.MiddleRight)
            .Sort(activeCol, _sortBy != SortMode.Size, col =>
                _sortBy = col switch { 0 => SortMode.Name, 1 => SortMode.Type, 2 => SortMode.Size, _ => _sortBy })
            .MultiSelect()
            .IsSelected(i => Selection.IsSelected(visible[i].item))
            .SelectionFocused(_contentSelectionFocused)
            .OnSelectModified((i, ctrl, shift) => Selection.HandleListClick(visible[i].item, flatObjects, i, ctrl, shift))
            .OnRowActivate(i => OpenAsset(visible[i].item))
            .OnRowContext(i =>
            {
                var it = visible[i].item;
                SelectContextTarget(it);
                Origami.ContextMenu((float)paper.PointerPos.X, (float)paper.PointerPos.Y, ItemContextMenu(it));
            })
            .OnRowDragStart(i =>
            {
                var it = visible[i].item;
                if (it.IsSubAsset && it.Guid != Guid.Empty)
                {
                    var db = EditorAssetBackend.Instance;
                    Type? subType = db?.GetSubAssets(it.ParentGuid).FirstOrDefault(s => s.Guid == it.Guid)?.Type;
                    DragDrop.StartDrag(new AssetDragPayload(it.Guid, it.Name, subType));
                }
                else
                {
                    var payload = BuildAssetDragPayload(it);
                    if (payload != null) DragDrop.StartDrag(payload);
                }
            })
            .OnRowHover((i, _) =>
            {
                var it = visible[i].item;
                if (it.IsFolder && (DragDrop.IsDragging || DragDrop.IsDropFrame)) _dragHoverFolderNext = it.RelativePath;
            })
            .IsPinged(i => { var g = visible[i].item.Guid; return g != Guid.Empty && g == Selection.PingedGuid; })
            .PingAlpha(() => Selection.GetPingAlpha())
            .RowCount(visible.Count)
            .CellContent((rowIdx, col) => DrawTableCell(paper, font, mono, semi, visible[rowIdx].item, visible[rowIdx].isSub, col))
            .Show();
    }

    // Per-frame reused view buffers for DrawListView (see note there).
    private readonly List<(ContentItem item, bool isSub)> _visibleRows = new();
    private readonly List<object> _flatSelectionObjects = new();

    // Host-drawn content for one table cell (the table owns the column width, selection bg, scrolling).
    private void DrawTableCell(Paper paper, Scribe.FontFile font, Scribe.FontFile mono, Scribe.FontFile semi,
        ContentItem item, bool isSub, int col)
    {
        string id = item.Guid != Guid.Empty ? item.Guid.ToString() : item.RelativePath;
        bool isSelected = Selection.IsSelected(item);
        bool hasSubs = item.Subs.Count > 0;
        bool expanded = hasSubs && _expandedAssets.Contains(item.Guid);
        var style = item.IsFolder
            ? FolderStyle(item.RelativePath)
            : AssetTypeStyles.For(Path.GetExtension(item.Name), item.TypeLabel);

        if (col == 0)
        {
            if (isSub)
                paper.Box(UiId.Underscore("proj_tcind", id)).Width(20).Height(TableRowH).IsNotInteractable();
            else if (hasSubs)
                paper.Box(UiId.Underscore("proj_tccar", id)).Width(15).Height(TableRowH)
                    .StopEventPropagation()
                    .OnClick(item.Guid, (g, _) => ToggleSubAssetExpansion(g))
                    .Icon(paper, ProjectSubAssetDisclosureIcons.Get(expanded, paper.DpiScale), Color.White, size: 16f);
            else
                paper.Box(UiId.Underscore("proj_tcsp", id)).Width(15).Height(TableRowH).IsNotInteractable();

            var ic = paper.Box(UiId.Underscore("proj_tcico", id)).Width(18).Height(TableRowH).Margin(2, 0, 0, 0);
            if (style.Badge != null)
                ic.Text(style.Badge, mono).TextColor(style.Color).FontSize(10f).Alignment(TextAlignment.MiddleCenter);
            else
                ic.Icon(paper, style.Icon, style.IconColor, size: 15f);

            if (RenameOverlay.IsRenaming(UiId.Underscore("proj_asset", item.RelativePath)))
            {
                RenameOverlay.Draw(paper, UiId.Underscore("proj_tcrn", id));
            }
            else
            {
                // Name hugs its text so the sub-count tag sits right beside it; a trailing spacer fills the rest.
                paper.Box(UiId.Underscore("proj_tclbl", id)).Width(UnitValue.Auto).Height(TableRowH).Margin(6, 0, 0, 0).Clip()
                    .Text(DisplayName(item), font)
                    .TextColor(isSelected ? Origami.Current.SelectionText(_contentSelectionFocused)
                        : isSub ? EditorTheme.Ink400 : EditorTheme.Ink500)
                    .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleLeft);

                if (hasSubs)
                    paper.Box(UiId.Underscore("proj_tctag", id)).Width(UnitValue.Auto).Height(17).Rounded(5).Padding(6, 6, 0, 0).Margin(7, 0, UnitValue.StretchOne, UnitValue.StretchOne)
                        .BackgroundColor(EditorTheme.Selected).BorderColor(Color.FromArgb(77, EditorTheme.Purple400)).BorderWidth(1)
                        .Text(item.Subs.Count.ToString(), semi).TextColor(EditorTheme.AccentText)
                        .FontSize(11f).Alignment(TextAlignment.MiddleCenter);
                else if (isSub)
                    paper.Box(UiId.Underscore("proj_tctag", id)).Width(UnitValue.Auto).Height(17).Rounded(5).Padding(6, 6, 0, 0).Margin(7, 0, UnitValue.StretchOne, UnitValue.StretchOne)
                        .BackgroundColor(EditorTheme.Selected).BorderColor(Color.FromArgb(77, EditorTheme.Purple400)).BorderWidth(1)
                        .Text("sub", semi).TextColor(EditorTheme.AccentText)
                        .FontSize(10f).Alignment(TextAlignment.MiddleCenter);

                paper.Box(UiId.Underscore("proj_tcnsp", id)).Height(TableRowH).IsNotInteractable();
            }
        }
        else if (col == 1)
        {
            paper.Box(UiId.Underscore("proj_tctype", id)).Height(TableRowH).IsNotInteractable()
                .Text(item.IsFolder
                    ? (IsPackageRoot(item.RelativePath) ? item.TypeLabel : Loc.Get("inspector.folder"))
                    : item.TypeLabel, font).TextColor(EditorTheme.Ink300)
                .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleLeft);
        }
        else
        {
            paper.Box(UiId.Underscore("proj_tcsize", id)).Height(TableRowH).IsNotInteractable()
                .Text(item.IsFolder || isSub ? "-" : FormatSize(item.Size), mono)
                .TextColor(isSub ? EditorTheme.InkFaint : EditorTheme.InkDim).FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleRight);
        }
    }

    internal static void SelectContextTarget(ContentItem item)
    {
        // Preserve an existing range only when the context target belongs to it.
        if (!Selection.IsSelected(item)) Selection.Select(item);
    }

    internal static bool CanModifySelectedFiles()
    {
        var selected = Selection.Selected;
        if (selected.Count == 0) return false;
        for (int i = 0; i < selected.Count; i++)
            if (selected[i] is not ContentItem { IsSubAsset: false } item
                || string.IsNullOrEmpty(item.RelativePath) || IsReadOnlyPackageAsset(item.RelativePath))
                return false;
        return true;
    }

    private void BuildItemContextMenu(Paper paper, string id, ContentItem item, bool inTree = false)
        => Origami.RightClickMenu(paper, id, ItemContextMenu(item, inTree));

    // The item context menu as a reusable ContextBuilder action (for RightClickMenu on an element, or
    // Origami.ContextMenu at a point - the table opens it from OnRowContext).
    private Action<ContextBuilder> ItemContextMenu(ContentItem item, bool inTree = false) => builder =>
        {
            Instance = this;
            DockSpace.SetFocusedPanel(this);
            SelectContextTarget(item);
            bool canModify = CanModifySelectedFiles();

            bool isMulti = Selection.Count > 1;
            bool isRoot = string.IsNullOrEmpty(item.RelativePath);
            bool isPkg = IsPackagePath(item.RelativePath);
            bool isPkgTree = IsPackagesTreePath(item.RelativePath);
            bool isPkgRoot = IsPackageRoot(item.RelativePath);
            var titleStyle = item.IsFolder
                ? (isPkgRoot || item.RelativePath.Equals("Packages", StringComparison.OrdinalIgnoreCase)
                    ? AssetTypeStyles.Package
                    : FolderStyle(item.RelativePath))
                : AssetTypeStyles.For(Path.GetExtension(item.Name), item.TypeLabel);

            builder.Title(isMulti ? Loc.Get("project.item_count", new { count = Selection.Count }) : item.Name, iconDraw: titleStyle.Icon);

            if (isPkgRoot)
            {
                string? sourceLine = PackageSourceLine(item.RelativePath);
                if (sourceLine != null)
                    builder.Item(sourceLine, () => { }, enabled: false);
            }

            builder.Item(Loc.Get("launcher.open"), () => OpenAsset(item), icon: EditorIcons.FolderOpen);
            builder.Item(Loc.Get("project.show_in_explorer"), () => ShowInExplorer(item), icon: EditorIcons.FolderTree);
            builder.Item(Loc.Get("context.properties"), () => Panels.PropertiesPanel.Open(item), icon: EditorIcons.Sliders);

            if (!isPkgTree)
            {
                builder.Separator();
                builder.Item("Cut", () => CopySelectedItems(cut: true), enabled: canModify, icon: EditorIcons.Scissors);
                builder.Item("Copy", () => CopySelectedItems(cut: false), enabled: canModify, icon: EditorIcons.Copy);
                builder.Item("Duplicate", DuplicateSelectedItems, enabled: !isRoot && canModify, icon: EditorIcons.Copy);
                string pasteFolder = item.IsFolder
                    ? item.RelativePath
                    : Path.GetDirectoryName(item.RelativePath)?.Replace('\\', '/') ?? "";
                builder.Item("Paste", () => PasteClipboard(pasteFolder), enabled: CanPasteClipboard(pasteFolder), icon: EditorIcons.Paste);
            }

            if (item.IsFolder && !isRoot && !isPkgTree)
            {
                var favoriteProject = Project.Current;
                var guid = EditorAssetBackend.Instance?.GetEntry(item.RelativePath)?.Guid ?? Guid.Empty;
                bool favorite = guid != Guid.Empty && Project.Current?.FolderFavorites.Contains(guid) == true;
                builder.Item(Loc.Get(favorite ? "project.remove_favorite" : "project.add_favorite"),
                    () => { if (ReferenceEquals(favoriteProject, Project.Current)) { if (favorite) RemoveFolderFavorite(guid); else AddFolderFavoriteByGuid(guid); } },
                    enabled: favorite ? Project.Current?.FolderFavorites.CanWrite == true : CanAddFolderFavorite(item.RelativePath), icon: EditorIcons.Star);
            }

            bool canCreateVariant = !isMulti && CanCreatePrefabVariantFrom(item, EditorAssetBackend.Instance);

            if (!isPkgTree)
            {
                builder.Separator();
                builder.Submenu(Loc.Get("project.create"), sub =>
                {
                    if (canCreateVariant)
                    {
                        sub.Item("Prefab Variant", () => CreatePrefabVariantFromItem(item), icon: EditorIcons.Cubes);
                        sub.Separator();
                    }
                    MenuItemAttribute.BuildContextMenu(sub, "Assets/Create");
                }, icon: EditorIcons.FileCirclePlus);
                if (canCreateVariant)
                    builder.Item("Create Prefab Variant", () => CreatePrefabVariantFromItem(item), icon: EditorIcons.Cubes);
                string importFolder = item.IsFolder ? item.RelativePath : Path.GetDirectoryName(item.RelativePath)?.Replace('\\', '/') ?? "";
                builder.Item(Loc.Get("project.import_new_asset"), () => ImportNewAsset(importFolder), icon: EditorIcons.FileArrowUp);
            }
            else if (canCreateVariant)
            {
                builder.Separator();
                builder.Item("Create Prefab Variant", () => CreatePrefabVariantFromItem(item), icon: EditorIcons.Cubes);
            }

            builder.Separator();

            if (!IsReadOnlyPackageAsset(item.RelativePath))
                builder.Item(Loc.Get("project.rename"), () => StartRename(item, inTree), enabled: !isMulti && !isRoot && CanRename(item), icon: EditorIcons.PenToSquare);
            builder.Item(Loc.Get("project.copy_path"), () => paper_SetClipboard(item.RelativePath), icon: EditorIcons.Copy);
            if (isPkg && TryResolveAbsoluteItemPath(item.RelativePath, out string phys))
                builder.Item(Loc.Get("project.copy_physical_path"), () => paper_SetClipboard(phys), icon: EditorIcons.Copy);
            if (!item.IsFolder && item.Guid != Guid.Empty)
                builder.Item(Loc.Get("project.copy_guid"), () => paper_SetClipboard(item.Guid.ToString()), icon: EditorIcons.Fingerprint);
            if (!item.IsFolder)
                builder.Item(Loc.Get("project.reimport"), () =>
                {
                    var db = EditorAssetBackend.Instance;
                    if (db == null) return;
                    foreach (var sel in Selection.GetSelected<ContentItem>())
                        if (sel.Guid != Guid.Empty) db.Reimport(sel.Guid);
                }, icon: EditorIcons.ArrowsRotate);

            if (!item.IsFolder && !item.IsSubAsset && EditorAssetBackend.Instance is { } materialDb)
            {
                var materialSources = SelectedMaterialSourceGuids(materialDb);
                builder.Item("Extract Materials", () =>
                {
                    var extracted = ProjectAssetActions.ExtractMaterials(materialDb, materialSources);
                    if (extracted.Count > 0)
                        InvalidateContentCache();
                }, enabled: materialSources.Count > 0, icon: EditorIcons.Palette);
            }

            if (!item.IsFolder && item.Guid != Guid.Empty)
            {
                var dependencyGuids = SelectDependencyGuids(EditorAssetBackend.Instance?.Dependencies,
                    Selection.GetSelected<ContentItem>().Select(static selected => selected.Guid));
                builder.Item("Select Dependencies", () => SelectDependencyItems(dependencyGuids),
                    enabled: dependencyGuids.Count > 0, icon: EditorIcons.Link);
            }

            if (!isPkgTree)
            {
                builder.Separator();
                builder.Item(Loc.Get("project.export_package"), () =>
                {
                    var paths = new List<string>();
                    if (inTree)
                    {
                        if (!string.IsNullOrEmpty(item.RelativePath))
                            paths.Add(item.RelativePath);
                        else
                            paths.AddRange(XEnginePackage.CollectFolderAssets(""));
                    }
                    else
                    {
                        foreach (var c in Selection.GetSelected<ContentItem>())
                        {
                            if (c.IsSubAsset || IsPackagesTreePath(c.RelativePath)) continue;
                            if (c.IsFolder || c.Guid != Guid.Empty)
                                paths.Add(c.RelativePath);
                        }
                    }
                    if (paths.Count > 0)
                        PackageExportDialog.Open(paths);
                }, icon: EditorIcons.FileZipper);
            }

            if (!IsReadOnlyPackageAsset(item.RelativePath))
            {
                builder.Separator();
                builder.Item(Loc.Get("project.delete"), () => DeleteSelectedItems(), enabled: canModify, danger: true, icon: EditorIcons.Trash);
            }
        };

    private List<Guid> SelectedMaterialSourceGuids(EditorAssetBackend db)
    {
        var result = new List<Guid>();
        foreach (ContentItem selected in Selection.GetSelected<ContentItem>())
        {
            if (selected.IsFolder || selected.IsSubAsset || selected.Guid == Guid.Empty) continue;
            if (ProjectAssetActions.HasExtractableMaterials(db, selected.Guid))
                result.Add(selected.Guid);
        }
        return result;
    }

    private void InvalidateContentCache()
    {
        _entriesStamp = long.MinValue;
        _gridItemObjectsStamp = long.MinValue;
        _subObjectsCache.Clear();
        _gridRows.Reset();
        _visibleRows.Clear();
        _flatSelectionObjects.Clear();
        _listNavigationEntries.Clear();
        _gridCharacterEntries.Clear();
    }

    private void paper_SetClipboard(string text) => _paper?.SetClipboard(text);

    private void BuildFolderTreeContextMenu(Paper paper, string id, string relativePath)
    {
        var item = new ContentItem
        {
            Name = string.IsNullOrEmpty(relativePath) ? "Assets"
                : relativePath.Equals("Packages", StringComparison.OrdinalIgnoreCase) ? "Packages"
                : IsPackageRoot(relativePath) ? PackageDisplayName(Path.GetFileName(relativePath))
                : Path.GetFileName(relativePath),
            RelativePath = relativePath,
            IsFolder = true,
            Guid = EditorAssetBackend.Instance?.PathToGuid(relativePath) ?? Guid.Empty,
            Icon = FolderNodeIcon(relativePath).Glyph,
            TypeLabel = IsPackageRoot(relativePath) ? "Package" : "Folder"
        };
        BuildItemContextMenu(paper, id, item, inTree: true);
    }

    private void BuildBackgroundContextMenu(Paper paper, string id)
    {
        Origami.RightClickMenu(paper, id, builder =>
        {
            Instance = this;
            DockSpace.SetFocusedPanel(this);
            string folder = _currentFolder;
            bool inPackages = IsPackagesTreePath(folder);

            if (!inPackages)
            {
                builder.Submenu(Loc.Get("project.create"), sub => MenuItemAttribute.BuildContextMenu(sub, "Assets/Create"), icon: EditorIcons.FileCirclePlus);
                builder.Separator();
                builder.Item(Loc.Get("project.import_new_asset"), () => ImportNewAsset(folder), icon: EditorIcons.FileArrowUp);
                builder.Item(Loc.Get("menu.assets.import_package"), () =>
                {
                    EditorApplication.OpenFileDialog(FileDialogMode.Open, path =>
                    {
                        if (path != null && File.Exists(path))
                            PackageImportDialog.Open(path);
                    },
                    startPath: Project.Current?.PackagesPath,
                    filters: new[] { "*.xenginepackage" },
                    filterLabels: new[] { Loc.Get("editor.filter_package") });
                }, icon: EditorIcons.BoxOpen);
                builder.Item(Loc.Get("project.export_package"), () =>
                {
                    var paths = string.IsNullOrEmpty(folder)
                        ? XEnginePackage.CollectFolderAssets("")
                        : new List<string> { folder };
                    if (paths.Count > 0)
                        PackageExportDialog.Open(paths);
                }, icon: EditorIcons.FileZipper);
                builder.Separator();
                builder.Item("Paste", () => PasteClipboard(folder), enabled: CanPasteClipboard(folder), icon: EditorIcons.Paste);
            }

            builder.Item(Loc.Get("project.show_in_explorer"), () =>
            {
                if (TryResolveAbsoluteItemPath(folder, out string absPath))
                    EditorUtils.OpenFileSystemPath(absPath);
            }, icon: EditorIcons.FolderOpen);

            builder.Separator();

            builder.Item(Loc.Get("menu.assets.reimport_all"), () =>
            {
                var db = EditorAssetBackend.Instance;
                if (db == null) return;
                foreach (var e in db.GetAllEntries().ToList())
                    db.Reimport(e.Guid);
                Runtime.Debug.Log("[AssetDatabase] Reimported all assets.");
            }, icon: EditorIcons.ArrowsRotate);
        });
    }

    private void ImportNewAsset(string destinationFolder)
    {
        if (Project.Current is not { } project || IsPackagesTreePath(destinationFolder)) return;

        EditorApplication.OpenFileDialog(FileDialogMode.Open, sourcePath =>
        {
            if (string.IsNullOrWhiteSpace(sourcePath)) return;
            if (AssetDropImporter.TryImport(project, destinationFolder, sourcePath, importImmediately: true) is not { } path) return;
            InvalidateContentCache();
            var guid = EditorAssetBackend.Instance!.PathToGuid(path);
            Selection.Select(new ContentItem { Name = Path.GetFileName(path), RelativePath = path, Guid = guid });
            Selection.Ping(guid);
        }, project.AssetsPath);
    }

    private void OnCreated(string relativePath)
    {
        // Select the newly created item and enter rename
        var newItem = new ContentItem
        {
            Name = Path.GetFileName(relativePath),
            RelativePath = relativePath,
            IsFolder = Directory.Exists(Path.Combine(Project.Current!.AssetsPath, relativePath)),
            Icon = EditorIcons.File
        };
        Selection.Select(newItem);
        StartRename(newItem);
    }

    /// <summary>
    /// Arrow keys move the active selection through the visible entries: ±1 horizontally,
    /// ±columns vertically in grid mode (±1 in list mode). Shift extends the range.
    /// </summary>
    internal void HandleArrowNavigation(Paper paper, List<ContentItem> entries, float width, bool isList)
    {
        if (entries.Count == 0) return;
        int dx = 0, dy = 0;
        if (paper.IsKeyPressedOrRepeating(PaperKey.Left)) dx = -1;
        else if (paper.IsKeyPressedOrRepeating(PaperKey.Right)) dx = 1;
        else if (paper.IsKeyPressedOrRepeating(PaperKey.Up)) dy = -1;
        else if (paper.IsKeyPressedOrRepeating(PaperKey.Down)) dy = 1;
        if (dx == 0 && dy == 0) return;
        if (!ShortcutManager.CanHandleArrowKeys(paper, this)) return;

        // Column count mirrors the flex-wrap math of DrawGridView: cellSize-wide cards with a
        // 6px gap inside a 9px-margined container.
        float cellSize = _thumbnailSize + 8f;
        int cols = isList ? 1 : Math.Max(1, (int)((width - 18f) / (cellSize + 6f)));
        int step = dx != 0 ? dx : dy * cols;

        var active = Selection.ActiveObject;
        int idx = -1;
        for (int i = 0; i < entries.Count; i++)
            if (IsActiveSearchResult(entries[i], active)) { idx = i; break; }
        int next = idx < 0 ? 0 : Math.Clamp(idx + step, 0, entries.Count - 1);
        if (next == idx) return;

        bool shift = paper.IsKeyDown(PaperKey.LeftShift) || paper.IsKeyDown(PaperKey.RightShift);
        if (shift)
        {
            var flat = new List<object>(entries.Count);
            foreach (var e in entries) flat.Add(e);
            Selection.HandleListClick(entries[next], flat, next, ctrl: false, shift: true);
        }
        else
            Selection.Select(entries[next]);
    }

    /// <summary>
    /// Unity ProjectBrowser's ObjectListArea selects the next visible asset whose name starts
    /// with a typed character. The Paper queue belongs to this surface and is only consumed here
    /// while the content collection owns keyboard input, so search/rename/text controls keep their
    /// normal text handling.
    /// </summary>
    private readonly List<ContentItem> _gridCharacterEntries = new();

    private List<ContentItem> BuildGridCharacterEntries(IReadOnlyList<ContentItem> entries)
    {
        _gridCharacterEntries.Clear();
        for (int i = 0; i < entries.Count; i++)
        {
            ContentItem item = entries[i];
            _gridCharacterEntries.Add(item);
            if (item.Subs.Count > 0 && _expandedAssets.Contains(item.Guid))
                _gridCharacterEntries.AddRange(item.Subs);
        }
        return _gridCharacterEntries;
    }

    private void HandleCharacterOffsetSelection(Paper paper, IReadOnlyList<ContentItem> entries,
        IReadOnlyList<ContentItem> layoutEntries, float width, bool isList)
    {
        if (paper.InputString.Count == 0) return;

        bool modified = paper.IsKeyDown(PaperKey.LeftControl) || paper.IsKeyDown(PaperKey.RightControl)
            || paper.IsKeyDown(PaperKey.LeftAlt) || paper.IsKeyDown(PaperKey.RightAlt);
        while (paper.InputString.Count > 0)
        {
            char character = paper.InputString.Dequeue();
            if (modified || char.IsControl(character) || char.IsWhiteSpace(character)) continue;

            int next = FindCharacterOffsetSelectionIndex(entries, Selection.ActiveObject, character, _showExtensions);
            if (next < 0) continue;

            Selection.Select(entries[next]);
            RevealCharacterOffsetSelection(entries[next], next, layoutEntries, paper, width, isList);
        }
    }

    /// <summary>Resolve one character against the supplied visible ordering. The active item is
    /// skipped until the search wraps, matching Unity's repeat-to-cycle behavior.</summary>
    internal static int FindCharacterOffsetSelectionIndex(IReadOnlyList<ContentItem> entries,
        object? active, char character, bool showExtensions)
    {
        if (entries.Count == 0 || char.IsControl(character) || char.IsWhiteSpace(character)) return -1;

        int activeIndex = -1;
        for (int i = 0; i < entries.Count; i++)
        {
            if (IsActiveSearchResult(entries[i], active))
            {
                activeIndex = i;
                break;
            }
        }

        string prefix = character.ToString();
        for (int offset = 1; offset <= entries.Count; offset++)
        {
            int index = activeIndex < 0
                ? offset - 1
                : (activeIndex + offset) % entries.Count;
            ContentItem item = entries[index];
            string name = showExtensions || item.IsFolder || item.IsSubAsset
                ? item.Name
                : Path.GetFileNameWithoutExtension(item.Name);
            if (name.StartsWith(prefix, StringComparison.CurrentCultureIgnoreCase))
                return index;
        }

        return -1;
    }

    private void RevealCharacterOffsetSelection(ContentItem selected, int index,
        IReadOnlyList<ContentItem> layoutEntries, Paper paper, float width, bool isList)
    {
        if (isList)
        {
            // TableBuilder hosts its fixed-row body in the `${id}_sv` scroll view.
            float listRowTop = index * (TableRowH + 1f);
            Origami.ScrollTo("proj_table_sv", new Float2(0, Math.Max(0, listRowTop)));
            return;
        }

        int columns;
        float rowTop;
        float cellSize = _thumbnailSize + 8f;
        var key = new ProjectGridRowTable.Key(_entriesStamp, cellSize, width,
            paper.DisplayFramebufferScale.Y, _showExtensions);
        bool hasExpandedDrawer = false;
        for (int i = 0; i < layoutEntries.Count; i++)
            if (layoutEntries[i].Subs.Count > 0 && _expandedAssets.Contains(layoutEntries[i].Guid))
            {
                hasExpandedDrawer = true;
                break;
            }

        int gridIndex = -1;
        for (int i = 0; i < layoutEntries.Count; i++)
        {
            bool matches = selected.IsSubAsset
                ? layoutEntries[i].Guid == selected.ParentGuid
                : layoutEntries[i].Equals(selected);
            if (matches) { gridIndex = i; break; }
        }
        if (gridIndex < 0) return;

        if (_gridRows.IsValidFor(key) && !hasExpandedDrawer)
        {
            columns = Math.Max(1, _gridRows.Columns);
            rowTop = _gridRows.RowTop(gridIndex / columns);
        }
        else
        {
            columns = Math.Max(1, (int)MathF.Floor((width - 18f + GridGapX) / (cellSize + GridGapX)));
            rowTop = hasExpandedDrawer
                ? EstimateExpandedGridSelectionTop(layoutEntries, gridIndex, columns, cellSize, width, selected.IsSubAsset)
                : (gridIndex / columns) * (cellSize + GridCellStyle.LabelHeight + 21f + GridGapY);
        }

        float targetY = GridContentOffset + rowTop;
        Origami.ScrollTo("proj_content", new Float2(0, Math.Max(0, targetY)));
    }

    private float EstimateExpandedGridSelectionTop(IReadOnlyList<ContentItem> entries,
        int targetIndex, int columns, float cellSize, float width, bool revealDrawer)
    {
        float cardHeight = cellSize + GridCellStyle.LabelHeight + 21f;
        float y = 0f;
        int cardsInRow = 0;
        float target = 0f;
        for (int i = 0; i < entries.Count; i++)
        {
            if (cardsInRow == columns)
            {
                y += cardHeight + GridGapY;
                cardsInRow = 0;
            }

            if (i == targetIndex) target = y;
            cardsInRow++;

            ContentItem item = entries[i];
            if (item.Subs.Count == 0 || !_expandedAssets.Contains(item.Guid)) continue;

            y += cardHeight + GridGapY;
            if (i == targetIndex && revealDrawer) target = y;
            cardsInRow = 0;

            // Drawer cards are 62px wide with 12px horizontal margins; estimate the wrapped
            // rows from the same grid viewport width used by the drawer's parent panel.
            int subColumns = Math.Max(1, (int)MathF.Floor((width - 45f) / 74f));
            int drawerRows = (item.Subs.Count + subColumns - 1) / subColumns;
            y += 58f + drawerRows * 78f + GridGapY;
        }
        return target;
    }

    /// <summary>
    /// Ctrl+D: copy each selected file/folder next to itself under a unique name. Main files
    /// preserve their companion settings/labels with a new GUID. Folders use a staged tree copy
    /// with new main/sub identities and schema-aware internal reference remapping.
    /// An imported AnimationClip sub-asset is extracted as a standalone .anim in its model's
    /// sibling Animations folder instead of copying the parent model.
    /// </summary>
    private void DuplicateSelectedItems()
    {
        var db = EditorAssetBackend.Instance;
        if (db == null || Project.Current == null) return;
        int copied = 0;
        var newSelections = new List<ContentItem>();
        foreach (var sel in Selection.GetSelected<ContentItem>().ToList())
        {
            if (string.IsNullOrEmpty(sel.RelativePath)) continue;
            if (IsPackagesTreePath(sel.RelativePath)) continue;

            // Imported model clips are sub-assets and cannot be copied as files. Ctrl+D on an
            // AnimationClip extracts only that clip into the model's sibling Animations folder;
            // the FBX/GLTF parent and its mesh/material family are deliberately not duplicated.
            if (sel.IsSubAsset)
            {
                string? extractError = null;
                bool extracted = sel.Guid != Guid.Empty
                    && AnimationClipExtractionService.TryExtractSubAsset(
                        db, sel.Guid, out _, out extractError);
                if (extracted)
                {
                    copied++;
                }
                else if (!string.IsNullOrEmpty(extractError))
                {
                    Runtime.Debug.LogWarning($"Duplicate failed for sub-asset '{sel.Name}': {extractError}");
                }
                continue;
            }

            string srcAbs = Path.Combine(Project.Current.AssetsPath, sel.RelativePath);
            try
            {
                if (sel.IsFolder && Directory.Exists(srcAbs))
                {
                    var result = db.DuplicateAssetDirectory(sel.RelativePath);
                    if (result.SourceTreePublished)
                    {
                        copied++;
                        newSelections.Add(new ContentItem { Name = Path.GetFileName(result.Path!), RelativePath = result.Path!,
                            Guid = result.Guid, IsFolder = true, Icon = EditorIcons.Folder, TypeLabel = "Folder" });
                    }
                    if (result.Error != null)
                        Runtime.Debug.LogWarning($"Duplicate {(result.SourceTreePublished ? "created but import failed" : "failed")} for '{sel.RelativePath}': {result.Error}");
                }
                else if (File.Exists(srcAbs))
                {
                    var result = db.DuplicateAssetFile(sel.RelativePath);
                    if (result.Created) copied++;
                    if (result.Created) newSelections.Add(new ContentItem { Name = Path.GetFileName(result.Path!), RelativePath = result.Path!,
                        Guid = result.Guid, Icon = EditorIcons.File });
                    if (result.Error != null)
                        Runtime.Debug.LogWarning($"Duplicate {(result.Created ? "created but import failed" : "failed")} for '{sel.RelativePath}': {result.Error}");
                }
            }
            catch (Exception ex)
            {
                Runtime.Debug.LogWarning($"Duplicate failed for '{sel.RelativePath}': {ex.Message}");
            }
        }
        if (copied > 0)
        {
            db.InvalidateFolderIndex();
            if (newSelections.Count > 0)
            {
                Selection.Select(newSelections[0]);
                for (int i = 1; i < newSelections.Count; i++) Selection.AddToSelection(newSelections[i]);
            }
        }
    }

    private void CopySelectedItems(bool cut)
    {
        if (!CanModifySelectedFiles()) return;
        _assetClipboard.Clear();
        foreach (var item in Selection.GetSelected<ContentItem>())
        {
            if (item.IsSubAsset || string.IsNullOrEmpty(item.RelativePath)
                || IsPackagesTreePath(item.RelativePath)) continue;
            _assetClipboard.Add(item.RelativePath.Replace('\\', '/').TrimEnd('/'));
        }
        _assetClipboardCut = cut && _assetClipboard.Count > 0;
    }

    private static bool CanPasteClipboard(string destinationFolder)
    {
        if (_assetClipboard.Count == 0 || IsPackagesTreePath(destinationFolder)) return false;
        if (Project.Current == null) return false;
        string destination = string.IsNullOrEmpty(destinationFolder)
            ? Project.Current.AssetsPath
            : Path.Combine(Project.Current.AssetsPath, destinationFolder);
        return Directory.Exists(destination);
    }

    /// <summary>Paste Project assets into a folder. Copy creates a new asset family first;
    /// cut moves the original through AssetUndo so both paths remain undoable.</summary>
    private void PasteClipboard(string destinationFolder)
    {
        if (!CanPasteClipboard(destinationFolder)) return;
        var db = EditorAssetBackend.Instance;
        if (db == null || Project.Current == null) return;
        destinationFolder = (destinationFolder ?? "").Replace('\\', '/').TrimEnd('/');
        int changed = 0;
        var pasted = new List<ContentItem>();
        foreach (string source in _assetClipboard.ToArray())
        {
            if (IsPackagesTreePath(source)) continue;
            string sourceAbs = Path.Combine(Project.Current.AssetsPath, source);
            bool folder = Directory.Exists(sourceAbs) && !File.Exists(sourceAbs);
            if (!folder && !File.Exists(sourceAbs)) continue;
            string sourceName = Path.GetFileName(source);
            string sourceDirectory = Path.GetDirectoryName(source)?.Replace('\\', '/') ?? "";
            string destinationAbs = string.IsNullOrEmpty(destinationFolder)
                ? Project.Current.AssetsPath
                : Path.Combine(Project.Current.AssetsPath, destinationFolder);
            if (_assetClipboardCut && sourceDirectory.Equals(destinationFolder, StringComparison.OrdinalIgnoreCase))
                continue;

            string destinationName = AssetCreateMenu.FindUniqueName(destinationAbs,
                folder ? sourceName : Path.GetFileNameWithoutExtension(sourceName),
                folder ? "" : Path.GetExtension(sourceName));
            string destinationPath = string.IsNullOrEmpty(destinationFolder)
                ? destinationName : destinationFolder + "/" + destinationName;

            string? pastedPath = null;
            if (_assetClipboardCut)
            {
                pastedPath = folder
                    ? (AssetUndo.MoveFolder(source, destinationPath) ? destinationPath : null)
                    : (AssetUndo.MoveAsset(source, destinationPath) ? destinationPath : null);
            }
            else
            {
                // Duplicate beside the source to reuse the backend's GUID/meta/reference-aware
                // copy implementation, then move the new family to the requested destination.
                if (folder)
                {
                    var result = db.DuplicateAssetDirectory(source);
                    if (result.SourceTreePublished && result.Path != null
                        && (result.Path.Equals(destinationPath, StringComparison.OrdinalIgnoreCase)
                            || AssetUndo.MoveFolder(result.Path, destinationPath))) pastedPath = destinationPath;
                }
                else
                {
                    var result = db.DuplicateAssetFile(source);
                    if (result.Created && result.Path != null
                        && (result.Path.Equals(destinationPath, StringComparison.OrdinalIgnoreCase)
                            || AssetUndo.MoveAsset(result.Path, destinationPath))) pastedPath = destinationPath;
                }
            }

            if (pastedPath == null) continue;
            changed++;
            pasted.Add(new ContentItem { Name = Path.GetFileName(pastedPath), RelativePath = pastedPath,
                IsFolder = folder, Icon = folder ? EditorIcons.Folder : EditorIcons.File });
        }

        if (_assetClipboardCut && changed > 0)
        {
            _assetClipboard.Clear();
            _assetClipboardCut = false;
        }
        db.InvalidateFolderIndex();
        if (pasted.Count > 0)
            Selection.Select(pasted[0]);
    }

    private void DeleteSelectedItems()
    {
        if (!CanModifySelectedFiles() || EditorAssetBackend.Instance is not { } db) return;
        var selected = DeduplicateDeleteTargets(Selection.GetSelected<ContentItem>());
        if (selected.Count == 0) return;

        string names = selected.Count == 1 ? selected[0].Name : Loc.Get("project.item_count", new { count = selected.Count });

        Origami.Confirm(Loc.Get("dialog.delete_assets"), Loc.Get("project.delete_confirm_body", new { names = names }), () =>
        {
            if (!ReferenceEquals(db, EditorAssetBackend.Instance)) return;
            foreach (var sel in selected)
            {
                if (string.IsNullOrEmpty(sel.RelativePath)) continue;
                if (Project.Current == null || !Project.Current.TryGetEditableAssetPath(sel.RelativePath, out string absPath)) continue;
                if (sel.IsFolder)
                {
                    if (Directory.Exists(absPath))
                    {
                        // The whole tree goes to the recycle bin FIRST, as one restorable unit; the
                        // per-asset DeleteAsset pass below then finds the files already gone and only
                        // cleans engine state (dispose instances, GUID index, recompile triggers).
                        string metaPath = MetaFile.GetMetaPath(absPath);
                        RecycleBin.TryDelete(absPath);
                        RecycleBin.TryDelete(metaPath);

                        string prefix = sel.RelativePath + "/";
                        var toDelete = db.GetAllAssetPaths()
                            .Where(p => p.Equals(sel.RelativePath, StringComparison.OrdinalIgnoreCase)
                                     || p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                            .ToList();
                        foreach (var path in toDelete)
                            db.DeleteAsset(path);

                        // Hard-delete fallback when the recycle bin refused (non-Windows, locked file).
                        if (Directory.Exists(absPath))
                            Directory.Delete(absPath, true);
                        if (File.Exists(metaPath)) File.Delete(metaPath);
                        db.InvalidateFolderIndex();
                    }
                    if (_currentFolder == sel.RelativePath || _currentFolder.StartsWith(sel.RelativePath + "/"))
                        _currentFolder = "";
                }
                else
                {
                    db.DeleteAsset(sel.RelativePath);
                }
            }
            db.InvalidateFolderIndex();
            Selection.Clear();
        });
    }

    internal static List<ContentItem> DeduplicateDeleteTargets(IEnumerable<ContentItem> items)
    {
        var list = new List<ContentItem>();
        var folders = new List<string>();
        foreach (var item in items)
        {
            if (string.IsNullOrEmpty(item.RelativePath) || item.IsSubAsset || IsReadOnlyPackageAsset(item.RelativePath))
                continue;
            list.Add(item);
            if (item.IsFolder)
                folders.Add(item.RelativePath.Replace('\\', '/').TrimEnd('/') + "/");
        }
        if (folders.Count == 0) return list;

        var filtered = new List<ContentItem>(list.Count);
        for (int i = 0; i < list.Count; i++)
        {
            string norm = list[i].RelativePath.Replace('\\', '/').TrimEnd('/');
            bool coveredByParent = false;
            for (int f = 0; f < folders.Count; f++)
            {
                if (norm.StartsWith(folders[f], StringComparison.OrdinalIgnoreCase))
                {
                    coveredByParent = true;
                    break;
                }
            }
            if (!coveredByParent) filtered.Add(list[i]);
        }
        return filtered;
    }

    internal static HashSet<Guid> SelectDependencyGuids(DependencyGraph? graph, IEnumerable<Guid> roots)
    {
        var rootSet = new HashSet<Guid>();
        foreach (Guid root in roots)
            if (root != Guid.Empty) rootSet.Add(root);
        if (graph == null || rootSet.Count == 0) return new HashSet<Guid>();

        var dependencies = graph.GetTransitiveDependencies(rootSet);
        dependencies.ExceptWith(rootSet);
        dependencies.Remove(Guid.Empty);
        return dependencies;
    }

    private void SelectDependencyItems(IReadOnlyCollection<Guid> guids)
    {
        var db = EditorAssetBackend.Instance;
        if (db == null || guids.Count == 0) return;

        Selection.Clear();
        Guid first = Guid.Empty;
        foreach (Guid guid in guids)
        {
            ContentItem? item = CreateContentItemForGuid(db, guid);
            if (item == null) continue;
            if (first == Guid.Empty) first = guid;
            Selection.AddToSelection(item);
        }
        if (first != Guid.Empty)
            Selection.Ping(first);
    }

    private static ContentItem? CreateContentItemForGuid(EditorAssetBackend db, Guid guid)
    {
        AssetEntry? entry = db.GetEntry(guid);
        if (entry != null)
        {
            string name = Path.GetFileName(entry.Path);
            string ext = Path.GetExtension(name).ToLowerInvariant();
            return new ContentItem
            {
                Name = name,
                RelativePath = entry.Path,
                Guid = entry.Guid,
                Icon = GetFileIcon(ext),
                TypeLabel = entry.MainAssetType?.Name ?? AssetTypeStyles.TypeNameForExtension(ext) ?? ext.TrimStart('.').ToUpperInvariant(),
                IsFolder = entry.IsFolder,
                Modified = new DateTime(entry.LastModifiedTicks, DateTimeKind.Utc),
            };
        }

        if (!db.TryGetParentGuid(guid, out Guid parentGuid)) return null;
        AssetEntry? parent = db.GetEntry(parentGuid);
        if (parent?.SubAssets == null) return null;
        foreach (SubAssetEntry sub in parent.SubAssets)
        {
            if (sub.Guid != guid) continue;
            Type? type = sub.Type;
            return new ContentItem
            {
                Name = sub.Name,
                RelativePath = $"{parent.Path}#{sub.Name}",
                Guid = sub.Guid,
                ParentGuid = parent.Guid,
                IsSubAsset = true,
                Icon = GetSubAssetIcon(type),
                TypeLabel = type?.Name ?? "Unknown",
                Modified = new DateTime(parent.LastModifiedTicks, DateTimeKind.Utc),
            };
        }
        return null;
    }

    // Renaming a .cs file only renames the file, not the class it declares, breaking the file-name =
    // class-name convention and every serialized reference to that component type. Disabled until proper
    // script renaming (rename the class + serialized type aliasing) is supported.
    private static bool CanRename(ContentItem item)
        => !item.IsSubAsset && !IsReadOnlyPackageAsset(item.RelativePath)
           && (item.IsFolder || !string.Equals(Path.GetExtension(item.Name), ".cs", StringComparison.OrdinalIgnoreCase));

    private void StartRename(ContentItem item, bool inTree = false)
    {
        if (IsReadOnlyPackageAsset(item.RelativePath))
            return;
        if (!CanRename(item))
        {
            Toasts.Show(Loc.Get("toast.rename_failed"), "Renaming script files isn't supported yet - it would break the class/file-name link.", ToastType.Warning, 4f);
            return;
        }

        string id = inTree ? $"proj_folder_{item.RelativePath}" : $"proj_asset_{item.RelativePath}";
        string editName = item.IsFolder ? item.Name : Path.GetFileNameWithoutExtension(item.Name);

        RenameOverlay.Begin(id, editName, newText =>
        {
            string ext = item.IsFolder ? "" : Path.GetExtension(item.Name);
            string newName = newText + ext;
            if (newName == item.Name || string.IsNullOrWhiteSpace(newText))
                return;

            string parentFolder = Path.GetDirectoryName(item.RelativePath)?.Replace('\\', '/') ?? "";
            string newRelPath = string.IsNullOrEmpty(parentFolder) ? newName : parentFolder + "/" + newName;

            if (item.IsFolder)
            {
                bool success = AssetUndo.MoveFolder(item.RelativePath, newRelPath);
                if (!success)
                    Toasts.Show(Loc.Get("toast.rename_failed"), Loc.Get("toast.rename_exists", new { name = newName }), ToastType.Warning, 3f);
                else if (_currentFolder == item.RelativePath)
                    _currentFolder = newRelPath;
            }
            else
            {
                bool success = AssetUndo.MoveAsset(item.RelativePath, newRelPath);
                if (!success)
                    Toasts.Show(Loc.Get("toast.rename_failed"), Loc.Get("toast.rename_exists", new { name = newName }), ToastType.Warning, 3f);
            }
        });
    }

    internal static bool IsPackagePath(string relativePath)
        => !string.IsNullOrEmpty(relativePath)
           && relativePath.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase);

    internal static bool IsPackageRoot(string relativePath)
        => IsPackagePath(relativePath) && relativePath.IndexOf('/', "Packages/".Length) < 0;

    internal static bool IsReadOnlyPackageAsset(string relativePath)
        => IsPackagesTreePath(relativePath) && (Project.Current == null
            || !Project.Current.TryGetEditableAssetPath(relativePath, out _));

    internal static bool IsPackagesTreePath(string relativePath)
        => !string.IsNullOrEmpty(relativePath)
           && (relativePath.Equals("Packages", StringComparison.OrdinalIgnoreCase) || IsPackagePath(relativePath));

    internal static (string Glyph, Color Color) FolderNodeIcon(string relativePath)
    {
        if (string.Equals(relativePath, "Packages", StringComparison.OrdinalIgnoreCase))
            return (EditorIcons.BoxOpen, EditorTheme.Purple400);
        if (IsPackageRoot(relativePath))
            return (EditorIcons.Box, EditorTheme.Purple400);
        return (EditorIcons.Folder, EditorTheme.Amber400);
    }

    internal static bool TryResolveAbsoluteItemPath(string relativePath, out string absPath)
    {
        absPath = "";
        var project = Project.Current;
        if (project == null) return false;
        relativePath = (relativePath ?? "").Replace('\\', '/');

        if (relativePath.Equals("Packages", StringComparison.OrdinalIgnoreCase))
        {
            absPath = project.PackagesPath;
            return true;
        }

        if (IsPackagePath(relativePath))
            return PackageManager.TryResolveLogicalAssetPath(project, relativePath, out absPath);

        absPath = string.IsNullOrEmpty(relativePath)
            ? project.AssetsPath
            : Path.Combine(project.AssetsPath, relativePath);
        return true;
    }

    private static string PackageDisplayName(string packageName)
    {
        var project = Project.Current;
        var packages = project != null ? PackageManager.PeekCached(project) : null;
        if (packages != null)
        {
            foreach (var pkg in packages)
            {
                if (!pkg.Name.Equals(packageName, StringComparison.OrdinalIgnoreCase)) continue;
                return string.IsNullOrWhiteSpace(pkg.DisplayName) ? pkg.Name : pkg.DisplayName;
            }
        }
        return packageName;
    }

    private static string? PackageSourceLine(string logicalRoot)
    {
        var project = Project.Current;
        var packages = project != null ? PackageManager.PeekCached(project) : null;
        if (packages == null) return null;
        foreach (var pkg in packages)
        {
            if (!pkg.LogicalRoot.Equals(logicalRoot, StringComparison.OrdinalIgnoreCase)) continue;
            return $"{pkg.Source} · {pkg.Version}";
        }
        return null;
    }

    // Registered editors own source/code formats. Only indexed media files can fall
    // through to the desktop association. A sub-asset's display name is never a file path.
    internal static bool TryGetExternalMediaPath(ContentItem item, out string path)
    {
        path = "";
        if (item.IsFolder || item.IsSubAsset || item.Guid == Guid.Empty
            || EditorAssetBackend.Instance is not { } db
            || db.GuidToPath(item.Guid) != item.RelativePath
            || !db.TryGetSourcePath(item.Guid, out var source)) return false;
        switch (Path.GetExtension(source).ToLowerInvariant())
        {
            case ".png": case ".jpg": case ".jpeg": case ".tga": case ".bmp":
            case ".gif": case ".tif": case ".tiff": case ".psd": case ".exr": case ".hdr":
            case ".wav": case ".mp3": case ".ogg": case ".flac": case ".aif": case ".aiff":
            case ".mp4": case ".mov": case ".webm":
                path = source;
                return true;
            default: return false;
        }
    }

    internal void OpenAsset(ContentItem item)
    {
        if (item.IsFolder)
        {
            if (!ToggleOneColumnItem(item)) NavigateTo(item.RelativePath);
            return;
        }

        if (item.IsSubAsset)
        {
            // Resolve by GUID and type even when a mesh or material name ends in ".anim".
            if (EditorAssetBackend.Instance is { } db)
                foreach (var sub in db.GetSubAssets(item.ParentGuid))
                    if (sub.Guid == item.Guid && sub.Type == typeof(AnimationClip)
                        && EditorSceneManager.OpenAnimationClip(item.Guid)) return;
        }
        else
        {
            if (EditorSceneManager.HandleAssetDoubleClick(item.RelativePath, item.Guid)) return;
            if (item.HasSubAssets || item.Subs.Count != 0)
            {
                if (!ToggleOneColumnItem(item)) ToggleSubAssetExpansion(item.Guid);
                return;
            }
            if (TryGetExternalMediaPath(item, out string source))
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(source) { UseShellExecute = true });
                    return;
                }
                catch (Exception ex) { Debug.LogWarning($"Could not open '{item.RelativePath}': {ex.Message}"); }
            }
        }

        if (!Selection.IsSelected(item)) Selection.Select(item);
        EditorApplication.Instance?.OpenPanel(typeof(InspectorPanel));
    }

    private static void ShowInExplorer(ContentItem item)
    {
        if (TryResolveAbsoluteItemPath(item.RelativePath, out string absPath))
            EditorUtils.OpenFileSystemPath(absPath);
    }

    // ================================================================
    //  Grid View
    // ================================================================

    // Range-selection anchor list for the grid. Rebuilt only when the entries stamp moves: the
    // previous per-frame Select(...).ToList() was a steady allocation on every presented frame.
    private List<object> GridItemObjects(List<ContentItem> entries)
    {
        if (_gridItemObjectsStamp != _entriesStamp || _gridItemObjects.Count != entries.Count)
        {
            _gridItemObjects.Clear();
            foreach (var e in entries) _gridItemObjects.Add(e);
            _gridItemObjectsStamp = _entriesStamp;
        }
        return _gridItemObjects;
    }

    private const float GridGapX = GridCellStyle.MinimumHorizontalSpacing;
    private const float GridGapY = GridCellStyle.VerticalSpacing;

    // The expanded grid uses the same visual stream as Unity's ObjectListArea: main assets and
    // their sub-assets are ordinary wrap cells, with a background band painted beneath each
    // contiguous sub-asset run. These buffers are reused because the Project panel can redraw every
    // frame while previews finish importing.
    private readonly List<ContentItem> _gridVisualItems = new();
    private readonly List<bool> _subAssetGridItemFlags = new();
    private readonly List<Rect> _subAssetGridCellRects = new();
    private readonly List<ProjectSubAssetGridBand> _subAssetGridBands = new();

    internal readonly record struct ProjectSubAssetGridBand(
        int FirstIndex, int LastIndex, Rect LeftCap, Rect Middle, Rect RightCap, bool Continued);

    /// <summary>Builds Unity ObjectListArea's per-row left/middle/right sub-asset band geometry
    /// from the actual laid-out cell rectangles. A row that reaches the next row with more
    /// sub-assets uses the open-ended right cap; all other runs close.</summary>
    internal static void BuildSubAssetGridBands(IReadOnlyList<bool> isSubAsset,
        IReadOnlyList<Rect> cellRects, int columns, float horizontalSpacing,
        List<ProjectSubAssetGridBand> output)
    {
        output.Clear();
        if (columns <= 0 || isSubAsset.Count == 0 || isSubAsset.Count != cellRects.Count) return;

        for (int rowStart = 0; rowStart < isSubAsset.Count; rowStart += columns)
        {
            int rowEnd = Math.Min(isSubAsset.Count, rowStart + columns) - 1;
            int index = rowStart;
            while (index <= rowEnd)
            {
                if (!isSubAsset[index]) { index++; continue; }
                int first = index;
                while (index < rowEnd && isSubAsset[index + 1]) index++;
                int last = index;
                bool continued = last == rowEnd && rowEnd + 1 < isSubAsset.Count && isSubAsset[rowEnd + 1];

                Rect firstCell = cellRects[first], lastCell = cellRects[last];
                float scale = (float)firstCell.Size.X / 128f;
                float capWidth = 30f * scale;
                float leftExtra = first % columns == 0 ? 18f * scale : horizontalSpacing + 10f * scale;
                float leftX = (float)firstCell.Min.X - leftExtra;
                float y = MathF.Round((float)firstCell.Min.Y + 4f);
                float height = MathF.Ceiling((float)firstCell.Size.X - 8f + 9f * scale - 1f);
                float rightExtra = continued || last % columns == columns - 1 ? 16f * scale : 8f * scale;
                float rightX = (float)lastCell.Max.X - capWidth + rightExtra;
                float middleX = leftX + capWidth;
                float middleWidth = MathF.Max(0f, rightX - middleX);

                output.Add(new ProjectSubAssetGridBand(first, last,
                    new Rect(leftX, y, leftX + capWidth, y + height),
                    new Rect(middleX, y, middleX + middleWidth, y + height),
                    new Rect(rightX, y, rightX + capWidth, y + height), continued));
                index++;
            }
        }
    }

    private void CaptureSubAssetGridBands(ElementHandle wrap)
    {
        _subAssetGridBands.Clear();
        _subAssetGridItemFlags.Clear();
        _subAssetGridCellRects.Clear();
        var children = wrap.Data.ChildIndices;
        if (children == null || children.Count != _gridVisualItems.Count) return;

        float wrapX = (float)wrap.Data.X, wrapY = (float)wrap.Data.Y;
        int columns = 0;
        float firstRowY = 0f;
        for (int i = 0; i < children.Count; i++)
        {
            ref var child = ref new ElementHandle(wrap.Owner, children[i]).Data;
            float x = (float)child.X - wrapX, y = (float)child.Y - wrapY;
            float width = (float)child.LayoutWidth, height = (float)child.LayoutHeight;
            _subAssetGridCellRects.Add(new Rect(x, y, x + width, y + height));
            _subAssetGridItemFlags.Add(_gridVisualItems[i].IsSubAsset);
            if (i == 0) { firstRowY = y; columns = 1; }
            else if (columns > 0 && MathF.Abs(y - firstRowY) < 0.5f) columns++;
        }

        BuildSubAssetGridBands(_subAssetGridItemFlags, _subAssetGridCellRects,
            columns, GridGapX, _subAssetGridBands);
    }

    private static ulong SubAssetGridBandVersion(IReadOnlyList<ContentItem> visualItems,
        float cellSize, float width, float scale)
    {
        unchecked
        {
            ulong hash = 14695981039346656037UL;
            hash = (hash ^ (uint)BitConverter.SingleToInt32Bits(cellSize)) * 1099511628211UL;
            hash = (hash ^ (uint)BitConverter.SingleToInt32Bits(width)) * 1099511628211UL;
            hash = (hash ^ (uint)BitConverter.SingleToInt32Bits(scale)) * 1099511628211UL;
            for (int i = 0; i < visualItems.Count; i++)
            {
                ContentItem item = visualItems[i];
                hash = (hash ^ (uint)item.Guid.GetHashCode()) * 1099511628211UL;
                hash = (hash ^ (item.IsSubAsset ? 1UL : 0UL)) * 1099511628211UL;
            }
            return hash;
        }
    }

    private void DrawSubAssetGridBands(Canvas canvas, Rect wrapRect)
    {
        // IP-A3.5a: the grouping band is one procedural accent panel per run (theme blue, closed
        // or open-ended), replacing the extracted cap/middle bitmap strips.
        float originX = (float)wrapRect.Min.X;
        float originY = (float)wrapRect.Min.Y;
        for (int i = 0; i < _subAssetGridBands.Count; i++)
        {
            ProjectSubAssetGridBand band = _subAssetGridBands[i];
            Rect run = new(band.LeftCap.Min.X, band.LeftCap.Min.Y, band.RightCap.Max.X, band.RightCap.Max.Y);
            (band.Continued ? EditorSubAssetBandIcon.OpenEnded : EditorSubAssetBandIcon.Closed)
                .Draw(canvas, OffsetSubAssetBandRect(run, originX, originY), Color.White);
        }
    }

    internal static Rect OffsetSubAssetBandRect(Rect rect, float x, float y)
        => new((float)rect.Min.X + x, (float)rect.Min.Y + y,
            (float)rect.Max.X + x, (float)rect.Max.Y + y);

    private void DrawGridView(Paper paper, Scribe.FontFile font, List<ContentItem> entries, float width,
        Action<ElementHandle>? postLayout = null)
    {
        float cellSize = _thumbnailSize + 8f;
        var itemObjects = GridItemObjects(entries);
        bool hasExpandedSubAssets = false;
        for (int i = 0; i < entries.Count; i++)
            if (entries[i].Subs.Count > 0 && _expandedAssets.Contains(entries[i].Guid))
            { hasExpandedSubAssets = true; break; }

        if (hasExpandedSubAssets)
        {
            _gridVisualItems.Clear();
            for (int i = 0; i < entries.Count; i++)
            {
                ContentItem item = entries[i];
                _gridVisualItems.Add(item);
                if (item.Subs.Count == 0 || !_expandedAssets.Contains(item.Guid)) continue;
                for (int sub = 0; sub < item.Subs.Count; sub++) _gridVisualItems.Add(item.Subs[sub]);
            }
        }
        _gridRowsBuilt = 0;

        // Main assets and expanded sub-assets share this wrap flow, matching Unity's ObjectListArea.
        var wrap = paper.Row("proj_grid_wrap").Width(UnitValue.Stretch()).Height(UnitValue.Auto)
            .WrapContent().RowBetween(GridGapY).ColBetween(GridGapX);
        if (hasExpandedSubAssets || postLayout != null)
            wrap.OnPostLayout((handle, rect) =>
            {
                if (hasExpandedSubAssets) CaptureSubAssetGridBands(handle);
                postLayout?.Invoke(handle);
            });
        using (wrap.Enter())
        {
            if (hasExpandedSubAssets)
            {
                ulong version = SubAssetGridBandVersion(_gridVisualItems, cellSize, width, paper.DisplayFramebufferScale.Y);
                // Paper.Draw is the wrap's background render layer, so the Unity strip textures
                // are painted before the thumbnail and label cells below.
                paper.DrawVersioned("project.subasset-grid-bands", version,
                    (canvas, rect) => DrawSubAssetGridBands(canvas, rect));
            }

            for (int i = 0; i < entries.Count; i++)
            {
                DrawGridItem(paper, font, UiId.Cat("proj_gc_", i), entries[i], i, itemObjects, cellSize);
                if (entries[i].Subs.Count > 0 && _expandedAssets.Contains(entries[i].Guid))
                    DrawSubDrawer(paper, font, entries[i], width);
            }
        }
    }

    /// <summary>The grid sits inside <c>proj_content_inner</c>'s 9px margin, so row 0 starts this
    /// far below the scroll content origin.</summary>
    internal const float GridContentOffset = 9f;

    // Banded grid: only the rows intersecting the viewport are built; the rows above and below are
    // replaced by one spacer each whose height keeps the scroll extent identical to the full
    // layout. Cards are a fixed width, so every line holds the same number of cards, but a line
    // is as tall as its tallest label, so rows are not a uniform stride in mixed folders. The row
    // offsets therefore come from one full flow layout of the folder (measured after layout,
    // before paint, and keyed on everything the layout depends on); band frames then verify the
    // rows they built against that table and re-measure on any disagreement. An expanded sub-asset
    // drawer or an active rename changes a card's height, so those frames use the full layout.
    private void DrawGridViewBanded(Paper paper, Scribe.FontFile font, List<ContentItem> entries, float width, ScrollViewport vp)
    {
        if (RenameOverlay.IsActive) { DrawGridView(paper, font, entries, width); return; }
        foreach (var e in entries)
            if (e.Subs.Count > 0 && _expandedAssets.Contains(e.Guid)) { DrawGridView(paper, font, entries, width); return; }

        float cellSize = _thumbnailSize + 8f;
        var key = new ProjectGridRowTable.Key(_entriesStamp, cellSize, width, paper.DisplayFramebufferScale.Y, _showExtensions);
        if (_gridRows.IsDisabled(key)) { DrawGridView(paper, font, entries, width); return; }
        if (!_gridRows.IsValidFor(key))
        {
            // Measurement frame: the full layout once, recording every row's top and the total.
            DrawGridView(paper, font, entries, width, handle => RecordGridRows(paper, handle, key));
            _gridRowsBuilt = (entries.Count + Math.Max(1, _gridRows.Columns) - 1) / Math.Max(1, _gridRows.Columns);
            return;
        }

        var itemObjects = GridItemObjects(entries);
        int columns = _gridRows.Columns;
        var (first, last) = _gridRows.Band(vp.ScrollY, vp.Height, GridContentOffset);
        var (topH, botH) = _gridRows.Spacers(first, last);
        if (topH > 0f)
            paper.Box("proj_grid_vtop").Width(UnitValue.Stretch()).Height(topH).IsNotInteractable();

        _gridRowsBuilt = last >= first ? last - first + 1 : 0;
        using (paper.Row("proj_grid_wrap").Width(UnitValue.Stretch()).Height(UnitValue.Auto)
            .WrapContent().RowBetween(GridGapY).ColBetween(GridGapX)
            .OnPostLayout((this, key, first), static (cap, handle, rect) => cap.Item1.VerifyGridRows(handle.Owner, handle, cap.key, cap.first))
            .Enter())
        {
            int start = first * columns, end = Math.Min(entries.Count, (last + 1) * columns);
            for (int i = start; i < end; i++)
                DrawGridItem(paper, font, UiId.Cat("proj_gc_", i), entries[i], i, itemObjects, cellSize);
        }

        if (botH > 0f)
            paper.Box("proj_grid_vbot").Width(UnitValue.Stretch()).Height(botH).IsNotInteractable();
    }

    /// <summary>Row tops of the wrap row's laid-out children relative to the first card, followed
    /// by the wrap's total height; returns the cards on the first line and that line's height
    /// (its tallest card). Pure bookkeeping.</summary>
    private int CollectGridRowTops(Paper paper, ElementHandle wrap, List<float> rowTops, out float firstLineHeight)
    {
        rowTops.Clear();
        firstLineHeight = 0f;
        var children = wrap.Data.ChildIndices;
        if (children == null || children.Count == 0) return 0;
        float firstY = new ElementHandle(paper, children[0]).Data.Y;
        int columns = 0;
        float lineY = firstY;
        rowTops.Add(0f);
        for (int i = 0; i < children.Count; i++)
        {
            ref var child = ref new ElementHandle(paper, children[i]).Data;
            float y = child.Y;
            if (MathF.Abs(y - firstY) < 0.5f) { columns++; firstLineHeight = MathF.Max(firstLineHeight, (float)child.LayoutHeight); }
            else if (MathF.Abs(y - lineY) >= 0.5f) { lineY = y; rowTops.Add(y - firstY); }
        }
        rowTops.Add((float)wrap.Data.LayoutHeight);
        return columns;
    }

    private void RecordGridRows(Paper paper, ElementHandle wrap, ProjectGridRowTable.Key key)
    {
        int columns = CollectGridRowTops(paper, wrap, _gridRowScratch, out float firstLineHeight);
        // The wrap layout separates lines by a gap that is absent after the last line; a band
        // ending before the last row is therefore one gap shorter than the table distance.
        float lineGap = _gridRowScratch.Count > 2 ? _gridRowScratch[1] - firstLineHeight : 0f;
        _gridRows.Set(key, columns, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_gridRowScratch), lineGap);
    }

    private void VerifyGridRows(Paper paper, ElementHandle wrap, ProjectGridRowTable.Key key, int first)
    {
        int columns = CollectGridRowTops(paper, wrap, _gridRowScratch, out _);
        var tops = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_gridRowScratch);
        float height = tops.Length > 0 ? tops[^1] : 0f;
        if (!_gridRows.Verify(key, columns, first, tops[..Math.Max(0, tops.Length - 1)], height))
            EditorApplication.Instance?.RequestContinuousRedraw(this); // re-measure next frame
    }

    private void DrawSubDrawer(Paper paper, Scribe.FontFile font, ContentItem parent, float width)
    {
        if (!_subObjectsCache.TryGetValue(parent.Guid, out var subObjects) || subObjects.Count != parent.Subs.Count
            || (subObjects.Count > 0 && !ReferenceEquals(subObjects[0], parent.Subs[0])))
        {
            subObjects = new List<object>(parent.Subs.Count);
            foreach (var sub in parent.Subs) subObjects.Add(sub);
            _subObjectsCache[parent.Guid] = subObjects;
        }

        for (int i = 0; i < parent.Subs.Count; i++)
            DrawSubThumb(paper, font, parent.Subs[i], i, subObjects);
    }

    private void DrawSubThumb(Paper paper, Scribe.FontFile font, ContentItem sub, int idx, List<object> subObjects)
    {
        var style = AssetTypeStyles.For(Path.GetExtension(sub.Name), sub.TypeLabel);
        bool isSelected = Selection.IsSelected(sub);
        bool isCut = IsClipboardCutItem(sub);
        Color selectionFill = Origami.Current.SelectionBackground(_contentSelectionFocused);
        var contentStyle = Origami.Current.ProjectContent;
        float cellSize = _thumbnailSize + 8f;
        float thumbSize = cellSize - 8f;

        using (paper.Column(UiId.Cat("proj_sub_", sub.Guid)).Width(cellSize).Height(UnitValue.Auto)
            .BackgroundColor(contentStyle?.SubAssetBackground ?? Color.FromArgb(20, EditorTheme.Accent))
            .OnClick((sub, idx, subObjects), (cap, e) =>
            {
                e.StopPropagation();
                bool ctrl = _paper?.IsKeyDown(PaperKey.LeftControl) == true || _paper?.IsKeyDown(PaperKey.RightControl) == true;
                bool shift = _paper?.IsKeyDown(PaperKey.LeftShift) == true || _paper?.IsKeyDown(PaperKey.RightShift) == true;
                Selection.HandleListClick(cap.Item1, (IReadOnlyList<object>)cap.Item3, cap.Item2, ctrl, shift);
            })
            .OnDoubleClick(sub, (it, _) => OpenAsset(it))
            .OnDragStart(sub, (s, _) =>
            {
                var db = EditorAssetBackend.Instance;
                Type? subType = db?.GetSubAssets(s.ParentGuid).FirstOrDefault(x => x.Guid == s.Guid)?.Type;
                DragDrop.StartDrag(new AssetDragPayload(s.Guid, s.Name, subType));
            })
            .Enter())
        {
            var thumbTex = EditorAssetBackend.Instance?.GetThumbnailTexture(sub.Guid);
            if (thumbTex != null)
            {
                var thumbnail = paper.Box(UiId.Cat("proj_subth_", sub.Guid))
                    // Keep the expanded sub-asset thumbnail's retained draw identical to the
                    // normal Unity grid path; the cut state is carried by its icon and label tint.
                    .Margin(4, 4, 4, 0).OnPostLayout((handle, _) => DrawThumbnailTile(paper, ref handle, thumbTex, isSelected));
                if (thumbSize == 42f) thumbnail.Width(42).Height(42);
                else thumbnail.Width(thumbSize).Height(thumbSize);
            }
            else
            {
                var thumbnail = paper.Box(UiId.Cat("proj_subth_", sub.Guid)).Margin(4, 4, 4, 0);
                if (thumbSize == 42f) thumbnail.Width(42).Height(42);
                else thumbnail.Width(thumbSize).Height(thumbSize);
                thumbnail.Margin(UnitValue.StretchOne, UnitValue.StretchOne, 0, 0)
                    .Icon(paper, style.Icon, GridCellStyle.AssetIconTint(style.IconColor, isSelected, isCut), size: MathF.Min(20f, thumbSize * 0.5f));
            }

            // Unity 7 draws the normal grid label with isHover:false. Selection highlights
            // the label, while ordinary pointer hover stays visually neutral.
            var label = paper.Box(UiId.Cat("proj_subnm_", sub.Guid))
                .Width(UnitValue.Stretch()).Height(GridCellStyle.LabelHeight).Margin(3, 3, 4, 6).Clip().Tooltip(sub.Name);
            if (isSelected)
                label.BackgroundColor(contentStyle?.SelectionBackground ?? selectionFill);
            label.Text(sub.Name, font).TextColor(isCut ? EditorTheme.WithAlpha(isSelected
                    ? contentStyle?.SelectedText ?? Origami.Current.SelectionText(_contentSelectionFocused)
                    : contentStyle?.SubAssetText ?? EditorTheme.AccentText, 150) : isSelected
                    ? contentStyle?.SelectedText ?? Origami.Current.SelectionText(_contentSelectionFocused)
                    : contentStyle?.SubAssetText ?? EditorTheme.AccentText)
                .FontSize(10f).Alignment(TextAlignment.MiddleCenter).TextTruncate();

            if (sub.Subs.Count > 0)
            {
                bool expanded = _expandedAssets.Contains(sub.Guid);
                paper.Box(UiId.Cat("proj_sub_expand_", sub.Guid)).PositionType(PositionType.SelfDirected)
                    .Position(cellSize - 22, 2).Size(16, 16).StopEventPropagation()
                    .OnClick(sub.Guid, (guid, _) => ToggleSubAssetExpansion(guid))
                    .Icon(paper, ProjectSubAssetDisclosureIcons.Get(expanded, paper.DpiScale), Color.White, size: 16f);
            }

            BuildItemContextMenu(paper, UiId.Cat("proj_sub_ctx_", sub.Guid), sub);
        }
    }

    private static readonly object s_pingPaintSource = new();

    /// <summary>Unity's ProjectBrowser draws the preview square and applies its selection tint to
    /// the image. Keep this as one versioned draw so thumbnail replacement or selection invalidates
    /// the retained region without adding a rounded card/border around the preview.</summary>
    private static void DrawThumbnailTile(Paper paper, ref ElementHandle handle, Runtime.Resources.Texture2D thumbTex, bool selected)
        => DrawThumbnailTile(paper, ref handle, thumbTex, selected, cut: false);

    private static void DrawThumbnailTile(Paper paper, ref ElementHandle handle, Runtime.Resources.Texture2D thumbTex,
        bool selected, bool cut)
    {
        Color32 tint = GridCellStyle.ImageTint(selected, cut);
        ulong version = GridCellStyle.ImagePaintVersion(selected) ^ (cut ? 0xC17UL : 0UL);
        paper.DrawVersioned(ref handle, "project.thumb", version, 0, thumbTex, null, (canvas, r) =>
        {
            float x = (float)r.Min.X, y = (float)r.Min.Y, w = (float)r.Size.X, h = (float)r.Size.Y;
            canvas.DrawImage(thumbTex, x, y, w, h, tint);
        });
    }

    private void DrawGridItem(Paper paper, Scribe.FontFile font, string id, ContentItem item,
        int idx, List<object> itemObjects, float cellSize)
    {
        bool isSelected = Selection.IsSelected(item);
        bool isCut = IsClipboardCutItem(item);
        bool isSubAsset = item.IsSubAsset;
        bool isPinged = item.Guid != Guid.Empty && item.Guid == Selection.PingedGuid;
        bool isFolderDropTarget = item.IsFolder && _dragHoverFolder == item.RelativePath
            && (DragDrop.IsDraggingType<GameObjectDragPayload>()
                || (DragDrop.IsDraggingType<AssetDragPayload>() && CanAcceptAssetDropInto(item.RelativePath)));
        Color selectionFill = Origami.Current.SelectionBackground(_contentSelectionFocused);
        var contentStyle = Origami.Current.ProjectContent;
        _gridCardsBuilt++;

        using (paper.Column(id)
            .Width(cellSize).Height(UnitValue.Auto)
            .BackgroundColor(isSubAsset
                ? contentStyle?.SubAssetBackground ?? Color.FromArgb(20, EditorTheme.Accent)
                : Color.Transparent)
            .BorderColor(isSelected && _contentSelectionFocused
                ? contentStyle?.FocusBorder ?? Color.Transparent : Color.Transparent)
            .BorderWidth(isSelected && _contentSelectionFocused ? 1f : 0f)
            .OnClick((item, idx, itemObjects), (cap, e) =>
            {
                e.StopPropagation();
                bool ctrl = _paper?.IsKeyDown(PaperKey.LeftControl) == true || _paper?.IsKeyDown(PaperKey.RightControl) == true;
                bool shift = _paper?.IsKeyDown(PaperKey.LeftShift) == true || _paper?.IsKeyDown(PaperKey.RightShift) == true;
                Selection.HandleListClick(cap.Item1, (IReadOnlyList<object>)cap.Item3, cap.Item2, ctrl, shift);
            })
            .OnDoubleClick(item, (it, _) => OpenAsset(it))
            .OnDragStart(item, (it, _) =>
            {
                if (it.IsSubAsset && it.Guid != Guid.Empty)
                {
                    var db = EditorAssetBackend.Instance;
                    Type? subType = db?.GetSubAssets(it.ParentGuid).FirstOrDefault(s => s.Guid == it.Guid)?.Type;
                    DragDrop.StartDrag(new AssetDragPayload(it.Guid, it.Name, subType));
                    return;
                }

                var payload = BuildAssetDragPayload(it);
                if (payload != null) DragDrop.StartDrag(payload);
            })
            .OnHover(item, (it, _) =>
            {
                if (!it.IsFolder) return;
                if (DragDrop.IsDragging || DragDrop.IsDropFrame) _dragHoverFolderNext = it.RelativePath;
            })
            .OnPostLayout((handle, rect) =>
            {
                if (!isPinged) return;
                // Alpha sampled at build time so the versioned draw's inputs are exact: the ping
                // animation advances by rebuilding each frame, and the region recaptures only while
                // the alpha actually changes.
                float alpha = Selection.GetPingAlpha();
                paper.DrawVersioned(ref handle, "project.ping", unchecked((uint)BitConverter.SingleToInt32Bits(alpha)), 0, s_pingPaintSource, null, (canvas, r) =>
                {
                    if (alpha <= 0f) return;
                    int fillA = (int)(alpha * 60);
                    int borderA = (int)(alpha * 200);
                    var fillColor = Color.FromArgb(fillA, 255, 220, 50);
                    var borderColor = Color.FromArgb(borderA, 255, 200, 0);
                    float x = (float)r.Min.X, y = (float)r.Min.Y;
                    float w = (float)r.Size.X, h = (float)r.Size.Y;
                    canvas.RoundedRectFilled(x, y, w, h, 4, 4, 4, 4, fillColor);
                    canvas.SetStrokeColor(borderColor);
                    canvas.SetStrokeWidth(2f);
                    canvas.BeginPath();
                    canvas.RoundedRect(x + 1, y + 1, w - 2, h - 2, 3, 3, 3, 3);
                    canvas.Stroke();
                });
            })
            .Enter())
        {
            bool hasSubs = item.Subs.Count > 0;
            var style = item.IsFolder
                ? FolderStyle(item.RelativePath)
                : ResolveAssetTypeStyle(item);

            // Thumbnail area
            var thumbTex = EditorAssetBackend.Instance?.GetThumbnailTexture(item.Guid);
            if (thumbTex != null)
            {
                paper.Box(UiId.Underscore(id, "t"))
                    .Width(cellSize - 8).Height(cellSize - 8)
                    .Margin(4, 4, 4, 0)
                    .BackgroundColor(contentStyle?.ThumbnailBackground ?? Color.Transparent)
                    .OnPostLayout((handle, rect) => DrawThumbnailTile(paper, ref handle, thumbTex, isSelected, isCut));
            }
            else
            {
                float tileSz = cellSize - 8;
                var tile = paper.Box(UiId.Underscore(id, "t")).Width(tileSz).Height(tileSz).Margin(4, 4, 4, 0);

                if (style.Bare)
                {
                    // Folders use the same unboxed object icon treatment as Unity's grid.
                    tile.Icon(paper, style.Icon, GridCellStyle.AssetIconTint(style.IconColor, isSelected, isCut), size: tileSz * 0.62f);
                }
                else if (style.Badge != null)
                {
                    tile.Text(style.Badge, EditorTheme.FontMono ?? font).TextColor(GridCellStyle.AssetIconTint(style.Color, isSelected, isCut))
                        .FontSize(tileSz * 0.4f).Alignment(TextAlignment.MiddleCenter);
                }
                else
                    tile.Icon(paper, style.Icon, GridCellStyle.AssetIconTint(style.IconColor, isSelected, isCut), size: tileSz * 0.5f);
            }

            // Sub-asset disclosure control: the small expand/collapse texture (14x16) is kept
            // centered in the 16x16 hit target.
            if (hasSubs)
            {
                bool expanded = _expandedAssets.Contains(item.Guid);
                paper.Box(UiId.Underscore(id, "sb")).PositionType(PositionType.SelfDirected).Position(cellSize - 22, 2)
                    .Size(16, 16)
                    .StopEventPropagation()
                    .OnClick(item.Guid, (guid, _) => ToggleSubAssetExpansion(guid))
                    .Icon(paper, ProjectSubAssetDisclosureIcons.Get(expanded, paper.DpiScale), Color.White, size: 16f);
            }

            // Unity's ProjectBrowserGridLabel is a 14px, 10px-font, vertically centered band with
            // ellipsis below the preview. Ordinary browsing paints only selection; valid folder
            // drop targets use the active label fill rather than a full-cell border overlay.
            if (RenameOverlay.IsRenaming(UiId.Underscore("proj_asset", item.RelativePath)))
            {
                RenameOverlay.Draw(paper, UiId.Underscore(id, "rename"), RenameOverlay.Position.Bottom);
            }
            else
            {
                var label = paper.Box(UiId.Underscore(id, "l"))
                    .Width(UnitValue.Stretch()).Height(GridCellStyle.LabelHeight)
                    .Margin(3, 3, 4, 6).Tooltip(item.Name);
                if (isSelected)
                    label.BackgroundColor(contentStyle?.SelectionBackground ?? selectionFill);
                else if (isFolderDropTarget)
                    label.BackgroundColor(contentStyle?.DropTargetBackground ?? EditorTheme.Hover);

                Color labelColor = isSelected
                    ? contentStyle?.SelectedText ?? Origami.Current.SelectionText(_contentSelectionFocused)
                    : isSubAsset ? contentStyle?.SubAssetText ?? EditorTheme.AccentText
                    : contentStyle?.LabelText ?? EditorTheme.Ink400;
                if (isCut) labelColor = EditorTheme.WithAlpha(labelColor, 150);
                string displayName = DisplayName(item);
                if (thumbTex != null && !item.IsFolder && style.TypeName != "Texture2D" && style.Icon != null)
                {
                    // Unity's ObjectListArea adds the asset type icon beside grid labels when a
                    // preview exists, except for Texture2D assets.
                    using (label.Enter())
                    {
                        Origami.Label(paper, UiId.Underscore(id, "label_content"), displayName)
                            .Width(cellSize - 6f).Height(GridCellStyle.LabelHeight).FontSize(10f)
                            .TextColor(labelColor).AlignCenter().Padding(0, 0).IconGap(2f).Ellipsis()
                            .LeadingIcon(style.Icon, 12f).Show();
                    }
                }
                else
                {
                    label.Text(displayName, EditorTheme.FontMedium ?? font)
                        .TextColor(labelColor).FontSize(10f).Alignment(TextAlignment.MiddleCenter).TextTruncate();
                }
            }

            BuildItemContextMenu(paper, UiId.Underscore(id, "ctx"), item);
        }
    }

    // ================================================================
    //  Content Item Helpers
    // ================================================================

    internal long ComputeContentCacheStamp(EditorAssetBackend db)
        => ((long)db.FolderIndexVersion << 32)
           ^ ((long)db.LabelIndexVersion * 0x9E3779B1L)
           ^ ((long)db.ImportLogIndexVersion * 0x165667B1L)
           ^ (uint)_currentFolder.GetHashCode()
           ^ ((long)_searchText.GetHashCode() << 1)
           ^ ((long)_sortBy << 16)
           ^ (_showHidden ? 1L << 20 : 0)
           ^ (_packageVisibilityRevision * 0xC2B2AE35L)
           ^ (_groupByType ? 1L << 21 : 0)
           ^ ((long)_searchScope << 60)
           ^ ((long)VirtualContentItems.Count << 22)
           ^ (AssetCreationVersion * 0x85EBCA77L);

    private long ComputeFolderTreeStamp()
    {
        RefreshPackageVisibility();
        var db = EditorAssetBackend.Instance;
        int packages = 0;
        var project = Project.Current;
        if (project != null)
            packages = PackageManager.PeekCached(project)?.Count ?? 0;
        return ((long)(db?.FolderIndexVersion ?? 0) << 32) ^ (uint)packages ^ (_packageVisibilityRevision * 0xC2B2AE35L);
    }

    private IEnumerable<(ContentItem item, List<ContentItem> subs)> SortUnits(List<(ContentItem item, List<ContentItem> subs)> units)
    {
        IEnumerable<(ContentItem item, List<ContentItem> subs)> sorted = _sortBy switch
        {
            SortMode.Type     => units.OrderBy(u => u.item.TypeLabel, StringComparer.OrdinalIgnoreCase).ThenBy(u => u.item.Name, StringComparer.OrdinalIgnoreCase),
            SortMode.Size     => units.OrderByDescending(u => u.item.Size),
            SortMode.Modified => units.OrderByDescending(u => u.item.Modified),
            _                 => units.OrderBy(u => u.item.Name, StringComparer.OrdinalIgnoreCase),
        };
        if (_groupByType && _sortBy != SortMode.Type)
            sorted = sorted.OrderBy(u => u.item.TypeLabel, StringComparer.OrdinalIgnoreCase);
        return sorted;
    }

    /// <summary>
    /// Flat search over cached folders, main assets and independently matching sub-assets.
    /// Each result retains its own identity; unmatched parents/siblings are not injected.
    /// Rebuilt only when the content-cache inputs change, never by scanning disk per frame.
    /// </summary>
    private List<ContentItem> SearchAllAssets(EditorAssetBackend db, SearchQuery query)
    {
        var items = new List<ContentItem>();
        foreach (var folder in db.GetAllFolders())
        {
            if (!IsProjectPackagePathVisible(folder.RelativePath)) continue;
            if (!IsInSearchScope(folder.RelativePath)) continue;
            if (!_showHidden && folder.Name.StartsWith('.')) continue;
            string typeLabel = IsPackageRoot(folder.RelativePath) ? "Package" : "Folder";
            var folderEntry = db.GetEntry(folder.RelativePath);
            if (!query.MatchesImportLog(folderEntry?.ImportLogFlags ?? AssetImportLogFlags.None)) continue;
            if (!query.Matches(folder.Name, typeLabel, folderEntry?.Labels)) continue;
            items.Add(new ContentItem
            {
                Name = folder.Name, RelativePath = folder.RelativePath, IsFolder = true,
                Icon = FolderNodeIcon(folder.RelativePath).Glyph, TypeLabel = typeLabel,
                Guid = folderEntry?.Guid ?? Guid.Empty,
            });
        }
        items.Sort(static (a, b) =>
        {
            int name = StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
            return name != 0 ? name : StringComparer.OrdinalIgnoreCase.Compare(a.RelativePath, b.RelativePath);
        });

        var units = new List<(ContentItem item, List<ContentItem> subs)>();
        foreach (var entry in db.GetAllEntries())
        {
            if (!IsProjectPackagePathVisible(entry.Path)) continue;
            if (entry.IsFolder) continue;
            if (!query.MatchesImportLog(entry.ImportLogFlags)) continue;
            if (string.IsNullOrEmpty(entry.Path)) continue;
            if (!IsInSearchScope(entry.Path)) continue;
            string fileName = Path.GetFileName(entry.Path);
            if (!_showHidden && fileName.StartsWith('.')) continue;
            string ext = Path.GetExtension(fileName).ToLowerInvariant();
            // Unimported assets have no MainAssetType yet; the extension's canonical type name
            // keeps t:AnimationClip etc. matching them anyway.
            string typeLabel = entry.MainAssetType?.Name
                ?? AssetTypeStyles.TypeNameForExtension(ext)
                ?? ext.TrimStart('.').ToUpperInvariant();
            if (query.Matches(fileName, typeLabel, entry.Labels, ext, entry.MainAssetType))
            {
                var item = new ContentItem
                {
                    Name = fileName, RelativePath = entry.Path,
                    Icon = GetFileIcon(ext), TypeLabel = typeLabel, Guid = entry.Guid,
                    Modified = new DateTime(entry.LastModifiedTicks, DateTimeKind.Utc),
                };
                try
                {
                    if (TryResolveAbsoluteItemPath(entry.Path, out string abs) && File.Exists(abs))
                        item.Size = new FileInfo(abs).Length;
                }
                catch { }
                units.Add((item, item.Subs));
            }

            if (entry.SubAssets != null)
                foreach (var sub in entry.SubAssets)
                {
                    Type? subType = sub.Type;
                    string subTypeLabel = subType?.Name ?? "Unknown";
                    if (!query.Matches(sub.Name, subTypeLabel, entry.Labels, assetType: subType)) continue;
                    var item = new ContentItem
                    {
                        Name = sub.Name, RelativePath = $"{entry.Path}#{sub.Name}", IsFolder = false,
                        IsSubAsset = true, Icon = GetSubAssetIcon(subType),
                        TypeLabel = subTypeLabel, Guid = sub.Guid, ParentGuid = entry.Guid,
                        Modified = new DateTime(entry.LastModifiedTicks, DateTimeKind.Utc),
                    };
                    units.Add((item, item.Subs));
                }
        }

        foreach (var u in SortUnits(units)) items.Add(u.item);
        return items;
    }

    private List<ContentItem> GetContentEntries(EditorAssetBackend db)
    {
        RefreshPackageVisibility();
        EnsureVisiblePackageFolder();
        long stamp = ComputeContentCacheStamp(db);
        if (stamp == _entriesStamp)
            return _cachedEntries;

        // The shown folder can vanish underneath the panel (deleted or renamed outside the editor,
        // package removed). Fall back to the nearest ancestor that still exists instead of showing
        // an empty view for a path that no longer resolves; the stamp mixes in the folder so this
        // re-runs only when the index or the folder changes. Package paths are exempt: the index
        // lists them only once the package manager has resolved, and that resolve can land later
        // than the first paint.
        if (!HasSearch && _currentFolder.Length > 0 && !IsPackagesTreePath(_currentFolder) && !db.FolderExists(_currentFolder))
        {
            _currentFolder = NearestExistingAncestor(db, _currentFolder);
            stamp = ComputeContentCacheStamp(db);
        }

        // A non-empty search leaves folder browsing entirely: the whole project is searched flat
        // with Unity's filter dialect (bare words, t:Type, l:Label). The stamp above already mixes
        // in the search text, so this branch re-runs only when the query or the index changes.
        if (!string.IsNullOrWhiteSpace(_searchText))
        {
            var results = SearchAllAssets(db, SearchQuery.Parse(_searchText));
            _cachedEntries.Clear();
            _cachedEntries.AddRange(results);
            _entriesStamp = stamp;
            return _cachedEntries;
        }

        // Folders and files come from the asset database's cached index (single source of truth),
        // not per-frame filesystem calls.
        var folders = new List<ContentItem>();
        foreach (var sub in db.GetSubFolders(_currentFolder ?? ""))
        {
            if (!IsProjectPackagePathVisible(sub.RelativePath)) continue;
            if (!_showHidden && sub.Name.StartsWith('.')) continue;
            bool pkgRoot = IsPackageRoot(sub.RelativePath);
            folders.Add(new ContentItem
            {
                Name = sub.Name, RelativePath = sub.RelativePath, IsFolder = true,
                Icon = FolderNodeIcon(sub.RelativePath).Glyph,
                TypeLabel = pkgRoot ? "Package" : "Folder",
                Guid = db.PathToGuid(sub.RelativePath),
            });
        }
        folders = folders.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();

        // Files gathered as units (a top-level file plus any expanded sub-assets) so sorting keeps
        // sub-assets attached to their parent.
        var units = new List<(ContentItem item, List<ContentItem> subs)>();
        foreach (var fileRec in db.GetFolderFiles(_currentFolder ?? ""))
        {
            string fileName = fileRec.Name;
            if (!_showHidden && fileName.StartsWith('.')) continue;

            string relPath = fileRec.RelativePath;
            string ext = Path.GetExtension(fileName).ToLowerInvariant();
            var entry = db.GetEntry(relPath);
            bool hasSubAssets = entry?.SubAssets != null && entry.SubAssets.Length > 0;

            var item = new ContentItem
            {
                Name = fileName, RelativePath = relPath, IsFolder = false,
                Icon = GetFileIcon(ext),
                TypeLabel = entry?.MainAssetType?.Name
                    ?? AssetTypeStyles.TypeNameForExtension(ext)
                    ?? ext.TrimStart('.').ToUpperInvariant(),
                Guid = entry?.Guid ?? Guid.Empty, HasSubAssets = hasSubAssets,
                Size = fileRec.Size, Modified = fileRec.Modified,
            };

            // Sub-assets are ALWAYS gathered onto the parent (item.Subs); the views decide whether
            // to reveal them (grid drawer / expandable table rows) based on _expandedAssets.
            if (hasSubAssets && entry != null)
                foreach (var sub in entry.SubAssets)
                    item.Subs.Add(new ContentItem
                    {
                        Name = sub.Name, RelativePath = $"{relPath}#{sub.Name}", IsFolder = false,
                        IsSubAsset = true, Icon = GetSubAssetIcon(sub.Type),
                        TypeLabel = sub.Type?.Name ?? "Unknown", Guid = sub.Guid, ParentGuid = entry.Guid,
                    });

            units.Add((item, item.Subs));
        }

        var sorted = SortUnits(units);

        var items = new List<ContentItem>();
        items.AddRange(folders);
        items.AddRange(VirtualContentItems);
        foreach (var u in sorted) items.Add(u.item);  // subs live on item.Subs, not flattened

        _cachedEntries.Clear();
        _cachedEntries.AddRange(items);
        _entriesStamp = stamp;
        return _cachedEntries;
    }

    // Display name honouring the "Show Extensions" toggle (folders + sub-assets always show as-is).
    private string DisplayName(ContentItem item) =>
        (_showExtensions || item.IsFolder || item.IsSubAsset) ? item.Name : Path.GetFileNameWithoutExtension(item.Name);

    private static string FormatSize(long bytes)
    {
        if (bytes <= 0) return "-";
        string[] u = { "B", "KB", "MB", "GB" };
        double s = bytes; int i = 0;
        while (s >= 1024 && i < u.Length - 1) { s /= 1024; i++; }
        return $"{(i == 0 ? s.ToString("0") : s.ToString("0.#"))} {u[i]}";
    }

    private static string GetFileIcon(string ext) => EditorRegistries.GetFileIconForExtension(ext);

    /// <summary>Resolve the visual type from the asset's concrete label as well as its extension.
    /// Expanded model children have no useful extension, so their Mesh, Material and AnimationClip
    /// labels must reach the same registry used by ordinary Project rows.</summary>
    internal static AssetTypeStyle ResolveAssetTypeStyle(ContentItem item)
        => AssetTypeStyles.For(Path.GetExtension(item.Name), item.TypeLabel);

    private static string GetSubAssetIcon(Type? type)
    {
        if (type == null) return EditorIcons.File;
        if (typeof(Runtime.Resources.Mesh).IsAssignableFrom(type)) return EditorIcons.VectorSquare;
        if (typeof(Runtime.Resources.Material).IsAssignableFrom(type)) return EditorIcons.Palette;
        if (typeof(AnimationClip).IsAssignableFrom(type)) return EditorIcons.Film;
        if (typeof(Runtime.Resources.Texture2D).IsAssignableFrom(type)) return EditorIcons.FileImage;
        return EditorIcons.File;
    }

    public override bool SerializeState(System.Text.Json.Nodes.JsonObject state)
    {
        state["folder"] = _currentFolder;
        state["treeWidth"] = _treeWidth;
        state["thumbSize"] = _thumbnailSize;
        state["sortBy"] = (int)_sortBy;
        state["showExtensions"] = _showExtensions;
        state["showHidden"] = _showHidden;
        state["skipHiddenPackages"] = _skipHiddenPackages;
        state["groupByType"] = _groupByType;
        state["searchScope"] = (int)_searchScope;
        SaveOneColumnState(state);
        return true;
    }

    public override void RestoreState(System.Text.Json.Nodes.JsonObject state)
    {
        // A folder deleted since last session just renders empty; crumbs still navigate back up.
        _currentFolder = state["folder"]?.GetValue<string>() ?? _currentFolder;
        _treeWidth = Math.Clamp(state["treeWidth"]?.GetValue<float>() ?? _treeWidth, 120f, 400f);
        _thumbnailSize = Math.Clamp(state["thumbSize"]?.GetValue<float>() ?? _thumbnailSize, 20f, 128f);
        if (state["sortBy"]?.GetValue<int>() is int sort && sort >= 0 && sort <= (int)SortMode.Modified)
            _sortBy = (SortMode)sort;
        _showExtensions = state["showExtensions"]?.GetValue<bool>() ?? _showExtensions;
        _showHidden = state["showHidden"]?.GetValue<bool>() ?? _showHidden;
        SetSkipHiddenPackages(state["skipHiddenPackages"]?.GetValue<bool>() ?? _skipHiddenPackages);
        _groupByType = state["groupByType"]?.GetValue<bool>() ?? _groupByType;
        if (state["searchScope"]?.GetValue<int>() is int scope && scope >= 0 && scope <= (int)ProjectSearchScope.CurrentFolder)
            _searchScope = (ProjectSearchScope)scope;
        RestoreOneColumnState(state);
    }
}

/// <summary>
/// Represents a single item (file or folder) in the Project panel content view.
/// </summary>
public class ContentItem
{
    public string Name = "";
    public string RelativePath = "";
    public bool IsFolder;
    public bool IsSubAsset;
    public string Icon = "";
    public string TypeLabel = "";
    public Guid Guid;
    public Guid ParentGuid; // For sub-assets: the parent file's GUID
    public bool HasSubAssets; // True if this file has expandable sub-assets
    public long Size;         // File size in bytes (0 for folders/virtual)
    public DateTime Modified; // Last write time (UTC)
    public List<ContentItem> Subs = new(); // Sub-assets of this file (populated for both views)

    public override bool Equals(object? obj) => obj is ContentItem c && c.Guid == Guid && c.RelativePath == RelativePath;
    public override int GetHashCode() => Guid != Guid.Empty ? Guid.GetHashCode() : RelativePath.GetHashCode();
}
