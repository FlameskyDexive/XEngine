using System;
using XEngine.Editor.Core;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.Events;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime.Rendering;
using XEngine.Vector;
using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI.SceneView;

/// <summary>One Scene owner's persistent, grouped debug chooser. It owns no renderer resources.</summary>
internal sealed class SceneDebugModePopup
{
    private readonly SceneViewPanel _panel;
    private readonly string _rootId = "sv_debug_popup_" + Guid.NewGuid().ToString("N");
    private readonly string _outsideId = "sv_debug_outside_" + Guid.NewGuid().ToString("N");
    private Paper? _paper;
    private int _trigger;
    private Rect _anchor;
    private CustomDrawModal? _modal;
    private IModal? _parent;
    private bool _miscExpanded = true, _engineExpanded = true;
    private Action<ClickEvent>? _outside, _misc, _engine, _overdraw, _unlit, _debugger;
    private readonly Action<ScrollViewport> _drawRows;
    internal bool IsOpen => _modal != null && Modal.Contains(_modal);
    private bool HasDebugger => _panel.Camera?.Camera.Pipeline is null or StandardRenderPipeline;

    internal SceneDebugModePopup(SceneViewPanel panel)
    {
        _panel = panel;
        _drawRows = _ => DrawRows();
    }

    internal void Observe(Paper paper, ElementBuilder trigger, ElementBuilder anchor, IModal? parent = null)
    {
        if (_paper != null && (!ReferenceEquals(_paper, paper) || _trigger != trigger._handle.Data.ID
            || !ReferenceEquals(_parent, parent))) Close();
        _paper = paper;
        _parent = parent;
        _trigger = trigger._handle.Data.ID;
        anchor.OnPostLayout((_, rect) => _anchor = rect);
    }

    private bool HasOwner(Paper paper)
    {
        if (!ReferenceEquals(_paper, paper) || (_parent != null && !Modal.Contains(_parent))) return false;
        var trigger = paper.FindElementByID(_trigger);
        if (!trigger.IsValid) return false;
        // Modal.Draw runs before this frame's layout. Use the last completed
        // layout, while checking trigger membership in the current frame above.
        var rect = _anchor;
        return rect.Size.X > 0 && rect.Size.Y > 0 && rect.Max.X > 0 && rect.Max.Y > 0
            && rect.Min.X < paper.Width && rect.Min.Y < paper.Height;
    }

    internal void Toggle()
    {
        if (IsOpen) { Close(); return; }
        if (_paper is not { } paper || !HasOwner(paper)) return;
        _miscExpanded = _engineExpanded = true;
        var modal = new CustomDrawModal(Draw)
        { BackdropAlpha = 0, BackdropFocusable = false, CloseOnBackdrop = false, CloseOnEscape = false };
        _modal = modal;
        bool Valid() => ReferenceEquals(_modal, modal) && HasOwner(paper) && Modal.IsTopmost(modal, paper);
        Action<ClickEvent> Guard(Action action) => e =>
        {
            if (e.Button == PaperMouseBtn.Left && Valid()) action();
        };
        _outside = Guard(Close);
        _misc = Guard(() => _miscExpanded = !_miscExpanded);
        _engine = Guard(() => _engineExpanded = !_engineExpanded);
        _overdraw = Guard(() => Select(DebugViewMode.Overdraw));
        _unlit = Guard(() => Select(DebugViewMode.Unlit));
        _debugger = Guard(() =>
        {
            if (!HasDebugger) return;
            Close();
            EditorApplication.Instance?.OpenPanel(typeof(RenderingDebuggerPanel));
        });
        modal.OnDismissed = reason =>
        {
            if (!ReferenceEquals(_modal, modal)) return;
            if (reason == ModalDismissReason.OwnerReleased) Release();
            else Close();
        };
        Modal.Push(modal, paper);
    }

    private void Select(DebugViewMode mode)
    {
        _panel.Settings.SelectDebugMode(mode);
        _panel.InvalidateRender();
    }

    internal void Close()
    {
        var modal = _modal; _modal = null;
        if (modal != null) Modal.Remove(modal);
        _outside = _misc = _engine = _overdraw = _unlit = _debugger = null;
    }

    internal void Release()
    {
        Close(); _paper = null; _parent = null; _trigger = 0; _anchor = default;
    }

    internal void CloseForParent(IModal parent)
    {
        if (ReferenceEquals(_parent, parent)) Release();
    }

    // Native uses 205 logical units and 18-unit rows. XEngine's extra diagnostic is
    // named separately; unsupported Unity modes are never presented as working options.
    internal float ContentHeight => 18 * (2 + (_miscExpanded ? 1 : 0) + (_engineExpanded ? 1 : 0)
        + (HasDebugger ? 1 : 0)) + 3;

    internal static Rect Place(Rect anchor, float screenWidth, float screenHeight, float contentHeight, float preferredWidth = 205)
    {
        float inset = MathF.Min(4, MathF.Min(screenWidth, screenHeight) * .5f);
        float width = MathF.Max(0, MathF.Min(preferredWidth, screenWidth - inset * 2));
        float height = MathF.Max(0, MathF.Min(contentHeight, screenHeight - inset * 2));
        float x = Math.Clamp((float)anchor.Min.X, inset, MathF.Max(inset, screenWidth - width - inset));
        float y = (float)anchor.Max.Y;
        if (y + height > screenHeight - inset) y = (float)anchor.Min.Y - height;
        y = Math.Clamp(y, inset, MathF.Max(inset, screenHeight - height - inset));
        return new Rect(x, y, x + width, y + height);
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
        var rect = Place(_anchor, paper.Width, paper.Height, ContentHeight);
        using (paper.Column(_rootId).PositionType(PositionType.SelfDirected)
            .Position(rect.Min.X, rect.Min.Y).Size(rect.Size.X, rect.Size.Y).Layer(layer + 1)
            .BackgroundColor(Color.FromArgb(60, 60, 60)).BorderColor(Color.FromArgb(99, 99, 99))
            .BorderWidth(1).Clip().StopEventPropagation().Enter())
        {
            if (rect.Size.Y < ContentHeight)
                Origami.ScrollView(paper, "sv_debug_scroll", (float)rect.Size.X, (float)rect.Size.Y)
                    .SmoothScroll(false).Body(_drawRows);
            else DrawRows();
        }
    }

    private void DrawRows()
    {
        var paper = _paper!;
        // Native puts user-defined groups first. This engine-specific diagnostic is
        // intentionally distinct from Unity's common Unlit camera button.
        Header("sv_debug_engine", "XEngine", _engineExpanded, _engine!);
        if (_engineExpanded) Item("sv_debug_unlit", "Unlit (Debug)", DebugViewMode.Unlit, _unlit!);
        Header("sv_debug_misc", "Miscellaneous", _miscExpanded, _misc!);
        if (_miscExpanded) Item("sv_debug_overdraw", "Overdraw", DebugViewMode.Overdraw, _overdraw!);
        if (HasDebugger)
        {
            using (paper.Row("sv_debug_debugger").Size(UnitValue.Stretch(), 18)
                .Hovered.BackgroundColor(Color.FromArgb(62, 95, 150)).End().OnClick(_debugger!).Enter())
            {
                paper.Box("spacer").Size(22, 18).IsNotInteractable();
                paper.Box("label").Size(UnitValue.Stretch(), 18).IsNotInteractable()
                    .Text("Rendering Debugger...", EditorTheme.DefaultFont).FontSize(12).TextColor(Color.FromArgb(180, 180, 180))
                    .Alignment(TextAlignment.MiddleLeft).TextTruncate();
            }
        }
    }

    private void Header(string id, string label, bool expanded, Action<ClickEvent> click)
    {
        var paper = _paper!;
        using (paper.Row(id).Size(UnitValue.Stretch(), 18)
            .Hovered.BackgroundColor(Color.FromArgb(62, 95, 150)).End().OnClick(click).Enter())
        {
            paper.Box("arrow").Size(14, 18).IsNotInteractable()
                .Icon(paper, FoldIcon(expanded, paper.DpiScale), Color.White, size: 13);
            paper.Box("label").Size(UnitValue.Stretch(), 18).IsNotInteractable()
                .Text(label, EditorTheme.DefaultFont).FontSize(12).TextColor(Color.FromArgb(210, 210, 210))
                .Alignment(TextAlignment.MiddleLeft).TextTruncate();
        }
    }

    private void Item(string id, string label, DebugViewMode mode, Action<ClickEvent> click)
    {
        var paper = _paper!;
        var row = paper.Row(id).Size(UnitValue.Stretch(), 18)
            .Hovered.BackgroundColor(Color.FromArgb(62, 95, 150)).End().OnClick(click);
        bool hovered = paper.HoveredElementId == row._handle.Data.ID;
        using (row.Enter())
        {
            var check = paper.Box("check").Size(22, 18).IsNotInteractable();
            if (_panel.Settings.DrawMode == mode)
                check.Icon(paper, CheckIcon(hovered), Color.White, size: 16);
            paper.Box("label").Size(UnitValue.Stretch(), 18).Padding(0, 22, 1, 2).IsNotInteractable()
                .Text(label, EditorTheme.DefaultFont).FontSize(12).TextColor(hovered ? Color.White : Color.FromArgb(180, 180, 180))
                .Alignment(TextAlignment.MiddleLeft).TextTruncate();
        }
    }

    private static IOrigamiIcon? s_check;
    private static IOrigamiIcon FoldIcon(bool expanded, float dpi)
        => EditorVectorIcon.TryLoad("Chrome." + (expanded ? "FoldDown" : "FoldRight"), EditorTheme.Ink400)
            ?? SceneViewIcons.Glyph(EditorIcons.CaretRight);
    private static IOrigamiIcon CheckIcon(bool hovered) => hovered
        ? s_check ??= EditorVectorIcon.TryLoad("Chrome.Check", Color.White)
            ?? SceneViewIcons.Glyph(EditorIcons.Check)
        : EditorVectorIcon.TryLoad("Chrome.Check", EditorTheme.Ink400)
            ?? SceneViewIcons.Glyph(EditorIcons.Check);
}
