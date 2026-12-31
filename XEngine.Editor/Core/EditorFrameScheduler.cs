using System;
using XEngine.Vector;

namespace XEngine.Editor.Core;

[Flags]
public enum EditorSurfaceDirtyReason
{
    None = 0,
    Input = 1 << 0,
    Layout = 1 << 1,
    Selection = 1 << 2,
    AssetData = 1 << 3,
    Window = 1 << 4,
    SceneCamera = 1 << 5,
    GameView = 1 << 6,
    Animation = 1 << 7,
    Theme = 1 << 8,
    ExplicitRepaint = 1 << 9,
    Tooltip = 1 << 10,
    UiFollowUp = 1 << 11,
}

public enum EditorSurfaceSchedulerState
{
    Unscheduled,
    Interactive,
    Animated,
    Idle,
    Unfocused,
}

/// <summary>
/// Allocation-free state machine for one editor presentation surface. Rendering integration is
/// intentionally separate so existing Scene/Game View invalidation producers remain authoritative.
/// </summary>
public sealed class EditorFrameScheduler
{
    private const EditorSurfaceDirtyReason InternalReasons =
        EditorSurfaceDirtyReason.Tooltip | EditorSurfaceDirtyReason.UiFollowUp;

    private bool _focused = true;
    private bool _interactiveRequested;
    private Int2? _routedPointer;
    private bool _repaintQueued;
    private double _animationUntil;
    private double _uiFollowUpUntil;
    private EditorSurfaceDirtyReason _queuedReasons;

    public EditorSurfaceSchedulerState State { get; private set; } = EditorSurfaceSchedulerState.Idle;
    public EditorSurfaceDirtyReason LastRenderReasons { get; private set; }

    public static bool HasExternalInvalidation(EditorSurfaceDirtyReason reasons)
        => (reasons & ~InternalReasons) != EditorSurfaceDirtyReason.None;

    public void SetFocused(bool focused)
    {
        if (_focused == focused) return;
        _focused = focused;
        if (focused)
            Invalidate(EditorSurfaceDirtyReason.Window);
    }

    public void Invalidate(EditorSurfaceDirtyReason reason)
    {
        _queuedReasons |= reason;
        _repaintQueued = true;
    }

    public void RequestInteractiveFrame() => _interactiveRequested = true;

    public void ReleaseInteractiveFrame() => _interactiveRequested = false;

    /// <summary>
    /// Per-pass truth form of the Request/Release pair: callers must state whether the condition
    /// still holds this pass. A sticky <c>RequestInteractiveFrame</c> on a detached window renders
    /// that surface every pass even after the pointer leaves it, until visibility bypasses the gate.
    /// </summary>
    public void SetInteractiveActive(bool active)
        => _interactiveRequested = active;

    // An unrouted pointer has no position on this surface. Repaint once on exit to
    // clear hover, then ignore motion until the pointer returns or a drag is captured.
    internal void UpdatePointer(Int2? position, bool interacting)
    {
        bool changed = position != _routedPointer;
        _routedPointer = position;
        if (changed)
            Invalidate(EditorSurfaceDirtyReason.Input);
        SetInteractiveActive(interacting || (changed && position.HasValue));
    }

    public void RegisterAnimation(double until)
    {
        if (until > _animationUntil)
            _animationUntil = until;
    }

    public void RegisterUiFollowUpAnimation(double until)
    {
        if (until > _uiFollowUpUntil)
            _uiFollowUpUntil = until;
    }

    public bool ShouldRender(double now)
    {
        if (!_focused)
        {
            State = EditorSurfaceSchedulerState.Unfocused;
            return ConsumeQueuedRepaint();
        }

        if (_interactiveRequested)
        {
            State = EditorSurfaceSchedulerState.Interactive;
            LastRenderReasons = GetRenderReasons(now);
            _queuedReasons = EditorSurfaceDirtyReason.None;
            _repaintQueued = false;
            return true;
        }

        if (now < _animationUntil || now < _uiFollowUpUntil)
        {
            State = EditorSurfaceSchedulerState.Animated;
            LastRenderReasons = GetRenderReasons(now);
            _queuedReasons = EditorSurfaceDirtyReason.None;
            _repaintQueued = false;
            return true;
        }

        State = EditorSurfaceSchedulerState.Idle;
        return ConsumeQueuedRepaint();
    }

    private bool ConsumeQueuedRepaint()
    {
        if (!_repaintQueued) return false;
        LastRenderReasons = _queuedReasons;
        _queuedReasons = EditorSurfaceDirtyReason.None;
        _repaintQueued = false;
        return true;
    }

    private EditorSurfaceDirtyReason GetRenderReasons(double now)
    {
        var reasons = _queuedReasons;
        if (now < _animationUntil)
            reasons |= EditorSurfaceDirtyReason.Animation;
        if (now < _uiFollowUpUntil)
            reasons |= EditorSurfaceDirtyReason.UiFollowUp;
        return reasons;
    }
}
