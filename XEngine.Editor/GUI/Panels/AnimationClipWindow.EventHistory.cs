using System;
using System.Diagnostics.CodeAnalysis;
using XEngine.Animation;
using XEngine.Editor.AnimationEditor;
using XEngine.Editor.Core;
using XEngine.PaperUI;
using XEngine.Runtime;

namespace XEngine.Editor.GUI.Panels;

public partial class AnimationClipWindow
{
    private bool CanEditEvents([NotNullWhen(true)] AnimationClip? clip) =>
        clip != null && !clip.IsDisposed && !_model.ClipIsReadOnly && !AnimationWindowBinding.IsReadOnlyClip(clip);

    private sealed record EventState(AnimationClipEvent[] Events, int Selected, float? LastAddTime);

    private EventState CaptureEventState(AnimationClip clip)
    {
        var events = new AnimationClipEvent[clip.Events.Count];
        clip.Events.CopyTo(events);
        return new EventState(events, _selectedEventIndex, _lastAddEventTime);
    }

    private void RegisterEventChange(AnimationClip clip, EventState before, EventState after, string description)
    {
        if (SameEvents(before.Events, after.Events)) return;
        var clipRef = new WeakReference<AnimationClip>(clip);
        var windowRef = new WeakReference<AnimationClipWindow>(this);
        Undo.RegisterAssetAction(description,
            () => RestoreEvents(clipRef, windowRef, before),
            () => RestoreEvents(clipRef, windowRef, after));
    }

    private static bool SameEvents(AnimationClipEvent[] before, AnimationClipEvent[] after)
    {
        if (before.Length != after.Length) return false;
        for (int i = 0; i < before.Length; i++)
            if (!before[i].Equals(after[i])) return false;
        return true;
    }

    private static void RestoreEvents(WeakReference<AnimationClip> clipRef,
        WeakReference<AnimationClipWindow> windowRef, EventState state)
    {
        if (!clipRef.TryGetTarget(out var clip) || clip.IsDisposed || AnimationWindowBinding.IsReadOnlyClip(clip)) return;
        clip.Events.Clear();
        clip.Events.AddRange(state.Events);
        if (windowRef.TryGetTarget(out var window) && ReferenceEquals(window._model.Clip, clip))
        {
            window._selectedEventIndex = state.Selected;
            window._lastAddEventTime = state.LastAddTime;
            window._model.BumpContent();
            window._model.BumpVisual();
        }
    }

    private void CompleteEventDrag() => _eventDragSession?.Complete(cancel: false);

    // Snapshots happen at gesture boundaries, never once per mouse movement/frame.
    private sealed class EventDragSession : IInputEditSession
    {
        private AnimationClipWindow? _owner;
        private AnimationClip? _clip;
        private EventState? _before;

        public EventDragSession(AnimationClipWindow owner)
        {
            owner.CompleteEventDrag();
            _owner = owner;
            _clip = owner._model.Clip;
            Undo.TrackAssetEdit(this);
        }

        public void Apply(Action mutation)
        {
            var owner = _owner; var clip = _clip;
            if (owner == null || !owner._draggingEvent || !ReferenceEquals(owner._model.Clip, clip)
                || !owner.CanEditEvents(clip)) return;
            _before ??= owner.CaptureEventState(clip);
            mutation();
        }

        public void Complete(bool cancel)
        {
            var owner = _owner; var clip = _clip; var before = _before;
            if (owner == null) return;
            _owner = null; _clip = null; _before = null;
            Undo.UntrackAssetEdit(this);
            if (ReferenceEquals(owner._eventDragSession, this)) owner._eventDragSession = null;
            owner._draggingEvent = false;
            if (before == null || clip == null || clip.IsDisposed || AnimationWindowBinding.IsReadOnlyClip(clip)) return;
            if (cancel)
                RestoreEvents(new WeakReference<AnimationClip>(clip), new WeakReference<AnimationClipWindow>(owner), before);
            else
                owner.RegisterEventChange(clip, before, owner.CaptureEventState(clip), "Move Animation Event");
        }
    }
}
