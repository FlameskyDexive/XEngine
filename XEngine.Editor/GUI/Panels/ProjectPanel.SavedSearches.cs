using System;
using XEngine.Editor.Core;
using XEngine.Editor.GUI.Popups;
using XEngine.Editor.Projects;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Rosetta;

namespace XEngine.Editor.GUI.Panels;

public partial class ProjectPanel
{
    private int _savedSearchRevision = -1;
    private Guid _selectedSavedSearch;
    private Project? _selectedSavedSearchProject;
    private ProjectSavedSearches.Search? _pendingSavedSearch;
    private Project? _savedSearchRenameProject;
    private string? _savedSearchRenameId;
    private readonly string _savedSearchOwner = Guid.NewGuid().ToString("N");
    private static IOrigamiIcon? _saveSearchIcon;
    private ElementHandle _saveSearchToolbarHandle;
    private Action? _beginSaveSearch;
    private Action<ElementHandle>? _captureSaveSearch;
    private Paper? _savedSearchPaper;
    private SavedSearchChoice? _savedSearchChoice;

    private bool HasSelectedSavedSearch(Project project) => ReferenceEquals(project, _selectedSavedSearchProject)
        && project.SavedSearches.Find(_selectedSavedSearch) != null;

    internal bool CanSaveSearch => _layout == ProjectLayout.TwoColumns && HasSearch
        && _searchText.Length <= ProjectSavedSearches.QueryLimit
        && Project.Current is { } project && project.SavedSearches.CanWrite
        && (project.SavedSearches.Searches.Count < ProjectSavedSearches.Limit || HasSelectedSavedSearch(project));

    private void DrawSaveSearchButton(Paper paper)
    {
        if (!ReferenceEquals(_savedSearchPaper, paper))
        {
            CancelSavedSearchChoice();
            _savedSearchPaper = paper;
        }
        if (_layout != ProjectLayout.TwoColumns) { _saveSearchToolbarHandle = default; return; }
        EditorToolbar.IconButton(paper, "proj_save_search",
            _saveSearchIcon ??= EditorProjectIcons.Favorite,
            _beginSaveSearch ??= () => BeginSaveSearch(), enabled: CanSaveSearch)
            .Rounding(0).Tooltip(Loc.Get("project.save_search"))
            .WithHandle(_captureSaveSearch ??= handle => _saveSearchToolbarHandle = handle).Show();
    }

    internal bool BeginSaveSearch()
    {
        if (!CanSaveSearch) return false;
        RenameOverlay.Cancel();
        var project = Project.Current!;
        string name = Loc.Get("project.new_saved_search");
        var snapshot = new ProjectSavedSearches.Search(Guid.NewGuid(), name, _searchText, (int)_searchScope, _currentFolder, _thumbnailSize, _showHidden);
        if (!ProjectSavedSearches.IsValid(snapshot)) return false;
        if (_savedSearchChoice != null) return true;
        if (HasSelectedSavedSearch(project))
        {
            var current = project.SavedSearches.Find(_selectedSavedSearch)!;
            var choice = new SavedSearchChoice(this, project, current.Id, current.Name, snapshot);
            _savedSearchChoice = choice;
            // A headless caller can inspect/resolve the choice, but never broadcast to all surfaces.
            if (_savedSearchPaper != null)
            {
                Modal.Push(choice, _savedSearchPaper);
                choice.Published = true;
            }
            EditorApplication.Instance?.InvalidateSurface(EditorSurfaceDirtyReason.AssetData);
            return true;
        }
        BeginNewSavedSearch(project, snapshot);
        return true;
    }

    private void BeginNewSavedSearch(Project project, ProjectSavedSearches.Search snapshot)
    {
        _pendingSavedSearch = snapshot;
        BeginSavedSearchRename(project, snapshot, pending: true);
    }

    private void BeginSavedSearchRename(Project project, ProjectSavedSearches.Search search, bool pending)
    {
        // Cancel the previous owner's callbacks before publishing this session's identity.
        RenameOverlay.Cancel();
        _savedSearchRenameProject = project;
        _savedSearchRenameId = "proj_saved_search_" + _savedSearchOwner + "_" + search.Id.ToString("N");
        _folderTreeStamp = long.MinValue;
        RenameOverlay.Begin(_savedSearchRenameId, search.Name, text =>
        {
            bool sameProject = ReferenceEquals(Project.Current, project);
            bool saved = sameProject && (pending
                ? project.SavedSearches.Add(search with { Name = text.Trim() })
                : project.SavedSearches.Rename(search.Id, text));
            ClearSavedSearchRename();
            if (saved && pending) ApplySavedSearch(project, search.Id);
            if (!saved && sameProject)
                Toasts.Show(Loc.Get("project.save_search_failed"), Loc.Get("project.save_search_failed_hint"), ToastType.Warning, 4f);
        }, ClearSavedSearchRename);
        EditorApplication.Instance?.InvalidateSurface(EditorSurfaceDirtyReason.AssetData);
    }

    private void ClearSavedSearchRename()
    {
        _pendingSavedSearch = null; _savedSearchRenameId = null; _savedSearchRenameProject = null;
        _folderTreeStamp = long.MinValue;
        EditorApplication.Instance?.InvalidateSurface(EditorSurfaceDirtyReason.AssetData);
    }

    private void CancelSavedSearchRename()
    {
        CancelSavedSearchChoice();
        if (_savedSearchRenameId != null && RenameOverlay.IsRenaming(_savedSearchRenameId)) RenameOverlay.Cancel();
        ClearSavedSearchRename();
    }

    private void ValidateSavedSearchProject()
    {
        if (_savedSearchRenameProject != null && !ReferenceEquals(_savedSearchRenameProject, Project.Current)) CancelSavedSearchRename();
        if (_savedSearchChoice is { } choice && (!ReferenceEquals(choice.Project, Project.Current)
            || choice.Project.SavedSearches.Find(choice.Target) == null || (choice.Published && !Modal.Contains(choice))))
            CancelSavedSearchChoice();
    }

    private void DrawNarrowSavedSearchRename(Paper paper, float width)
    {
        if (width >= 280 || _savedSearchRenameId == null || !RenameOverlay.IsRenaming(_savedSearchRenameId)) return;
        // Narrow browsers hide their folder tree. Keep naming reachable below the toolbar.
        using (paper.Row("proj_saved_search_narrow").PositionType(PositionType.SelfDirected)
            .Position(0, EditorToolbar.Height).Size(width, EditorTheme.RowHeight).Layer(Layer.Topmost).Enter())
            RenameOverlay.Draw(paper, "proj_saved_search_narrow_rename");
    }

    private bool IsSavedSearchSelected(ProjectSavedSearches.Search search) => ReferenceEquals(Project.Current, _selectedSavedSearchProject)
        && search.Id == _selectedSavedSearch
        && Project.Current?.SavedSearches.Find(search.Id) != null && _searchText == search.Query
        && (int)_searchScope == search.Scope && _currentFolder == search.Folder && _showHidden == search.ShowHidden;

    internal bool ApplySavedSearch(Project project, Guid id)
    {
        if (!ReferenceEquals(project, Project.Current) || project.SavedSearches.Find(id) is not { } search) return false;
        NavigateTo(search.Folder);
        _searchText = search.Query; _searchScope = (ProjectSearchScope)search.Scope; _thumbnailSize = search.PreviewSize;
        _showHidden = search.ShowHidden;
        _selectedSavedSearch = id;
        _selectedSavedSearchProject = project;
        EditorApplication.Instance?.InvalidateSurface(EditorSurfaceDirtyReason.AssetData);
        return true;
    }

    private void SavedSearchContextMenu(Paper paper, string id, ProjectSavedSearches.Search search)
    {
        Origami.RightClickMenu(paper, id, builder =>
        {
            var project = Project.Current;
            bool enabled = project?.SavedSearches.CanWrite == true && project.SavedSearches.Find(search.Id) != null;
            builder.Item(Loc.Get("project.rename"), () =>
            {
                if (ReferenceEquals(Project.Current, project) && project?.SavedSearches.Find(search.Id) is { } current)
                    BeginSavedSearchRename(project, current, pending: false);
            }, enabled: enabled, icon: EditorIcons.PenToSquare);
            builder.Item(Loc.Get("project.remove_favorite"), () =>
            {
                if (!ReferenceEquals(Project.Current, project) || project?.SavedSearches.Remove(search.Id) != true) return;
                if (_selectedSavedSearch == search.Id) _selectedSavedSearch = Guid.Empty;
                EditorApplication.Instance?.InvalidateSurface(EditorSurfaceDirtyReason.AssetData);
            }, enabled: enabled, icon: EditorIcons.Star);
        });
    }
}
