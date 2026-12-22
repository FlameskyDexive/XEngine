using System;
using System.Collections.Generic;
using XEngine.Editor.Core;
using XEngine.Editor.Inspector;
using XEngine.Editor.Projects;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.Events;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;
using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI.Panels;

public partial class InspectorPanel
{
    internal const float MaterialLabelsStripHeight = 23f;
    private string[]? _materialChipSource;
    private readonly List<string> _materialChips = new(10);
    private readonly Dictionary<string, Action<ClickEvent>> _materialChipClicks = new(StringComparer.Ordinal);
    private Paper? _materialChipPaper;
    private AssetLabelEditSession? _materialChipSession;

    // Unity shows an asset's labels as a strip along the Inspector's bottom edge. Every selected asset
    // gets it unless its editor puts the labels in a footer, as a model's disclosure does. A sub-asset
    // has no labels of its own, and Debug mode keeps the block with its editing rows.
    private ContentItem? GetMaterialLabelsItem(object? active)
    {
        var selected = _locked ? (IReadOnlyList<object>)_lockedSelection : Selection.Selected;
        if (_debugMode || selected.Count != 1 || active is not ContentItem { IsSubAsset: false } item) return null;
        return ResolveAssetEditor(item)?.LabelsPlacement != AssetLabelsPlacement.Footer ? item : null;
    }

    private bool MatchesMaterialLabelsSelection(AssetEntry entry)
    {
        if (_locked && _lockedHasContentItem && !ReferenceEquals(_lockedContentProject, Project.Current)) return false;
        object? active = _locked && _lockedSelection.Count > 0 ? _lockedSelection[0] : Selection.ActiveObject;
        var item = GetMaterialLabelsItem(active);
        return item != null && item.Guid == entry.Guid && item.RelativePath == entry.Path;
    }

    private void ValidateMaterialLabelsOwner(Paper paper, ContentItem? item)
    {
        if (item == null || !ReferenceEquals(_materialLabelsPaper, paper)
            || !ReferenceEquals(_materialLabelsProject, Project.Current)
            || _materialLabelsEntry?.Guid != item.Guid || _materialLabelsEntry.Path != item.RelativePath
            || !ReferenceEquals(_labelBackend, EditorAssetBackend.Instance)
            || Origami.IsReadOnly || Application.IsPlaying)
            CloseMaterialLabelsPopup();
    }

    private void DrawMaterialLabelsStrip(Paper paper, float width, float height, ContentItem item)
    {
        var (entry, readOnly) = PrepareAssetLabels(item);
        if (entry == null) { CloseMaterialLabelsPopup(); return; }
        _materialLabelsPaper = paper; _materialLabelsProject = Project.Current; _materialLabelsEntry = entry;
        if (!ReferenceEquals(_materialChipPaper, paper) || !ReferenceEquals(_materialChipSession, _labelSession))
        {
            _materialChipClicks.Clear(); _materialChipPaper = paper; _materialChipSession = _labelSession;
        }
        _materialLabelsEditable = !readOnly && !Origami.IsReadOnly && _labelSession != null;
        if (!_materialLabelsEditable) CloseMaterialLabelsPopup();
        string[] labels = _labelSession?.Labels ?? entry.Labels;
        if (!ReferenceEquals(labels, _materialChipSource))
        {
            _materialChipSource = labels; _materialChips.Clear(); _materialChipClicks.Clear();
            for (int i = 0; i < labels.Length; i++) _materialChips.Add(labels[i]);
            _materialChips.Sort(StringComparer.CurrentCultureIgnoreCase);
        }
        float iconWidth = MathF.Min(20f, MathF.Max(0f, width));
        float available = MathF.Max(0f, width - iconWidth - 7f);
        using (paper.Row("insp_material_labels_strip").Size(MathF.Max(0f, width), height).Clip()
            .Padding(1, 2, 3, 0).ColBetween(4).BackgroundColor(Color.FromArgb(56, 56, 56)).Enter())
        {
            using (paper.Row("chips").Size(available, MathF.Max(0, height - 3)).Clip().ColBetween(6).Enter())
            {
                float used = 0;
                for (int i = 0; i < _materialChips.Count && i < 10; i++)
                {
                    string label = _materialChips[i];
                    float chipWidth = MathF.Ceiling((float)paper.MeasureText(label, 10f, EditorTheme.DefaultFont!, 0).X) + 12f;
                    if (used + chipWidth >= available) break;
                    used += chipWidth + 6;
                    if (!_materialChipClicks.TryGetValue(label, out var click))
                    {
                        var owner = _materialLabelsPaper; var session = _labelSession;
                        click = e =>
                        {
                            if (e.Button != PaperMouseBtn.Left || !HasMaterialLabelsOwner(owner!)
                                || !ReferenceEquals(_labelSession, session)) return;
                            CloseMaterialLabelsPopup(); _materialLabelsInitialPrefix = label; ToggleMaterialLabelsPopup();
                        };
                        _materialChipClicks.Add(label, click);
                    }
                    using (paper.Box(label).Size(chipWidth, 15).IsNotFocusable().OnClick(click).Enter())
                    {
                        // IP-A3.5a: the chip is a procedural lozenge that stretches to any label width
                        // at any DPI; the label text stays painted on top by the strip.
                        paper.Box("art").PositionType(PositionType.SelfDirected).Position(0, 0).Size(chipWidth, 15)
                            .Icon(paper, EditorAssetLabelChipIcon.Instance, Color.White).IsNotInteractable();
                        paper.Box("text").Size(chipWidth, 15).Padding(6, 6, 2, 0)
                            .Text(label, EditorTheme.DefaultFont).FontSize(10)
                            .TextColor(EditorTheme.IsLight ? EditorTheme.Ink500 : Color.FromArgb(210, 210, 210))
                            .Alignment(TextAlignment.MiddleCenter).IsNotInteractable();
                    }
                }
            }
            var button = paper.Box("insp_material_labels_button").Size(iconWidth, MathF.Max(0, height - 3))
                .IsNotFocusable().OnClick(_materialLabelsTagClick ??= MaterialLabelsTagClick).Cursor(PaperCursor.Pointer)
                .Tooltip(_labelSession?.Error ?? _labelError ?? "Asset Labels");
            _materialLabelsHandle = button._handle; _materialLabelsTriggerId = button._handle.Data.ID;
            button._handle.Data.OnPostLayout += _captureMaterialLabelsRect ??= (_, rect) => _materialLabelsAnchor = rect;
            using (button.Enter())
                paper.Box("art").Size(iconWidth, 15).Margin(0, 0, 2, 3).IsNotInteractable()
                    .Icon(paper, EditorProjectIcons.AssetLabelTag,
                        _materialLabelsEditable ? Color.White : Color.FromArgb(100, 255, 255, 255));
        }
    }

    private Action<ClickEvent>? _materialLabelsTagClick;
    private void MaterialLabelsTagClick(ClickEvent e)
    {
        if (e.Button != PaperMouseBtn.Left) return;
        _materialLabelsInitialPrefix = ""; ToggleMaterialLabelsPopup();
    }
}
