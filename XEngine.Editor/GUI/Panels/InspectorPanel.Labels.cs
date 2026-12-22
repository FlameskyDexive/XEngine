using System;
using XEngine.Editor.Theming;
using XEngine.Editor.UI;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.Events;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;

namespace XEngine.Editor.GUI.Panels;

public partial class InspectorPanel
{
    private AssetLabelEditSession? _labelSession;
    private EditorAssetBackend? _labelBackend;
    private Guid _labelGuid;
    private string? _labelPath;
    private string? _labelError;
    private string _newAssetLabel = "";
    private bool _assetLabelsExpanded;
    private Action<ClickEvent>? _assetLabelsToggleClick;

    private void ResetAssetLabels()
    {
        ClearMaterialLabelsToolbar();
        _materialChipSource = null;
        _materialChipPaper = null; _materialChipSession = null;
        _materialChips.Clear(); _materialChipClicks.Clear();
        _labelSession = null;
        _labelBackend = null;
        _labelGuid = Guid.Empty;
        _labelPath = null;
        _labelError = null;
        _newAssetLabel = "";
        _assetLabelsExpanded = false;
    }

    private void LoadAssetLabels(EditorAssetBackend db, AssetEntry entry)
    {
        _labelSession = null;
        _labelError = null;
        try { _labelSession = AssetLabelEditSession.Load(db, entry); }
        catch (Exception ex) { _labelError = ex.Message; }
    }

    private bool OwnsAssetLabels(AssetLabelEditSession session, AssetEntry entry)
        => ReferenceEquals(_labelSession, session) && ReferenceEquals(_labelBackend, EditorAssetBackend.Instance)
            && session.Matches(_labelBackend!, entry);

    private (AssetEntry? Entry, bool ReadOnly) PrepareAssetLabels(ContentItem item)
    {
        var db = EditorAssetBackend.Instance;
        var entry = item.IsSubAsset ? db?.GetEntry(item.ParentGuid) : db?.GetEntry(item.RelativePath);
        if (db == null || entry == null) return (null, true);
        bool readOnly = item.IsSubAsset || _debugMode || Application.IsPlaying
            || entry.Path.Replace('\\', '/').StartsWith("Packages/", StringComparison.OrdinalIgnoreCase);
        if (!ReferenceEquals(_labelBackend, db) || _labelGuid != entry.Guid || _labelPath != entry.Path)
        {
            ResetAssetLabels();
            _labelBackend = db;
            _labelGuid = entry.Guid;
            _labelPath = entry.Path;
            if (!readOnly) LoadAssetLabels(db, entry);
        }
        if (!readOnly && _labelSession == null && _labelError == null) LoadAssetLabels(db, entry);
        if (!readOnly && _labelSession != null && !SameLabelValues(_labelSession.Labels, entry.Labels))
            LoadAssetLabels(db, entry);
        return (entry, readOnly);
    }

    private void DrawAssetLabels(Paper paper, Scribe.FontFile font, ContentItem item, bool compactFooter = false)
    {
        var (entry, readOnly) = PrepareAssetLabels(item);
        var db = _labelBackend;
        if (entry == null || db == null) return;

        var session = _labelSession;
        string[] labels = session?.Labels ?? entry.Labels;
        if (compactFooter)
        {
            DrawAssetLabelsDisclosure(paper, "insp_labels_footer", "Labels", labels.Length,
                _assetLabelsExpanded, _assetLabelsToggleClick ??= ToggleAssetLabels);
            if (!_assetLabelsExpanded) return;

            if (!readOnly)
                Origami.Button(paper, "insp_labels_reload", "Reload Labels", () =>
                {
                    if (ReferenceEquals(_labelBackend, db) && _labelGuid == entry.Guid && _labelPath == entry.Path)
                        LoadAssetLabels(db, entry);
                }).Height(22).Show();
        }
        else
        {
            using (paper.Row("insp_labels_header").Width(UnitValue.Stretch()).Height(24).RowBetween(6).Enter())
            {
                paper.Box("insp_labels_title").Width(UnitValue.Stretch()).Height(24).IsNotInteractable()
                    .Text(item.IsSubAsset ? "Labels (source asset)" : "Labels", font)
                    .TextColor(EditorTheme.Ink500).FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleLeft);
                if (!readOnly)
                    Origami.Button(paper, "insp_labels_reload", "Reload Labels", () =>
                    {
                        if (ReferenceEquals(_labelBackend, db) && _labelGuid == entry.Guid && _labelPath == entry.Path)
                            LoadAssetLabels(db, entry);
                    }).Height(22).Show();
            }
        }
        for (int i = 0; i < labels.Length; i++)
        {
            string label = labels[i];
            string id = UiId.Cat("insp_label_", i);
            using (paper.Row(id).Width(UnitValue.Stretch()).Height(24).RowBetween(6).Enter())
            {
                paper.Box(id + "_text").Width(UnitValue.Stretch()).Height(24).Clip().IsNotInteractable()
                    .Text(label, font).TextColor(EditorTheme.Ink500).FontSize(EditorTheme.FontSizeSmall)
                    .Alignment(TextAlignment.MiddleLeft);
                if (!readOnly && session != null)
                    Origami.Button(paper, id + "_remove", "Remove", () =>
                    {
                        if (OwnsAssetLabels(session, entry)) session.Remove(label);
                    }).Width(64).Height(22).Show();
            }
        }
        if (readOnly)
            Origami.Label(paper, "insp_labels_readonly", "Labels are read-only for this selection.").FontSize(EditorTheme.FontSizeSmall).Show();
        else if (session != null)
        {
            using (paper.Row("insp_labels_add_row").Width(UnitValue.Stretch()).Height(26).RowBetween(6).Enter())
            {
                Origami.TextField(paper, "insp_labels_new_" + entry.Guid.ToString("N"), _newAssetLabel, text =>
                {
                    if (OwnsAssetLabels(session, entry)) _newAssetLabel = text;
                }).Placeholder("New label...").MaxLength(128).Height(24).Show();
                Origami.Button(paper, "insp_labels_add", "Add", () =>
                {
                    if (OwnsAssetLabels(session, entry) && session.Add(_newAssetLabel)) _newAssetLabel = "";
                }).Width(48).Height(24).Disabled(string.IsNullOrWhiteSpace(_newAssetLabel)).Show();
            }
        }
        string? error = session?.Error ?? _labelError;
        if (error != null)
            Origami.Label(paper, "insp_labels_error", error).FontSize(EditorTheme.FontSizeSmall).Show();
        Origami.Separator(paper, "insp_labels_separator").Show();
    }

    internal static void DrawAssetLabelsDisclosure(Paper paper, string id, string label, int count,
        bool expanded, Action<ClickEvent> onClick)
    {
        var font = EditorTheme.DefaultFont;
        if (font == null) return;
        using (paper.Row(id).Width(UnitValue.Stretch()).Height(22).Padding(4, 4, 0, 0).RowBetween(6)
            .OnClick(onClick).Cursor(PaperCursor.Pointer).Hovered.BackgroundColor(EditorTheme.Hover).End().Enter())
        {
            paper.Box(id + "_tag").Size(14, 20).IsNotInteractable()
                .Text(EditorIcons.Tag, font).TextColor(EditorTheme.Ink400).FontSize(10)
                .Alignment(TextAlignment.MiddleCenter);
            paper.Box(id + "_label").Width(UnitValue.Stretch()).Height(20).IsNotInteractable()
                .Text($"{label} ({count})", font).TextColor(EditorTheme.Ink400)
                .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleLeft).TextTruncate();
            paper.Box(id + "_chevron").Width(14).Height(20).IsNotInteractable()
                .Text(expanded ? EditorIcons.ChevronDown : EditorIcons.ChevronRight, font)
                .TextColor(EditorTheme.Ink400).FontSize(9).Alignment(TextAlignment.MiddleCenter);
        }
    }

    private void ToggleAssetLabels(ClickEvent _) => _assetLabelsExpanded = !_assetLabelsExpanded;

    private static bool SameLabelValues(string[] a, string[] b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
            if (!string.Equals(a[i], b[i], StringComparison.Ordinal)) return false;
        return true;
    }
}
