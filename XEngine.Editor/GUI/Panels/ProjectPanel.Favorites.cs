using System;
using System.Collections.Generic;
using System.IO;
using XEngine.Editor.Core;
using XEngine.Editor.Projects;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Rosetta;

namespace XEngine.Editor.GUI.Panels;

public partial class ProjectPanel
{
    private WeakReference<EditorAssetBackend>? _folderTreeBackend;
    private Project? _folderTreeProject;
    private int _folderFavoritesRevision = -1;
    private bool _folderTreeInitializing;
    private Guid _selectedFavorite;
    private string? _folderTreeLocale;
    private readonly HashSet<TreeNode> _folderTreeNodeSet = new();
    private readonly HashSet<string> _emptyFolderTreePaths = new(StringComparer.OrdinalIgnoreCase);
    private sealed record FavoriteNode(Guid Guid, string PathHint, string? ResolvedPath);
    private enum FavoriteReorderKind { SavedSearch, FolderShortcut }

    private sealed class FavoriteReorderPayload : DragPayload
    {
        internal readonly Project SourceProject;
        internal readonly FavoriteReorderKind Kind;
        internal readonly Guid SourceId;
        private readonly int _revision;
        public override string DisplayName { get; }
        public override string Icon => EditorIcons.Star;

        internal FavoriteReorderPayload(Project project, FavoriteReorderKind kind, Guid sourceId, string displayName)
        {
            SourceProject = project; Kind = kind; SourceId = sourceId; DisplayName = displayName;
            _revision = kind == FavoriteReorderKind.SavedSearch ? project.SavedSearches.Revision : project.FolderFavorites.Revision;
        }

        internal bool IsCurrent
        {
            get
            {
                if (!ReferenceEquals(Project.Current, SourceProject)) return false;
                return Kind == FavoriteReorderKind.SavedSearch
                    ? SourceProject.SavedSearches.CanWrite && SourceProject.SavedSearches.Revision == _revision
                        && SourceProject.SavedSearches.Find(SourceId) != null
                    : SourceProject.FolderFavorites.CanWrite && SourceProject.FolderFavorites.Revision == _revision
                        && SourceProject.FolderFavorites.Contains(SourceId);
            }
        }
    }

    private string? _favoriteReorderHoverTargetId;
    private TreeDropPosition? _favoriteReorderHoverPosition;
    private string? _favoriteReorderHoverTargetNextId;
    private TreeDropPosition? _favoriteReorderHoverPositionNext;
    private bool _favoriteReorderTreeDrawnThisFrame;

    private void StartFavoriteReorder(TreeNode node)
    {
        var project = Project.Current;
        if (DragDrop.IsDragging || Origami.IsReadOnly || project == null
            || !ReferenceEquals(project, _folderTreeProject) || !_folderTreeNodeSet.Contains(node)) return;
        if (node.UserData is FavoriteNode folder
            && project.FolderFavorites.CanWrite && project.FolderFavorites.Contains(folder.Guid))
            DragDrop.StartDrag(new FavoriteReorderPayload(project, FavoriteReorderKind.FolderShortcut, folder.Guid, node.Label));
        else if (node.UserData is ProjectSavedSearches.Search search
            && project.SavedSearches.CanWrite && project.SavedSearches.Find(search.Id) != null)
            DragDrop.StartDrag(new FavoriteReorderPayload(project, FavoriteReorderKind.SavedSearch, search.Id, node.Label));
    }

    private bool CanFavoriteReorderDrop(FavoriteReorderPayload payload, TreeNode target, bool after)
    {
        if (!payload.IsCurrent || !ReferenceEquals(Project.Current, _folderTreeProject)
            || !ReferenceEquals(Project.Current, payload.SourceProject) || !_folderTreeNodeSet.Contains(target)) return false;
        return payload.Kind switch
        {
            FavoriteReorderKind.SavedSearch when target.UserData is ProjectSavedSearches.Search search
                => payload.SourceProject.SavedSearches.CanMove(payload.SourceId, search.Id, after),
            FavoriteReorderKind.FolderShortcut when target.UserData is FavoriteNode folder
                => payload.SourceProject.FolderFavorites.CanMove(payload.SourceId, folder.Guid, after),
            _ => false
        };
    }

    private void HoverFavoriteReorder(Paper paper, TreeNode node, float normalizedY)
    {
        if (!(DragDrop.IsDragging || DragDrop.IsDropFrame) || DragDrop.Payload is not FavoriteReorderPayload payload) return;
        var position = normalizedY < .5f ? TreeDropPosition.Above : TreeDropPosition.Below;
        bool valid = CanFavoriteReorderDrop(payload, node, after: position == TreeDropPosition.Below);
        if (DragDrop.IsDropFrame)
        {
            _favoriteReorderHoverTargetId = valid ? node.Id : null;
            _favoriteReorderHoverPosition = valid ? position : null;
        }
        else
        {
            _favoriteReorderHoverTargetNextId = valid ? node.Id : null;
            _favoriteReorderHoverPositionNext = valid ? position : null;
        }
        if (!valid)
        {
            DragDrop.SetVisualMode(paper, DragVisualMode.Rejected);
            return;
        }
        DragDrop.SetVisualMode(paper, DragVisualMode.Move);
    }

    private void BeginFavoriteReorderFrame()
    {
        _favoriteReorderTreeDrawnThisFrame = false;
        if (!DragDrop.IsDropFrame)
        {
            _favoriteReorderHoverTargetId = _favoriteReorderHoverTargetNextId;
            _favoriteReorderHoverPosition = _favoriteReorderHoverPositionNext;
            _favoriteReorderHoverTargetNextId = null;
            _favoriteReorderHoverPositionNext = null;
        }
        for (int i = 0; i < _folderTreeNodes.Count; i++) _folderTreeNodes[i].DropIndicator = null;
    }

    private void ClearFavoriteReorderState()
    {
        _favoriteReorderTreeDrawnThisFrame = false;
        _favoriteReorderHoverTargetId = _favoriteReorderHoverTargetNextId = null;
        _favoriteReorderHoverPosition = _favoriteReorderHoverPositionNext = null;
        for (int i = 0; i < _folderTreeNodes.Count; i++) _folderTreeNodes[i].DropIndicator = null;
    }

    private void ApplyFavoriteReorderDropIndicator()
    {
        if (DragDrop.Payload is not FavoriteReorderPayload payload || !payload.IsCurrent
            || _favoriteReorderHoverTargetId == null || _favoriteReorderHoverPosition is not (TreeDropPosition.Above or TreeDropPosition.Below)) return;
        for (int i = 0; i < _folderTreeNodes.Count; i++)
        {
            var node = _folderTreeNodes[i];
            if (node.Id == _favoriteReorderHoverTargetId
                && CanFavoriteReorderDrop(payload, node, after: _favoriteReorderHoverPosition == TreeDropPosition.Below))
            {
                node.DropIndicator = _favoriteReorderHoverPosition;
                return;
            }
        }
    }

    private bool FinishFavoriteReorderDrop(Paper paper)
    {
        if (!DragDrop.IsDropFrameFor(paper) || DragDrop.Payload is not FavoriteReorderPayload payload) return false;
        TreeNode? target = !_favoriteReorderTreeDrawnThisFrame || _favoriteReorderHoverTargetId == null ? null
            : _folderTreeNodes.Find(node => node.Id == _favoriteReorderHoverTargetId);
        TreeDropPosition? position = _favoriteReorderHoverPosition;
        bool after = position == TreeDropPosition.Below;
        bool valid = target != null && position is (TreeDropPosition.Above or TreeDropPosition.Below)
            && CanFavoriteReorderDrop(payload, target, after);
        DragDrop.EndDrag();
        _favoriteReorderHoverTargetId = _favoriteReorderHoverTargetNextId = null;
        _favoriteReorderHoverPosition = null;
        _favoriteReorderHoverPositionNext = null;
        if (!valid || target == null) return true;

        bool moved = payload.Kind switch
        {
            FavoriteReorderKind.SavedSearch when target.UserData is ProjectSavedSearches.Search search
                => payload.SourceProject.SavedSearches.Move(payload.SourceId, search.Id, after),
            FavoriteReorderKind.FolderShortcut when target.UserData is FavoriteNode folder
                => payload.SourceProject.FolderFavorites.Move(payload.SourceId, folder.Guid, after),
            _ => false
        };
        if (moved) EditorApplication.Instance?.InvalidateSurface(EditorSurfaceDirtyReason.AssetData);
        return true;
    }

    internal bool CanAddFolderFavorite(string relativePath)
    {
        var project = Project.Current;
        var db = EditorAssetBackend.Instance;
        return project != null && db != null && db.IsForProject(project) && !db.IsInitializing
            && ProjectFolderFavorites.IsAssetFolderPath(relativePath)
            && db.GetEntry(relativePath) is { IsFolder: true, Guid: var guid } && guid != Guid.Empty
            && TryGetFavoritePath(guid, out _)
            && project.FolderFavorites.CanWrite && project.FolderFavorites.Folders.Count < ProjectFolderFavorites.Limit
            && !project.FolderFavorites.Contains(guid);
    }

    internal bool AddFolderFavorite(string relativePath)
    {
        if (!CanAddFolderFavorite(relativePath)) return false;
        var entry = EditorAssetBackend.Instance!.GetEntry(relativePath)!;
        bool added = Project.Current!.FolderFavorites.Add(entry.Guid, entry.Path);
        if (added) EditorApplication.Instance?.InvalidateSurface(EditorSurfaceDirtyReason.AssetData);
        return added;
    }

    private void AddFolderFavoriteByGuid(Guid guid)
    {
        var project = Project.Current;
        var db = EditorAssetBackend.Instance;
        if (project != null && db?.IsForProject(project) == true && db.GetEntry(guid) is { IsFolder: true } entry)
            AddFolderFavorite(entry.Path);
    }

    internal bool RemoveFolderFavorite(Guid guid)
    {
        if (Project.Current?.FolderFavorites.Remove(guid) != true) return false;
        if (_selectedFavorite == guid) _selectedFavorite = Guid.Empty;
        EditorApplication.Instance?.InvalidateSurface(EditorSurfaceDirtyReason.AssetData);
        return true;
    }

    private bool TryResolveFolderNode(TreeNode node, out string path)
    {
        var db = EditorAssetBackend.Instance;
        var project = Project.Current;
        if (!ReferenceEquals(project, _folderTreeProject) || !_folderTreeNodeSet.Contains(node)
            || !MatchesFolderTreeBackend(db) || (db != null && (project == null || !db.IsForProject(project))))
        { path = ""; return false; }
        if (node.UserData is string folder) { path = folder; return true; }
        if (node.UserData is FavoriteNode { ResolvedPath: not null } favorite && project != null && db != null && db.IsForProject(project)
            && project.FolderFavorites.Contains(favorite.Guid)
            && db.GetEntry(favorite.Guid) is { IsFolder: true } entry && ProjectFolderFavorites.IsAssetFolderPath(entry.Path))
        { path = entry.Path; return true; }
        path = "";
        return false;
    }

    private bool MatchesFolderTreeBackend(EditorAssetBackend? db) => db == null ? _folderTreeBackend == null
        : _folderTreeBackend != null && _folderTreeBackend.TryGetTarget(out var previous) && ReferenceEquals(db, previous);

    private static bool TryGetFavoritePath(Guid guid, out string path)
    {
        path = "";
        var project = Project.Current;
        var db = EditorAssetBackend.Instance;
        if (project == null || db?.IsForProject(project) != true || db.GetEntry(guid) is not { IsFolder: true } entry
            || !ProjectFolderFavorites.IsAssetFolderPath(entry.Path)) return false;
        // A failed folder scan deliberately keeps the last valid index, including when a new
        // companion changes identity. Confirm on rebuild/click, never from per-frame selection.
        try
        {
            string absolute = Path.Combine(project.AssetsPath, entry.Path);
            if (!Directory.Exists(absolute) || MetaFile.Read(absolute + ".meta").Guid != guid) return false;
            path = entry.Path;
            return true;
        }
        catch (Exception) { return false; } // unavailable metadata must never rebind a shortcut
    }

    internal void RebuildFolderTreeIfNeeded()
    {
        ValidateSavedSearchProject();
        var db = EditorAssetBackend.Instance;
        var project = Project.Current;
        int revision = project?.FolderFavorites.Revision ?? -1;
        int searchRevision = project?.SavedSearches.Revision ?? -1;
        string title = Loc.Get("project.favorites");
        long stamp = ComputeFolderTreeStamp();
        bool initializing = db?.IsInitializing == true;
        bool sameBackend = MatchesFolderTreeBackend(db);
        if (stamp == _folderTreeStamp && sameBackend && initializing == _folderTreeInitializing
            && ReferenceEquals(project, _folderTreeProject) && revision == _folderFavoritesRevision
            && searchRevision == _savedSearchRevision && title == _folderTreeLocale)
        { ApplyFavoriteReorderDropIndicator(); return; }

        if (!ReferenceEquals(project, _folderTreeProject) || project?.FolderFavorites.Contains(_selectedFavorite) != true)
            _selectedFavorite = Guid.Empty;
        if (!ReferenceEquals(project, _selectedSavedSearchProject) || project?.SavedSearches.Find(_selectedSavedSearch) == null)
            _selectedSavedSearch = Guid.Empty;

        _folderTreeNodes.Clear(); _folderTreeItems.Clear(); _packageTooltips.Clear(); _folderTreeNodeSet.Clear();
        _emptyFolderTreePaths.Clear();
        var nodes = _folderTreeNodes;
        var favorites = project?.FolderFavorites.Folders;
        var searches = project?.SavedSearches.Searches;
        nodes.Add(new TreeNode { Id = "project:favorites", Label = title,
            HasChildren = favorites?.Count > 0 || searches?.Count > 0 || _pendingSavedSearch != null,
            OverrideExpanded = _pendingSavedSearch != null ? true : null, DefaultExpanded = true });
        if (_pendingSavedSearch != null) AddSavedSearchNode(nodes, _pendingSavedSearch);
        if (searches != null)
            foreach (var search in searches) AddSavedSearchNode(nodes, search);
        if (favorites != null)
            foreach (var favorite in favorites)
            {
                bool available = TryGetFavoritePath(favorite.Guid, out string path);
                nodes.Add(new TreeNode { Id = "favorite:" + favorite.Guid.ToString("N"), Depth = 1, IsLeaf = true,
                    Label = available ? Path.GetFileName(path) : Loc.Get("project.favorite_missing", new { name = Path.GetFileName(favorite.PathHint) }),
                    UserData = new FavoriteNode(favorite.Guid, favorite.PathHint, available ? path : null),
                    LabelColor = available ? null : EditorTheme.InkFaint });
            }
        BuildFolderNodes(nodes, "", "Assets", 0);
        if (project != null)
        {
            var packages = Projects.Packages.PackageManager.PeekCached(project);
            if (packages is { Count: > 0 })
            {
                BuildFolderNodes(nodes, "Packages", "Packages", 0);
                foreach (var pkg in packages)
                    _packageTooltips[pkg.LogicalRoot] = $"{pkg.Name} / {pkg.Version} / {pkg.Source} / {pkg.ResolvedRoot}";
            }
        }
        _folderTreeProject = project;
        if (db == null) _folderTreeBackend = null;
        else if (_folderTreeBackend == null) _folderTreeBackend = new(db);
        else _folderTreeBackend.SetTarget(db);
        foreach (var node in nodes) _folderTreeNodeSet.Add(node);
        foreach (var node in nodes)
        {
            if (!TryResolveFolderNode(node, out string path)) { _folderTreeItems.Add(new object()); continue; }
            if (node.UserData is string && db?.IsForProject(project!) == true
                && db.GetSubFolders(path).Count == 0 && db.GetFolderFiles(path).Count == 0)
                _emptyFolderTreePaths.Add(path);
            _folderTreeItems.Add(new ContentItem { Name = node.Label, RelativePath = path, IsFolder = true,
                Guid = db?.PathToGuid(path) ?? Guid.Empty, Icon = FolderNodeIcon(path).Glyph, TypeLabel = IsPackageRoot(path) ? "Package" : "Folder" });
        }
        _folderTreeStamp = stamp; _folderTreeProject = project;
        _folderTreeInitializing = initializing;
        _folderFavoritesRevision = revision; _folderTreeLocale = title;
        _savedSearchRevision = searchRevision;
        ApplyFavoriteReorderDropIndicator();
    }

    private static void AddSavedSearchNode(List<TreeNode> nodes, ProjectSavedSearches.Search search)
        => nodes.Add(new TreeNode { Id = "saved-search:" + search.Id.ToString("N"), Label = search.Name,
            Depth = 1, IsLeaf = true, UserData = search });

    private bool IsFolderNodeSelected(TreeNode node)
    {
        if (node.UserData is ProjectSavedSearches.Search search)
            return _folderTreeNodeSet.Contains(node) && ReferenceEquals(Project.Current, _folderTreeProject)
                && (ReferenceEquals(search, _pendingSavedSearch) || IsSavedSearchSelected(search));
        if (_pendingSavedSearch != null) return false;
        if (_selectedSavedSearch != Guid.Empty && Project.Current?.SavedSearches.Find(_selectedSavedSearch) is { } active && IsSavedSearchSelected(active)) return false;
        if (!TryResolveFolderNode(node, out string path)) return false;
        if (_selectedFavorite != Guid.Empty)
        {
            // Shortcuts have their own row identity; don't highlight the source row as well.
            if (node.UserData is FavoriteNode favorite) return favorite.Guid == _selectedFavorite && path == _currentFolder;
            if (EditorAssetBackend.Instance?.GetEntry(path)?.Guid == _selectedFavorite) return false;
        }
        else if (node.UserData is FavoriteNode) return false;
        foreach (var selected in Selection.GetSelected<ContentItem>())
            if (selected.IsFolder && selected.RelativePath == path) return true;
        return _currentFolder == path;
    }

    private void SelectFolderNode(TreeNode node, int index, bool ctrl, bool shift)
    {
        if ((uint)index >= (uint)_folderTreeNodes.Count || !ReferenceEquals(_folderTreeNodes[index], node)) return;
        if (node.UserData is ProjectSavedSearches.Search search)
        {
            if (ReferenceEquals(Project.Current, _folderTreeProject) && _folderTreeNodeSet.Contains(node) && _folderTreeProject != null)
                ApplySavedSearch(_folderTreeProject, search.Id);
            return;
        }
        if (!TryResolveFolderNode(node, out string path)) return;
        if (node.UserData is FavoriteNode target && !TryGetFavoritePath(target.Guid, out path)) return;
        NavigateTo(path);
        _selectedFavorite = node.UserData is FavoriteNode favorite ? favorite.Guid : Guid.Empty;
        // The header and unavailable shortcuts are not selectable range members.
        if (node.UserData is FavoriteNode)
            Selection.Select(new ContentItem { Name = Path.GetFileName(path), RelativePath = path, IsFolder = true,
                Guid = ((FavoriteNode)node.UserData).Guid,
                Icon = EditorIcons.Folder, TypeLabel = "Folder" });
        else
        {
            if ((uint)index >= (uint)_folderTreeItems.Count || _folderTreeNodes[index].Id != node.Id
                || _folderTreeItems[index] is not ContentItem item) return;
            _folderSelectableItems.Clear();
            int selectedIndex = 0;
            for (int i = 0; i < _folderTreeItems.Count; i++)
                if (IsSourceFolderNode(i))
                {
                    if (i == index) selectedIndex = _folderSelectableItems.Count;
                    _folderSelectableItems.Add(_folderTreeItems[i]);
                }
            Selection.HandleListClick(item, _folderSelectableItems, selectedIndex, ctrl, shift);
        }
    }
    private readonly List<object> _folderSelectableItems = new();
    private bool IsSourceFolderNode(int i) => _folderTreeNodes[i].UserData is string && _folderTreeItems[i] is ContentItem;

    private void FavoriteContextMenu(Paper paper, string id, FavoriteNode favorite)
    {
        Origami.RightClickMenu(paper, id, builder =>
        {
            var project = Project.Current;
            builder.Item(Loc.Get("project.remove_favorite"), () => { if (ReferenceEquals(Project.Current, project)) RemoveFolderFavorite(favorite.Guid); },
                enabled: Project.Current?.FolderFavorites.CanWrite == true, icon: EditorIcons.Star);
        });
    }
}
