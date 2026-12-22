using System;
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

/// <summary>Transient panel content for the collapsed Grid and Snap overlay.</summary>
internal sealed class SceneGridOverlayPopup
{
    private readonly SceneViewPanel _panel;
    private readonly Action _close;
    private readonly Action<ScrollViewport> _scrollBody;
    private readonly string _scrollId = "sv_grid_scroll_" + Guid.NewGuid().ToString("N");
    private float _scrollOffset;
    private readonly string _rootId = "sv_grid_popup_" + Guid.NewGuid().ToString("N");
    private readonly string _outsideId = "sv_grid_outside_" + Guid.NewGuid().ToString("N");
    private Paper? _paper;
    private int _trigger;
    private Rect _anchor;
    private CustomDrawModal? _modal;
    private Action<ClickEvent>? _outside;
    internal bool IsOpen => _modal != null && Modal.Contains(_modal);

    internal SceneGridOverlayPopup(SceneViewPanel panel)
    {
        _panel = panel; _close = Close;
        _scrollBody = viewport =>
        {
            _scrollOffset = viewport.ScrollX;
            SceneViewToolbar.DrawGridStrip(_paper!, EditorTheme.DefaultFont!, _panel, _panel.Settings, _modal);
        };
    }

    internal void Observe(Paper paper, ElementBuilder trigger)
    {
        if (_paper != null && (!ReferenceEquals(_paper, paper) || _trigger != trigger._handle.Data.ID)) Close();
        _paper = paper; _trigger = trigger._handle.Data.ID;
        trigger.OnPostLayout((_, rect) => _anchor = rect);
    }

    private bool HasOwner(Paper paper) => ReferenceEquals(_paper, paper)
        && _panel.GridOverlay is { Visible: true, Collapsed: true, Applicable: true }
        && paper.FindElementByID(_trigger).IsValid
        && _panel.GridOverlay.VisibleBounds.Max.X > _anchor.Min.X
        && _panel.GridOverlay.VisibleBounds.Min.X < _anchor.Max.X
        && _panel.GridOverlay.VisibleBounds.Max.Y > _anchor.Min.Y
        && _panel.GridOverlay.VisibleBounds.Min.Y < _anchor.Max.Y
        && _anchor.Max.X > 0 && _anchor.Max.Y > 0
        && _anchor.Min.X < paper.Width && _anchor.Min.Y < paper.Height;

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
        if (modal != null)
        {
            _panel.CloseGridSettingsForParent(modal);
            Modal.Remove(modal);
        }
        _outside = null;
    }

    internal void Release()
    {
        Close(); _paper = null; _trigger = 0; _anchor = default;
    }

    private void Draw(Paper paper, int layer, int stackIndex)
    {
        if (_modal is not { } modal || !HasOwner(paper)) { Close(); return; }
        if (Modal.IsTopmost(modal, paper))
        {
            paper.CaptureKeyboard(); paper.SkipKeyboardNavigation = true;
        }
        // Keep drawing content underneath our child settings modal so its current-frame
        // trigger survives. Input and Escape still belong only to the topmost session.
        paper.Box(_outsideId).PositionType(PositionType.SelfDirected).Position(0, 0)
            .Size(UnitValue.Stretch(), UnitValue.Stretch()).Layer(layer).IsNotFocusable()
            .StopEventPropagation().OnPress(_outside!);
        // The supported grid row, header and installed padding determine this popup's size.
        const float contentWidth = SceneViewToolbar.GridAndSnapWidth;
        const float popupWidth = contentWidth + 6 + 2;
        const float popupHeight = 2 + 16 + 3 + 20 + 3;
        bool narrow = paper.Width < popupWidth + 8;
        var rect = SceneDebugModePopup.Place(_anchor, paper.Width, paper.Height, popupHeight + (narrow ? 8 : 0), popupWidth);
        int first = paper.ElementCount;
        ElementHandle scroll = default;
        var root = paper.Column(_rootId).PositionType(PositionType.SelfDirected)
            .Position(rect.Min.X, rect.Min.Y).Size(rect.Size.X, rect.Size.Y).Layer(layer + 1)
            .Padding(3, 3, 2, 3)
            .BackgroundColor(Color.FromArgb(242, 0, 0, 0)).BorderColor(Color.FromArgb(99, 99, 99))
            .BorderWidth(1).Rounded(3).Clip().StopEventPropagation();
        using (root.Enter())
        {
            paper.Box("title").Size(UnitValue.Stretch(), 16).Margin(3, 3, 0, 0).IsNotInteractable()
                .Text(Loc.Get("overlay.grid_and_snap"), EditorTheme.DefaultFont).FontSize(12)
                .TextColor(Color.FromArgb(151, 151, 151)).Alignment(TextAlignment.MiddleLeft).TextTruncate();
            using (paper.Row("content").Size(narrow ? rect.Size.X - 8 : UnitValue.Auto, narrow ? 28 : 20)
                .Margin(0, 0, 3, 0).RowBetween(3).Enter())
            {
                if (narrow)
                {
                    int index = paper.ElementCount;
                    Origami.ScrollView(paper, _scrollId, (float)rect.Size.X - 8, 28)
                        .Vertical(false).Horizontal().ContentWidth(contentWidth).ContentHeight(20)
                        .OverlayScrollbars(false).AutoHideScrollbars(false).SmoothScroll(false).Body(_scrollBody);
                    scroll = paper.FindElementByID(paper.GetElementData(index).ID);
                }
                else SceneViewToolbar.DrawGridStrip(paper, EditorTheme.DefaultFont!, _panel, _panel.Settings, modal);
            }
        }
        SceneGridSettingsPopup.HandleKeyboard(paper, modal, first, paper.ElementCount, _close);
        if (narrow && scroll.IsValid && Modal.IsTopmost(modal, paper) && paper.IsKeyPressed(PaperKey.Tab))
        {
            int end = paper.ElementCount;
            root.OnPostLayout((_, _) =>
            {
                if (!Modal.IsTopmost(modal, paper)) return;
                var viewport = scroll.Data.LayoutRect;
                for (int i = first; i < end; i++)
                {
                    var field = paper.GetElementData(i);
                    if (!field.IsAHookedParent || field.ID != paper.FocusedElementId) continue;
                    float delta = field.X < viewport.Min.X ? field.X - viewport.Min.X
                        : field.X + field.LayoutWidth > viewport.Max.X ? field.X + field.LayoutWidth - viewport.Max.X : 0;
                    if (delta != 0)
                    {
                        paper.SetElementStorage(scroll, "scrollX", MathF.Max(0, _scrollOffset + delta));
                        paper.RequestFollowUpFrame();
                    }
                    break;
                }
            });
        }
    }
}
