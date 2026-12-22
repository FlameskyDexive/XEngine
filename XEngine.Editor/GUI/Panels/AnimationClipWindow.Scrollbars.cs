using System;
using System.Collections.Generic;
using XEngine.Editor.AnimationEditor;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.Events;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Quill;
using XEngine.Runtime;
using XEngine.Vector;
using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI.Panels;

public partial class AnimationClipWindow
{
    private const float CurveScrollSize = 13;
    private readonly List<CurveBinding> _valueViewBindings = new();
    private AnimationClip? _valueViewClip;
    private GameObject? _valueViewRoot;
    private int _valueViewEpoch = -1, _valueFrame = -1;
    private bool _manualValueView;
    private float _valueViewMin, _valueViewMax;
    private Paper? _scrollPaper;
    private float _scrollWidth, _scrollHeight;
    private ScrollViewSession? _scrollSession;

    private static float CurvePlotInset(float height) => Math.Min(40, Math.Max(0, (height - 1) * .5f));
    private static float CurvePlotHeight(float height) => Math.Max(1, height - CurvePlotInset(height) * 2);

    private void EnsureValueViewContext()
    {
        EnsureCurveBindings();
        bool changed = !ReferenceEquals(_valueViewClip, _model.Clip) || !ReferenceEquals(_valueViewRoot, _model.Root)
            || _valueViewEpoch != _curveContextEpoch || _valueViewBindings.Count != _displayedCurves.Count;
        for (int i = 0; i < _valueViewBindings.Count && !changed; i++) changed = _valueViewBindings[i] != _displayedCurves[i];
        if (changed)
        {
            _manualValueView = false;
            _valueViewBindings.Clear(); _valueViewBindings.AddRange(_displayedCurves);
            _valueViewClip = _model.Clip; _valueViewRoot = _model.Root; _valueViewEpoch = _curveContextEpoch;
        }
        if (_valueFrame != _model.FramingRevision)
        {
            _manualValueView = false; _valueFrame = _model.FramingRevision;
            if (_model.FrameOnlySelected && _model.HasKeyframeSelection)
            {
                CurveDataRange(out _valueViewMin, out _valueViewMax, selectedOnly: true);
                _manualValueView = true;
            }
        }
    }

    private void CancelScrollView() => _scrollSession?.Complete(true);

    private void HandleCurveZoom(ScrollEvent e, float width, float height, Paper paper)
    {
        if (_scrollSession != null || _curveDragSession != null) return;
        bool lockH = paper.IsKeyDown(PaperKey.LeftShift) || paper.IsKeyDown(PaperKey.RightShift);
        float factor = 1 / Math.Max(.01f, 1 - e.Delta * .01f);
        if (!lockH) _model.ZoomView(factor, _model.ScreenXToTime(e.RelativePosition.X, width));
        if (Ctrl(paper)) return;
        CurveValueRange(out float min, out float max);
        double anchor = ScreenYToValue(e.RelativePosition.Y, height, min, max);
        SetScrollRange(true, -(anchor + (max - anchor) * factor), -(anchor + (min - anchor) * factor));
    }

    private void DrawCurveScrollArea(Paper paper, float width, float height, float rail)
    {
        float plotH = Math.Max(0, height - rail);
        ReconcileScrollView(paper, width, plotH);
        using (paper.Column("animclip_scroll_area").Size(width + rail, height).Enter())
        {
            using (paper.Row("animclip_plot_row").Size(width + rail, plotH).Enter())
            {
                DrawCurveArea(paper, width, plotH);
                if (rail > 0) DrawRangeScrollbar(paper, true, plotH);
            }
            if (rail > 0)
            using (paper.Row("animclip_scroll_bottom").Size(width + rail, rail).Enter())
            {
                DrawRangeScrollbar(paper, false, width);
                paper.Box("corner").Size(rail, rail).BackgroundColor(AnimationEditorChrome.Panel).IsNotInteractable();
            }
        }
    }

    private void ReconcileScrollView(Paper paper, float width, float height)
    {
        if (!ReferenceEquals(_scrollPaper, paper) || _scrollWidth != width || _scrollHeight != height
            || paper.IsKeyPressed(PaperKey.Escape)) CancelScrollView();
        _scrollPaper = paper; _scrollWidth = width; _scrollHeight = height;
        EnsureValueViewContext();
        if (_scrollSession is { } session && !session.Valid()) session.Complete(true);
        if (_scrollSession != null && !paper.IsPointerDown(PaperMouseBtn.Left) && !paper.IsPointerReleased(PaperMouseBtn.Left)) CancelScrollView();
    }

    private AnimationMinMaxScrollbar ScrollGeometry(bool vertical, float length)
    {
        if (!vertical)
        {
            double end = _model.Clip is { } clip && float.IsFinite(clip.Duration) ? Math.Max(0, clip.Duration) : 1;
            return new(_model.ViewStartTime, _model.ViewEndTime, 0, Math.Max(1e-4, end), length);
        }
        CurveValueRange(out float min, out float max);
        CurveDataRange(out float low, out float high, selectedOnly: false);
        return new(-(double)max, -(double)min, -(double)high, -(double)low, length);
    }

    private void SetScrollRange(bool vertical, double min, double max)
    {
        if (!double.IsFinite(min) || !double.IsFinite(max) || min >= max) return;
        if (vertical)
        {
            float low = (float)Math.Clamp(-max, -float.MaxValue, float.MaxValue);
            float high = (float)Math.Clamp(-min, -float.MaxValue, float.MaxValue);
            if (low >= high) return;
            _manualValueView = true; _valueViewMin = low; _valueViewMax = high;
        }
        else
        {
            float low = (float)Math.Clamp(min, -float.MaxValue, float.MaxValue);
            float high = (float)Math.Clamp(max, -float.MaxValue, float.MaxValue);
            if (low >= high) return;
            _model.ViewStartTime = low; _model.ViewEndTime = high;
        }
        _model.BumpVisual();
    }

    private void DrawRangeScrollbar(Paper paper, bool vertical, float length)
    {
        string id = vertical ? "animclip_vrange" : "animclip_hrange";
        var geometry = ScrollGeometry(vertical, length);
        var box = paper.Box(id).Size(vertical ? CurveScrollSize : length, vertical ? length : CurveScrollSize)
            .Clip().BackgroundColor(AnimationEditorChrome.Panel)
            .OnHover(e =>
            {
                int part = geometry.Hit(vertical ? e.RelativePosition.Y : e.RelativePosition.X);
                e.Source.Data.Cursor = geometry.IsValid && part is -1 or 1
                    ? vertical ? PaperCursor.ResizeVertical : PaperCursor.ResizeHorizontal : PaperCursor.Default;
            })
            .OnPress(e =>
            {
                if (!geometry.IsValid || _model.Clip is not { IsDisposed: false }) return;
                CancelScrollView(); EnsureValueViewContext();
                _scrollSession = new(this, paper, vertical, geometry, e.ElementRect,
                    vertical ? e.PointerPosition.Y : e.PointerPosition.X);
            })
            .DragEditSession(() => (IInputEditSession?)_scrollSession ?? new EmptyScrollSession())
            .OnDragging(e => _scrollSession?.Move(e, vertical))
            .OnDragEnd(e => _scrollSession?.Release(e, vertical))
            .OnClick(0, (_, _) => _scrollSession?.ClickRelease(vertical))
            .OnRelease(_ => { if (_scrollSession is { } session && session.Vertical == vertical) session.Complete(true); })
            .OnScroll(e =>
            {
                if (!geometry.IsValid || _scrollSession != null) return;
                var range = geometry.Drag(0, e.Delta * 10, 0);
                SetScrollRange(vertical, range.Min, range.Max);
            })
            .OnPostLayout((handle, _) =>
            {
                if (_scrollSession is { } session && session.Vertical == vertical
                    && !session.SameRect(handle.Data.X, handle.Data.Y, handle.Data.LayoutWidth, handle.Data.LayoutHeight)) session.Complete(true);
                paper.Draw(ref handle, (canvas, rect) => DrawRangeScrollbarArt(canvas, rect, geometry, vertical));
            });
        using (box.Enter()) { }
    }

    private static void DrawRangeScrollbarArt(Canvas canvas, Rect rect, AnimationMinMaxScrollbar g, bool vertical)
    {
        // Flat trough + pill thumb drawn straight onto the canvas; the replaced Unity7
        // HRangeRail/VRangeRail + HRangeThumb/VRangeThumb nine-slice bitmaps are gone.
        Color32 ink = AnimationEditorChrome.Text;
        Color32 inkBright = AnimationEditorChrome.TextBright;
        float x = (float)rect.Min.X, y = (float)rect.Min.Y;
        float w = (float)rect.Size.X, h = (float)rect.Size.Y;
        float troughRadius = MathF.Min(w, h) * .5f;
        if (w > 0f && h > 0f)
        {
            canvas.RoundedRectFilled(x, y, w, h, troughRadius, new Color32(ink.R, ink.G, ink.B, 28));
            canvas.RoundedRectBorder(x, y, w, h, troughRadius, 1f, new Color32(ink.R, ink.G, ink.B, 110));
        }
        if (!g.IsValid) return;
        float tx = x + (vertical ? 1 : g.ThumbStart);
        float ty = y + (vertical ? g.ThumbStart : 1);
        float tw = vertical ? 10 : g.ThumbLength, th = vertical ? g.ThumbLength : 10;
        if (tw <= 0f || th <= 0f) return;
        float thumbRadius = MathF.Min(tw, th) * .5f;
        canvas.RoundedRectFilled(tx, ty, tw, th, thumbRadius, inkBright);
        canvas.RoundedRectBorder(tx, ty, tw, th, thumbRadius, 1f, new Color32(0, 0, 0, 90));
    }

    private sealed class EmptyScrollSession : IInputEditSession
    { public void Apply(Action action) { } public void Complete(bool cancel) { } }

    private sealed class ScrollViewSession : IInputEditSession
    {
        private AnimationClipWindow? _owner;
        private readonly Paper _paper;
        private readonly AnimationClip _clip;
        private readonly GameObject? _root;
        private readonly int _epoch, _content, _frame;
        private readonly float _x, _y, _width, _height, _dpi;
        private readonly float _timeMin, _timeMax, _valueMin, _valueMax;
        private readonly bool _manual;
        private readonly CurveBinding[] _bindings;
        internal readonly bool Vertical;
        private AnimationMinMaxScrollbar _geometry;
        private readonly float _startPointer;
        private int _part;
        private double _lastMin, _lastMax;
        internal ScrollViewSession(AnimationClipWindow owner, Paper paper, bool vertical, AnimationMinMaxScrollbar geometry, Rect rect, float pointer)
        {
            _owner = owner; _paper = paper; Vertical = vertical; _clip = owner._model.Clip!; _root = owner._model.Root;
            _epoch = owner._curveContextEpoch; _content = owner._model.ContentStamp; _frame = owner._model.FramingRevision;
            _x = rect.Min.X; _y = rect.Min.Y; _width = rect.Size.X; _height = rect.Size.Y; _dpi = paper.DpiScale;
            _timeMin = owner._model.ViewStartTime; _timeMax = owner._model.ViewEndTime;
            _manual = owner._manualValueView; _valueMin = owner._valueViewMin; _valueMax = owner._valueViewMax;
            _bindings = owner._displayedCurves.ToArray();
            _geometry = geometry; _startPointer = pointer;
            _lastMin = geometry.Min; _lastMax = geometry.Max;
            _part = geometry.Hit(pointer - (vertical ? _y : _x));
            if (_part == 2)
            {
                var range = geometry.Reposition(pointer - (vertical ? _y : _x));
                ApplyRange(range.Min, range.Max);
                _geometry = new(range.Min, range.Max, geometry.Lower, geometry.Upper, geometry.Length); _part = 0;
            }
        }
        internal bool SameRect(float x, float y, float width, float height) => _x == x && _y == y && _width == width && _height == height;
        internal bool Valid(bool restoring = false)
        {
            var o = _owner;
            o?.ReconcileReadOnlyVisibility();
            if (o == null || !ReferenceEquals(_owner, o) || !o._showCurves || (!restoring && (!ReferenceEquals(o._scrollPaper, _paper) || _paper.DpiScale != _dpi))
                || !ReferenceEquals(o._model.Clip, _clip) || _clip.IsDisposed || !ReferenceEquals(o._model.Root, _root)
                || _root is { IsDisposed: true } || _epoch != o._curveContextEpoch || _content != o._model.ContentStamp
                || _frame != o._model.FramingRevision) return false;
            o.EnsureCurveBindings();
            if (o._displayedCurves.Count != _bindings.Length) return false;
            for (int i = 0; i < _bindings.Length; i++)
                if (o._displayedCurves[i] != _bindings[i] || !o.BindingStillExists(_clip, _bindings[i])) return false;
            var g = o.ScrollGeometry(Vertical, _geometry.Length);
            return g.Min == _lastMin && g.Max == _lastMax;
        }
        private void ApplyRange(double min, double max)
        {
            var o = _owner; if (o == null) return;
            o.SetScrollRange(Vertical, min, max);
            var g = o.ScrollGeometry(Vertical, _geometry.Length); _lastMin = g.Min; _lastMax = g.Max;
        }
        internal void Move(DragEvent e, bool vertical)
        {
            if (vertical != Vertical || !SameRect(e.ElementRect.Min.X, e.ElementRect.Min.Y, e.ElementRect.Size.X, e.ElementRect.Size.Y) || !Valid()) { Complete(true); return; }
            double pixels = (Vertical ? e.PointerPosition.Y : e.PointerPosition.X) - _startPointer;
            double minSpan = Vertical ? Math.Max(1e-7, (_geometry.Max - _geometry.Min) * 1e-6) : AnimationClipEditorModel.MinViewSpan;
            var range = _geometry.Drag(_part, pixels, minSpan); ApplyRange(range.Min, range.Max);
        }
        internal void Release(DragEvent e, bool vertical) { Move(e, vertical); if (_owner != null) Retire(); }
        internal void ClickRelease(bool vertical) { if (vertical == Vertical && Valid()) Retire(); else Complete(true); }
        private void Retire() { var o = _owner; _owner = null; if (o != null && ReferenceEquals(o._scrollSession, this)) o._scrollSession = null; }
        public void Apply(Action mutation) => mutation();
        public void Complete(bool cancel)
        {
            var o = _owner; if (o == null) return;
            // No normal release: Paper also uses Complete(false) for a disappearing owner.
            if (Valid(restoring: true))
            {
                if (Vertical) { o._manualValueView = _manual; o._valueViewMin = _valueMin; o._valueViewMax = _valueMax; }
                else { o._model.ViewStartTime = _timeMin; o._model.ViewEndTime = _timeMax; }
                o._model.BumpVisual();
            }
            Retire();
        }
    }
}
