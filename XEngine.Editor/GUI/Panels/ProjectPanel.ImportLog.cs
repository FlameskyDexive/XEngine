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
    private Paper? _importLogPaper;
    private Project? _importLogProject;
    private CustomDrawModal? _importLogPopup;
    private ElementHandle _importLogHandle;
    private int _importLogTriggerId;
    private bool _importLogEditable;
    private string? _importLogQueryText;
    private AssetImportLogFlags _importLogFlags, _importLogChecks;
    private Action? _toggleImportLog;
    private Action<ElementHandle>? _captureImportLog;
    private Action<ClickEvent>? _chooseImportError, _chooseImportWarning, _closeImportOutside;
    private string? _importLogPopupId, _importLogOutsideId;
    private Rect _importLogAnchor;
    private Action<ElementHandle, Rect>? _captureImportLogRect;

    internal AssetImportLogFlags ImportLogFilter
    {
        get
        {
            if (!string.Equals(_importLogQueryText, _searchText, StringComparison.Ordinal))
            {
                _importLogQueryText = _searchText;
                _importLogFlags = SearchQuery.Parse(_searchText).ImportLogFlags;
            }
            return _importLogFlags;
        }
    }

    internal void ToggleImportLogFilter(AssetImportLogFlags flag, bool control)
    {
        if (flag is not (AssetImportLogFlags.Error or AssetImportLogFlags.Warning)) return;
        // Unity's Ctrl selection retains visual checks, but the query follows only this row.
        if (!control) _importLogChecks &= flag;
        _importLogChecks ^= flag;
        var tokens = new List<string>();
        foreach (string token in SearchQuery.Tokens(_searchText))
            if (!SearchQuery.TryImportLogToken(token, out _)) tokens.Add(token);
        if ((_importLogChecks & flag) != 0)
            tokens.Add(flag == AssetImportLogFlags.Error ? "i:errors" : "i:warnings");
        _searchText = string.Join(' ', tokens);
        EditorApplication.Instance?.InvalidateSurface(EditorSurfaceDirtyReason.AssetData);
    }

    private void DrawImportLogToolbar(Paper paper)
    {
        if (!ReferenceEquals(_importLogPaper, paper) || !ReferenceEquals(_importLogProject, Project.Current))
        {
            CloseImportLogPopup();
            if (!ReferenceEquals(_importLogProject, Project.Current)) _importLogChecks = AssetImportLogFlags.None;
            _importLogPaper = paper; _importLogProject = Project.Current;
        }
        _importLogEditable = !Origami.IsReadOnly;
        if (!_importLogEditable) CloseImportLogPopup();
        EditorToolbar.IconButton(paper, "proj_import_log", ProjectImportLogIcons.Get(ImportLogFilter, paper.DpiScale),
                _toggleImportLog ??= ToggleImportLogPopup, enabled: _importLogEditable)
            .Rounding(0).Tooltip(Loc.Get("project.search_import_log"))
            .WithHandle(_captureImportLog ??= h =>
            {
                _importLogHandle = h; _importLogTriggerId = h.Data.ID;
                h.Data.OnPostLayout += _captureImportLogRect ??= (_, rect) => _importLogAnchor = rect;
            }).Show();
    }

    private bool HasImportLogOwner(Paper paper)
        => ReferenceEquals(_importLogPaper, paper) && ReferenceEquals(_importLogProject, Project.Current)
            && _importLogEditable && paper.FindElementByID(_importLogTriggerId).IsValid;

    private void ToggleImportLogPopup()
    {
        if (_importLogPopup != null) { CloseImportLogPopup(); return; }
        if (_importLogPaper is not { } paper || !HasImportLogOwner(paper)) return;
        // Cold creation, pinned to the trigger's Paper. No global menu mirroring or dimming.
        var popup = new CustomDrawModal(DrawImportLogPopup)
        { BackdropAlpha = 0, BackdropFocusable = false, CloseOnBackdrop = false, CloseOnEscape = false };
        _importLogPopup = popup;
        _importLogPopupId ??= "proj_import_log_popup_" + _savedSearchOwner;
        _importLogOutsideId ??= "proj_import_log_outside_" + _savedSearchOwner;
        _chooseImportError = e => SelectImportLogRow(popup, paper, AssetImportLogFlags.Error, e);
        _chooseImportWarning = e => SelectImportLogRow(popup, paper, AssetImportLogFlags.Warning, e);
        _closeImportOutside = _ =>
        {
            if (ReferenceEquals(_importLogPopup, popup) && Modal.IsTopmost(popup, paper)) CloseImportLogPopup();
        };
        Modal.Push(popup, paper);
    }

    private void CloseImportLogPopup()
    {
        var popup = _importLogPopup; _importLogPopup = null;
        if (popup != null) Modal.Remove(popup);
        _chooseImportError = _chooseImportWarning = _closeImportOutside = null;
    }

    private void ClearImportLogToolbar()
    {
        CloseImportLogPopup();
        _importLogPaper = null; _importLogProject = null; _importLogHandle = default;
        _importLogTriggerId = 0; _importLogEditable = false; _importLogQueryText = null;
        _importLogChecks = _importLogFlags = AssetImportLogFlags.None;
        _toggleImportLog = null; _captureImportLog = null;
        _importLogPopupId = _importLogOutsideId = null;
        _captureImportLogRect = null; _importLogAnchor = default;
    }

    private void HideImportLogToolbar()
    {
        CloseImportLogPopup(); _importLogHandle = default; _importLogTriggerId = 0; _importLogEditable = false;
        _importLogPaper = null;
        if (!ReferenceEquals(_importLogProject, Project.Current)) _importLogChecks = AssetImportLogFlags.None;
        _importLogProject = Project.Current;
    }

    private void DrawImportLogPopup(Paper paper, int layer, int stackIndex)
    {
        var popup = _importLogPopup;
        if (popup == null || !HasImportLogOwner(paper)) { CloseImportLogPopup(); return; }
        bool top = Modal.IsTopmost(popup, paper);
        if (top)
        {
            paper.SkipKeyboardNavigation = true;
            if (paper.IsKeyPressed(PaperKey.Escape)) { CloseImportLogPopup(); return; }
        }
        // Identity-safe outside dismissal: do not use Modal's deferred captured stack index.
        paper.Box(_importLogOutsideId!).PositionType(PositionType.SelfDirected)
            .Position(0, 0).Size(UnitValue.Stretch(), UnitValue.Stretch()).Layer(layer).IsNotFocusable()
            .StopEventPropagation().OnPress(_closeImportOutside!);
        // Current-frame elements are not laid out yet. Use the trigger's last completed layout.
        var anchor = _importLogAnchor;
        float width = Math.Min(150, (float)paper.ScreenRect.Size.X);
        float x = Math.Clamp(anchor.Min.X, 0, Math.Max(0, (float)paper.ScreenRect.Size.X - width));
        float y = anchor.Max.Y;
        if (y + 52 > paper.ScreenRect.Size.Y) y = Math.Max(0, anchor.Min.Y - 52);
        using (paper.Column(_importLogPopupId!).PositionType(PositionType.SelfDirected)
            .Position(x, y).Size(width, 52).BackgroundColor(Color.FromArgb(60, 60, 60))
            .BorderColor(Color.FromArgb(95, 95, 95)).BorderWidth(1).Layer(layer + 1)
            .StopEventPropagation().Enter())
        {
            if (top) paper.SetFocus(paper.CurrentParent);
            DrawImportLogRow(paper, AssetImportLogFlags.Error, "project.import_errors", 10, width, _chooseImportError!);
            DrawImportLogRow(paper, AssetImportLogFlags.Warning, "project.import_warnings", 26, width, _chooseImportWarning!);
        }
    }

    private void SelectImportLogRow(CustomDrawModal popup, Paper paper, AssetImportLogFlags flag, ClickEvent e)
    {
        if (!ReferenceEquals(_importLogPopup, popup) || !HasImportLogOwner(paper) || !Modal.IsTopmost(popup, paper) || e.Button != PaperMouseBtn.Left) return;
        ToggleImportLogFilter(flag, paper.IsKeyDown(PaperKey.LeftControl) || paper.IsKeyDown(PaperKey.RightControl));
    }

    private void DrawImportLogRow(Paper paper, AssetImportLogFlags flag, string label, float y, float width, Action<ClickEvent> select)
    {
        using (paper.Row(label).PositionType(PositionType.SelfDirected).Position(1, y).Size(width - 2, 16)
            .Padding(5, 4, 0, 0).RowBetween(5).IsNotFocusable()
            .Hovered.BackgroundColor(Color.FromArgb(64, 96, 150)).End()
            .OnPress(select).Enter())
        {
            var check = paper.Box("check").Size(10, 16).IsNotInteractable();
            if ((_importLogChecks & flag) != 0) check.Icon(paper, EditorIcons.Check_I, Color.FromArgb(200, 200, 200), size: 8);
            paper.Box("label").Size(UnitValue.Stretch(), 16).Text(Loc.Get(label), EditorTheme.DefaultFont)
                .FontSize(12).TextColor(Color.FromArgb(200, 200, 200)).Alignment(TextAlignment.MiddleLeft).IsNotInteractable();
        }
    }
}

internal static class ProjectImportLogIcons
{
    /// <summary>IP-A3.5a: the import-log toolbar glyph is the severity state of the active filter,
    /// so it reuses the console severity family from IP-A3.4 — the red octagon while the query
    /// filters import errors, the amber triangle for warnings, and the ink-grey info disc when no
    /// import-log filter is active. One vector artwork serves every DPI.</summary>
    internal static IOrigamiIcon Get(AssetImportLogFlags flag, float dpi)
        => EditorConsoleIcons.Get(
            flag == AssetImportLogFlags.Error ? 2 : flag == AssetImportLogFlags.Warning ? 1 : 0,
            hasMessages: flag is AssetImportLogFlags.Error or AssetImportLogFlags.Warning).Icon;
}
