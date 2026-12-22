using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;
using XEngine.Editor.Core;
using XEngine.Editor.GUI.Popups;
using XEngine.Editor.GUI.Registries;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Packages;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;
using XEngine.Vector;
using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI.Panels;

internal enum ProjectLayout { OneColumn = 1, TwoColumns = 2 }

public partial class ProjectPanel
{
    private ProjectLayout _layout = ProjectLayout.TwoColumns;
    internal bool ShowThumbnailSlider => _layout == ProjectLayout.TwoColumns || HasSearch;
    private readonly List<TreeNode> _oneColumnNodes = new();
    private readonly HashSet<TreeNode> _oneColumnNodeSet = new();
    private readonly List<object> _oneColumnVisibleItems = new();
    private readonly Dictionary<string, bool> _oneColumnExpanded = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> _oneColumnResolved = new(StringComparer.Ordinal);
    private readonly ProjectAssetRevisionObserver _oneColumnMetadata = new();
    private Project? _oneColumnProject;
    private string? _oneColumnStateRoot;
    private IReadOnlyList<ResolvedPackage>? _oneColumnPackages;
    private long _oneColumnRevision = -1;
    private long _oneColumnCreationVersion = -1;
    private long _oneColumnPackageVisibilityRevision = -1;
    private int _oneColumnFolderVersion = -1;
    private bool _oneColumnInitializing, _oneColumnHidden, _oneColumnExtensions, _oneColumnGroup;
    private SortMode _oneColumnSort;
    private HierarchyRowIndex? _oneColumnIndex;
    private TreeBuilder? _oneColumnTree;
    private Paper? _oneColumnPaper;
    private bool _oneColumnWasSearching;
    private long _oneColumnSelectionVersion = -1;
    private Guid _oneColumnPingGuid;
    private long _oneColumnPingVersion = -1;
    private string? _oneColumnRangeAnchor;

    internal void SetLayout(ProjectLayout layout)
    {
        if (layout is not (ProjectLayout.OneColumn or ProjectLayout.TwoColumns) || layout == _layout) return;
        EndOwnedProjectRename();
        _layout = layout;
        _oneColumnSelectionVersion = -1;
        _oneColumnPingGuid = Guid.Empty;
        _oneColumnPingVersion = -1;
        EditorApplication.Instance?.InvalidateSurface(EditorSurfaceDirtyReason.AssetData);
    }

    private void EndOwnedProjectRename()
    {
        CancelSavedSearchRename();
        if (!RenameOverlay.IsActive) return;
        foreach (var node in _oneColumnNodes)
            if (node.UserData is ContentItem item && RenameOverlay.IsRenaming("proj_asset_" + item.RelativePath))
            { RenameOverlay.EndEditing(true); return; }
        foreach (var item in _cachedEntries)
            if (RenameOverlay.IsRenaming("proj_asset_" + item.RelativePath))
            { RenameOverlay.EndEditing(true); return; }
        foreach (var node in _folderTreeNodes)
            if (node.UserData is string path && RenameOverlay.IsRenaming("proj_folder_" + path))
            { RenameOverlay.EndEditing(true); return; }
    }

    private void DrawOneColumnLayout(Paper paper, Scribe.FontFile font, List<ContentItem> entries, float width, float height)
    {
        if (HasSearch)
        {
            _oneColumnWasSearching = true;
            DrawSearchScopeToolbar(paper, width);
            DrawContent(paper, font, entries, width, Math.Max(0, height - EditorToolbar.Height - FooterHeight));
        }
        else DrawOneColumnTree(paper, font, width, Math.Max(0, height - FooterHeight));
        DrawFooter(paper, font, entries, width);
    }

    internal IReadOnlyList<TreeNode> RebuildOneColumnIfNeeded()
    {
        RefreshPackageVisibility();
        var project = Project.Current;
        var db = EditorAssetBackend.Instance;
        if (project == null || db?.IsForProject(project) != true) db = null;
        _oneColumnMetadata.Bind(db);
        var packages = project != null ? PackageManager.PeekCached(project) : null;
        if (db != null && !ReferenceEquals(packages, _oneColumnPackages))
            db.InvalidateFolderIndex();
        int version = db?.FolderIndexVersion ?? -1;
        bool initializing = db?.IsInitializing == true;
        if (_oneColumnRevision == _oneColumnMetadata.Revision && _oneColumnFolderVersion == version
            && _oneColumnPackageVisibilityRevision == _packageVisibilityRevision
            && _oneColumnCreationVersion == AssetCreationVersion
            && ReferenceEquals(project, _oneColumnProject) && ReferenceEquals(packages, _oneColumnPackages)
            && initializing == _oneColumnInitializing && _showHidden == _oneColumnHidden
            && _showExtensions == _oneColumnExtensions && _sortBy == _oneColumnSort && _groupByType == _oneColumnGroup)
            return _oneColumnNodes;

        if (_oneColumnStateRoot != null && !string.Equals(project?.RootPath, _oneColumnStateRoot, StringComparison.OrdinalIgnoreCase))
        {
            _oneColumnExpanded.Clear();
            _oneColumnRangeAnchor = null;
        }
        _oneColumnStateRoot = project?.RootPath;
        _oneColumnNodes.Clear(); _oneColumnNodeSet.Clear();
        AddOneColumnFolder(db, "", "Assets", 0);
        AddOneColumnFolder(db, "Packages", "Packages", 0);
        foreach (var node in _oneColumnNodes) _oneColumnNodeSet.Add(node);
        // Keep expansion state bounded to the current database, without reusing a deleted
        // asset's path identity for an unrelated replacement. Reimports keep stable GUID keys.
        if (db != null && !initializing && packages != null)
        {
            var present = new HashSet<string>(StringComparer.Ordinal);
            foreach (var node in _oneColumnNodes) present.Add(node.Id);
            var stale = new List<string>();
            foreach (var id in _oneColumnExpanded.Keys)
                if (!present.Contains(id) && !RetainHiddenPackageExpansion(db, id)) stale.Add(id);
            foreach (var id in stale) _oneColumnExpanded.Remove(id);
        }
        _oneColumnIndex = _oneColumnNodes.Count <= HierarchyRowIndex.MaxNodes
            ? new HierarchyRowIndex(_oneColumnNodes, _oneColumnExpanded, _oneColumnResolved) : null;
        _oneColumnProject = project; _oneColumnPackages = packages;
        _oneColumnRevision = _oneColumnMetadata.Revision; _oneColumnFolderVersion = db?.FolderIndexVersion ?? -1;
        _oneColumnCreationVersion = AssetCreationVersion;
        _oneColumnPackageVisibilityRevision = _packageVisibilityRevision;
        _oneColumnInitializing = initializing; _oneColumnHidden = _showHidden; _oneColumnExtensions = _showExtensions;
        _oneColumnSort = _sortBy; _oneColumnGroup = _groupByType; _oneColumnSelectionVersion = -1;
        _oneColumnPingGuid = Guid.Empty;
        _oneColumnPingVersion = -1;
        return _oneColumnNodes;
    }

    private void AddOneColumnFolder(EditorAssetBackend? db, string path, string name, int depth)
    {
        var item = new ContentItem { Name = name, RelativePath = path, IsFolder = true,
            Guid = db?.PathToGuid(path) ?? Guid.Empty, Icon = FolderNodeIcon(path).Glyph,
            TypeLabel = IsPackageRoot(path) ? "Package" : "Folder" };
        var node = NewOneColumnNode(item, depth);
        node.DefaultExpanded = depth == 0 && path.Length == 0;
        int begin = _oneColumnNodes.Count;
        if (db != null)
        {
            var folders = new List<EditorAssetBackend.FolderRecord>();
            foreach (var folder in db.GetSubFolders(path))
                if ((_showHidden || !folder.Name.StartsWith('.')) && IsProjectPackagePathVisible(folder.RelativePath)) folders.Add(folder);
            folders.Sort(static (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
            foreach (var folder in folders) AddOneColumnFolder(db, folder.RelativePath, folder.Name, depth + 1);
            for (int i = 0; i < VirtualContentItems.Count; i++)
            {
                var pending = VirtualContentItems[i];
                if ((Path.GetDirectoryName(pending.RelativePath)?.Replace('\\', '/') ?? "") == path)
                    NewOneColumnNode(pending, depth + 1);
            }
            var files = new List<ContentItem>();
            foreach (var file in db.GetFolderFiles(path))
            {
                if (!_showHidden && file.Name.StartsWith('.')) continue;
                var entry = db.GetEntry(file.RelativePath);
                string ext = Path.GetExtension(file.Name);
                var content = new ContentItem { Name = file.Name, RelativePath = file.RelativePath,
                    Guid = entry?.Guid ?? Guid.Empty, Icon = GetFileIcon(ext), Size = file.Size, Modified = file.Modified,
                    TypeLabel = entry?.MainAssetType?.Name ?? AssetTypeStyles.TypeNameForExtension(ext) ?? ext.TrimStart('.'),
                    HasSubAssets = entry?.SubAssets is { Length: > 0 } };
                if (entry?.SubAssets != null)
                    foreach (var sub in entry.SubAssets)
                        content.Subs.Add(new ContentItem { Name = sub.Name, RelativePath = file.RelativePath + "#" + sub.Name,
                            Guid = sub.Guid, ParentGuid = content.Guid, IsSubAsset = true,
                            Icon = GetSubAssetIcon(sub.Type), TypeLabel = sub.Type?.Name ?? "Unknown" });
                files.Add(content);
            }
            files.Sort(CompareOneColumnFiles);
            foreach (var file in files)
            {
                var fileNode = NewOneColumnNode(file, depth + 1); fileNode.HasChildren = file.Subs.Count > 0;
                for (int i = 0; i < file.Subs.Count; i++) NewOneColumnNode(file.Subs[i], depth + 2, i);
            }
        }
        node.HasChildren = _oneColumnNodes.Count > begin;
    }

    private TreeNode NewOneColumnNode(ContentItem item, int depth, int subIndex = -1)
    {
        var node = new TreeNode { Id = item.Guid != Guid.Empty ? "asset:" + item.Guid.ToString("N")
                : "path:" + item.RelativePath + (subIndex >= 0 ? ":" + subIndex : ""),
            Label = DisplayName(item), UserData = item, Depth = depth };
        _oneColumnNodes.Add(node); return node;
    }

    private int CompareOneColumnFiles(ContentItem a, ContentItem b)
    {
        int order = _sortBy switch { SortMode.Size => b.Size.CompareTo(a.Size), SortMode.Modified => b.Modified.CompareTo(a.Modified),
            SortMode.Type => StringComparer.OrdinalIgnoreCase.Compare(a.TypeLabel, b.TypeLabel), _ => 0 };
        if (_groupByType && _sortBy != SortMode.Type) order = StringComparer.OrdinalIgnoreCase.Compare(a.TypeLabel, b.TypeLabel);
        return order != 0 ? order : StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
    }

    private void DrawOneColumnTree(Paper paper, Scribe.FontFile font, float width, float height)
    {
        RebuildOneColumnIfNeeded();
        if (_oneColumnTree == null || !ReferenceEquals(_oneColumnPaper, paper))
        {
            _oneColumnTree?.Dispose(); _oneColumnPaper = paper;
            _oneColumnTree = Origami.Tree(paper, "proj_one_tree", width, height)
                .RowHeight(16).BaseIndent(2).IndentSize(14).ArrowWidth(11).TopPadding(4).Padding(4)
                .ThemeFoldoutIcons().MultiSelect().ExpandStateStore(_oneColumnExpanded)
                .IsSelected(static n => n.UserData is ContentItem item && Selection.IsSelected(item))
                .OnSelectModified((e, ctrl, shift) => SelectOneColumnNode(e.Node, ctrl, shift))
                .OnDoubleClick(ActivateOneColumnNode).OnRightClick(ContextOneColumnNode)
                .CanDrag(static n => n.UserData is ContentItem { Guid: var guid } && guid != Guid.Empty)
                .OnDragStart(DragOneColumnNode)
                .OnHover((n, _) => { if (n.UserData is ContentItem { IsFolder: true } item && (DragDrop.IsDragging || DragDrop.IsDropFrame)) _dragHoverFolderNext = item.RelativePath; })
                .IsPinged(static n => n.UserData is ContentItem { Guid: var guid } && guid != Guid.Empty && guid == Selection.PingedGuid)
                .PingAlpha(Selection.GetPingAlpha).CustomRowContent(DrawOneColumnRow);
        }
        using (paper.Column("proj_one_body").Size(width, height).Clip().TabIndex(0)
            .OnPress(paper, static (p, e) => p.SetFocus(e.Source))
            .OnClick(0, (_, _) => Selection.Clear()).Enter())
        {
            BuildBackgroundContextMenu(paper, "proj_one_bg_ctx");
            bool searchHandoff = AcceptOneColumnSearchFocus(paper);
            if (DragDrop.IsDragging || DragDrop.IsDropFrame) _contentBgHovered = paper.IsParentHovered;
            if (DragDrop.IsDragging && paper.IsParentHovered)
            {
                string target = _dragHoverFolder ?? _currentFolder;
                DragDrop.SetVisualMode(paper, DragDrop.Payload switch
                { AssetDragPayload => CanAcceptAssetDropInto(target) ? DragVisualMode.Move : DragVisualMode.Rejected,
                    GameObjectDragPayload => IsPackagesTreePath(target) ? DragVisualMode.Rejected : DragVisualMode.Copy,
                    _ => DragVisualMode.Rejected });
            }
            _contentSelectionFocused = EditorSelectionPresentation.IsFocused(paper);
            if (_oneColumnWasSearching && !_toolbarSearchFocused && !paper.WantsCaptureKeyboard) paper.SetFocus(paper.CurrentParent);
            if (_oneColumnWasSearching || _oneColumnSelectionVersion != Selection.ChangeVersion)
            { RevealOneColumnSelection(); _oneColumnWasSearching = false; _oneColumnSelectionVersion = Selection.ChangeVersion; }
            if (_oneColumnPingGuid != Selection.PingedGuid || _oneColumnPingVersion != Selection.PingVersion)
            {
                var ping = Selection.PingedGuid;
                if (ping == Guid.Empty) { _oneColumnPingGuid = Guid.Empty; _oneColumnPingVersion = Selection.PingVersion; }
                else
                    for (int i = 0; i < _oneColumnNodes.Count; i++)
                        if (_oneColumnNodes[i].UserData is ContentItem item && item.Guid == ping)
                        { RevealOneColumnNode(i); _oneColumnPingGuid = ping; _oneColumnPingVersion = Selection.PingVersion; break; }
            }
            AttachPaintRegion(paper, ref _treePaintRegion);
            _oneColumnTree.Nodes(_oneColumnNodes).RowIndex(_oneColumnIndex).Size(width, height).SelectionFocused(_contentSelectionFocused).Show();
            if (!searchHandoff && paper.IsParentFocusWithin && !paper.WantsCaptureKeyboard) HandleOneColumnKeyboard(paper);
        }
    }

    private void HandleOneColumnKeyboard(Paper paper)
    {
        bool control = paper.IsKeyDown(PaperKey.LeftControl) || paper.IsKeyDown(PaperKey.RightControl);
        if (paper.IsKeyPressed(PaperKey.Delete)) { DeleteSelectedItems(); return; }
        if (control && paper.IsKeyPressed(PaperKey.D)) { DuplicateSelectedItems(); return; }
        if (control && paper.IsKeyPressed(PaperKey.A))
        {
            Selection.Clear();
            if (_oneColumnIndex != null)
                for (int i = 0; i < _oneColumnIndex.Count; i++) Selection.AddToSelection(_oneColumnNodes[_oneColumnIndex.GetNodeIndex(i)].UserData!);
            return;
        }
        if (!(paper.IsKeyPressedOrRepeating(PaperKey.Up) || paper.IsKeyPressedOrRepeating(PaperKey.Down)
            || paper.IsKeyPressedOrRepeating(PaperKey.Left) || paper.IsKeyPressedOrRepeating(PaperKey.Right)
            || paper.IsKeyPressed(PaperKey.Home) || paper.IsKeyPressed(PaperKey.End)
            || paper.IsKeyPressed(PaperKey.Enter) || paper.IsKeyPressed(PaperKey.F2))) return;
        var index = _oneColumnIndex;
        if (index == null || index.Count == 0) return;
        int selected = -1;
        var active = Selection.GetActiveAs<ContentItem>();
        for (int i = 0; i < _oneColumnNodes.Count; i++)
            if (_oneColumnNodes[i].UserData is ContentItem item && IsActiveSearchResult(item, Selection.ActiveObject)) { selected = i; active = item; break; }
        int rank = selected >= 0 ? index.GetVisibleRank(selected) : -1, next = rank;
        if (paper.IsKeyPressedOrRepeating(PaperKey.Down)) next = Math.Clamp(rank + 1, 0, index.Count - 1);
        else if (paper.IsKeyPressedOrRepeating(PaperKey.Up)) next = Math.Max(0, rank - 1);
        else if (paper.IsKeyPressed(PaperKey.Home)) next = 0;
        else if (paper.IsKeyPressed(PaperKey.End)) next = index.Count - 1;
        else if (selected >= 0 && paper.IsKeyPressedOrRepeating(PaperKey.Left))
        {
            if (index.IsExpanded(selected)) SetOneColumnExpanded(selected, false);
            else if (index.GetParentIndex(selected) is int parent && parent >= 0) next = index.GetVisibleRank(parent);
        }
        else if (selected >= 0 && paper.IsKeyPressedOrRepeating(PaperKey.Right) && _oneColumnNodes[selected].HasChildren)
        { if (!index.IsExpanded(selected)) SetOneColumnExpanded(selected, true); else next = Math.Min(rank + 1, index.Count - 1); }
        else if (selected >= 0 && paper.IsParentFocused && paper.IsKeyPressed(PaperKey.Enter)) ActivateOneColumnNode(new TreeNodeEvent(_oneColumnNodes[selected], selected));
        else if (selected >= 0 && paper.IsKeyPressed(PaperKey.F2) && active is { IsSubAsset: false } && _oneColumnNodes[selected].Depth > 0)
            StartRename(active);
        if (next >= 0 && next != rank)
            SelectOneColumnNode(_oneColumnNodes[index.GetNodeIndex(next)], false,
                paper.IsKeyDown(PaperKey.LeftShift) || paper.IsKeyDown(PaperKey.RightShift));
    }

    internal void SetOneColumnExpanded(int nodeIndex, bool expanded)
    {
        if ((uint)nodeIndex >= (uint)_oneColumnNodes.Count) return;
        _oneColumnExpanded[_oneColumnNodes[nodeIndex].Id] = expanded;
        _oneColumnIndex?.SetExpanded(_oneColumnNodes[nodeIndex].Id, expanded);
    }

    private void ExpandOneColumnFolder(string path)
    {
        RebuildOneColumnIfNeeded();
        for (int i = 0; i < _oneColumnNodes.Count; i++)
            if (_oneColumnNodes[i].UserData is ContentItem { IsFolder: true } item && item.RelativePath == path)
            { SetOneColumnExpanded(i, true); return; }
    }

    private bool ResolveOneColumnNode(TreeNode node, out ContentItem item)
    {
        RebuildOneColumnIfNeeded(); item = node.UserData as ContentItem ?? null!;
        return item != null && _oneColumnNodeSet.Contains(node);
    }

    internal void SelectOneColumnNode(TreeNode node, bool ctrl, bool shift)
    {
        if (!ResolveOneColumnNode(node, out var item)) return;
        _oneColumnVisibleItems.Clear(); int index = 0;
        if (_oneColumnIndex != null && !shift)
            index = _oneColumnIndex.GetVisibleRank(node.Id);
        else if (_oneColumnIndex != null)
            for (int i = 0; i < _oneColumnIndex.Count; i++)
            { var current = _oneColumnNodes[_oneColumnIndex.GetNodeIndex(i)]; if (ReferenceEquals(current, node)) index = _oneColumnVisibleItems.Count; _oneColumnVisibleItems.Add(current.UserData!); }
        else
            foreach (var current in _oneColumnNodes)
            { if (ReferenceEquals(current, node)) index = _oneColumnVisibleItems.Count; _oneColumnVisibleItems.Add(current.UserData!); }
        NavigateTo(item.IsFolder ? item.RelativePath : Path.GetDirectoryName(item.RelativePath.Split('#')[0])?.Replace('\\', '/') ?? "");
        int anchor = _oneColumnRangeAnchor != null ? _oneColumnIndex?.GetVisibleRank(_oneColumnRangeAnchor) ?? -1 : -1;
        Selection.HandleListClick(item, _oneColumnVisibleItems, index, ctrl, shift, anchor);
        if (!shift || anchor < 0) _oneColumnRangeAnchor = node.Id;
    }

    private void ActivateOneColumnNode(TreeNodeEvent e)
    {
        if (ResolveOneColumnNode(e.Node, out var item)) OpenAsset(item);
    }

    private bool ToggleOneColumnItem(ContentItem item)
    {
        if (_layout != ProjectLayout.OneColumn || HasSearch) return false;
        for (int i = 0; i < _oneColumnNodes.Count; i++)
        {
            var node = _oneColumnNodes[i];
            if (!item.Equals(node.UserData)) continue;
            if (node.HasChildren)
                SetOneColumnExpanded(i, !(_oneColumnIndex?.IsExpanded(i)
                    ?? _oneColumnExpanded.GetValueOrDefault(node.Id, node.DefaultExpanded)));
            return true;
        }
        return false;
    }

    private void ContextOneColumnNode(TreeNodeEvent e)
    {
        if (!ResolveOneColumnNode(e.Node, out var item)) return;
        SelectContextTarget(item);
        Origami.ContextMenu(_oneColumnPaper!.PointerPos.X, _oneColumnPaper.PointerPos.Y, ItemContextMenu(item));
    }
    private void DragOneColumnNode(TreeNode node)
    {
        if (!ResolveOneColumnNode(node, out var item)) return;
        if (item.IsSubAsset)
        {
            Type? type = null;
            foreach (var sub in EditorAssetBackend.Instance!.GetSubAssets(item.ParentGuid)) if (sub.Guid == item.Guid) { type = sub.Type; break; }
            DragDrop.StartDrag(new AssetDragPayload(item.Guid, item.Name, type));
        }
        else if (BuildAssetDragPayload(item) is { } payload) DragDrop.StartDrag(payload);
    }

    private void DrawOneColumnRow(Paper paper, TreeNode node, bool selected, bool expanded)
    {
        var item = (ContentItem)node.UserData!;
        bool isCut = IsClipboardCutItem(item);
        var style = item.IsFolder
            ? (!node.HasChildren ? AssetTypeStyles.FolderEmpty
                : expanded ? AssetTypeStyles.FolderOpen : AssetTypeStyles.Folder)
            : AssetTypeStyles.For(Path.GetExtension(item.Name), item.TypeLabel);
        IOrigamiIcon icon = style.Icon!;
        Color iconColor = GridCellStyle.AssetIconTint(style.IconColor, selected, isCut);
        paper.Box("one_icon").Size(16, 16).Margin(3, 0, 0, 0).Icon(paper, icon, iconColor, size: 16);
        if (RenameOverlay.IsActive && RenameOverlay.IsRenaming("proj_asset_" + item.RelativePath)) RenameOverlay.Draw(paper, "one_rename");
        else paper.Box("one_label").Height(16).Margin(3, 0, 0, 0).Text(node.Label,
                node.Depth == 0 ? EditorTheme.FontBold ?? EditorTheme.DefaultFont : EditorTheme.DefaultFont)
            .FontSize(EditorTheme.FontSize).TextColor(isCut
                ? EditorTheme.WithAlpha(selected ? Origami.Current.SelectionText(_contentSelectionFocused) : EditorTheme.Ink500, 150)
                : selected ? Origami.Current.SelectionText(_contentSelectionFocused) : EditorTheme.Ink500)
            .Alignment(TextAlignment.MiddleLeft);
    }

    private void RevealOneColumnSelection()
    {
        if (_oneColumnIndex == null) return;
        var active = Selection.ActiveObject;
        int fallback = -1;
        for (int i = 0; i < _oneColumnNodes.Count; i++)
        {
            if (_oneColumnNodes[i].UserData is not ContentItem item) continue;
            if (active is ContentItem selected && item.Equals(selected)
                || active is EngineObject asset && item.Guid != Guid.Empty && item.Guid == asset.AssetID)
            { RevealOneColumnNode(i); return; }
            if (fallback < 0 && Selection.IsSelected(item)) fallback = i;
        }
        if (fallback >= 0) RevealOneColumnNode(fallback);
    }

    private void RevealOneColumnNode(int i)
    {
        if (_oneColumnIndex == null) return;
        for (int p = _oneColumnIndex.GetParentIndex(i); p >= 0; p = _oneColumnIndex.GetParentIndex(p))
        { _oneColumnExpanded[_oneColumnNodes[p].Id] = true; _oneColumnIndex.SetExpanded(_oneColumnNodes[p].Id, true); }
        int rank = _oneColumnIndex.GetVisibleRank(i);
        Origami.ScrollTo("proj_one_tree_scroll", new Float2(0, Math.Max(0, rank * 16 - 32)));
    }

    private void SaveOneColumnState(JsonObject state)
    {
        state["layout"] = (int)_layout;
        var expanded = new JsonObject(); foreach (var pair in _oneColumnExpanded) expanded[pair.Key] = pair.Value;
        state["assetTreeExpanded"] = expanded;
    }
    private void RestoreOneColumnState(JsonObject state)
    {
        if (state["layout"] is JsonValue layout && layout.TryGetValue<int>(out int mode) && mode is 1 or 2) _layout = (ProjectLayout)mode;
        if (state["assetTreeExpanded"] is JsonObject expanded)
        { _oneColumnExpanded.Clear(); foreach (var pair in expanded) if (pair.Value is JsonValue value && value.TryGetValue<bool>(out bool open)) _oneColumnExpanded[pair.Key] = open; }
        _oneColumnStateRoot = Project.Current?.RootPath;
        _oneColumnRevision = -1;
        _oneColumnSelectionVersion = -1;
    }
    private void ClearOneColumnCache()
    {
        _oneColumnTree?.Dispose(); _oneColumnTree = null; _oneColumnPaper = null; _oneColumnIndex = null;
        _oneColumnMetadata.Dispose(); _oneColumnRevision = -1; _oneColumnFolderVersion = -1;
        _oneColumnPingGuid = Guid.Empty;
        _oneColumnRangeAnchor = null;
        _oneColumnProject = null; _oneColumnPackages = null;
        _oneColumnNodes.Clear(); _oneColumnNodeSet.Clear(); _oneColumnVisibleItems.Clear(); _oneColumnResolved.Clear();
    }
}
