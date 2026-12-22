using System;
using System.Collections.Generic;
using XEngine.Editor.Core;
using XEngine.Editor.Projects;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.Events;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;
using XEngine.Vector;
using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI.Panels;

public partial class InspectorPanel
{
    private Paper? _materialLabelsPaper;
    private Project? _materialLabelsProject;
    private EditorAssetBackend? _materialLabelsBackend;
    private int _materialLabelsVersion = -1, _materialLabelsTriggerId;
    private CustomDrawModal? _materialLabelsPopup;
    private ProjectLabelFilter _materialLabelsData = new();
    private string _materialLabelsInitialPrefix = "";
    private AssetEntry? _materialLabelsEntry;
    private readonly string _materialLabelsOwner = Guid.NewGuid().ToString("N");
    private Rect _materialLabelsAnchor;
    private ElementHandle _materialLabelsHandle, _materialLabelsInput;
    private bool _materialLabelsEditable, _materialLabelsResetScroll, _materialLabelsForceInput;
    private string? _materialLabelsPopupId, _materialLabelsOutsideId, _materialLabelsScrollId;
    private Action<ScrollViewport>? _drawMaterialLabelsRows;
    private Action<ElementHandle, Rect>? _captureMaterialLabelsRect;
    private Action<ClickEvent>? _closeMaterialLabelsOutside, _clearMaterialLabelsInput;
    private Action<string>? _setMaterialLabelsInput;
    private Func<char, string, bool>? _materialLabelsCharacterFilter;
    private readonly Dictionary<ProjectLabelFilter.Row, (Action<ClickEvent> Click, Action<ElementEvent> Hover)> _materialLabelsCallbacks = new();

    private ProjectLabelFilter MaterialLabelsData(EditorAssetBackend? db)
    {
        string prefix = _materialLabelsData.Prefix;
        bool complete = _materialLabelsData.Completion.Length != 0;
        if (!ReferenceEquals(_materialLabelsBackend, db) || _materialLabelsVersion != (db?.LabelIndexVersion ?? 0))
        {
            _materialLabelsBackend = db; _materialLabelsVersion = db?.LabelIndexVersion ?? 0;
            var data = new ProjectLabelFilter();
            if (db != null) foreach (var entry in db.GetAllEntries()) data.AddAsset(entry.Labels);
            // Keep unchecked/custom candidates for this open PopupList. Removing the
            // last project use must not make the row disappear under the pointer.
            if (_materialLabelsPopup != null)
                for (int i = 0; i < _materialLabelsData.Rows.Count; i++)
                {
                    var previous = _materialLabelsData.Rows[i];
                    data.GetOrAdd(previous.Text).WasSelected |= previous.WasSelected;
                }
            data.SyncAssetSelection(_labelSession?.Labels ?? Array.Empty<string>());
            data.SetPrefix(prefix, complete);
            _materialLabelsData = data; _materialLabelsCallbacks.Clear();
            _materialLabelsForceInput = _materialLabelsResetScroll = true;
        }
        return _materialLabelsData;
    }

    private bool AcceptMaterialLabelsCharacter(char character, string value)
        // Physical delimiters submit; clipboard paste keeps multiword/custom spelling.
        => character != '\t' && (character != ' ' && character != ','
            || _materialLabelsPaper is { } paper && (paper.IsKeyDown(PaperKey.LeftControl) || paper.IsKeyDown(PaperKey.RightControl)));

    private void ChooseMaterialLabels(ProjectLabelFilter.Row row)
    {
        if (_labelSession is not { } session || _materialLabelsEntry is not { } entry || !OwnsAssetLabels(session, entry)) return;
        string spelling = row.Text;
        bool selected = false;
        for (int i = 0; i < session.Labels.Length; i++)
            if (session.Labels[i].Equals(spelling, StringComparison.OrdinalIgnoreCase))
            { spelling = session.Labels[i]; selected = true; break; }
        if (selected ? session.Remove(spelling) : session.Add(spelling))
            _materialLabelsData.SyncAssetSelection(session.Labels);
        EditorApplication.Instance?.InvalidateSurface(EditorSurfaceDirtyReason.AssetData);
    }

    private bool HasMaterialLabelsOwner(Paper paper)
        => ReferenceEquals(_materialLabelsPaper, paper) && ReferenceEquals(_materialLabelsProject, Project.Current)
            && _materialLabelsEditable && !Origami.IsReadOnly && !Application.IsPlaying
            && _materialLabelsEntry is { } entry && _labelSession is { } session
            && OwnsAssetLabels(session, entry)
            && MatchesMaterialLabelsSelection(entry)
            && paper.FindElementByID(_materialLabelsTriggerId).IsValid;

    private void ToggleMaterialLabelsPopup()
    {
        if (_materialLabelsPopup != null) { CloseMaterialLabelsPopup(); return; }
        if (_materialLabelsPaper is not { } paper || !HasMaterialLabelsOwner(paper)) return;
        var data = MaterialLabelsData(EditorAssetBackend.Instance);
        data.SyncAssetSelection(_labelSession!.Labels);
        data.SelectInitialCompletion(_materialLabelsInitialPrefix);
        var popup = new CustomDrawModal(DrawMaterialLabelsPopup)
        { BackdropAlpha = 0, BackdropFocusable = false, CloseOnBackdrop = false, CloseOnEscape = false };
        _materialLabelsPopup = popup;
        popup.OnDismissed = _ => { if (ReferenceEquals(_materialLabelsPopup, popup)) CloseMaterialLabelsPopup(); };
        _materialLabelsPopupId ??= "insp_material_label_popup_" + _materialLabelsOwner;
        _materialLabelsOutsideId ??= "insp_material_label_outside_" + _materialLabelsOwner;
        _materialLabelsScrollId ??= "insp_material_label_scroll_" + _materialLabelsOwner;
        bool Valid() => ReferenceEquals(_materialLabelsPopup, popup) && HasMaterialLabelsOwner(paper) && Modal.IsTopmost(popup, paper);
        _closeMaterialLabelsOutside = _ => { if (Valid()) CloseMaterialLabelsPopup(); };
        _clearMaterialLabelsInput = e =>
        {
            if (!Valid() || e.Button != PaperMouseBtn.Left) return;
            _materialLabelsData.SetPrefix("", false); _materialLabelsForceInput = _materialLabelsResetScroll = true;
        };
        _setMaterialLabelsInput = value =>
        {
            if (!Valid()) return;
            var state = paper.GetElementStorage(_materialLabelsInput, "TextInputState", default(ElementBuilder.TextInputState));
            int cursor = Math.Clamp(state.CursorPosition, 0, value.Length);
            string prefix = value[..cursor];
            bool complete = !paper.IsKeyDown(PaperKey.Backspace) && !paper.IsKeyDown(PaperKey.Delete);
            _materialLabelsData.SetPrefix(prefix, complete);
            _materialLabelsForceInput = _materialLabelsResetScroll = true;
        };
        _materialLabelsCallbacks.Clear(); _materialLabelsForceInput = _materialLabelsResetScroll = true;
        Modal.Push(popup, paper);
    }

    private void CloseMaterialLabelsPopup()
    {
        var popup = _materialLabelsPopup; _materialLabelsPopup = null;
        if (popup == null) return;
        Modal.Remove(popup);
        _materialLabelsData.ResetScores();
        _materialLabelsVersion = -1;
        _materialLabelsInput = default;
        _materialLabelsResetScroll = _materialLabelsForceInput = false;
        _setMaterialLabelsInput = null; _closeMaterialLabelsOutside = _clearMaterialLabelsInput = null;
        _materialLabelsCallbacks.Clear();
    }

    private void ResetMaterialLabelsData()
    {
        _materialLabelsBackend = null; _materialLabelsVersion = -1;
        _materialLabelsData.Clear();
    }

    private void ClearMaterialLabelsToolbar()
    {
        CloseMaterialLabelsPopup(); ResetMaterialLabelsData();
        _materialLabelsPaper = null; _materialLabelsProject = null; _materialLabelsHandle = default;
        _materialLabelsTriggerId = 0; _materialLabelsEditable = false; _materialLabelsAnchor = default;
        _materialLabelsPopupId = _materialLabelsOutsideId = _materialLabelsScrollId = null;
        _drawMaterialLabelsRows = null;
        _captureMaterialLabelsRect = null;
        _materialLabelsCharacterFilter = null;
    }

    private void DrawMaterialLabelsPopup(Paper paper, int layer, int stackIndex)
    {
        var popup = _materialLabelsPopup;
        if (popup == null || !HasMaterialLabelsOwner(paper)) { CloseMaterialLabelsPopup(); return; }
        var data = MaterialLabelsData(EditorAssetBackend.Instance);
        bool top = Modal.IsTopmost(popup, paper), submit = false;
        if (top)
        {
            paper.SkipKeyboardNavigation = true;
            if (paper.IsKeyPressed(PaperKey.Escape)) { CloseMaterialLabelsPopup(); return; }
            int direction = paper.IsKeyPressedOrRepeating(PaperKey.Down) ? 1 : paper.IsKeyPressedOrRepeating(PaperKey.Up) ? -1 : 0;
            if (direction != 0) { data.MoveCompletion(direction); _materialLabelsForceInput = true; }
            bool enter = paper.IsKeyPressed(PaperKey.Enter) || paper.IsKeyPressed(PaperKey.KeypadEnter);
            bool clear = paper.IsKeyPressed(PaperKey.Tab) || paper.IsKeyPressed(PaperKey.Comma);
            submit = enter || clear || paper.IsKeyPressed(PaperKey.Space);
            if (submit && data.DisplayText.Length != 0)
            {
                ChooseMaterialLabels(data.GetOrAdd(data.DisplayText));
                if (enter) { CloseMaterialLabelsPopup(); return; }
                if (clear) { data.SetPrefix("", false); _materialLabelsForceInput = _materialLabelsResetScroll = true; }
            }
        }
        paper.Box(_materialLabelsOutsideId!).PositionType(PositionType.SelfDirected)
            .Position(0, 0).Size(UnitValue.Stretch(), UnitValue.Stretch()).Layer(layer).IsNotFocusable()
            .StopEventPropagation().OnPress(_closeMaterialLabelsOutside!);
        var anchor = _materialLabelsAnchor;
        float width = Math.Min(150, (float)paper.ScreenRect.Size.X), height = Math.Min(276, (float)paper.ScreenRect.Size.Y);
        float x = Math.Clamp(anchor.Min.X, 0, Math.Max(0, (float)paper.ScreenRect.Size.X - width)), y = anchor.Max.Y;
        if (y + height > paper.ScreenRect.Size.Y) y = Math.Max(0, anchor.Min.Y - height);
        using (paper.Column(_materialLabelsPopupId!).PositionType(PositionType.SelfDirected)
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
                    _materialLabelsInput = field._handle;
                    if (top) paper.SetFocus(_materialLabelsInput);
                    var settings = ElementBuilder.TextInputSettings.Default;
                    settings.Font = EditorTheme.DefaultFont; settings.TextColor = Color.FromArgb(200, 200, 200);
                    settings.ReadOnly = !top || submit;
                    settings.CharFilter = _materialLabelsCharacterFilter ??= AcceptMaterialLabelsCharacter;
                    bool force = _materialLabelsForceInput;
                    if (force) { settings.ForceValue = data.DisplayText; _materialLabelsForceInput = false; }
                    field.TextField(data.DisplayText, settings, _setMaterialLabelsInput!);
                    if (force && data.Completion.Length != 0)
                    {
                        var state = paper.GetElementStorage(_materialLabelsInput, "TextInputState", default(ElementBuilder.TextInputState));
                        state.CursorPosition = data.Prefix.Length; state.SelectionStart = data.Prefix.Length; state.SelectionEnd = data.Completion.Length;
                        paper.SetElementStorage(_materialLabelsInput, "TextInputState", state);
                    }
                }
                var cancel = paper.Box("clear").Size(14, 16).IsNotFocusable().OnPress(_clearMaterialLabelsInput!);
                if (data.DisplayText.Length != 0) cancel.Icon(paper, ProjectSearchFieldChrome.ClearIcon, Color.White, size: 12);
            }
            string? error = _labelSession?.Error ?? _labelError;
            if (error != null)
                paper.Box("error").PositionType(PositionType.SelfDirected).Position(5, height - 13)
                    .Size(width - 10, 12).Text(error, EditorTheme.DefaultFont).FontSize(10)
                    .TextColor(Color.FromArgb(240, 160, 140)).TextTruncate().Tooltip(error).IsNotInteractable();
            if (_materialLabelsResetScroll) { Origami.ScrollTo(_materialLabelsScrollId!, Float2.Zero); _materialLabelsResetScroll = false; }
            using (paper.Column("rows").PositionType(PositionType.SelfDirected).Position(1, 26)
                .Size(width - 2, Math.Max(0, height - 36)).Enter())
                Origami.ScrollView(paper, _materialLabelsScrollId!, width - 2, Math.Max(0, height - 36))
                    .SmoothScroll(false).Body(_drawMaterialLabelsRows ??= DrawMaterialLabelsRows);
        }
    }

    private void DrawMaterialLabelsRows(ScrollViewport viewport)
    {
        var paper = _materialLabelsPaper!; var popup = _materialLabelsPopup; var data = _materialLabelsData;
        var rows = data.Visible;
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (!_materialLabelsCallbacks.TryGetValue(row, out var callbacks))
            {
                callbacks = CreateMaterialLabelsCallbacks(row, popup!, paper, data);
                _materialLabelsCallbacks.Add(row, callbacks);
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
    private (Action<ClickEvent> Click, Action<ElementEvent> Hover) CreateMaterialLabelsCallbacks(
        ProjectLabelFilter.Row row, CustomDrawModal popup, Paper paper, ProjectLabelFilter data)
    {
        bool Valid() => ReferenceEquals(_materialLabelsPopup, popup) && ReferenceEquals(_materialLabelsData, data)
            && HasMaterialLabelsOwner(paper) && Modal.IsTopmost(popup!, paper);
        return (e =>
        {
            if (!Valid() || e.Button != PaperMouseBtn.Left) return;
            ChooseMaterialLabels(row);
        }, _ =>
        {
            if (!Valid() || !paper.IsPointerMoving) return;
            var visible = data.Visible;
            for (int j = 0; j < visible.Count; j++) if (ReferenceEquals(visible[j], row))
            { data.HoverCompletion(j); _materialLabelsForceInput = true; break; }
        });
    }

}
