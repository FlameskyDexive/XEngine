// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Editor.Core;
using XEngine.Editor.GUI.Registries;
using XEngine.Editor.Projects;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;
using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI.Panels;

/// <summary>
/// Unity 7 Quick Search (<c>Ctrl+K</c>): unified fuzzy finder across Hierarchy objects,
/// Project assets, Editor menu commands, and Settings/Preferences pages. Uses preallocated
/// scratch lists and explicit loops to keep per-frame search UI allocation-minimal.
/// </summary>
public sealed class QuickSearchWindow : DockPanel
{
    public enum SearchScope { All, Hierarchy, Assets, Menus, Settings }

    private readonly struct SearchHit
    {
        public readonly SearchScope Scope;
        public readonly string Title;
        public readonly string Subtitle;
        public readonly string Icon;
        public readonly int Score;
        public readonly Action Activate;

        public SearchHit(SearchScope scope, string title, string subtitle, string icon, int score, Action activate)
        {
            Scope = scope;
            Title = title;
            Subtitle = subtitle;
            Icon = icon;
            Score = score;
            Activate = activate;
        }
    }

    private const int MaxResults = 60;
    private const float RowHeight = 26f;

    private string _query = "";
    private string _lastQuery = "\0";
    private SearchScope _scope = SearchScope.All;
    private SearchScope _lastScope = (SearchScope)(-1);
    private int _selectedIndex;
    private bool _focusSearchOnOpen = true;
    private readonly List<SearchHit> _hits = new(MaxResults);

    private static readonly (SearchScope Scope, string Label, string Prefix)[] Tabs =
    {
        (SearchScope.All,       "All",       ""),
        (SearchScope.Hierarchy, "Hierarchy", "h:"),
        (SearchScope.Assets,    "Assets",    "p:"),
        (SearchScope.Menus,     "Menus",     "m:"),
        (SearchScope.Settings,  "Settings",  "s:"),
    };

    [MenuItem("Window/Search/New Window", priority: 15)]
    public static void OpenOrFocus()
    {
        var app = EditorApplication.Instance;
        if (app == null) return;
        app.OpenPanel(typeof(QuickSearchWindow));
        if (app.FindOpenPanel(typeof(QuickSearchWindow)) is QuickSearchWindow q)
            q.RequestFocus();
    }

    public override string Title => "Search";
    public override string Icon => EditorIconBindings.SearchWindow;
    public override Float2 MinimumSize => new(420f, 300f);

    public string Query
    {
        get => _query;
        set => _query = value ?? string.Empty;
    }

    public SearchScope ActiveScope
    {
        get => _scope;
        set => _scope = value;
    }

    public int ResultCount => _hits.Count;

    public void RequestFocus() => _focusSearchOnOpen = true;

    public override void OnGUI(Paper paper, float width, float height)
    {
        var font = EditorTheme.DefaultFont;
        if (font == null) return;

        // Keyboard navigation inside Quick Search
        if (Input.GetKeyDown(KeyCode.Down) && _hits.Count > 0)
            _selectedIndex = Math.Min(_hits.Count - 1, _selectedIndex + 1);
        else if (Input.GetKeyDown(KeyCode.Up) && _hits.Count > 0)
            _selectedIndex = Math.Max(0, _selectedIndex - 1);
        else if (Input.GetKeyDown(KeyCode.Enter) && (uint)_selectedIndex < (uint)_hits.Count)
            _hits[_selectedIndex].Activate();

        RebuildIfNeeded();

        using (paper.Column("qs_root").Width(width).Height(height)
            .BackgroundColor(EditorTheme.Neutral200).Clip().Enter())
        {
            // Top search bar (Unity 7 Search header)
            using (paper.Row("qs_bar").Width(width).Height(34f)
                .BackgroundColor(EditorTheme.Toolbar)
                .BorderColor(EditorTheme.BorderSoft).BorderWidth(1)
                .Padding(8, 8, 5, 5).RowBetween(6).Enter())
            {
                var field = Origami.SearchField(paper, "qs_input", _query, v => _query = v ?? string.Empty,
                    "Search Hierarchy (h:), Assets (p:), Menus (m:), Settings (s:)...")
                    .Height(22f);
                field.Show();
                if (_focusSearchOnOpen)
                {
                    _focusSearchOnOpen = false;
                }
            }

            // Scope filter tabs
            using (paper.Row("qs_tabs").Width(width).Height(24f)
                .BackgroundColor(EditorTheme.Neutral300)
                .BorderColor(EditorTheme.BorderSoft).BorderWidth(1)
                .Padding(8, 8, 2, 2).RowBetween(4).Enter())
            {
                for (int i = 0; i < Tabs.Length; i++)
                {
                    var tab = Tabs[i];
                    bool active = _scope == tab.Scope;
                    var bg = active ? EditorTheme.Selected : Color.Transparent;
                    var fg = active ? EditorTheme.Ink500 : EditorTheme.Ink300;
                    paper.Box(UiId.Cat("qs_tab_", i))
                        .Width(UnitValue.Auto).Height(20f).Padding(8, 8, 0, 0).Rounded(EditorTheme.Roundness)
                        .BackgroundColor(bg)
                        .Hovered.BackgroundColor(active ? EditorTheme.Selected : EditorTheme.Hover).End()
                        .Text(tab.Label, font).TextColor(fg).FontSize(EditorTheme.FontSizeSmall)
                        .Alignment(TextAlignment.MiddleCenter)
                        .OnClick(tab.Scope, (s, _) => _scope = s);
                }
                paper.Box("qs_tab_sp").Width(UnitValue.StretchOne).IsNotInteractable();
                paper.Box("qs_count").Width(UnitValue.Auto).Height(20f).IsNotInteractable()
                    .Text($"{_hits.Count} items", font).TextColor(EditorTheme.InkDim).FontSize(EditorTheme.FontSizeSmall)
                    .Alignment(TextAlignment.MiddleRight);
            }

            // Results list
            float listH = Math.Max(40f, height - 34f - 24f);
            Origami.ScrollView(paper, "qs_list", width, listH).Padding(4).Body(() =>
            {
                if (_hits.Count == 0)
                {
                    paper.Box("qs_empty").Height(36f)
                        .Text("No matching results", font).TextColor(EditorTheme.InkDim)
                        .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleCenter)
                        .IsNotInteractable();
                    return;
                }

                for (int i = 0; i < _hits.Count; i++)
                {
                    var hit = _hits[i];
                    bool selected = i == _selectedIndex;
                    var rowBg = selected
                        ? EditorTheme.Selected
                        : ((i & 1) == 1 ? EditorTheme.Neutral300 : EditorTheme.Neutral200);

                    using (paper.Row(UiId.Cat("qs_row_", i)).Height(RowHeight)
                        .Rounded(EditorTheme.Roundness)
                        .BackgroundColor(rowBg)
                        .Hovered.BackgroundColor(selected ? EditorTheme.Selected : EditorTheme.Hover).End()
                        .Padding(8, 8, 0, 0).RowBetween(8).Clip()
                        .OnClick(i, (idx, _) =>
                        {
                            _selectedIndex = idx;
                            if ((uint)idx < (uint)_hits.Count)
                                _hits[idx].Activate();
                        })
                        .Enter())
                    {
                        paper.Box(UiId.Cat("qs_ico_", i)).Width(16f).Height(RowHeight).IsNotInteractable()
                            .Text(hit.Icon, font).TextColor(selected ? EditorTheme.Ink500 : EditorTheme.Ink300)
                            .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleCenter);

                        paper.Box(UiId.Cat("qs_ttl_", i)).Width(UnitValue.Auto).Height(RowHeight).IsNotInteractable()
                            .Text(hit.Title, font).TextColor(EditorTheme.Ink500)
                            .FontSize(EditorTheme.FontSize).Alignment(TextAlignment.MiddleLeft);

                        paper.Box(UiId.Cat("qs_sub_", i)).Width(UnitValue.StretchOne).Height(RowHeight).IsNotInteractable()
                            .Text(hit.Subtitle, font).TextTruncate().TextColor(selected ? EditorTheme.Ink400 : EditorTheme.InkDim)
                            .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleRight);
                    }
                }
            });
        }
    }

    internal void RebuildIfNeeded()
    {
        if (string.Equals(_query, _lastQuery, StringComparison.Ordinal) && _scope == _lastScope)
            return;
        _lastQuery = _query;
        _lastScope = _scope;
        RebuildResults(_query, _scope);
    }

    internal void RebuildResults(string rawQuery, SearchScope selectedScope)
    {
        _hits.Clear();

        string q = (rawQuery ?? string.Empty).Trim();
        SearchScope effectiveScope = selectedScope;
        if (q.StartsWith("h:", StringComparison.OrdinalIgnoreCase)) { effectiveScope = SearchScope.Hierarchy; q = q[2..].Trim(); }
        else if (q.StartsWith("p:", StringComparison.OrdinalIgnoreCase)) { effectiveScope = SearchScope.Assets; q = q[2..].Trim(); }
        else if (q.StartsWith("m:", StringComparison.OrdinalIgnoreCase)) { effectiveScope = SearchScope.Menus; q = q[2..].Trim(); }
        else if (q.StartsWith("s:", StringComparison.OrdinalIgnoreCase)) { effectiveScope = SearchScope.Settings; q = q[2..].Trim(); }

        if (effectiveScope == SearchScope.All || effectiveScope == SearchScope.Hierarchy)
            CollectHierarchyHits(q);
        if (effectiveScope == SearchScope.All || effectiveScope == SearchScope.Assets)
            CollectAssetHits(q);
        if (effectiveScope == SearchScope.All || effectiveScope == SearchScope.Menus)
            CollectMenuHits(q);
        if (effectiveScope == SearchScope.All || effectiveScope == SearchScope.Settings)
            CollectSettingsHits(q);

        _hits.Sort(static (a, b) =>
        {
            int cmp = b.Score.CompareTo(a.Score);
            return cmp != 0 ? cmp : StringComparer.OrdinalIgnoreCase.Compare(a.Title, b.Title);
        });

        if (_hits.Count > MaxResults)
            _hits.RemoveRange(MaxResults, _hits.Count - MaxResults);

        if (_selectedIndex >= _hits.Count)
            _selectedIndex = Math.Max(0, _hits.Count - 1);
    }

    private void CollectHierarchyHits(string query)
    {
        var scene = Scene.Current;
        if (scene == null) return;
        foreach (var root in scene.RootObjects)
            VisitGameObject(root, "", query);
    }

    private void VisitGameObject(GameObject go, string parentPath, string query)
    {
        if (go == null) return;
        string path = parentPath.Length == 0 ? go.Name : parentPath + "/" + go.Name;
        int score = ScoreMatch(go.Name, path, query);
        if (score > 0)
        {
            var captured = go;
            _hits.Add(new SearchHit(SearchScope.Hierarchy, go.Name,
                parentPath.Length == 0 ? "Hierarchy" : parentPath,
                EditorIcons.Cube, score + 10,
                () =>
                {
                    Selection.Select(captured);
                    EditorApplication.Instance?.OpenPanel(typeof(InspectorPanel));
                }));
        }

        var children = go.Children;
        for (int i = 0; i < children.Count; i++)
            VisitGameObject(children[i], path, query);
    }

    private void CollectAssetHits(string query)
    {
        var db = EditorAssetBackend.Instance;
        if (db == null) return;
        int added = 0;
        foreach (var entry in db.GetAllEntries())
        {
            string rel = entry.Path ?? string.Empty;
            string name = System.IO.Path.GetFileName(rel);
            int score = ScoreMatch(name, rel, query);
            if (score <= 0) continue;

            Guid guid = entry.Guid;
            _hits.Add(new SearchHit(SearchScope.Assets, name, rel,
                EditorRegistries.GetFileIcon(name), score,
                () =>
                {
                    Selection.Ping(guid);
                    EditorApplication.Instance?.OpenPanel(typeof(ProjectPanel));
                }));
            if (++added >= MaxResults * 2) break;
        }
    }

    private void CollectMenuHits(string query)
    {
        var roots = MenuRegistry.RootMenus;
        for (int i = 0; i < roots.Count; i++)
            VisitMenu(roots[i], "", query);
    }

    private void VisitMenu(AppMenuItem item, string prefix, string query)
    {
        if (item.IsSeparator) return;
        string label = item.DynamicLabelFunc?.Invoke() ?? item.Label;
        string path = prefix.Length == 0 ? label : prefix + "/" + label;
        if (item.HasSubItems)
        {
            for (int i = 0; i < item.SubItems.Count; i++)
                VisitMenu(item.SubItems[i], path, query);
            return;
        }

        int score = ScoreMatch(label, path, query);
        if (score <= 0 || item.OnClick == null) return;
        string subtitle = string.IsNullOrEmpty(item.Shortcut) ? prefix : $"{prefix}  ({item.Shortcut})";
        var action = item.OnClick;
        _hits.Add(new SearchHit(SearchScope.Menus, label, subtitle,
            string.IsNullOrEmpty(item.Icon) ? EditorIcons.Bars : item.Icon, score + 5, action));
    }

    private void CollectSettingsHits(string query)
    {
        var entries = EditorRegistries.SettingsEntries;
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (entry.Instance == null || !entry.Instance.DrawInProjectSettingsPanel) continue;
            int score = ScoreMatch(entry.Name, "Project Settings/" + entry.Name, query);
            if (score <= 0) continue;
            string pageName = entry.Name;
            _hits.Add(new SearchHit(SearchScope.Settings, pageName, "Project Settings",
                EditorIcons.Gear, score + 6,
                () =>
                {
                    var app = EditorApplication.Instance;
                    if (app == null) return;
                    app.OpenPanel(typeof(ProjectSettingsPanel));
                    if (app.FindOpenPanel(typeof(ProjectSettingsPanel)) is ProjectSettingsPanel ps)
                        ps.SelectSettingsByName(pageName);
                }));
        }

        int prefScore = ScoreMatch("Preferences", "Edit/Preferences", query);
        if (prefScore > 0)
        {
            _hits.Add(new SearchHit(SearchScope.Settings, "Preferences", "Editor Preferences",
                EditorIcons.Sliders, prefScore + 6,
                () => EditorApplication.Instance?.OpenPanel(typeof(PreferencesPanel))));
        }
    }

    internal static int ScoreMatch(string primary, string secondary, string query)
    {
        if (string.IsNullOrEmpty(query)) return 10;
        if (string.Equals(primary, query, StringComparison.OrdinalIgnoreCase)) return 100;
        if (primary.StartsWith(query, StringComparison.OrdinalIgnoreCase)) return 80;
        if (primary.Contains(query, StringComparison.OrdinalIgnoreCase)) return 60;
        if (secondary.Contains(query, StringComparison.OrdinalIgnoreCase)) return 40;

        // Subsequence fuzzy match on primary
        int qi = 0;
        for (int i = 0; i < primary.Length && qi < query.Length; i++)
        {
            if (char.ToUpperInvariant(primary[i]) == char.ToUpperInvariant(query[qi]))
                qi++;
        }
        return qi == query.Length ? 25 : 0;
    }
}
