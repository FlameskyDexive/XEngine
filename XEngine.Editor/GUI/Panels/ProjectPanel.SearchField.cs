using XEngine.Editor.Core;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Rosetta;
using XEngine.Runtime;
using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI.Panels;

public partial class ProjectPanel
{
    private bool _searchResultFocusRequested;
    private bool _toolbarSearchFocused;
    private System.Action<string>? _setToolbarSearch;

    private void DrawToolbarSearch(Paper paper, float width)
    {
        using (paper.Row("proj_search_wrap").Width(width).Height(EditorToolbar.SearchHeight)
            .Margin(0, 0, UnitValue.StretchOne, UnitValue.StretchOne).Enter())
        {
            EditorToolbar.Search(paper, "proj_search", _searchText,
                    _setToolbarSearch ??= value => _searchText = value, width, Loc.Get("project.search"))
                .SearchStyle(ProjectSearchFieldChrome.Style, ProjectSearchFieldChrome.SearchIcon, ProjectSearchFieldChrome.ClearIcon).Show();
            _toolbarSearchFocused = paper.IsParentFocusWithin;
            if (!Origami.IsReadOnly && _toolbarSearchFocused
                && (paper.IsKeyPressedOrRepeating(PaperKey.Up) || paper.IsKeyPressedOrRepeating(PaperKey.Down)))
                _searchResultFocusRequested = true;
        }
    }

    internal static bool IsActiveSearchResult(ContentItem item, object? active)
        => active is ContentItem content ? item.Equals(content)
            : active is EngineObject asset && item.Guid != System.Guid.Empty && item.Guid == asset.AssetID;

    internal static void SelectSearchResultForFocus(System.Collections.Generic.IReadOnlyList<ContentItem> entries)
    {
        for (int i = 0; i < entries.Count; i++)
            if (IsActiveSearchResult(entries[i], Selection.ActiveObject)) return;
        if (entries.Count > 0) Selection.Select(entries[0]);
    }

    // Reused per-panel buffer mirrors expanded sub-assets in the table's visible row order.
    private readonly System.Collections.Generic.List<ContentItem> _listNavigationEntries = new();
    internal System.Collections.Generic.List<ContentItem> BuildListNavigationEntries(System.Collections.Generic.List<ContentItem> entries)
    {
        _listNavigationEntries.Clear();
        for (int i = 0; i < entries.Count; i++)
        {
            var item = entries[i]; _listNavigationEntries.Add(item);
            if (_expandedAssets.Contains(item.Guid))
                for (int j = 0; j < item.Subs.Count; j++) _listNavigationEntries.Add(item.Subs[j]);
        }
        return _listNavigationEntries;
    }

    private bool AcceptSearchResultFocus(Paper paper, System.Collections.Generic.IReadOnlyList<ContentItem> entries)
    {
        if (!_searchResultFocusRequested) return false;
        _searchResultFocusRequested = false;
        SelectSearchResultForFocus(entries);
        paper.SetFocus(paper.CurrentParent);
        return true;
    }

    private bool AcceptOneColumnSearchFocus(Paper paper)
    {
        if (!_searchResultFocusRequested) return false;
        _searchResultFocusRequested = false;
        ContentItem? first = null; bool found = false;
        if (_oneColumnIndex != null)
            for (int i = 0; i < _oneColumnIndex.Count; i++)
                if (_oneColumnNodes[_oneColumnIndex.GetNodeIndex(i)].UserData is ContentItem item)
                {
                    first ??= item;
                    if (IsActiveSearchResult(item, Selection.ActiveObject)) { found = true; break; }
                }
        if (!found && first != null) Selection.Select(first);
        paper.SetFocus(paper.CurrentParent);
        return true;
    }
}

internal static class ProjectSearchFieldChrome
{
    internal static readonly OrigamiSearchFieldStyle Style = new(Color.FromArgb(42, 42, 42),
        Color.FromArgb(32, 32, 32), Color.FromArgb(13, 13, 13),
        Color.FromArgb(101, 101, 101), Color.FromArgb(58, 121, 187));
    // IP-A3.5a: original vector magnifier and clear glyphs. The field chrome is fixed dark in both
    // themes, so the glyphs keep a fixed light ink instead of following the theme.
    internal static IOrigamiIcon SearchIcon => EditorProjectIcons.SearchFieldSearch;
    internal static IOrigamiIcon ClearIcon => EditorProjectIcons.SearchFieldClear;
}
