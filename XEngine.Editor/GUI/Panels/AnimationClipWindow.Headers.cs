using System;
using System.Collections.Generic;
using XEngine.Editor.AnimationEditor;
using XEngine.Editor.Core;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;
using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI.Panels;

public partial class AnimationClipWindow
{
    private string _hierarchySearch = "";
    private AnimationSearchQuery _searchQuery = new("");
    private bool _filterBySelection;
    private readonly List<AnimationClipEditorModel.PropertyRow> _unfilteredRows = new();
    private int _filteredRowsStamp;
    private int _hierarchySearchFocusId;

    public string HierarchySearch
    {
        get => _hierarchySearch;
        set { value ??= ""; if (_hierarchySearch == value) return; if (_queryDocument.Raw != value) _queryField.Reset(); CompleteCurveDrag(); RetireSheetQueryInteraction(); _curveContextEpoch++; _hierarchySearch = value; _searchQuery = new(value); _queryDocument.SetRaw(value, _searchQuery); _model.BumpVisual(); }
    }

    public bool FilterBySelection
    {
        get => _filterBySelection;
        set { if (_filterBySelection == value) return; CompleteCurveDrag(); RetireSheetQueryInteraction(); _curveContextEpoch++; _filterBySelection = value; _model.BumpVisual(); }
    }

    private void DrawKeyframeHeader(Paper paper, float width)
    {
        using (paper.Row("animclip_keyframe_header").Size(width, RulerHeight).Padding(3, 0, 0, 1)
            .BackgroundColor(AnimationEditorChrome.TimeAreaHeader).Enter())
        {
            DrawHeaderBorder(paper, width);
            bool unknown = _model.Clip!.FrameRate == 0;
            float labelWidth = Math.Clamp(width - 83, 37, unknown ? 61 : 55);
            if (ShowSampleRate)
            {
                string hint = unknown ? AnimationFrameTime.UnknownRateHint : "Samples per second; changing this preserves key and event frame numbers.";
                paper.Box("animclip_samplbl").Size(labelWidth, 20).Text(unknown ? "Samples*" : "Samples", EditorTheme.DefaultFont!)
                    .FontSize(12).TextColor(AnimationEditorChrome.Text).Alignment(TextAlignment.MiddleLeft).TextTruncate().Tooltip(hint);
                int version = _toolbarBindingVersion;
                Origami.NumericField(paper, $"animclip_samples_{version}", SampleRate, v =>
                    { if (version == _toolbarBindingVersion) SampleRate = v; })
                    .Width(width < 132 ? 32 : 35).Height(20).Delayed().ReadOnly(_model.ClipIsReadOnly || Application.IsPlaying).Show();
            }
            else paper.Box("animclip_samples_hidden").Size(labelWidth + (width < 132 ? 32 : 35), 20).IsNotInteractable();
            paper.Box("animclip_keyframe_spring").Size(UnitValue.Stretch(), 1).IsNotInteractable();
            DrawAuthoringControls(paper);
        }
    }

    private void DrawPropertyHeader(Paper paper, float width)
    {
        ReconcileAddPropertyPopup();
        using (paper.Row("animclip_property_header").Size(width, EventHeaderHeight)
            .BackgroundColor(AnimationEditorChrome.TimeAreaHeader).Enter())
        {
            DrawHeaderBorder(paper, width);
            bool enabled = CanAddProperty;
            var trigger = paper.Row("animclip_addprop").Size(32, 20).Padding(2, 2, 0, 0)
                .BackgroundColor(Color.Transparent).Hovered.BackgroundColor(Color.FromArgb(70, 70, 70)).End()
                .Tooltip("Add Property");
            if (enabled) trigger.OnClick(0, (_, _) => ToggleAddPropertyPopup()); else trigger.IsNotInteractable();
            ObserveAddPropertyTrigger(paper, trigger);
            using (trigger.Enter())
            {
                var tint = AnimationIcons.ChromeInk(enabled ? 255 : 128);
                paper.Box("create").Size(16, 20).IsNotInteractable().Icon(paper, AnimationIcons.Create, tint, size: 16);
                paper.Box("dropdown").Size(12, 20).IsNotInteractable().Icon(paper, AnimationIcons.Dropdown, tint, size: 12);
            }
            if (EnableQueryBuilder) DrawQueryBuilder(paper, Math.Max(1, width - 56));
            else
            {
                Origami.SearchField(paper, "animclip_hierarchy_search", HierarchySearch, v => HierarchySearch = v ?? "", "Search")
                    .Width(Math.Max(1, width - 56)).Height(20).MaxLength(AnimationSearchQuery.MaxLength)
                    .FocusTarget(handle => _hierarchySearchFocusId = handle.Data.ID).Show();
            }
            var filter = paper.Box("animclip_filter_selection").Size(24, 20)
                .BackgroundColor(_filterBySelection ? AnimationEditorChrome.Selection : Color.Transparent)
                .Hovered.BackgroundColor(Color.FromArgb(70, 70, 70)).End().Tooltip("Filter by Selection")
                .Icon(paper, _filterBySelection ? AnimationIcons.FilterSelection : AnimationIcons.Filter,
                    _filterBySelection ? Color.White : AnimationIcons.ChromeInk(255), size: 16);
            if (_model.Root != null) filter.OnClick(0, (_, _) => FilterBySelection = !FilterBySelection);
            else filter.IsNotInteractable();
        }
        if (!CanAddProperty) CloseAddPropertyPopup();
        else if (_showAddProperty && _addPropertyModal == null) OpenAddPropertyPopup();
    }

    private static void DrawHeaderBorder(Paper paper, float width)
        => paper.Box("header_border").PositionType(PositionType.SelfDirected).Position(0, 20).Size(width, 1)
            .BackgroundColor(Color.FromArgb(35, 35, 35)).IsNotInteractable();

    private bool RowMatches(AnimationClipEditorModel.PropertyRow row)
    {
        if (_searchQuery.IsActive) { EnsureCurveBindings(); return _queryRows.ContainsKey(QueryRowId(row)); }
        return !_filterBySelection || Selection.IsSelected(_model.ResolveTarget(row.BonePath)!);
    }

    private void FillFilteredRows()
    {
        ReconcileReadOnlyVisibility();
        _unfilteredRows.Clear();
        if (!ReadOnlyPropertiesHidden) _model.FillVisibleRows(_unfilteredRows);
        _rows.Clear();
        for (int i = 0; i < _unfilteredRows.Count; i++)
            if (RowMatches(_unfilteredRows[i])) _rows.Add(_unfilteredRows[i]);
        // Equal row counts can still refer to different selected objects. Invalidate retained
        // dopesheet painting when row identity changes, including external selection changes.
        var stamp = new HashCode();
        for (int i = 0; i < _rows.Count; i++)
        {
            var row = _rows[i]; stamp.Add(row.Kind); stamp.Add(row.BonePath); stamp.Add(row.Channel);
            stamp.Add(row.Component); stamp.Add(row.TypeName); stamp.Add(row.Property); stamp.Add(row.Expanded);
        }
        int nextStamp = stamp.ToHashCode();
        if (nextStamp != _filteredRowsStamp) { _filteredRowsStamp = nextStamp; _model.BumpVisual(); }
    }
}
