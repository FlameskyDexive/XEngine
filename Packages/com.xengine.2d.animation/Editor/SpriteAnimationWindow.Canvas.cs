// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Editor.AnimationEditor;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.Events;
using XEngine.Quill;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;
using XEngine.Vector.Spatial;

namespace XEngine.Editor.TwoD.Animation;

using Sprite = global::XEngine.Runtime.Resources.Sprite;

public sealed partial class SpriteAnimationWindow
{
    private const int Slot = 73, Row = 27;
    private static readonly Color32 Ink = new(222, 228, 240, 255);
    private static readonly Color32 Active = new(123, 202, 255, 255);
    private static readonly Color32 White = new(255, 255, 255, 255);
    private readonly Action<Canvas, Rect> _drawPreview, _drawTimeline, _drawList, _drawSheet;
    private readonly List<AssetRef<Sprite>> _slices = [];
    private SpriteRect[] _sliceRects = [];
    private AssetRef<Texture2D> _sheet;
    private Float2 _sheetOrigin, _dragStart, _dragEnd;
    private Float2 _sheetViewport, _sheetPan, _panStart;
    private float _sheetScale, _sheetZoom = 1;
    private bool _selecting, _scrolling, _panning;
    private int _labelCount = -1;
    private float _listHeight, _timelineWidth;
    private int _dragFrom = -1, _dragTo = -1;
    private int _firstClip, _firstFrame, _visibleClips = 1, _visibleFrames = 1;
    private SpriteAnimationFrame[]? _previewFrames, _labelFrames;
    private long _previewRetry;
    private Float2 _anchor, _extent;
    private string[] _frameLabels = [];
    private string _counter = "";

    private void RevealSelection()
    {
        _firstClip = Math.Clamp(_firstClip, Math.Max(0, _session.Clip - _visibleClips + 1), _session.Clip);
        _firstFrame = Math.Clamp(_firstFrame, Math.Max(0, _session.Frame - _visibleFrames + 1), _session.Frame);
    }

    private void ClipList(Paper paper, float height)
    {
        float listHeight = Math.Max(1, height - 31);
        _listHeight = listHeight;
        _visibleClips = Math.Max(1, (int)(listHeight / Row));
        _firstClip = Math.Clamp(_firstClip, 0, Math.Max(0, AnimationCount - _visibleClips));
        using (paper.Box("sa_left").Size(170, height).Enter())
        {
            using (paper.Row("sa_commands").Size(170, 31).RowBetween(4).Enter())
            {
                Button(paper, "sa_new", Command.New, Ui("+ 新建", "+ New"), 58);
                Button(paper, "sa_clone", Command.Clone, Ui("复制", "Clone"), 53);
                Button(paper, "sa_close", Command.Close, Ui("移除", "Close"), 51,
                    tip: Ui("从列表移除，不删除资源", "Remove from this list. Assets remain on disk."));
            }
            using (paper.Box("sa_clips").Size(170, listHeight).Rounded(4).Clip().BackgroundColor(EditorTheme.Toolbar)
                .OnDragStart(this, static (self, e) => self.ScrollClips(e.RelativePosition))
                .OnDragging(this, static (self, e) => self.ScrollClips(e.RelativePosition))
                .OnClick(this, static (self, e) =>
                {
                    if (self.ScrollClips(e.RelativePosition)) return;
                    self._playing = false;
                    self._session.SelectClip(self._firstClip + (int)(e.RelativePosition.Y / Row));
                    self._firstFrame = 0;
                    self._hint = "";
                }).OnScroll(this, static (self, e) =>
                {
                    self._firstClip += e.Delta > 0 ? -1 : 1;
                    e.StopPropagation();
                }).Enter()) paper.Draw(_drawList);
        }
    }

    private bool ScrollClips(Float2 p)
    {
        if (p.X < 160 || AnimationCount <= _visibleClips) return false;
        _firstClip = Math.Clamp((int)(p.Y / _listHeight * AnimationCount) - _visibleClips / 2, 0, AnimationCount - _visibleClips);
        return true;
    }

    private void DrawList(Canvas canvas, Rect rect)
    {
        canvas.SaveState();
        canvas.IntersectScissor(rect.Min.X, rect.Min.Y, rect.Size.X, rect.Size.Y);
        int end = Math.Min(AnimationCount, _firstClip + _visibleClips + 1);
        for (int i = _firstClip; i < end; i++)
        {
            float y = rect.Min.Y + (i - _firstClip) * Row;
            var clip = _session.Clips[i];
            if (i == _session.Clip) canvas.RectFilled(rect.Min.X, y, rect.Size.X, Row, new Color32(40, 91, 140, 255));
            if (clip.Dirty) canvas.RectFilled(rect.Min.X + 4, y + 7, 3, 13, Active);
            canvas.DrawText(clip.Name, rect.Min.X + 12, y + 7, Ink, 13, EditorTheme.DefaultFont!);
        }
        if (AnimationCount > _visibleClips)
        {
            float length = Math.Max(10, rect.Size.Y * _visibleClips / AnimationCount);
            float offset = (rect.Size.Y - length) * _firstClip / (AnimationCount - _visibleClips);
            canvas.RectFilled(rect.Min.X + 163, rect.Min.Y + offset, 4, length, Active);
        }
        canvas.RestoreState();
    }

    private void Timeline(Paper paper, float width)
    {
        var frames = _session.Current.Frames;
        if (!ReferenceEquals(_labelFrames, frames))
        {
            _labelFrames = frames;
            _frameLabels = new string[frames.Length];
            _labelCount = -1;
        }
        if (_labelCount != _session.SelectedCount)
        {
            _labelCount = _session.SelectedCount;
            _counter = _labelCount > 1 ? Ui($"已选 {_labelCount} 帧", $"{_labelCount} selected") :
                $"{frames.Length}   /   {_session.Duration:0.###} s";
        }

        bool any = frames.Length != 0;
        using (paper.Row("sa_playback").Size(width, 36).ChildLeft(6).ChildTop(6).RowBetween(4).Enter())
        {
            Button(paper, "sa_prev", Command.Previous, "<", 26, enabled: _session.Frame > 0);
            Button(paper, "sa_play", Command.Play, _playing ? Ui("暂停", "Pause") : Ui("播放", "Play"), 56, _playing, any);
            Button(paper, "sa_next", Command.Next, ">", 26, enabled: _session.Frame + 1 < frames.Length);
            Button(paper, "sa_onion", Command.Onion, Ui("洋葱皮", "Onion"), 57, _onion);
            Button(paper, "sa_copy", Command.Copy, Ui("复制帧", "Copy"), 58, enabled: any);
            Button(paper, "sa_delete", Command.Delete, Ui("删除帧", "Delete"), 58, enabled: any);
            Button(paper, "sa_reverse", Command.Reverse, Ui("倒序", "Reverse"), 63, enabled: frames.Length > 1);
            Button(paper, "sa_ping", Command.PingPong, Ui("往返", "Ping Pong"), 76, enabled: frames.Length is > 2 and <= 32769,
                tip: Ui("追加反向的中间帧，首尾各播放一次", "Append reversed interior frames, without duplicating the ends"));
            if (any)
            {
                Origami.NumericField<float>(paper, "sa_ms", frames[_session.Frame].Duration * 1000, _setMs)
                    .Width(75).Height(25).Show();
                Caption(paper, "sa_unit", "ms", 22);
            }
            Button(paper, "sa_events", Command.Events, Ui("事件…", "Events..."), 61, enabled: any,
                tip: Ui("保存片段并在 Animation 窗口中编辑事件", "Save the clip and edit events in the Animation window"));
            Caption(paper, "sa_count", _counter, width - 634);
        }

        _timelineWidth = width;
        _visibleFrames = Math.Max(1, (int)(width / Slot));
        _firstFrame = Math.Clamp(_firstFrame, 0, Math.Max(0, frames.Length - _visibleFrames));
        using (paper.Box("sa_timeline").Size(width, 77).Clip().BackgroundColor(EditorTheme.Toolbar)
            .Tooltip(Ui("Shift 单击选择连续帧，修改 ms 可统一时长。拖动排序，滚轮翻页。",
                "Shift-click a range and edit ms to set all durations. Drag to reorder. Scroll to see more."))
            .OnClick(this, static (self, e) =>
            {
                self._playing = false;
                if (e.RelativePosition.Y >= 70 && self.FrameCount > self._visibleFrames)
                {
                    self.ScrollTimeline(e.RelativePosition.X);
                    return;
                }
                self._session.SelectFrame(self.FrameIndex(e.RelativePosition.X), Input.IsShiftPressed);
            })
            .OnDragStart(this, static (self, e) =>
            {
                self._playing = false;
                self._scrolling = e.RelativePosition.Y - e.TotalDelta.Y >= 70 && self.FrameCount > self._visibleFrames;
                if (self._scrolling) { self.ScrollTimeline(e.RelativePosition.X); return; }
                int from = self.FrameIndex(e.RelativePosition.X - e.TotalDelta.X);
                if ((uint)from >= self.FrameCount) return;
                self._dragFrom = from;
                self._dragTo = self.FrameIndex(e.RelativePosition.X);
            })
            .OnDragging(this, static (self, e) =>
            {
                if (self._scrolling) self.ScrollTimeline(e.RelativePosition.X);
                else self._dragTo = self.FrameIndex(e.RelativePosition.X);
            })
            .OnDragEnd(this, static (self, e) =>
            {
                if (!self._scrolling)
                    self._session.Move(self._dragFrom, Math.Clamp(self.FrameIndex(e.RelativePosition.X), 0, Math.Max(0, self.FrameCount - 1)));
                self._scrolling = false;
                self._dragFrom = self._dragTo = -1;
            })
            .OnScroll(this, static (self, e) =>
            {
                self._playing = false;
                self._firstFrame += e.Delta > 0 ? -2 : 2;
                e.StopPropagation();
            }).Enter()) paper.Draw(_drawTimeline);
    }

    private int FrameIndex(float x) => _firstFrame + (int)MathF.Floor(x / Slot);

    private void ScrollTimeline(float x)
    {
        _firstFrame = Math.Clamp((int)(x / Math.Max(1, _timelineWidth) * FrameCount) - _visibleFrames / 2,
            0, Math.Max(0, FrameCount - _visibleFrames));
    }

    private void DrawTimeline(Canvas canvas, Rect rect)
    {
        canvas.SaveState();
        canvas.IntersectScissor(rect.Min.X, rect.Min.Y, rect.Size.X, rect.Size.Y);
        var frames = _session.Current.Frames;
        int end = Math.Min(frames.Length, _firstFrame + _visibleFrames + 1);
        for (int i = _firstFrame; i < end; i++)
        {
            float x = rect.Min.X + (i - _firstFrame) * Slot + 2, y = rect.Min.Y + 2;
            if (_session.IsSelected(i)) canvas.RectFilled(x, y, Slot - 4, 73,
                i == _session.Frame ? new Color32(40, 91, 140, 255) : new Color32(35, 68, 102, 255));
            if (i == _dragTo && _dragFrom >= 0) canvas.RectBorder(x, y, Slot - 4, 73, 2, Active);
            if (frames[i].Sprite.Res is { } sprite)
            {
                var r = sprite.Rect;
                float scale = Math.Min(62f / Math.Max(1, r.Width), 49f / Math.Max(1, r.Height));
                Image(canvas, sprite, x + (Slot - 4 - r.Width * scale) * .5f, y + (55 - r.Height * scale) * .5f, scale, White);
            }
            if (i < _frameLabels.Length)
            {
                var label = _frameLabels[i] ??= $"{i + 1}  {frames[i].Duration * 1000:0.#}ms";
                canvas.DrawText(label, x + 4, y + 55, Ink, 10, EditorTheme.DefaultFont!);
            }
        }
        if (frames.Length > _visibleFrames)
        {
            float length = Math.Max(12, rect.Size.X * _visibleFrames / frames.Length);
            float offset = (rect.Size.X - length) * _firstFrame / (frames.Length - _visibleFrames);
            canvas.RectFilled(rect.Min.X + offset, rect.Min.Y + 72, length, 4, Active);
        }
        canvas.RestoreState();
    }

    internal static void Image(Canvas canvas, Sprite sprite, float x, float y, float scale, Color32 tint)
    {
        var r = sprite.Rect;
        if (sprite.Texture.Res is not { } texture || r.Width < 1 || r.Height < 1) return;
        canvas.SetBrushTexture(texture);
        canvas.SetBrushTextureTransform(Transform2D.CreateTranslation(x - r.X * scale, y + r.MaxY * scale)
            * Transform2D.CreateScale(texture.Width * scale, -texture.Height * scale));
        canvas.RectFilled(x, y, r.Width * scale, r.Height * scale, tint);
        canvas.ClearBrushTexture();
    }

    // Fit every exposure to a common pivot in world units so trimmed sprites don't drift or change size.
    private void DrawPreview(Canvas canvas, Rect rect)
    {
        var frames = _session.Current.Frames;
        if (frames.Length == 0)
        {
            canvas.DrawText(Ui("拖入精灵或图集", "Drop sprites or a sheet"), rect.Min.X + 16, rect.Min.Y + 18,
                Ink, 13, EditorTheme.DefaultFont!);
            return;
        }
        if (!ReferenceEquals(frames, _previewFrames) || (_previewRetry != 0 && Environment.TickCount64 >= _previewRetry))
        {
            _previewFrames = frames;
            _previewRetry = 0;
            float left = 0, right = 0, top = 0, bottom = 0;
            foreach (var frame in frames)
            {
                if (frame.Sprite.Res is not { } sprite)
                {
                    if (!frame.Sprite.IsExplicitNull && AssetLoadingConfig.AsyncEnabled) _previewRetry = Environment.TickCount64 + 200;
                    continue;
                }
                if (sprite.PixelsPerUnit <= 0) continue;
                var size = sprite.SizeInUnits;
                left = Math.Max(left, size.X * sprite.Pivot.X);
                right = Math.Max(right, size.X * (1 - sprite.Pivot.X));
                top = Math.Max(top, size.Y * (1 - sprite.Pivot.Y));
                bottom = Math.Max(bottom, size.Y * sprite.Pivot.Y);
            }
            _anchor = new(left, top);
            _extent = new(left + right, top + bottom);
        }
        if (_extent.X <= 0 || _extent.Y <= 0) return;
        float zoom = Math.Min((rect.Size.X - 24) / _extent.X, (rect.Size.Y - 24) / _extent.Y);
        var pivot = rect.Min + (rect.Size - _extent * zoom) * .5f + _anchor * zoom;
        if (_onion)
        {
            Draw(_session.Frame - 1, new Color32(121, 198, 255, 78));
            Draw(_session.Frame + 1, new Color32(255, 156, 111, 78));
        }
        Draw(_session.Frame, White);

        void Draw(int index, Color32 tint)
        {
            if ((uint)index >= frames.Length || frames[index].Sprite.Res is not { } sprite || sprite.PixelsPerUnit <= 0) return;
            float scale = zoom / sprite.PixelsPerUnit;
            Image(canvas, sprite, pivot.X - sprite.Rect.Width * sprite.Pivot.X * scale,
                pivot.Y - sprite.Rect.Height * (1 - sprite.Pivot.Y) * scale, scale, tint);
        }
    }

    private void CloseSheet()
    {
        _sheet = default;
        _slices.Clear();
        _sliceRects = [];
        ResetSheetView();
    }

    private void ResetSheetView()
    {
        _sheetZoom = 1;
        _sheetPan = default;
        _sheetScale = 0;
        _panning = _selecting = false;
    }

    private void ZoomSheet(float factor, Float2 anchor)
    {
        float zoom = Math.Clamp(_sheetZoom * factor, 1, 128);
        var relative = anchor - _sheetViewport * .5f;
        _sheetPan = relative - (relative - _sheetPan) * (zoom / _sheetZoom);
        _sheetZoom = zoom;
    }

    private void LayoutSheet(Float2 viewport, float width, float height)
    {
        _sheetViewport = viewport;
        _sheetScale = Math.Min(viewport.X / width, viewport.Y / height) * _sheetZoom;
        float extraX = (width * _sheetScale - viewport.X) * .5f;
        float extraY = (height * _sheetScale - viewport.Y) * .5f;
        _sheetPan = new(extraX > 0 ? Math.Clamp(_sheetPan.X, -extraX, extraX) : 0,
            extraY > 0 ? Math.Clamp(_sheetPan.Y, -extraY, extraY) : 0);
        _sheetOrigin = _sheetPan + new Float2(-extraX, viewport.Y + extraY);
    }

    private void SheetPanel(Paper paper, float width, float height)
    {
        using var panel = paper.Box("sa_sheet").Size(width, height).Enter();
        using (paper.Row("sa_sheet_bar").Size(width, 31).RowBetween(4).Enter())
        {
            Button(paper, "sa_all", Command.AddAll, Ui("全部添加", "Add All"), 73, true);
            Button(paper, "sa_minus", Command.ZoomOut, "−", 26, enabled: _sheetZoom > 1);
            Button(paper, "sa_plus", Command.ZoomIn, "+", 26, enabled: _sheetZoom < 128);
            Button(paper, "sa_fit", Command.FitSheet, Ui("适配", "Fit"), 46,
                tip: Ui("恢复图集全貌", "Fit the whole sheet"));
            Button(paper, "sa_exit_sheet", Command.CloseSheet, Ui("关闭图集", "Close Sheet"), 86);
        }
        using (paper.Box("sa_grid").Size(width, height - 31).Clip().BackgroundColor(EditorTheme.Toolbar)
            .Tooltip(Ui("滚轮缩放，空格拖动平移。拖框选帧，Shift 插入。", "Scroll to zoom. Space + drag to pan. Drag to add, Shift to insert."))
            .OnScroll(this, static (self, e) =>
            {
                self.ZoomSheet(e.Delta > 0 ? 1.25f : .8f, e.RelativePosition);
                e.StopPropagation();
            })
            .OnClick(this, static (self, e) =>
            {
                if (e.Button == PaperMouseBtn.Left && !Input.GetKey(KeyCode.Space))
                    self.AddRegion(e.RelativePosition, e.RelativePosition);
            })
            .OnDragStart(this, static (self, e) =>
            {
                self._panning = Input.GetKey(KeyCode.Space);
                self._panStart = self._sheetPan;
                self._dragStart = e.RelativePosition - e.TotalDelta;
                self._dragEnd = e.RelativePosition;
                self._selecting = !self._panning;
            })
            .OnDragging(this, static (self, e) =>
            {
                if (self._panning) self._sheetPan = self._panStart + e.TotalDelta;
                else self._dragEnd = e.RelativePosition;
            })
            .OnDragEnd(this, static (self, e) =>
            {
                if (self._panning) self._sheetPan = self._panStart + e.TotalDelta;
                else if (self._selecting) self.AddRegion(self._dragStart, e.RelativePosition);
                self._panning = self._selecting = false;
            }).Enter()) paper.Draw(_drawSheet);
    }

    private void AddRegion(Float2 from, Float2 to)
    {
        if (_sheetScale <= 0) return;
        float x0 = Math.Max(0, Math.Min(from.X, to.X)), y0 = Math.Max(0, Math.Min(from.Y, to.Y));
        float x1 = Math.Min(_sheetViewport.X, Math.Max(from.X, to.X)), y1 = Math.Min(_sheetViewport.Y, Math.Max(from.Y, to.Y));
        if (x1 < x0 || y1 < y0) return;
        var selection = new List<AssetRef<Sprite>>();
        for (int i = 0; i < _sliceRects.Length; i++)
        {
            var r = _sliceRects[i];
            float left = _sheetOrigin.X + r.X * _sheetScale, top = _sheetOrigin.Y - r.MaxY * _sheetScale;
            if ((x1 > left || x0 == x1 && x0 == left) && x0 < left + r.Width * _sheetScale &&
                (y1 > top || y0 == y1 && y0 == top) && y0 < top + r.Height * _sheetScale)
                selection.Add(_slices[i]);
        }
        if (selection.Count == 0) return;
        _playing = false;
        _session.Append(selection, Input.IsShiftPressed);
        RevealSelection();
    }

    private void DrawSheet(Canvas canvas, Rect rect)
    {
        if (_sheet.Res is not { } texture || texture.Width == 0 || texture.Height == 0) return;
        LayoutSheet(rect.Size, texture.Width, texture.Height);
        float w = texture.Width * _sheetScale, h = texture.Height * _sheetScale;
        Float2 origin = rect.Min + _sheetOrigin;
        canvas.SaveState();
        canvas.IntersectScissor(rect.Min.X, rect.Min.Y, rect.Size.X, rect.Size.Y);
        canvas.SetBrushTexture(texture);
        canvas.SetBrushTextureTransform(Transform2D.CreateTranslation(origin.X, origin.Y) * Transform2D.CreateScale(w, -h));
        canvas.RectFilled(origin.X, origin.Y - h, w, h, White);
        canvas.ClearBrushTexture();
        foreach (var r in _sliceRects)
        {
            float x = _sheetOrigin.X + r.X * _sheetScale, y = _sheetOrigin.Y - r.MaxY * _sheetScale;
            float sw = r.Width * _sheetScale, sh = r.Height * _sheetScale;
            if (x >= rect.Size.X || y >= rect.Size.Y || x + sw <= 0 || y + sh <= 0 || sw < 3 || sh < 3) continue;
            canvas.RectBorder(rect.Min.X + x, rect.Min.Y + y, sw, sh, 1, Active);
        }
        if (_selecting)
        {
            float x = rect.Min.X + Math.Min(_dragStart.X, _dragEnd.X), y = rect.Min.Y + Math.Min(_dragStart.Y, _dragEnd.Y);
            canvas.RectFilled(x, y, Math.Abs(_dragStart.X - _dragEnd.X), Math.Abs(_dragStart.Y - _dragEnd.Y), new Color32(94, 180, 255, 95));
        }
        canvas.RestoreState();
    }
}
