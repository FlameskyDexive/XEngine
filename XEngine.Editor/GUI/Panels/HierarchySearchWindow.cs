// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Text.Json.Nodes;

using XEngine.Editor.Core;
using XEngine.Editor.GUI;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Rosetta;
using XEngine.Vector;

using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI.Panels;

/// <summary>A small detached Search window linked to the Hierarchy panel that opened it.</summary>
internal sealed class HierarchySearchWindow : DockPanel
{
    private readonly string _id = "hier_search_window_" + Guid.NewGuid().ToString("N");
    private Func<string>? _getOwnerQuery;
    private Action<string>? _setOwnerQuery;
    private Action<HierarchySearchWindow>? _closed;
    private string _query = "";
    private int _lastHostId = -1;
    private bool _ownerClosed;
    private bool _focusQueryOnShow = true;
    private bool _closedOnce;

    public HierarchySearchWindow() { }

    internal HierarchySearchWindow(Func<string> getOwnerQuery, Action<string> setOwnerQuery,
        Action<HierarchySearchWindow> closed)
    {
        _getOwnerQuery = getOwnerQuery ?? throw new ArgumentNullException(nameof(getOwnerQuery));
        _setOwnerQuery = setOwnerQuery ?? throw new ArgumentNullException(nameof(setOwnerQuery));
        _closed = closed ?? throw new ArgumentNullException(nameof(closed));
    }

    public override string Title => "Search";
    public override string Icon => EditorIcons.MagnifyingGlassArrowRight;
    public override Float2 MinimumSize => new(300, 86);

    internal bool OwnerClosed => _ownerClosed;
    internal bool IsClosed => _closedOnce;
    internal string Query => _getOwnerQuery?.Invoke() ?? _query;

    internal void SetQuery(string? value)
    {
        string query = value ?? "";
        if (string.Equals(Query, query, StringComparison.Ordinal)) return;
        _query = query;
        _setOwnerQuery?.Invoke(query);
        EditorApplication.Instance?.InvalidateSurface(EditorSurfaceDirtyReason.AssetData);
    }

    /// <summary>Break the link when its Hierarchy owner closes in a host shared with other panels.</summary>
    internal void DetachOwner()
    {
        if (_getOwnerQuery == null && _setOwnerQuery == null) return;
        _query = Query;
        _getOwnerQuery = null;
        _setOwnerQuery = null;
        _closed = null;
        _ownerClosed = true;
    }

    internal void RememberHost(int hostId) => _lastHostId = hostId;

    public override bool SerializeState(JsonObject state)
    {
        state["query"] = Query;
        return true;
    }

    public override void RestoreState(JsonObject state)
    {
        _query = state["query"]?.GetValue<string>() ?? "";
        _ownerClosed = true;
        _getOwnerQuery = null;
        _setOwnerQuery = null;
        _closed = null;
    }

    public override void OnClosed()
    {
        if (_closedOnce) return;
        _closedOnce = true;
        _query = Query;
        var callback = _closed;
        _closed = null;
        _getOwnerQuery = null;
        _setOwnerQuery = null;
        callback?.Invoke(this);
        CloseEmptyDetachedHost();
    }

    public override void OnGUI(Paper paper, float width, float height)
    {
        if (EditorApplication.Instance?.Workspace.FindOwner(this) is { } host)
            _lastHostId = host.Id;

        var font = EditorTheme.DefaultFont;
        if (font == null) return;

        using (paper.Column(_id + "_root").Size(width, height).Padding(10, 8, 8, 8).ColBetween(8).Enter())
        {
            EditorToolbar.Search(paper, _id + "_query", Query, SetQuery, UnitValue.Stretch(),
                    "Search Hierarchy", height: 24, fontSize: 12)
                .FocusOnShow(_focusQueryOnShow).SelectAllOnFocus()
                .Show();
            _focusQueryOnShow = false;

            string hint = _ownerClosed
                ? "The Hierarchy window closed. This query is kept here, but no longer filters a panel."
                : "Search by name or use t:Component to filter by component type.";
            paper.Box(_id + "_hint").Width(UnitValue.Stretch()).Height(UnitValue.Auto)
                .Text(hint, font).TextColor(EditorTheme.Ink300).FontSize(EditorTheme.FontSizeSmall)
                .Wrap(Scribe.TextWrapMode.Wrap).Alignment(TextAlignment.MiddleLeft).IsNotInteractable();
        }
    }

    private void CloseEmptyDetachedHost()
    {
        if (_lastHostId <= 0 || EditorApplication.Instance is not { } app) return;
        var workspace = app.Workspace;
        if (workspace.FindOwner(this) != null) return;
        if (workspace.FindHost(_lastHostId) is { HasPanels: false } host)
            workspace.TryDestroyHost(host.Id, out _);
    }
}
