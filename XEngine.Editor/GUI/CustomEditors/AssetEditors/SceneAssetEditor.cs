using System;

using XEngine.Editor.Core;
using XEngine.Editor.GUI;
using XEngine.Editor.GUI.Registries;
using XEngine.Rosetta;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.Inspector;

/// <summary>Scene assets need only their path in Normal mode. Debug resolves the indexed
/// dependencies without instantiating any of the scene's objects.</summary>
[CustomAssetEditor(typeof(Scene))]
public class SceneAssetEditor : AssetImporterEditor
{
    // Resolved, de-duplicated list of true top-level asset references (cached per scene).
    private AssetEntry? _cachedEntry;
    private long _cachedRevision;
    private Guid[]? _cachedDependencies;
    internal override bool InspectFromMetadata => true;
    private readonly System.Collections.Generic.List<Guid> _refs = new();

    public override AssetInspectorCapabilities Capabilities => new(
        CanEdit: false,
        HasImporterSettings: false,
        SupportsSubAssets: false,
        SupportsMultiEdit: false,
        SupportsPreview: false,
        PreviewKind: AssetPreviewKind.None,
        ThumbnailKind: AssetPreviewKind.Scene);

    public override void OnGUI(Paper paper, string id, AssetEntry entry, EngineObject? asset)
    {
        var font = EditorTheme.DefaultFont;
        if (font == null) return;
        EditorGUI.Row(paper, $"{id}_path", Loc.Get("inspector.path"), () =>
            paper.Box($"{id}_path_value").Height(EditorTheme.RowHeight).Text(entry.Path, font)
                .TextColor(EditorTheme.Ink400).FontSize(EditorTheme.FontSizeSmall)
                .Alignment(TextAlignment.MiddleLeft).TextTruncate());
    }

    public override void OnInspectorGUI(Paper paper, string id, AssetEntry entry, EngineObject? asset,
        in AssetInspectorContext context)
    {
        OnGUI(paper, id, entry, asset);
        if (!context.Debug || EditorTheme.DefaultFont is not { } font
            || EditorAssetBackend.Instance is not { } db) return;

        if (!ReferenceEquals(entry, _cachedEntry) || entry.ImportRevision != _cachedRevision
            || !ReferenceEquals(entry.Dependencies, _cachedDependencies))
            RebuildRefs(entry, db);

        var deps = _refs;
        var mono = EditorTheme.FontMono ?? font;
        var m = Origami.Current.Metrics;
        EditorGUI.Row(paper, $"{id}_guid", Loc.Get("inspector.guid"), () =>
            paper.Box($"{id}_guid_value").Height(EditorTheme.RowHeight).Text(entry.Guid.ToString(), mono)
                .TextColor(EditorTheme.Ink400).FontSize(EditorTheme.FontSizeSmall)
                .Alignment(TextAlignment.MiddleLeft).TextTruncate());
        EditorGUI.SectionHeader(paper, $"{id}_deps_hdr", $"{Loc.Get("inspector.scene_references")} ({deps.Count})");

        if (deps.Count == 0)
        {
            paper.Box($"{id}_deps_empty").Height(40).Margin(m.PaddingLarge, m.PaddingLarge, 0, 0)
                .IsNotInteractable().Text(Loc.Get("inspector.scene_no_references"), font)
                .TextColor(EditorTheme.Ink300).FontSize(EditorTheme.FontSizeSmall)
                .Alignment(TextAlignment.MiddleLeft);
            return;
        }

        float rowH = EditorTheme.RowHeight + 4f;
        float tableH = 26f + Math.Clamp(deps.Count, 1, 14) * rowH;
        float tableW = context.Width > 0 ? context.Width - 2 * m.PaddingLarge - 16f : 400f;

        using (paper.Box($"{id}_deps_wrap").Height(UnitValue.Auto)
            .Margin(m.PaddingLarge, m.PaddingLarge, 0, m.SpacingLarge).Enter())
        {
            Origami.Table(paper, $"{id}_deps_tbl", -1, _ => { })
                .Bordered(true)
                .Scroll(tableW, tableH).RowHeight(rowH)
                .Virtualize()
                .Column(Loc.Get("inspector.scene_asset"), 2.2f)
                .Column(Loc.Get("inspector.type"), 1f)
                .OnRowActivate(i => Selection.Ping(deps[i]))
                .RowCount(deps.Count)
                .CellContent((row, col) => DrawDepCell(paper, font, mono, rowH, deps[row], col, db))
                .Show();
        }
    }

    // Resolve raw dependency GUIDs to their true top-level asset (sub-assets -> parent), de-duplicated,
    // so the list shows real asset references instead of sub-asset GUIDs that read as "Missing".
    private void RebuildRefs(AssetEntry entry, EditorAssetBackend db)
    {
        _cachedEntry = entry;
        _cachedRevision = entry.ImportRevision;
        _cachedDependencies = entry.Dependencies;
        _refs.Clear();
        var seen = new System.Collections.Generic.HashSet<Guid>();
        foreach (var dep in entry.Dependencies)
        {
            if (dep == Guid.Empty || dep == entry.Guid) continue; // don't list the scene itself

            Guid top;
            if (BuiltInAssets.IsBuiltIn(dep))
                top = dep;
            else
            {
                string? path = db.GuidToPathIncludingSubAssets(dep);
                top = path != null ? (db.GetEntry(path)?.Guid ?? dep) : dep;
            }

            if (top != entry.Guid && seen.Add(top))
                _refs.Add(top);
        }
    }

    private static void DrawDepCell(Paper paper, XEngine.Scribe.FontFile font, XEngine.Scribe.FontFile mono,
        float rowH, Guid guid, int col, EditorAssetBackend db)
    {
        string? path = db.GuidToPath(guid);
        bool builtIn = BuiltInAssets.IsBuiltIn(guid);

        string name;
        string typeLabel;
        if (builtIn)
        {
            name = BuiltInAssets.Entries.TryGetValue(guid, out var bi) ? bi.Name : guid.ToString()[..8];
            typeLabel = "Built-in";
        }
        else if (path != null)
        {
            name = System.IO.Path.GetFileNameWithoutExtension(path);
            typeLabel = db.GetEntry(path)?.MainAssetType?.Name ?? System.IO.Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
        }
        else
        {
            name = guid.ToString()[..8] + "...";
            typeLabel = "Missing";
        }

        if (col == 0)
        {
            var style = builtIn || path == null
                ? AssetTypeStyles.Folder
                : AssetTypeStyles.For(System.IO.Path.GetExtension(path), typeLabel);

            var ic = paper.Box($"dep_ic_{guid}").Width(20).Height(rowH).Margin(6, 0, 0, 0).IsNotInteractable();
            if (builtIn)
                ic.Text(EditorIcons.Star, font).TextColor(EditorTheme.Amber400).FontSize(EditorTheme.FontSizeSmall)
                    .Alignment(TextAlignment.MiddleCenter);
            else if (style.Badge != null)
                ic.Text(style.Badge, mono).TextColor(style.Color).FontSize(10f).Alignment(TextAlignment.MiddleCenter);
            else
                ic.Icon(paper, style.Icon, style.Color, size: 15f);

            paper.Box($"dep_nm_{guid}").Height(rowH).Margin(4, 6, 0, 0).IsNotInteractable()
                .Text(name, font).TextColor(path == null && !builtIn ? EditorTheme.Red400 : EditorTheme.Ink500)
                .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleLeft).TextTruncate();
        }
        else
        {
            paper.Box($"dep_ty_{guid}").Height(rowH).Margin(2, 6, 0, 0).IsNotInteractable()
                .Text(typeLabel, font).TextColor(EditorTheme.Ink300)
                .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleLeft).TextTruncate();
        }
    }

}
