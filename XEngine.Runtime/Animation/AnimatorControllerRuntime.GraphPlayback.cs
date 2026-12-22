using System;
using XEngine.Playables;

namespace XEngine.Animation;

public sealed partial class AnimatorControllerRuntime
{
    private AnimationPlayable? _graphOutgoingPlayable;
    private int _graphOutgoingState = -1, _graphTransitionIndex = -1;
    private AnimatorGraphTransitionKind _graphTransitionKind;
    private ulong _graphGeneration;
    private ulong _graphIncomingFadeRevision, _graphOutgoingFadeRevision;

    private void PublishGraphEntry()
    {
        _graphIncomingFadeRevision = _currentPlayable?.FadeRevision ?? 0;
        _graphOutgoingFadeRevision = _graphOutgoingPlayable?.FadeRevision ?? 0;
    }

    private void CaptureGraphEntry(int transitionIndex, AnimatorGraphTransitionKind kind)
    {
        _graphOutgoingState = _currentState;
        _graphOutgoingPlayable = _currentPlayable;
        _graphTransitionIndex = transitionIndex;
        _graphTransitionKind = _currentState >= 0 ? kind : AnimatorGraphTransitionKind.None;
        _graphGeneration++;
    }

    private void ClearGraphPlayback()
    {
        _graphOutgoingPlayable = null;
        _graphOutgoingState = _graphTransitionIndex = -1;
        _graphTransitionKind = AnimatorGraphTransitionKind.None;
        _graphGeneration++;
    }

    /// <summary>Reads clocks from the graph itself, including its actual fade elapsed/duration.
    /// No reflection, wall-clock extrapolation, easing inversion or short-name path search.</summary>
    public AnimatorGraphPlaybackSnapshot GetGraphPlaybackSnapshot()
    {
        // A raw clip Play/Stop can supersede a controller motion without entering another
        // controller state. Do not paint the old controller state as if it still owned playback.
        bool superseded = _currentPlayable != null
            && (_currentPlayable.TargetWeight <= 0f || _currentPlayable.IsDone
                || _currentPlayable.FadeRevision != _graphIncomingFadeRevision);
        if (_currentState < 0 || superseded)
            return new(_layerIndex, _graphGeneration, default, default, false, -1, -1,
                AnimatorGraphTransitionKind.None, false, 0f);

        bool transition = IsInTransition && _graphOutgoingState >= 0;
        var incoming = SampleGraphState(_currentState, _currentPlayable, shared: false);
        bool clock = _currentPlayable != null && _currentPlayable.TryGetFadeProgress(out _);
        float progress = 0f;
        if (clock) _currentPlayable!.TryGetFadeProgress(out progress);
        var current = transition
            ? SampleGraphState(_graphOutgoingState, _graphOutgoingPlayable,
                ReferenceEquals(_graphOutgoingPlayable, _currentPlayable),
                _graphOutgoingPlayable != null && _graphOutgoingPlayable.FadeRevision != _graphOutgoingFadeRevision)
            : incoming;
        int owner = -1;
        if (transition && (_graphTransitionKind & AnimatorGraphTransitionKind.AnyState) == 0
            && _graphTransitionIndex >= 0)
        {
            int end = _statesStart + _statesCount;
            for (int i = _statesStart; i < end; i++)
            {
                StateDef s = _c.States[i];
                if (_graphTransitionIndex >= s.TransitionsStart
                    && _graphTransitionIndex < s.TransitionsStart + s.TransitionsCount)
                { owner = i; break; }
            }
        }
        return new(_layerIndex, _graphGeneration, current, transition ? incoming : default,
            transition, transition ? _graphTransitionIndex : -1, owner,
            transition ? _graphTransitionKind : AnimatorGraphTransitionKind.None,
            transition && clock, progress);
    }

    private AnimatorGraphStateSnapshot SampleGraphState(int index, AnimationPlayable? playable, bool shared, bool superseded = false)
    {
        if ((uint)index >= (uint)_c.States.Length) return default;
        StateDef state = _c.States[index];
        var status = AnimatorGraphClockStatus.Valid;
        float time = 0f;
        if (shared) status = AnimatorGraphClockStatus.SharedPlayable;
        else if (superseded) status = AnimatorGraphClockStatus.Superseded;
        else if (playable == null) status = AnimatorGraphClockStatus.MissingMotion;
        else if (playable.IsDone) status = AnimatorGraphClockStatus.Stopped;
        else if (playable is AnimationClipPlayable clip && clip.Duration >= 0d)
            time = clip.UnwrappedNormalizedTime;
        else if (playable.Duration > 0d)
            time = (float)(playable.Time / playable.Duration);
        else status = AnimatorGraphClockStatus.UnsupportedDuration;
        if (!float.IsFinite(time)) { time = 0f; status = AnimatorGraphClockStatus.InvalidTime; }
        return new(true, index, state.NameHash, state.IsLooping, time, status);
    }
}
