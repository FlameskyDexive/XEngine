using System;
using System.Collections.Generic;

using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Rosetta;
using XEngine.Editor.Theming;

namespace XEngine.Editor.GUI.Panels;

internal enum ProjectSearchScope { All, Assets, Packages, CurrentFolder }

public partial class ProjectPanel
{
    private ProjectSearchScope _searchScope;
    private bool HasSearch => !string.IsNullOrWhiteSpace(_searchText);
    private static readonly string[] SearchScopeIds = { "proj_scope_all", "proj_scope_assets", "proj_scope_packages", "proj_scope_folder" };

    private bool IsInSearchScope(string path)
    {
        return _searchScope switch
        {
            ProjectSearchScope.Assets => !IsPackagesTreePath(path),
            ProjectSearchScope.Packages => IsPackagesTreePath(path),
            ProjectSearchScope.CurrentFolder when _currentFolder.Length == 0 => !IsPackagesTreePath(path),
            ProjectSearchScope.CurrentFolder => path.Length > _currentFolder.Length
                && path.StartsWith(_currentFolder, StringComparison.OrdinalIgnoreCase)
                && path[_currentFolder.Length] == '/',
            _ => true,
        };
    }

    private static string SearchScopeLabel(ProjectSearchScope scope) => Loc.Get(scope switch
    {
        ProjectSearchScope.Assets => "project.scope_assets",
        ProjectSearchScope.Packages => "project.scope_packages",
        ProjectSearchScope.CurrentFolder => "project.scope_folder",
        _ => "project.scope_all",
    });

    private void DrawSearchScopeToolbar(Paper paper, float width)
    {
        using (paper.Row("proj_search_scope").Height(EditorToolbar.Height)
            .ChildLeft(2).ChildRight(2).RowBetween(2).Clip().Enter())
        {
            if (width < 320)
            {
                // Keep all scopes reachable when the content pane cannot fit the four tabs.
                Origami.Button(paper, "proj_scope_menu", SearchScopeLabel(_searchScope),
                    () => Origami.ContextMenu((float)paper.PointerPos.X, (float)paper.PointerPos.Y, BuildSearchScopeMenu))
                    .Width(UnitValue.StretchOne).Height(EditorToolbar.ButtonHeight).Ghost()
                    .TrailingIcon(EditorIcons.ChevronDown_I).Rounding(0)
                    .Tooltip(SearchScopeTooltip()).Show();
            }
            else
            {
                for (var scope = ProjectSearchScope.All; scope <= ProjectSearchScope.CurrentFolder; scope++)
                {
                    var selectedScope = scope;
                    var button = Origami.Button(paper, SearchScopeIds[(int)scope], SearchScopeLabel(scope),
                            () => _searchScope = selectedScope)
                        .Width(scope switch { ProjectSearchScope.All => 48f, ProjectSearchScope.Assets => 68f,
                            ProjectSearchScope.Packages => 88f, _ => 100f })
                        .Height(EditorToolbar.ButtonHeight).Ghost().Rounding(0);
                    if (scope == _searchScope) button.Primary();
                    if (scope == ProjectSearchScope.CurrentFolder) button.Tooltip(CurrentSearchFolderLabel());
                    button.Show();
                }
            }
        }
    }

    private string SearchScopeTooltip() => _searchScope == ProjectSearchScope.CurrentFolder
        ? CurrentSearchFolderLabel() : SearchScopeLabel(_searchScope);

    private string CurrentSearchFolderLabel() => _currentFolder.Length == 0 ? "Assets" : _currentFolder;

    private void BuildSearchScopeMenu(ContextBuilder menu)
    {
        for (var scope = ProjectSearchScope.All; scope <= ProjectSearchScope.CurrentFolder; scope++)
        {
            var selectedScope = scope;
            menu.Item(SearchScopeLabel(scope), () => _searchScope = selectedScope, on: scope == _searchScope);
        }
    }

    internal void SetSearchType(string? type)
    {
        // Replace only type tokens. Name words remain conjunctive; label filters retain their independent group.
        var tokens = new List<string>();
        foreach (string token in SearchQuery.Tokens(_searchText))
            if (!token.StartsWith("t:", StringComparison.OrdinalIgnoreCase)) tokens.Add(token);
        if (!string.IsNullOrEmpty(type)) tokens.Add(SearchQuery.FilterToken("t:", type));
        _searchText = string.Join(' ', tokens);
    }

    internal List<string> GetSearchLabels(EditorAssetBackend? db)
    {
        // Build only when the menu opens; never walk the asset index in the frame path.
        var labels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (db != null)
            foreach (var entry in db.GetAllEntries())
                foreach (string label in entry.Labels)
                    if (!string.IsNullOrWhiteSpace(label)) labels.Add(label);
        foreach (string label in SearchQuery.Parse(_searchText).Labels) labels.Add(label);
        var sorted = new List<string>(labels);
        sorted.Sort(StringComparer.OrdinalIgnoreCase);
        return sorted;
    }

    internal void ToggleSearchLabel(string label)
    {
        var tokens = new List<string>();
        bool removed = false;
        foreach (string token in SearchQuery.Tokens(_searchText))
        {
            if (token.StartsWith("l:", StringComparison.OrdinalIgnoreCase)
                && SearchQuery.DecodeToken(token[2..]).Equals(label, StringComparison.OrdinalIgnoreCase))
            { removed = true; continue; }
            tokens.Add(token);
        }
        if (!removed && !string.IsNullOrWhiteSpace(label)) tokens.Add(SearchQuery.FilterToken("l:", label));
        _searchText = string.Join(' ', tokens);
    }

    internal void ClearSearchLabels()
    {
        var tokens = new List<string>();
        foreach (string token in SearchQuery.Tokens(_searchText))
            if (!token.StartsWith("l:", StringComparison.OrdinalIgnoreCase)) tokens.Add(token);
        _searchText = string.Join(' ', tokens);
    }
}
