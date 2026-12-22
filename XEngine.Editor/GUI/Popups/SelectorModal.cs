// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Editor.Theming;
using XEngine.Editor.Utils;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Rosetta;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI.Popups;

/// <summary>
/// Controls which tabs are available in the selector.
/// </summary>
[Flags]
public enum SelectorTabs
{
    Scene = 1,
    Assets = 2,
    Both = Scene | Assets,
}

/// <summary>
/// Unified asset/scene selector modal. Provides two tabs:
/// <list type="bullet">
///   <item><b>Scene</b> lists GameObjects and components from the current scene (list view).</item>
///   <item><b>Assets</b> lists project + built-in assets with thumbnails (grid view).</item>
/// </list>
/// Only one selector can be open at a time.
/// </summary>
public static class SelectorModal
{
    // ---- State ----
    private static CustomDrawModal? _modal;
    private static WeakReference<EditorAssetBackend>? _backend;
    private static string _title = "";
    private static Type _targetType = typeof(object);
    private static Func<Type, bool>? _typeFilter;
    private static string? _typeCaption;
    private static long _session;

    [OnAssemblyUnload]
    internal static void ClearForReload()
    {
        Close();
        _targetType = typeof(object);
    }
    private static SelectorTabs _tabs;
    private static SelectorTabs _activeTab;
    private static Action<object?>? _callback;
    private static string _searchText = "";
    private static string _identitySearch = "";
    private static Guid _identityGuid;
    private static string _identityName = "";
    private static string _identityTypeName = "";
    private static string _identityLabel = "";
    private static string _identityPath = "";
    private static TooltipContent? _identityTooltip;

    public static bool IsOpen
    {
        get
        {
            if (_modal != null && !Modal.Contains(_modal)) Close();
            return _modal != null;
        }
    }

    /// <summary>
    /// Open the selector modal.
    /// </summary>
    /// <param name="title">Modal title (e.g. "Select Mesh").</param>
    /// <param name="targetType">The type being selected (e.g. typeof(Transform), typeof(Mesh), typeof(Rigidbody3D)).</param>
    /// <param name="tabs">Which tabs to show.</param>
    /// <param name="onSelect">Callback with the selected value, or null for "None".</param>
    public static void Open(string title, Type targetType, SelectorTabs tabs, Action<object?> onSelect)
        => Open(title, targetType, tabs, onSelect, Origami.ActivePaper);

    /// <summary>Open on one surface; null preserves host-independent programmatic use.</summary>
    public static void Open(string title, Type targetType, SelectorTabs tabs, Action<object?> onSelect, Paper? owner)
        => OpenCore(title, targetType, tabs, onSelect, owner, null, null);

    internal static void OpenFiltered(string title, string caption, Func<Type, bool> acceptsType, Action<object?> onSelect, Paper owner)
        => OpenCore(title, typeof(EngineObject), SelectorTabs.Assets, onSelect, owner, acceptsType, caption);

    private static void OpenCore(string title, Type targetType, SelectorTabs tabs, Action<object?> onSelect, Paper? owner,
        Func<Type, bool>? filter, string? caption)
    {
        Close();
        _typeFilter = filter;
        _typeCaption = caption;
        _title = title;
        _targetType = targetType;
        _tabs = tabs;
        _callback = onSelect;
        _searchText = "";
        _identitySearch = "";
        ClearAssetIdentity();
        _activeTab = tabs.HasFlag(SelectorTabs.Scene) ? SelectorTabs.Scene : SelectorTabs.Assets;
        _backend = EditorAssetBackend.Instance is { } db ? new(db) : null;
        _modal = new CustomDrawModal(static (paper, layer, _) => DrawInternal(paper, layer))
        {
            CloseOnBackdrop = true, CloseOnEscape = true, Closed = Close
        };
        Modal.Push(_modal, owner);
    }

    public static void Close()
    {
        _session++;
        if (_modal != null) Modal.Remove(_modal);
        _modal = null;
        _backend = null;
        _callback = null;
        _title = _searchText = _identitySearch = "";
        _targetType = typeof(object);
        _typeFilter = null;
        _typeCaption = null;
        ClearAssetIdentity();
    }

    private static void SelectValue(object? value)
    {
        if (!IsOpen || !BackendMatches()) { Close(); return; }
        if (value is EngineObject { IsDisposed: true } || value != null &&
            (!_targetType.IsInstanceOfType(value) || _typeFilter?.Invoke(value.GetType()) == false)) return;
        var callback = _callback;
        Close();
        callback?.Invoke(value);
    }

    private static void SelectSession(long session, object? value)
    {
        if (session == _session) SelectValue(value);
    }

    private static bool BackendMatches()
        => _backend == null ? EditorAssetBackend.Instance == null
            : _backend.TryGetTarget(out var db) && ReferenceEquals(db, EditorAssetBackend.Instance);

    private static void DrawInternal(Paper paper, int layer)
    {
        if (!IsOpen) return;
        if (!BackendMatches())
        {
            Close();
            return;
        }

        var font = EditorTheme.DefaultFont;
        if (font == null) return;
        if (_identitySearch != _searchText)
        {
            ClearAssetIdentity();
            _identitySearch = _searchText;
        }
        float width = MathF.Min(380, MathF.Max(1, (float)paper.ScreenRect.Size.X - 16));
        float height = MathF.Min(460, MathF.Max(1, paper.Height - 16));

        // Modal window (backdrop handled by modal stack)
        using (paper.Column("sel_modal")
            .PositionType(PositionType.SelfDirected)
            .Position((paper.Width - width) * .5f, (paper.Height - height) * .5f)
            .Size(width, height)
            .BackgroundColor(EditorTheme.Neutral300)
            .BorderColor(EditorTheme.Ink200).BorderWidth(1).Rounded(8)
            .Layer(layer)
            .StopEventPropagation()
            .Enter())
        {
            DrawHeader(paper, font);
            DrawSearchBar(paper, font);

            if (_tabs.HasFlag(SelectorTabs.Scene) && _tabs.HasFlag(SelectorTabs.Assets))
                DrawTabs(paper, font);

            // Content
            float contentH = height - 32 - 30 - 8;
            if (_tabs.HasFlag(SelectorTabs.Scene) && _tabs.HasFlag(SelectorTabs.Assets))
                contentH -= 28; // tabs row

            if (_activeTab == SelectorTabs.Scene)
                DrawSceneTab(paper, font, width, MathF.Max(1, contentH));
            else
            {
                DrawAssetsTab(paper, font, width, MathF.Max(1, contentH - 64));
                DrawAssetIdentity(paper, font);
            }
        }
    }

    // ================================================================
    //  Header
    // ================================================================

    private static void DrawHeader(Paper paper, XEngine.Scribe.FontFile font)
    {
        using (paper.Row("sel_header")
            .Height(32).ChildLeft(12).ChildRight(8).RowBetween(8)
            .BackgroundColor(EditorTheme.Neutral200)
            .Enter())
        {
            paper.Box("sel_title").Height(32)
                .Text(_title, font)
                .TextColor(EditorTheme.Ink500)
                .FontSize(EditorTheme.FontSize).Alignment(TextAlignment.MiddleLeft);

            paper.Box("sel_spacer");

            paper.Box("sel_close")
                .Width(24).Height(24).Rounded(4)
                .Hovered.BackgroundColor(EditorTheme.Red300).End()
                .Text(EditorIcons.Xmark, font).TextColor(EditorTheme.Ink400)
                .FontSize(12f).Alignment(TextAlignment.MiddleCenter)
                .OnClick(0, (_, _) => Close());
        }
    }

    // ================================================================
    //  Search bar
    // ================================================================

    private static void DrawSearchBar(Paper paper, XEngine.Scribe.FontFile font)
    {
        using (paper.Row("sel_searchrow").Height(30).Margin(6, 6, 6, 0).RowBetween(4).Enter())
        {
            paper.Box("sel_search_ico")
                .Width(18).Height(24)
                .Text(EditorIcons.MagnifyingGlass, font).TextColor(EditorTheme.Ink400)
                .FontSize(10f).Alignment(TextAlignment.MiddleCenter);

            Origami.SearchField(paper, "sel_search", _searchText, v => _searchText = v).Show();
        }
    }

    // ================================================================
    //  Tabs (Scene / Assets)
    // ================================================================

    private static void DrawTabs(Paper paper, XEngine.Scribe.FontFile font)
    {
        using (paper.Row("sel_tabs").Height(28).Margin(6, 6, 0, 0).RowBetween(2).Enter())
        {
            DrawTabButton(paper, font, "sel_tab_scene", $"{EditorIcons.Sitemap}  {Loc.Get("panel.scene")}", SelectorTabs.Scene);
            DrawTabButton(paper, font, "sel_tab_assets", $"{EditorIcons.FolderOpen}  {Loc.Get("menu.assets")}", SelectorTabs.Assets);
        }
    }

    private static void DrawTabButton(Paper paper, XEngine.Scribe.FontFile font, string id, string label, SelectorTabs tab)
    {
        bool active = _activeTab == tab;
        paper.Box(id)
            .Height(24).Rounded(4)
            .BackgroundColor(active ? EditorTheme.Purple400 : EditorTheme.Neutral200)
            .Hovered.BackgroundColor(active ? EditorTheme.Purple400 : EditorTheme.Ink200).End()
            .Text(label, font)
            .TextColor(active ? EditorTheme.Ink500 : EditorTheme.Ink400)
            .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleCenter)
            .OnClick(tab, (t, _) => { _activeTab = t; ClearAssetIdentity(); });
    }

    // ================================================================
    //  Scene tab list of GameObjects / Components
    // ================================================================

    private static void DrawSceneTab(Paper paper, XEngine.Scribe.FontFile font, float width, float height)
    {
        long session = _session;
        var scene = Runtime.Resources.Scene.Current;
        if (scene == null)
        {
            paper.Box("sel_scene_empty").Height(40)
                .Text(Loc.Get("selector.no_scene"), font)
                .TextColor(EditorTheme.Ink300)
                .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleCenter);
            return;
        }

        // Determine what we're listing
        bool isTransform = typeof(Transform).IsAssignableFrom(_targetType);
        bool isGameObject = typeof(GameObject).IsAssignableFrom(_targetType);
        bool isComponent = typeof(MonoBehaviour).IsAssignableFrom(_targetType);

        Origami.ScrollView(paper, "sel_scene_scroll", width, height).Padding(4, 4, 4, 0).Body(() =>
        {
            // None option always first
            paper.Box("sel_s_none")
                .Height(EditorTheme.RowHeight).ChildLeft(8)
                .Hovered.BackgroundColor(EditorTheme.Purple400).End()
                .Rounded(3)
                .Text($"{EditorIcons.Circle}  None ({_targetType.Name})", font)
                .TextColor(EditorTheme.Ink400)
                .FontSize(EditorTheme.FontSize).Alignment(TextAlignment.MiddleLeft)
                .OnClick(session, static (s, _) => SelectSession(s, null));

            int idx = 0;
            foreach (var go in scene.AllObjects)
            {
                if (go.HideFlags.HasFlag(HideFlags.Hide) || go.HideFlags.HasFlag(HideFlags.HideAndDontSave))
                    continue;

                if (isTransform || isGameObject)
                {
                    // Filter by search
                    if (!string.IsNullOrEmpty(_searchText) &&
                        !go.Name.Contains(_searchText, StringComparison.OrdinalIgnoreCase))
                        continue;

                    object selectValue = isTransform ? go.Transform : go;
                    string path = EditorUtils.GetHierarchyPath(go);
                    string detail = string.IsNullOrEmpty(path) ? "" : path;

                    DrawSceneItem(paper, font, $"sel_s_{idx++}", go.Name, detail,
                        GetGOIcon(go), selectValue);
                }
                else if (isComponent)
                {
                    // List matching components
                    foreach (var comp in go.GetComponents<MonoBehaviour>())
                    {
                        if (!_targetType.IsAssignableFrom(comp.GetType())) continue;

                        string compName = $"{comp.GetType().Name}";
                        if (!string.IsNullOrEmpty(_searchText) &&
                            !compName.Contains(_searchText, StringComparison.OrdinalIgnoreCase) &&
                            !go.Name.Contains(_searchText, StringComparison.OrdinalIgnoreCase))
                            continue;

                        DrawSceneItem(paper, font, $"sel_s_{idx++}", go.Name, compName,
                            EditorIcons.PuzzlePiece, comp);
                    }
                }

                if (idx > 200) break;
            }

            if (idx == 0)
            {
                paper.Box("sel_scene_none").Height(40)
                    .Text(Loc.Get("selector.no_objects"), font)
                    .TextColor(EditorTheme.Ink300)
                    .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleCenter);
            }
        });
    }

    private static void DrawSceneItem(Paper paper, XEngine.Scribe.FontFile font,
        string id, string name, string detail, string icon, object value)
    {
        using (paper.Row(id)
            .Height(EditorTheme.RowHeight).ChildLeft(8).RowBetween(4)
            .Hovered.BackgroundColor(EditorTheme.Purple400).End()
            .Rounded(3)
            .OnClick((value, _session), static (cap, _) =>
            {
                SelectSession(cap.Item2, cap.value);
            })
            .Enter())
        {
            paper.Box($"{id}_ico")
                .Width(14).Height(EditorTheme.RowHeight)
                .Text(icon, font).TextColor(EditorTheme.Ink400)
                .FontSize(9f).Alignment(TextAlignment.MiddleCenter);

            paper.Box($"{id}_name")
                .Width(UnitValue.Stretch()).Height(EditorTheme.RowHeight).Clip()
                .Text(name, font).TextColor(EditorTheme.Ink500)
                .FontSize(EditorTheme.FontSize).Alignment(TextAlignment.MiddleLeft);

            if (!string.IsNullOrEmpty(detail))
            {
                paper.Box($"{id}_detail")
                    .Width(UnitValue.Stretch()).Height(EditorTheme.RowHeight).ChildRight(4).Clip()
                    .Text(detail, font).TextColor(EditorTheme.Ink300)
                    .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleRight);
            }
        }
    }

    // ================================================================
    //  Assets tab grid with thumbnails
    // ================================================================

    private static void DrawAssetsTab(Paper paper, XEngine.Scribe.FontFile font, float width, float height)
    {
        long session = _session;
        var db = EditorAssetBackend.Instance;
        List<(Guid guid, string name, string parentPath, Type assetType)>? items = null;
        if (db != null)
        {
            items = new(200);
            // Bound the matching results, not the source inventory: a model after
            // the first 200 assets must remain searchable without loading it.
            foreach (var item in db.FindAllOfType(_targetType))
            {
                if (_typeFilter?.Invoke(item.assetType) == false) continue;
                if (!string.IsNullOrEmpty(_searchText)
                    && !item.name.Contains(_searchText, StringComparison.OrdinalIgnoreCase))
                    continue;
                items.Add(item);
                if (items.Count == 200) break;
            }
        }

        const float cellSize = 72f;
        const float labelH = 18f;
        const float totalCellH = cellSize + labelH;
        float gridWidth = width - 12;

        Origami.ScrollView(paper, "sel_asset_scroll", width, height).Padding(4, 4, 4, 0).Body(() =>
        {
            // None option always first
            paper.Box("sel_a_none")
                .Height(EditorTheme.RowHeight).ChildLeft(8)
                .Hovered.BackgroundColor(EditorTheme.Purple400).End()
                .Rounded(3)
                .Text($"{EditorIcons.Circle}  None ({_typeCaption ?? _targetType.Name})", font)
                .TextColor(EditorTheme.Ink400)
                .FontSize(EditorTheme.FontSize).Alignment(TextAlignment.MiddleLeft)
                .OnHover(0, static (_, _) => ClearAssetIdentity())
                .OnClick(session, static (s, _) => SelectSession(s, null));

            if (items == null)
            {
                paper.Box("sel_asset_empty").Height(40)
                    .Text(Loc.Get("selector.no_database"), font)
                    .TextColor(EditorTheme.Ink300)
                    .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleCenter);
            }
            else if (items.Count == 0)
            {
                paper.Box("sel_asset_none").Height(40)
                    .Text(Loc.Get("selector.no_assets"), font)
                    .TextColor(EditorTheme.Ink300)
                    .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleCenter);
            }
            else
            {
                int cols = Math.Max(1, (int)((gridWidth + 4) / (cellSize + 4)));
                int row = 0;
                for (int i = 0; i < items.Count; i += cols)
                {
                    using (paper.Row($"sel_ar_{row}")
                        .Height(totalCellH)
                        .RowBetween(4)
                        .Enter())
                    {
                        for (int j = 0; j < cols && i + j < items.Count; j++)
                        {
                            int idx = i + j;
                            var (guid, name, parentPath, assetType) = items[idx];
                            DrawAssetGridItem(paper, font, $"sel_a_{idx}", guid, name, parentPath, assetType.Name, cellSize, labelH, totalCellH);
                        }
                    }
                    row++;
                }
            }
        });
    }

    private static void DrawAssetGridItem(Paper paper, XEngine.Scribe.FontFile font,
        string id, Guid guid, string name, string path, string typeName, float cellSize, float labelH, float totalCellH)
    {
        var thumbTex = EditorAssetBackend.Instance?.GetThumbnailTexture(guid);

        using (paper.Column(id)
            .Width(cellSize).Height(totalCellH)
            .Hovered.BackgroundColor(EditorTheme.Hover).End()
            .Rounded(4)
            .OnClick((guid, _session), static (cap, _) =>
            {
                if (cap.Item2 != _session || !IsOpen || !BackendMatches()) return;
                var asset = Runtime.AssetDatabase.Get(cap.guid);
                // A failed/streaming load is not the explicit None choice.
                if (asset != null) SelectSession(cap.Item2, asset);
            })
            .OnHover((guid, name, path, typeName), static (item, e) =>
            {
                // Keep only identity strings and one tooltip; do not load the asset
                // or retain its Type/ALC just to distinguish same-name choices.
                if (_identityGuid != item.guid || _identityName != item.name
                    || _identityPath != item.path || _identityTypeName != item.typeName || _identityTooltip == null)
                {
                    _identityGuid = item.guid;
                    _identityName = item.name;
                    _identityTypeName = item.typeName;
                    string type = PropertyGridUtils.NicifyName(item.typeName);
                    _identityLabel = $"{item.name} ({type})";
                    _identityPath = item.path;
                    _identityTooltip = new TooltipContent { Title = type, Text = item.name + "\n" + item.path, MaxWidth = 360 };
                }
                TooltipSystem.Hover(e.Source, _identityTooltip);
            })
            .Enter())
        {
            if (thumbTex != null)
            {
                paper.Box($"{id}_t")
                    .Width(cellSize - 4).Height(cellSize - 4)
                    .Margin(2, 2, 2, 0).Rounded(4)
                    .OnPostLayout((handle, rect) => paper.Draw(ref handle, (canvas, r) =>
                    {
                        canvas.DrawImage(thumbTex,
                            (float)r.Min.X, (float)r.Min.Y,
                            (float)r.Size.X, (float)r.Size.Y);
                    }));
            }
            else
            {
                paper.Box($"{id}_t")
                    .Width(cellSize - 4).Height(cellSize - 4)
                    .Margin(2, 2, 2, 0).Rounded(4)
                    .Text(EditorIcons.Cube, font)
                    .TextColor(EditorTheme.Ink400)
                    .FontSize(cellSize * 0.45f)
                    .Alignment(TextAlignment.MiddleCenter);
            }

            paper.Box($"{id}_l")
                .Width(cellSize).Height(labelH).Clip()
                .Text(name, font)
                .TextColor(EditorTheme.Ink500)
                .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleCenter);
        }
    }

    // ================================================================
    //  Helpers
    // ================================================================

    private static void ClearAssetIdentity()
    {
        _identityGuid = Guid.Empty;
        _identityName = "";
        _identityTypeName = "";
        _identityLabel = "";
        _identityPath = "";
        _identityTooltip = null;
    }

    private static void DrawAssetIdentity(Paper paper, XEngine.Scribe.FontFile font)
    {
        using (paper.Column("sel_identity").Height(64).Padding(8, 8, 6, 6)
            .BackgroundColor(EditorTheme.Neutral200).Enter())
        {
            var label = paper.Box("sel_identity_name").Height(18).Clip()
                .Text(_identityLabel, font).FontSize(EditorTheme.FontSizeSmall)
                .TextColor(EditorTheme.Ink500).Alignment(TextAlignment.MiddleLeft);
            var path = paper.Box("sel_identity_path").Height(34).Clip()
                .Text(_identityPath, font).FontSize(EditorTheme.FontSizeSmall)
                .Wrap(XEngine.Scribe.TextWrapMode.Wrap)
                .TextColor(EditorTheme.Ink400).Alignment(TextAlignment.Left);
            if (_identityTooltip != null)
            {
                label.Tooltip(_identityTooltip);
                path.Tooltip(_identityTooltip);
            }
        }
    }

    private static string GetGOIcon(GameObject go)
    {
        if (go.GetComponent<Camera>() != null) return EditorIcons.Camera;
        if (go.GetComponent<Light>() != null) return EditorIcons.Sun;
        if (go.GetComponent<MeshRenderer>() != null) return EditorIcons.Cube;
        if (go.GetComponent<SkinnedMeshRenderer>() != null) return EditorIcons.Cubes;
        return EditorIcons.Circle;
    }

}
