using System;
using System.Collections.Generic;
using XEngine.Editor.Core;
using XEngine.Editor.Projects;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.Events;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Rosetta;
using XEngine.Vector;
using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI.Panels;

public partial class ProjectPanel
{
    private Paper? _labelFilterPaper;
    private Project? _labelFilterProject;
    private EditorAssetBackend? _labelFilterBackend;
    private int _labelFilterVersion = -1, _labelFilterTriggerId;
    private CustomDrawModal? _labelFilterPopup;
    private ProjectLabelFilter _labelFilterData = new();
    private string? _labelFilterQueryText;
    private Rect _labelFilterAnchor;
    private ElementHandle _labelFilterHandle, _labelFilterInput;
    private bool _labelFilterEditable, _labelFilterResetScroll, _labelFilterForceInput;
    private string? _labelFilterPopupId, _labelFilterOutsideId, _labelFilterScrollId;
    private Action? _toggleLabelFilter;
    private Action<ScrollViewport>? _drawLabelFilterRows;
    private Action<ElementHandle>? _captureLabelFilter;
    private Action<ElementHandle, Rect>? _captureLabelFilterRect;
    private Action<ClickEvent>? _closeLabelFilterOutside, _clearLabelFilterInput;
    private Action<string>? _setLabelFilterInput;
    private Func<char, string, bool>? _labelFilterCharacterFilter;
    private readonly Dictionary<ProjectLabelFilter.Row, (Action<ClickEvent> Click, Action<ElementEvent> Hover)> _labelFilterCallbacks = new();

    internal ProjectLabelFilter LabelFilterData(EditorAssetBackend? db)
    {
        bool rebuilt = false;
        string prefix = _labelFilterData.Prefix;
        bool complete = _labelFilterData.Completion.Length != 0;
        if (!ReferenceEquals(_labelFilterBackend, db) || _labelFilterVersion != (db?.LabelIndexVersion ?? 0))
        {
            _labelFilterBackend = db; _labelFilterVersion = db?.LabelIndexVersion ?? 0;
            var data = new ProjectLabelFilter();
            if (db != null) foreach (var entry in db.GetAllEntries()) data.AddAsset(entry.Labels);
            _labelFilterData = data; _labelFilterQueryText = null; _labelFilterCallbacks.Clear();
            rebuilt = true;
        }
        if (!string.Equals(_labelFilterQueryText, _searchText, StringComparison.Ordinal))
        {
            _labelFilterQueryText = _searchText;
            _labelFilterData.Sync(SearchQuery.Parse(_searchText).Labels);
        }
        if (rebuilt && _labelFilterPopup != null)
        {
            _labelFilterData.SetPrefix(prefix, complete);
            _labelFilterForceInput = _labelFilterResetScroll = true;
        }
        return _labelFilterData;
    }

    private bool AcceptLabelFilterCharacter(char character, string value)
        // Physical delimiters submit; clipboard paste keeps multiword/custom spelling.
        => character != '\t' && (character != ' ' && character != ','
            || _labelFilterPaper is { } paper && (paper.IsKeyDown(PaperKey.LeftControl) || paper.IsKeyDown(PaperKey.RightControl)));

    private void ChooseLabelFilter(ProjectLabelFilter.Row row, bool control)
    {
        _labelFilterData.Toggle(row, control);
        var tokens = new List<string>();
        foreach (string token in SearchQuery.Tokens(_searchText))
            if (!token.StartsWith("l:", StringComparison.OrdinalIgnoreCase)) tokens.Add(token);
        var rows = _labelFilterData.Rows;
        for (int i = 0; i < rows.Count; i++)
            if (rows[i].Selected) tokens.Add(SearchQuery.FilterToken("l:", rows[i].Text));
        _searchText = string.Join(' ', tokens); _labelFilterQueryText = _searchText;
        EditorApplication.Instance?.InvalidateSurface(EditorSurfaceDirtyReason.AssetData);
    }

    private void DrawLabelFilterToolbar(Paper paper)
    {
        if (!ReferenceEquals(_labelFilterPaper, paper) || !ReferenceEquals(_labelFilterProject, Project.Current))
        {
            CloseLabelFilterPopup();
            if (!ReferenceEquals(_labelFilterProject, Project.Current)) ResetLabelFilterData();
            _labelFilterPaper = paper; _labelFilterProject = Project.Current;
        }
        _labelFilterEditable = !Origami.IsReadOnly;
        if (!_labelFilterEditable) CloseLabelFilterPopup();
        EditorToolbar.IconButton(paper, "proj_label_filter", ProjectFilterToolbarIcons.Get(true, paper.DpiScale),
                _toggleLabelFilter ??= ToggleLabelFilterPopup, enabled: _labelFilterEditable)
            .Rounding(0).Tooltip(Loc.Get("project.search_label"))
            .WithHandle(_captureLabelFilter ??= h =>
            {
                _labelFilterHandle = h; _labelFilterTriggerId = h.Data.ID;
                h.Data.OnPostLayout += _captureLabelFilterRect ??= (_, rect) => _labelFilterAnchor = rect;
            }).Show();
    }

    private bool HasLabelFilterOwner(Paper paper)
        => ReferenceEquals(_labelFilterPaper, paper) && ReferenceEquals(_labelFilterProject, Project.Current)
            && _labelFilterEditable && paper.FindElementByID(_labelFilterTriggerId).IsValid;

    private void ToggleLabelFilterPopup()
    {
        if (_labelFilterPopup != null) { CloseLabelFilterPopup(); return; }
        if (_labelFilterPaper is not { } paper || !HasLabelFilterOwner(paper)) return;
        LabelFilterData(EditorAssetBackend.Instance).SetPrefix("", false);
        var popup = new CustomDrawModal(DrawLabelFilterPopup)
        { BackdropAlpha = 0, BackdropFocusable = false, CloseOnBackdrop = false, CloseOnEscape = false };
        _labelFilterPopup = popup;
        _labelFilterPopupId ??= "proj_label_popup_" + _savedSearchOwner;
        _labelFilterOutsideId ??= "proj_label_outside_" + _savedSearchOwner;
        _labelFilterScrollId ??= "proj_label_scroll_" + _savedSearchOwner;
        bool Valid() => ReferenceEquals(_labelFilterPopup, popup) && HasLabelFilterOwner(paper) && Modal.IsTopmost(popup, paper);
        _closeLabelFilterOutside = _ => { if (Valid()) CloseLabelFilterPopup(); };
        _clearLabelFilterInput = e =>
        {
            if (!Valid() || e.Button != PaperMouseBtn.Left) return;
            _labelFilterData.SetPrefix("", false); _labelFilterForceInput = _labelFilterResetScroll = true;
        };
        _setLabelFilterInput = value =>
        {
            if (!Valid()) return;
            var state = paper.GetElementStorage(_labelFilterInput, "TextInputState", default(ElementBuilder.TextInputState));
            int cursor = Math.Clamp(state.CursorPosition, 0, value.Length);
            string prefix = value[..cursor];
            bool complete = !paper.IsKeyDown(PaperKey.Backspace) && !paper.IsKeyDown(PaperKey.Delete);
            _labelFilterData.SetPrefix(prefix, complete);
            _labelFilterForceInput = _labelFilterResetScroll = true;
        };
        _labelFilterCallbacks.Clear(); _labelFilterForceInput = _labelFilterResetScroll = true;
        Modal.Push(popup, paper);
    }

    private void CloseLabelFilterPopup()
    {
        var popup = _labelFilterPopup; _labelFilterPopup = null;
        if (popup != null) Modal.Remove(popup);
        _labelFilterData.ResetScores();
        _labelFilterInput = default;
        _labelFilterResetScroll = _labelFilterForceInput = false;
        _setLabelFilterInput = null; _closeLabelFilterOutside = _clearLabelFilterInput = null;
        _labelFilterCallbacks.Clear();
    }

    private void ResetLabelFilterData()
    {
        _labelFilterBackend = null; _labelFilterVersion = -1; _labelFilterQueryText = null;
        _labelFilterData.Clear();
    }

    private void ClearLabelFilterToolbar()
    {
        CloseLabelFilterPopup(); ResetLabelFilterData();
        _labelFilterPaper = null; _labelFilterProject = null; _labelFilterHandle = default;
        _labelFilterTriggerId = 0; _labelFilterEditable = false; _labelFilterAnchor = default;
        _labelFilterPopupId = _labelFilterOutsideId = _labelFilterScrollId = null;
        _toggleLabelFilter = null; _drawLabelFilterRows = null;
        _captureLabelFilter = null; _captureLabelFilterRect = null;
        _labelFilterCharacterFilter = null;
    }

    private void DrawLabelFilterPopup(Paper paper, int layer, int stackIndex)
    {
        var popup = _labelFilterPopup;
        if (popup == null || !HasLabelFilterOwner(paper)) { CloseLabelFilterPopup(); return; }
        var data = LabelFilterData(EditorAssetBackend.Instance);
        bool top = Modal.IsTopmost(popup, paper), submit = false;
        if (top)
        {
            paper.SkipKeyboardNavigation = true;
            if (paper.IsKeyPressed(PaperKey.Escape)) { CloseLabelFilterPopup(); return; }
            int direction = paper.IsKeyPressedOrRepeating(PaperKey.Down) ? 1 : paper.IsKeyPressedOrRepeating(PaperKey.Up) ? -1 : 0;
            if (direction != 0) { data.MoveCompletion(direction); _labelFilterForceInput = true; }
            bool enter = paper.IsKeyPressed(PaperKey.Enter) || paper.IsKeyPressed(PaperKey.KeypadEnter);
            bool clear = paper.IsKeyPressed(PaperKey.Tab) || paper.IsKeyPressed(PaperKey.Comma);
            submit = enter || clear || paper.IsKeyPressed(PaperKey.Space);
            if (submit && data.DisplayText.Length != 0)
            {
                ChooseLabelFilter(data.GetOrAdd(data.DisplayText), paper.IsKeyDown(PaperKey.LeftControl) || paper.IsKeyDown(PaperKey.RightControl));
                if (enter) { CloseLabelFilterPopup(); return; }
                if (clear) { data.SetPrefix("", false); _labelFilterForceInput = _labelFilterResetScroll = true; }
            }
        }
        paper.Box(_labelFilterOutsideId!).PositionType(PositionType.SelfDirected)
            .Position(0, 0).Size(UnitValue.Stretch(), UnitValue.Stretch()).Layer(layer).IsNotFocusable()
            .StopEventPropagation().OnPress(_closeLabelFilterOutside!);
        var anchor = _labelFilterAnchor;
        float width = Math.Min(150, (float)paper.ScreenRect.Size.X), height = Math.Min(276, (float)paper.ScreenRect.Size.Y);
        float x = Math.Clamp(anchor.Min.X, 0, Math.Max(0, (float)paper.ScreenRect.Size.X - width)), y = anchor.Max.Y;
        if (y + height > paper.ScreenRect.Size.Y) y = Math.Max(0, anchor.Min.Y - height);
        using (paper.Column(_labelFilterPopupId!).PositionType(PositionType.SelfDirected)
            .Position(x, y).Size(width, height).BackgroundColor(Color.FromArgb(60, 60, 60))
            .BorderColor(Color.FromArgb(95, 95, 95)).BorderWidth(1).Layer(layer + 1).StopEventPropagation().Enter())
        {
            using (paper.Row("search").PositionType(PositionType.SelfDirected).Position(5, 5)
                .Size(Math.Max(0, width - 10), 16).Enter())
            {
                using (paper.Row("field").Size(Math.Max(0, width - 24), 16)
                    .BackgroundColor(Color.FromArgb(42, 42, 42)).BorderColor(Color.FromArgb(58, 121, 187))
                    .BorderWidth(1).Enter())
                {
                    paper.Box("icon").Size(13, 16).Icon(paper, ProjectSearchFieldChrome.SearchIcon, Color.White, size: 12).IsNotInteractable();
                    var field = paper.Box("input").Size(UnitValue.Stretch(), 14).Margin(0, 1, 1, 1).FontSize(12);
                    _labelFilterInput = field._handle;
                    if (top) paper.SetFocus(_labelFilterInput);
                    var settings = ElementBuilder.TextInputSettings.Default;
                    settings.Font = EditorTheme.DefaultFont; settings.TextColor = Color.FromArgb(200, 200, 200);
                    settings.ReadOnly = !top || submit;
                    settings.CharFilter = _labelFilterCharacterFilter ??= AcceptLabelFilterCharacter;
                    bool force = _labelFilterForceInput;
                    if (force) { settings.ForceValue = data.DisplayText; _labelFilterForceInput = false; }
                    field.TextField(data.DisplayText, settings, _setLabelFilterInput!);
                    if (force && data.Completion.Length != 0)
                    {
                        var state = paper.GetElementStorage(_labelFilterInput, "TextInputState", default(ElementBuilder.TextInputState));
                        state.CursorPosition = data.Prefix.Length; state.SelectionStart = data.Prefix.Length; state.SelectionEnd = data.Completion.Length;
                        paper.SetElementStorage(_labelFilterInput, "TextInputState", state);
                    }
                }
                var cancel = paper.Box("clear").Size(14, 16).IsNotFocusable().OnPress(_clearLabelFilterInput!);
                if (data.DisplayText.Length != 0) cancel.Icon(paper, ProjectSearchFieldChrome.ClearIcon, Color.White, size: 12);
            }
            if (_labelFilterResetScroll) { Origami.ScrollTo(_labelFilterScrollId!, Float2.Zero); _labelFilterResetScroll = false; }
            using (paper.Column("rows").PositionType(PositionType.SelfDirected).Position(1, 26)
                .Size(width - 2, Math.Max(0, height - 36)).Enter())
                Origami.ScrollView(paper, _labelFilterScrollId!, width - 2, Math.Max(0, height - 36))
                    .SmoothScroll(false).Body(_drawLabelFilterRows ??= DrawLabelFilterRows);
        }
    }

    private void DrawLabelFilterRows(ScrollViewport viewport)
    {
        var paper = _labelFilterPaper!; var popup = _labelFilterPopup; var data = _labelFilterData;
        var rows = data.Visible;
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (!_labelFilterCallbacks.TryGetValue(row, out var callbacks))
            {
                callbacks = CreateLabelFilterCallbacks(row, popup!, paper, data);
                _labelFilterCallbacks.Add(row, callbacks);
            }
            var builder = paper.Row(row.Text).Width(UnitValue.Stretch()).Height(16).Padding(5, 4, 0, 0)
                .RowBetween(5).IsNotFocusable().OnPress(callbacks.Click).OnHover(callbacks.Hover);
            if (i == data.CompletionIndex) builder.BackgroundColor(Color.FromArgb(64, 96, 150));
            using (builder.Enter())
            {
                var check = paper.Box("check").Size(10, 16).IsNotInteractable();
                if (row.Selected) check.Icon(paper, EditorIcons.Check_I, Color.FromArgb(200, 200, 200), size: 8);
                paper.Box("label").Size(UnitValue.Stretch(), 16).Text(row.Text, EditorTheme.DefaultFont)
                    .FontSize(12).TextColor(Color.FromArgb(200, 200, 200)).Alignment(TextAlignment.MiddleLeft).IsNotInteractable();
            }
        }
    }
    private (Action<ClickEvent> Click, Action<ElementEvent> Hover) CreateLabelFilterCallbacks(
        ProjectLabelFilter.Row row, CustomDrawModal popup, Paper paper, ProjectLabelFilter data)
    {
        bool Valid() => ReferenceEquals(_labelFilterPopup, popup) && ReferenceEquals(_labelFilterData, data)
            && HasLabelFilterOwner(paper) && Modal.IsTopmost(popup!, paper);
        return (e =>
        {
            if (!Valid() || e.Button != PaperMouseBtn.Left) return;
            ChooseLabelFilter(row, paper.IsKeyDown(PaperKey.LeftControl) || paper.IsKeyDown(PaperKey.RightControl));
        }, _ =>
        {
            if (!Valid() || !paper.IsPointerMoving) return;
            var visible = data.Visible;
            for (int j = 0; j < visible.Count; j++) if (ReferenceEquals(visible[j], row))
            { data.HoverCompletion(j); _labelFilterForceInput = true; break; }
        });
    }

}
