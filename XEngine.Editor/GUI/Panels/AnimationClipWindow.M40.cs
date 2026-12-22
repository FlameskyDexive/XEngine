// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Animation;
using XEngine.Editor.AnimationEditor;
using XEngine.Editor.Core;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Quill;
using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.Editor.GUI.Panels;

public partial class AnimationClipWindow
{
    private int _selectedEventIndex = -1;
    private bool _draggingEvent;
    private EventDragSession? _eventDragSession;

    public int SelectedEventIndex => _selectedEventIndex;
    public int ClipEventCount => _model.Clip?.Events.Count ?? 0;

    /// <summary>Moves the selected event to <paramref name="time"/> (frame-snapped). Unity: drag a marker to retime it.</summary>
    public bool MoveSelectedEvent(float time, bool snapshot = true)
    {
        if (snapshot) CompleteEventDrag();
        var clip = _model.Clip;
        if (!CanEditEvents(clip) || !float.IsFinite(time)) return false;
        if (_selectedEventIndex < 0 || _selectedEventIndex >= clip.Events.Count) return false;
        if (time < 0f) time = 0f;
        time = _model.SnapToFrame(time);
        AnimationClipEvent e = clip.Events[_selectedEventIndex];
        if (e.Time.Equals(time)) return false;
        var before = snapshot ? CaptureEventState(clip) : null;
        e.Time = time;
        clip.Events[_selectedEventIndex] = e;
        _model.BumpContent();
        _model.BumpVisual();
        if (before != null) RegisterEventChange(clip, before, CaptureEventState(clip), "Move Animation Event");
        return true;
    }

    public bool AddClipEvent(float time, string functionName)
    {
        CompleteEventDrag();
        var clip = _model.Clip;
        if (!CanEditEvents(clip) || !float.IsFinite(time)) return false;
        if (time < 0f) time = 0f;
        var before = CaptureEventState(clip);
        clip.Events.Add(new AnimationClipEvent
        {
            Time = _model.SnapToFrame(time),
            FunctionName = string.IsNullOrEmpty(functionName) ? "NewEvent" : functionName,
            StringParam = "",
        });
        _selectedEventIndex = clip.Events.Count - 1;
        _lastAddEventTime = time;
        _model.BumpContent();
        _model.BumpVisual();
        RegisterEventChange(clip, before, CaptureEventState(clip), "Add Animation Event");
        return true;
    }

    public bool RemoveSelectedEvent()
    {
        CompleteEventDrag();
        var clip = _model.Clip;
        if (!CanEditEvents(clip)) return false;
        if (_selectedEventIndex < 0 || _selectedEventIndex >= clip.Events.Count) return false;
        var before = CaptureEventState(clip);
        clip.Events.RemoveAt(_selectedEventIndex);
        _selectedEventIndex = -1;
        _model.BumpContent();
        _model.BumpVisual();
        RegisterEventChange(clip, before, CaptureEventState(clip), "Remove Animation Event");
        return true;
    }

    public bool SelectEvent(int index)
    {
        CompleteEventDrag();
        int n = ClipEventCount;
        if (index < 0 || index >= n) return false;
        _selectedEventIndex = index;
        _model.BumpVisual();
        return true;
    }

    public bool SetSelectedEventFunction(string name) => UpdateSelectedEvent(functionName: name ?? "");

    private readonly record struct EventValues(string FunctionName, float FloatParam, int IntParam, string StringParam);

    private bool UpdateSelectedEvent(string? functionName = null, float? floatParam = null,
        int? intParam = null, string? stringParam = null)
    {
        CompleteEventDrag();
        var clip = _model.Clip;
        if (!CanEditEvents(clip) || _selectedEventIndex < 0 || _selectedEventIndex >= clip.Events.Count)
            return false;
        AnimationClipEvent e = clip.Events[_selectedEventIndex];
        string nextFunction = functionName ?? e.FunctionName;
        float nextFloat = floatParam ?? e.FloatParam;
        int nextInt = intParam ?? e.IntParam;
        string nextString = stringParam ?? e.StringParam;
        if (e.FunctionName == nextFunction && e.FloatParam.Equals(nextFloat)
            && e.IntParam == nextInt && e.StringParam == nextString) return false;
        var before = new EventValues(e.FunctionName, e.FloatParam, e.IntParam, e.StringParam);
        e.FunctionName = nextFunction;
        e.FloatParam = nextFloat;
        e.IntParam = nextInt;
        e.StringParam = nextString;
        var after = new EventValues(e.FunctionName, e.FloatParam, e.IntParam, e.StringParam);
        // AnimationClip serializes its private event list itself; generic field snapshots
        // cannot restore it. Keep this asset-only record limited to the edited values.
        var clipRef = new WeakReference<AnimationClip>(clip);
        var modelRef = new WeakReference<AnimationClipEditorModel>(_model);
        int index = _selectedEventIndex;
        Undo.RegisterAssetAction("Edit Animation Event",
            () => RestoreEventValues(clipRef, modelRef, index, after, before),
            () => RestoreEventValues(clipRef, modelRef, index, before, after));
        clip.Events[_selectedEventIndex] = e;
        _model.BumpContent();
        _model.BumpVisual();
        return true;
    }

    private static void RestoreEventValues(WeakReference<AnimationClip> clipRef,
        WeakReference<AnimationClipEditorModel> modelRef, int index, EventValues from, EventValues to)
    {
        if (!clipRef.TryGetTarget(out var clip) || clip.IsDisposed
            || AnimationWindowBinding.IsReadOnlyClip(clip) || (uint)index >= (uint)clip.Events.Count) return;
        AnimationClipEvent value = clip.Events[index];
        if (from.FunctionName != to.FunctionName) value.FunctionName = to.FunctionName;
        if (!from.FloatParam.Equals(to.FloatParam)) value.FloatParam = to.FloatParam;
        if (from.IntParam != to.IntParam) value.IntParam = to.IntParam;
        if (from.StringParam != to.StringParam) value.StringParam = to.StringParam;
        clip.Events[index] = value;
        if (modelRef.TryGetTarget(out var model) && ReferenceEquals(model.Clip, clip))
        {
            model.BumpContent();
            model.BumpVisual();
        }
    }

    private void DrawEventTrack(Paper paper, float width)
    {
        float h = EventHeaderHeight;
        paper.Box("animclip_events")
            .Width(width).Height(h)
            .DragEditSession(() => _eventDragSession = new EventDragSession(this))
            .BackgroundColor(AnimationEditorChrome.Raised)
            .OnClick(0, (_, e) =>
            {
                float t = _model.ScreenXToTime((float)e.RelativePosition.X, width);
                int hit = HitEvent(t, width);
                if (hit >= 0) _selectedEventIndex = hit;
                else _selectedEventIndex = -1;
            })
            .OnDoubleClick(e =>
            {
                if (_model.ClipIsReadOnly) return;
                float t = _model.ScreenXToTime((float)e.RelativePosition.X, width);
                AddClipEvent(t, "NewEvent");
            })
            .OnDragStart(e =>
            {
                float t = _model.ScreenXToTime((float)e.StartPosition.X, width);
                int hit = HitEvent(t, width);
                _draggingEvent = hit >= 0 && !_model.ClipIsReadOnly;
                if (hit >= 0) _selectedEventIndex = hit;
            })
            .OnDragging(e =>
            {
                if (!_draggingEvent || _model.ClipIsReadOnly) return;
                float t = _model.ScreenXToTime((float)e.RelativePosition.X, width);
                MoveSelectedEvent(t, snapshot: false);
            })
            .OnDragEnd(_ =>
            {
                _draggingEvent = false;
            })
            .OnPostLayout((handle, _) =>
            {
                _drawEventsWidth = width;
                PaintEvents(paper, ref handle);
            });
    }

    private void DrawEventInspector(Paper paper, float width)
    {
        var clip = _model.Clip;
        if (clip == null || _selectedEventIndex < 0 || _selectedEventIndex >= clip.Events.Count)
            return;
        AnimationClipEvent ev = clip.Events[_selectedEventIndex];
        using (paper.Row("animclip_evins").Width(width).Height(AnimationEditorChrome.EventInspectorHeight)
            .BackgroundColor(AnimationEditorChrome.Panel).Padding(4, 2, 2, 2).ColBetween(4).Enter())
        {
            Origami.Label(paper, "animclip_evfnl", "Function").Show();
            Origami.TextField(paper, "animclip_evfn", ev.FunctionName ?? "", v =>
            {
                SetSelectedEventFunction(v);
            }).Height(20).ReadOnly(_model.ClipIsReadOnly).Delayed().Show();
            Origami.NumericField(paper, "animclip_evf", ev.FloatParam, v =>
            {
                UpdateSelectedEvent(floatParam: v);
            }).Height(20).ReadOnly(_model.ClipIsReadOnly).Delayed().Show();
            Origami.NumericField(paper, "animclip_evi", ev.IntParam, v =>
            {
                UpdateSelectedEvent(intParam: v);
            }).Height(20).ReadOnly(_model.ClipIsReadOnly).Delayed().Show();
            Origami.TextField(paper, "animclip_evs", ev.StringParam ?? "", v =>
            {
                UpdateSelectedEvent(stringParam: v ?? "");
            }).Height(20).ReadOnly(_model.ClipIsReadOnly).Delayed().Show();
        }
    }

    private void DrawEventMarkers(Canvas canvas, Rect rect, float width)
    {
        var clip = _model.Clip;
        if (clip == null) return;
        Float2 origin = rect.Min;
        var events = clip.Events;
        for (int i = 0; i < events.Count; i++)
        {
            float x = origin.X + _model.TimeToScreenX(events[i].Time, width);
            bool sel = i == _selectedEventIndex;
            canvas.SetFillColor(sel ? AnimationEditorChrome.Selection32 : AnimationEditorChrome.Playhead32);
            float y = origin.Y + rect.Size.Y * 0.5f;
            // Canvas.Fill preserves its current path; each marker must fill only its own shape.
            canvas.BeginPath();
            canvas.MoveTo(x, y - 4);
            canvas.LineTo(x + 4, y);
            canvas.LineTo(x, y + 4);
            canvas.LineTo(x - 4, y);
            canvas.ClosePath();
            canvas.Fill();
        }
    }

    private int HitEvent(float time, float width)
    {
        var clip = _model.Clip;
        if (clip == null) return -1;
        float span = Math.Max(1e-4f, _model.ViewEndTime - _model.ViewStartTime);
        float radius = span * 8f / Math.Max(1f, width);
        int best = -1;
        float bestD = radius;
        var events = clip.Events;
        for (int i = 0; i < events.Count; i++)
        {
            float d = events[i].Time - time;
            if (d < 0f) d = -d;
            if (d <= bestD)
            {
                bestD = d;
                best = i;
            }
        }
        return best;
    }
}
