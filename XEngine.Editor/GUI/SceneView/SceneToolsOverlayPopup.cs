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

/// <summary>Transient panel content for the collapsed Tools overlay.</summary>
internal sealed class SceneToolsOverlayPopup
{
    private readonly SceneViewPanel _panel;
    private readonly string _rootId = "sv_tools_popup_" + Guid.NewGuid().ToString("N");
    private readonly string _outsideId = "sv_tools_outside_" + Guid.NewGuid().ToString("N");
    private Paper? _paper;
    private int _trigger;
    private Rect _anchor;
    private CustomDrawModal? _modal;
    private Action<ClickEvent>? _outside;
    private Float2 _size = new(142, 44);
    internal bool IsOpen => _modal != null && Modal.Contains(_modal);

    internal SceneToolsOverlayPopup(SceneViewPanel panel) => _panel = panel;

    internal void Observe(Paper paper, ElementBuilder trigger)
    {
        if (_paper != null && (!ReferenceEquals(_paper, paper) || _trigger != trigger._handle.Data.ID)) Close();
        _paper = paper; _trigger = trigger._handle.Data.ID;
        trigger.OnPostLayout((_, rect) => _anchor = rect);
    }

    private bool HasOwner(Paper paper) => ReferenceEquals(_paper, paper)
        && _panel.ToolsOverlay is { Visible: true, Collapsed: true, Applicable: true }
        && paper.FindElementByID(_trigger).IsValid
        && _panel.ToolsOverlay.VisibleBounds.Max.X > _anchor.Min.X
        && _panel.ToolsOverlay.VisibleBounds.Min.X < _anchor.Max.X
        && _panel.ToolsOverlay.VisibleBounds.Max.Y > _anchor.Min.Y
        && _panel.ToolsOverlay.VisibleBounds.Min.Y < _anchor.Max.Y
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
            if (paper.IsKeyPressed(PaperKey.Escape)) { Close(); return; }
        }
        paper.Box(_outsideId).PositionType(PositionType.SelfDirected).Position(0, 0)
            .Size(UnitValue.Stretch(), UnitValue.Stretch()).Layer(layer).IsNotFocusable()
            .StopEventPropagation().OnPress(_outside!);
        // Last completed layout drives placement; content remains intrinsic for custom toolbars.
        var rect = SceneDebugModePopup.Place(_anchor, paper.Width, paper.Height, _size.Y, _size.X);
        using (paper.Column(_rootId).PositionType(PositionType.SelfDirected)
            .Position(rect.Min.X, rect.Min.Y).Size(UnitValue.Auto, UnitValue.Auto)
            .MaxWidth(MathF.Max(1, paper.Width - 16)).MaxHeight(MathF.Max(1, paper.Height - 16)).Layer(layer + 1)
            .OnPostLayout((_, bounds) => _size = new Float2((float)bounds.Size.X, (float)bounds.Size.Y))
            .Padding(3, 3, 2, 3)
            .BackgroundColor(Color.FromArgb(242, 0, 0, 0)).BorderColor(Color.FromArgb(99, 99, 99))
            .BorderWidth(1).Rounded(3).Clip().StopEventPropagation().Enter())
        {
            paper.Box("title").Size(UnitValue.Stretch(), 16).Margin(3, 3, 0, 0).IsNotInteractable()
                .Text(Loc.Get("overlay.tools"), EditorTheme.DefaultFont).FontSize(12)
                .TextColor(Color.FromArgb(151, 151, 151)).Alignment(TextAlignment.MiddleLeft).TextTruncate();
            using (paper.Row("content").Size(UnitValue.Auto, UnitValue.Auto).Margin(1.5f, 1.5f, 3, 0).RowBetween(1).Enter())
                _panel.DrawToolsContent(paper, EditorTheme.DefaultFont!, horizontal: true);
        }
    }
}
