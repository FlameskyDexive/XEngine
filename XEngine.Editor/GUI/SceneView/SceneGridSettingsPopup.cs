using System;
using XEngine.Editor.GUI;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.Events;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Rosetta;
using XEngine.Vector;
using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI.SceneView;

/// <summary>Owner-bound settings for the currently supported linked scalar grid and increments.</summary>
internal sealed class SceneGridSettingsPopup
{
    private readonly SceneViewPanel _panel;
    private readonly string _rootId = "sv_grid_settings_" + Guid.NewGuid().ToString("N");
    private readonly string _outsideId = "sv_grid_settings_outside_" + Guid.NewGuid().ToString("N");
    private readonly Action<ScrollViewport> _rows;
    private readonly Func<bool> _canEdit;
    private readonly Action _close;
    private Paper? _paper;
    private int _trigger;
    private Rect _anchor;
    private IModal? _parent;
    private CustomDrawModal? _modal;
    private Action<ClickEvent>? _outside;
    internal bool IsOpen => _modal != null && Modal.Contains(_modal);

    internal SceneGridSettingsPopup(SceneViewPanel panel)
    { _panel = panel; _rows = _ => DrawRows(); _canEdit = CanEdit; _close = Close; }

    private bool CanEdit() => _paper is { } paper && _modal is { } modal && HasOwner(paper) && Modal.IsTopmost(modal, paper);

    internal void Observe(Paper paper, ElementBuilder trigger, IModal? parent = null)
    {
        if (_paper != null && (!ReferenceEquals(_paper, paper) || _trigger != trigger._handle.Data.ID
            || !ReferenceEquals(_parent, parent))) Close();
        _paper = paper; _trigger = trigger._handle.Data.ID; _parent = parent;
        trigger.OnPostLayout((_, rect) => _anchor = rect);
    }

    private bool HasOwner(Paper paper)
    {
        if (!ReferenceEquals(_paper, paper) || _panel.GridOverlay is not { Visible: true, Applicable: true } overlay
            || !paper.FindElementByID(_trigger).IsValid || (_parent != null && !Modal.Contains(_parent))) return false;
        var visible = _parent != null ? new Rect(0, 0, paper.Width, paper.Height) : overlay.VisibleBounds;
        return _anchor.Size.X > 0 && _anchor.Size.Y > 0 && visible.Max.X > _anchor.Min.X
            && visible.Min.X < _anchor.Max.X && visible.Max.Y > _anchor.Min.Y && visible.Min.Y < _anchor.Max.Y;
    }

    internal void Toggle()
    {
        if (IsOpen) { Close(); return; }
        if (_paper is not { } paper || !HasOwner(paper)) return;
        var modal = new CustomDrawModal(Draw)
        { BackdropAlpha = 0, BackdropFocusable = false, CloseOnBackdrop = false, CloseOnEscape = false };
        _modal = modal;
        _outside = e =>
        {
            if (e.Button == PaperMouseBtn.Left && ReferenceEquals(_modal, modal)
                && HasOwner(paper) && Modal.IsTopmost(modal, paper)) Close();
        };
        modal.OnDismissed = reason =>
        {
            if (!ReferenceEquals(_modal, modal)) return;
            if (reason == ModalDismissReason.OwnerReleased) Release(); else Close();
        };
        Modal.Push(modal, paper);
    }

    internal void Close()
    {
        var modal = _modal; _modal = null;
        if (modal != null) Modal.Remove(modal);
        _outside = null;
    }
    internal void Release() { Close(); _paper = null; _trigger = 0; _parent = null; _anchor = default; }
    internal void CloseForParent(IModal parent) { if (ReferenceEquals(_parent, parent)) Release(); }

    private void Draw(Paper paper, int layer, int stackIndex)
    {
        if (_modal is not { } modal || !HasOwner(paper)) { Close(); return; }
        if (Modal.IsTopmost(modal, paper))
        {
            paper.CaptureKeyboard(); paper.SkipKeyboardNavigation = true;
        }
        paper.Box(_outsideId).PositionType(PositionType.SelfDirected).Position(0, 0)
            .Size(UnitValue.Stretch(), UnitValue.Stretch()).Layer(layer).IsNotFocusable()
            .StopEventPropagation().OnPress(_outside!);
        // Unity 7's registered Snap Settings window is 352x287. Keep the same useful content
        // height while allowing the existing viewport scroll behavior on compact windows.
        const float height = 287;
        var rect = SceneDebugModePopup.Place(_anchor, paper.Width, paper.Height, height, 352);
        int first = paper.ElementCount;
        using (paper.Column(_rootId).PositionType(PositionType.SelfDirected)
            .Position(rect.Min.X, rect.Min.Y).Size(rect.Size.X, rect.Size.Y).Layer(layer + 1)
            .BackgroundColor(Color.FromArgb(60, 60, 60)).BorderColor(Color.FromArgb(99, 99, 99))
            .BorderWidth(1).Clip().StopEventPropagation().Enter())
        {
            if (rect.Size.Y < height) Origami.ScrollView(paper, "scroll", (float)rect.Size.X, (float)rect.Size.Y)
                .SmoothScroll(false).Body(_rows);
            else DrawRows();
        }
        HandleKeyboard(paper, modal, first, paper.ElementCount, _close);
    }

    // Build the modal fields first: before DrawRows their IDs belong only to last frame.
    // Restrict Escape and Tab to this exact popup, never a retained background input focus.
    internal static void HandleKeyboard(Paper paper, IModal modal, int first, int end, Action close)
    {
        if (!Modal.IsTopmost(modal, paper)) return;
        int current = -1, count = 0;
        ElementHandle focused = default;
        for (int i = first; i < end; i++)
        {
            var field = paper.GetElementData(i);
            if (!field.IsAHookedParent) continue;
            if (field.ID == paper.FocusedElementId)
            {
                current = count;
                focused = new ElementHandle(paper, i);
            }
            count++;
        }
        if (paper.IsKeyPressed(PaperKey.Escape))
        {
            // Let an actively edited delayed field consume Escape and restore its draft. A clean
            // field may still own keyboard focus after Tab, but Escape should dismiss the popup.
            if (current < 0 || !HasPendingInputDraft(paper, focused, 0))
            { close(); return; }
        }
        if (!paper.IsKeyPressed(PaperKey.Tab) || count == 0) return;
        bool reverse = paper.IsKeyDown(PaperKey.LeftShift) || paper.IsKeyDown(PaperKey.RightShift);
        int next = current < 0 ? (reverse ? count - 1 : 0) : (current + (reverse ? count - 1 : 1)) % count;
        for (int i = first, index = 0; i < end; i++)
        {
            var field = paper.GetElementData(i);
            if (!field.IsAHookedParent) continue;
            if (index++ == next) { paper.SetFocus(paper.FindElementByID(field.ID)); break; }
        }
    }

    private static bool HasPendingInputDraft(Paper paper, ElementHandle element, int depth)
    {
        if (!element.IsValid || depth > 16) return false;
        var input = paper.GetElementStorage(element, "TextInputState", default(ElementBuilder.TextInputState));
        if (input.Value != null && input.EditStartValue != null && input.Value != input.EditStartValue)
            return true;
        foreach (int childIndex in element.Data.ChildIndices)
            if (HasPendingInputDraft(paper, new ElementHandle(paper, childIndex), depth + 1)) return true;
        return false;
    }

    private void DrawRows()
    {
        using (_paper!.Column("rows").Width(UnitValue.Stretch()).Height(UnitValue.Auto).Padding(4, 4, 4, 4).ColBetween(1).Enter())
        {
            using (_paper.Row("title_bar").Width(UnitValue.Stretch()).Height(20).RowBetween(2).Enter())
            {
                _paper.Box("title").Width(UnitValue.Stretch()).Height(20).IsNotInteractable()
                    .Text(Loc.Get("scene.grid_snap_settings"), EditorTheme.DefaultFont).FontSize(12)
                    .TextColor(Color.FromArgb(180, 180, 180)).Alignment(TextAlignment.MiddleLeft).TextTruncate();
                _paper.Box("pane_option").Size(20, 20).Tooltip(Loc.Get("overlay.menu"))
                    .Icon(_paper, SceneViewIcons.Ellipsis, EditorTheme.Ink300, size: 12)
                    .Hovered.BackgroundColor(EditorTheme.Hover).End()
                    .OnClick(0, (_, _) => Origami.ContextMenu(
                        (float)_paper.PointerPos.X, (float)_paper.PointerPos.Y, BuildOptionsMenu));
            }
            SceneViewToolbar.DrawGridSnapBody(_paper, EditorTheme.DefaultFont!, _panel, _panel.Settings, _canEdit);
        }
    }

    private void BuildOptionsMenu(ContextBuilder menu)
    {
        menu.Item(Loc.Get("inspector.reset"), () =>
        {
            if (_paper is not { } paper || !HasOwner(paper)) return;
            _panel.Settings.ResetGridSnapSettings();
            _panel.InvalidateRender();
        });
    }
}
