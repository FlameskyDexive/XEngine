using System;

namespace XEngine.Animation;

/// <summary>The authored route, retained before the compiler rewrites Entry/Exit destinations.</summary>
[Flags]
public enum AnimatorGraphTransitionKind : byte
{
    None = 0, Controller = 1, Code = 2, AnyState = 4, Entry = 8, Exit = 16,
}

/// <summary>Why a state cannot supply a normalized playback clock.</summary>
public enum AnimatorGraphClockStatus : byte
{
    Valid, MissingMotion, UnsupportedDuration, SharedPlayable, Stopped, InvalidTime, Superseded,
}

/// <summary>Load-time, unambiguous authoring identity of one flattened state. Paths exclude
/// the layer root. These strings are retained once by the constant, never built per frame.</summary>
public sealed class AnimatorGraphStateSource
{
    public int LayerIndex { get; }
    public string StateName { get; }
    public int StateOrdinal { get; }
    public ReadOnlyMemory<string> MachinePath { get; }
    /// <summary>Original authoring object; detects replacement by an identically named state.
    /// This optional diagnostic sidecar never participates in FSM evaluation.</summary>
    public AnimatorController.State AuthoredState { get; }

    internal AnimatorGraphStateSource(int layer, AnimatorController.State state, int ordinal, string[] path)
    { LayerIndex = layer; StateName = state.Name; StateOrdinal = ordinal; MachinePath = path; AuthoredState = state; }
}

/// <summary>One actual playable's sampled clock. Valid identity does not imply a valid clock.</summary>
public readonly record struct AnimatorGraphStateSnapshot(
    bool Valid, int StateIndex, int NameHash, bool Loop, float NormalizedTime,
    AnimatorGraphClockStatus ClockStatus)
{
    public bool HasClock => Valid && ClockStatus == AnimatorGraphClockStatus.Valid;
}

/// <summary>Allocation-free diagnostic sample. Current is the physical outgoing state while
/// fading, Next the incoming state; TransitionOwnerStateIndex identifies the authored edge's
/// source separately during interruptions. Generation changes on entry/reset, not UI repaint.
/// Does not change the historical GetStateInfo/behaviour callback contract.</summary>
public readonly record struct AnimatorGraphPlaybackSnapshot(
    int LayerIndex, ulong Generation, AnimatorGraphStateSnapshot Current,
    AnimatorGraphStateSnapshot Next, bool HasTransition, int TransitionIndex,
    int TransitionOwnerStateIndex, AnimatorGraphTransitionKind TransitionKind,
    bool HasTransitionClock, float TransitionNormalizedTime);
