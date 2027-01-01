// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Threading;

using XEngine.Async;
using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.XTween;

/// <summary>
/// Base class for all XTween animations (<see cref="XTweener{TValue}"/> and <see cref="XSequence"/>).
/// Provides fluent configuration, playback controls, lifecycle callbacks, <c>GameObject</c>/<c>EngineObject</c>
/// disposal linking, and <see cref="XTask"/> awaiters.
/// </summary>
public abstract class XTweenBase
{
    internal bool _isActive;
    internal bool _isPlaying = true;
    internal bool _isBackwards;
    internal bool _isComplete;
    internal bool _isStarted;
    internal bool _isInSequence;
    internal bool _pendingKill;
    internal bool _isAutoKill = true;
    internal bool _isRecyclable = true;
    internal bool _isFrom;
    internal bool _fromSetImmediately = true;
    internal bool _isRelative;
    internal bool _isSpeedBased;
    internal bool _isUnscaledTime;
    internal bool _isSnapping;

    internal float _delay;
    internal float _delayRemaining;
    internal float _duration;
    internal float _position;          // position within [0, _duration] for the current cycle
    internal float _timeScale = 1f;
    internal int _loops = 1;           // -1 = infinite
    internal int _completedLoops;
    internal XLoopType _loopType = XLoopType.Restart;
    internal XUpdateType _updateType = XUpdateType.Normal;

    internal XEase _ease = XEase.OutQuad;
    internal float _easeOvershoot = 1.70158f;
    internal float _easePeriod;
    internal Func<float, float>? _customEase;

    internal object? _target;
    internal object? _id;
    internal object? _linkedObject;
    internal XLinkBehaviour _linkBehaviour = XLinkBehaviour.KillOnDestroy;
    private bool _wasDisabledByLink;

    internal Action? _onStart;
    internal Action? _onPlay;
    internal Action? _onPause;
    internal Action? _onUpdate;
    internal Action? _onStepComplete;
    internal Action? _onRewind;
    internal Action? _onComplete;
    internal Action? _onKill;

    private List<AutoResetXTaskCompletionSource>? _completionWaiters;
    private List<AutoResetXTaskCompletionSource>? _killWaiters;
    private List<AutoResetXTaskCompletionSource>? _rewindWaiters;
    private List<AutoResetXTaskCompletionSource>? _stepCompleteWaiters;

    /// <summary>True while registered and not yet killed.</summary>
    public bool IsActive => _isActive && !_pendingKill;

    /// <summary>True while actively advancing on updates.</summary>
    public bool IsPlaying => IsActive && _isPlaying;

    /// <summary>True once the final cycle has completed naturally or via <see cref="Complete"/>.</summary>
    public bool IsComplete => _isComplete;

    /// <summary>True when running in reverse direction.</summary>
    public bool IsBackwards => _isBackwards;

    /// <summary>Normalized progress within the current loop cycle [0, 1].</summary>
    public float CycleProgress => _duration > 0f ? Math.Clamp(_position / _duration, 0f, 1f) : (_isComplete ? 1f : 0f);

    /// <summary>Elapsed playback time within the current cycle.</summary>
    public float Position => _position;

    /// <summary>Single-cycle duration in seconds.</summary>
    public float Duration => _duration;

    /// <summary>Remaining startup delay in seconds.</summary>
    public float Delay => _delay;

    /// <summary>Configured loop count (-1 means infinite).</summary>
    public int Loops => _loops;

    /// <summary>Number of completed loop cycles so far.</summary>
    public int CompletedLoops => _completedLoops;

    /// <summary>Associated target object (for target-scoped control queries).</summary>
    public object? Target => _target;

    /// <summary>Optional identifier (for id-scoped control queries).</summary>
    public object? Id => _id;

    /// <summary>Update phase in which this tween advances.</summary>
    public XUpdateType UpdateType => _updateType;

    /// <summary>True when ignoring <see cref="Time.TimeScale"/>.</summary>
    public bool IgnoreTimeScale => _isUnscaledTime;

    /// <summary>Per-tween playback speed multiplier.</summary>
    public float TimeScale
    {
        get => _timeScale;
        set => _timeScale = float.IsNaN(value) || value < 0f ? 0f : value;
    }

    /// <summary>True if this tween is currently a child inside an <see cref="XSequence"/>.</summary>
    public bool IsInSequence => _isInSequence;

    /// <summary>Total duration across all finite loops (excluding delay). Returns <see cref="float.PositiveInfinity"/> for infinite loops.</summary>
    public float FullDuration => _loops < 0 ? float.PositiveInfinity : _duration * Math.Max(1, _loops);

    protected void ResetBase()
    {
        _isActive = false;
        _isPlaying = true;
        _isBackwards = false;
        _isComplete = false;
        _isStarted = false;
        _isInSequence = false;
        _pendingKill = false;
        _isAutoKill = true;
        _isRecyclable = true;
        _isFrom = false;
        _fromSetImmediately = true;
        _isRelative = false;
        _isSpeedBased = false;
        _isUnscaledTime = false;
        _isSnapping = false;

        _delay = 0f;
        _delayRemaining = 0f;
        _duration = 0f;
        _position = 0f;
        _timeScale = 1f;
        _loops = 1;
        _completedLoops = 0;
        _loopType = XLoopType.Restart;
        _updateType = XUpdateType.Normal;

        _ease = XTween.DefaultEase;
        _easeOvershoot = 1.70158f;
        _easePeriod = 0f;
        _customEase = null;

        _target = null;
        _id = null;
        _linkedObject = null;
        _linkBehaviour = XLinkBehaviour.KillOnDestroy;
        _wasDisabledByLink = false;

        _onStart = null;
        _onPlay = null;
        _onPause = null;
        _onUpdate = null;
        _onStepComplete = null;
        _onRewind = null;
        _onComplete = null;
        _onKill = null;

        _completionWaiters?.Clear();
        _killWaiters?.Clear();
        _rewindWaiters?.Clear();
        _stepCompleteWaiters?.Clear();
    }

    // ───────────────────────── Playback Controls ─────────────────────────

    public XTweenBase Play()
    {
        if (!IsActive) return this;
        _isBackwards = false;
        if (_isComplete) return this;
        if (!_isPlaying)
        {
            _isPlaying = true;
            SafeInvoke(_onPlay);
        }
        return this;
    }

    public XTweenBase PlayBackwards()
    {
        if (!IsActive) return this;
        _isBackwards = true;
        _isComplete = false;
        if (!_isPlaying)
        {
            _isPlaying = true;
            SafeInvoke(_onPlay);
        }
        return this;
    }

    public XTweenBase PlayForward() => Play();

    public XTweenBase Pause()
    {
        if (!IsActive) return this;
        if (_isPlaying)
        {
            _isPlaying = false;
            SafeInvoke(_onPause);
        }
        return this;
    }

    public XTweenBase TogglePause() => _isPlaying ? Pause() : Play();

    public XTweenBase Flip()
    {
        if (!IsActive) return this;
        _isBackwards = !_isBackwards;
        if (_isComplete) _isComplete = false;
        return this;
    }

    public XTweenBase Restart(bool includeDelay = true, float changeDelayTo = -1f)
    {
        if (!IsActive) return this;
        if (changeDelayTo >= 0f)
            _delay = changeDelayTo;
        _delayRemaining = includeDelay ? _delay : 0f;
        _position = 0f;
        _completedLoops = 0;
        _isBackwards = false;
        _isComplete = false;
        _isPlaying = true;
        OnRewindInternal(resetStart: false);
        ApplyEvaluatedProgress(0f, loopIndex: 0);
        SafeInvoke(_onPlay);
        return this;
    }

    public XTweenBase Rewind(bool includeDelay = true)
    {
        if (!IsActive) return this;
        if (CheckAndHandleLink()) return this;
        _isPlaying = false;
        _isBackwards = false;
        _isComplete = false;
        _delayRemaining = includeDelay ? _delay : 0f;
        _position = 0f;
        _completedLoops = 0;
        OnRewindInternal(resetStart: false);
        if (_isStarted)
            ApplyEvaluatedProgress(0f, loopIndex: 0);
        SafeInvoke(_onRewind);
        SignalWaiters(_rewindWaiters);
        return this;
    }

    public XTweenBase SmoothRewind()
    {
        if (!IsActive) return this;
        _isBackwards = true;
        _isComplete = false;
        if (!_isPlaying)
        {
            _isPlaying = true;
            SafeInvoke(_onPlay);
        }
        return this;
    }

    public XTweenBase Goto(float to, bool andPlay = false)
    {
        if (!IsActive) return this;
        if (CheckAndHandleLink()) return this;
        EnsureInitializedForPlayback();

        _delayRemaining = 0f;
        float clamped = MathF.Max(0f, to);
        if (_duration <= 0f)
        {
            _position = 0f;
            _completedLoops = 0;
            ApplyEvaluatedProgress(1f, 0);
        }
        else if (_loops > 0 && clamped >= _duration * _loops)
        {
            _completedLoops = _loops - 1;
            _position = _duration;
            ApplyFinalLoopValue();
        }
        else
        {
            int loopIdx = (int)(clamped / _duration);
            if (_loops > 0 && loopIdx >= _loops) loopIdx = _loops - 1;
            _completedLoops = loopIdx;
            _position = clamped - loopIdx * _duration;
            float norm = Math.Clamp(_position / _duration, 0f, 1f);
            ApplyEvaluatedProgress(norm, _completedLoops);
        }

        _isComplete = false;
        _isPlaying = andPlay;
        if (andPlay) SafeInvoke(_onPlay);
        SafeInvoke(_onUpdate);
        return this;
    }

    public void Complete(bool withCallbacks = true)
    {
        if (!IsActive) return;
        if (CheckAndHandleLink()) return;
        EnsureInitializedForPlayback();

        _delayRemaining = 0f;
        if (_loops > 0)
        {
            _completedLoops = _loops;
            _position = _duration;
        }
        else
        {
            _position = _duration;
        }

        _isComplete = true;
        _isPlaying = false;
        ApplyFinalLoopValue();

        if (withCallbacks)
        {
            SafeInvoke(_onUpdate);
            SafeInvoke(_onStepComplete);
            SignalWaiters(_stepCompleteWaiters);
            SafeInvoke(_onComplete);
        }
        SignalWaiters(_completionWaiters);

        if (_isAutoKill && !_isInSequence)
            Kill(complete: false);
    }

    public void Kill(bool complete = false)
    {
        if (!_isActive || _pendingKill) return;
        if (complete)
        {
            Complete(withCallbacks: true);
            if (_pendingKill || !_isActive) return;
        }

        _pendingKill = true;
        _isPlaying = false;
        OnKillInternal();
        SafeInvoke(_onKill);
        SignalWaiters(_killWaiters);
        XTweenManager.NotifyKillRequested(this);
    }

    // ───────────────────────── XTask Awaiters ─────────────────────────

    public XTask AwaitForCompletion(CancellationToken cancellationToken = default)
    {
        if (!IsActive || _isComplete || cancellationToken.IsCancellationRequested)
            return XTask.CompletedTask;
        return RegisterWaiter(ref _completionWaiters, cancellationToken);
    }

    public XTask AwaitForKill(CancellationToken cancellationToken = default)
    {
        if (!IsActive || cancellationToken.IsCancellationRequested)
            return XTask.CompletedTask;
        return RegisterWaiter(ref _killWaiters, cancellationToken);
    }

    public XTask AwaitForRewind(CancellationToken cancellationToken = default)
    {
        if (!IsActive || (_position <= 0f && _completedLoops == 0 && _isStarted) || cancellationToken.IsCancellationRequested)
            return XTask.CompletedTask;
        return RegisterWaiter(ref _rewindWaiters, cancellationToken);
    }

    public XTask AwaitForStepComplete(CancellationToken cancellationToken = default)
    {
        if (!IsActive || _isComplete || cancellationToken.IsCancellationRequested)
            return XTask.CompletedTask;
        return RegisterWaiter(ref _stepCompleteWaiters, cancellationToken);
    }

    private static XTask RegisterWaiter(ref List<AutoResetXTaskCompletionSource>? waiters, CancellationToken ct)
    {
        var tcs = AutoResetXTaskCompletionSource.Create();
        waiters ??= new List<AutoResetXTaskCompletionSource>(2);
        waiters.Add(tcs);
        if (ct.CanBeCanceled)
        {
            ct.Register(static state =>
            {
                var source = (AutoResetXTaskCompletionSource)state!;
                source.TrySetCanceled();
            }, tcs);
        }
        return tcs.Task;
    }

    private static void SignalWaiters(List<AutoResetXTaskCompletionSource>? waiters)
    {
        if (waiters == null || waiters.Count == 0) return;
        int count = waiters.Count;
        for (int i = 0; i < count; i++)
            waiters[i].TrySetResult();
        waiters.Clear();
    }

    // ───────────────────────── Core Stepping ─────────────────────────

    internal void Advance(float scaledDelta, float unscaledDelta)
    {
        if (!IsActive || _isInSequence) return;
        if (CheckAndHandleLink()) return;
        if (!_isPlaying || _isComplete) return;

        float rawDt = _isUnscaledTime ? unscaledDelta : scaledDelta;
        if (rawDt <= 0f) return;

        float dt = rawDt * _timeScale;
        if (dt <= 0f) return;

        if (!_isBackwards && _delayRemaining > 0f)
        {
            _delayRemaining -= dt;
            if (_delayRemaining > 0f)
                return;
            dt = -_delayRemaining;
            _delayRemaining = 0f;
        }

        if (!_isStarted)
            EnsureInitializedForPlayback();

        if (_duration <= 0f)
        {
            ApplyEvaluatedProgress(_isBackwards ? 0f : 1f, _completedLoops);
            SafeInvoke(_onUpdate);
            if (_isBackwards)
            {
                _isPlaying = false;
                SafeInvoke(_onRewind);
                SignalWaiters(_rewindWaiters);
            }
            else
            {
                FinishCycleOrComplete();
            }
            return;
        }

        if (!_isBackwards)
        {
            _position += dt;
            while (_position >= _duration && IsActive && !_isComplete)
            {
                float overflow = _position - _duration;
                _position = _duration;
                ApplyEvaluatedProgress(1f, _completedLoops);
                SafeInvoke(_onUpdate);

                _completedLoops++;
                SafeInvoke(_onStepComplete);
                SignalWaiters(_stepCompleteWaiters);

                if (_loops > 0 && _completedLoops >= _loops)
                {
                    _isComplete = true;
                    _isPlaying = false;
                    SafeInvoke(_onComplete);
                    SignalWaiters(_completionWaiters);
                    if (_isAutoKill)
                        Kill(complete: false);
                    return;
                }

                // Next loop iteration
                _position = overflow;
                OnLoopStepInternal(_completedLoops);
                if (overflow <= 0f)
                    break;
            }

            if (IsActive && !_isComplete)
            {
                float norm = Math.Clamp(_position / _duration, 0f, 1f);
                ApplyEvaluatedProgress(norm, _completedLoops);
                SafeInvoke(_onUpdate);
            }
        }
        else
        {
            _position -= dt;
            while (_position <= 0f && IsActive)
            {
                float underflow = -_position;
                if (_completedLoops > 0)
                {
                    _completedLoops--;
                    _position = _duration - underflow;
                    ApplyEvaluatedProgress(0f, _completedLoops + 1);
                    SafeInvoke(_onUpdate);
                    SafeInvoke(_onStepComplete);
                    SignalWaiters(_stepCompleteWaiters);
                    if (underflow <= 0f)
                        break;
                }
                else
                {
                    _position = 0f;
                    ApplyEvaluatedProgress(0f, 0);
                    SafeInvoke(_onUpdate);
                    _isPlaying = false;
                    SafeInvoke(_onRewind);
                    SignalWaiters(_rewindWaiters);
                    return;
                }
            }

            if (IsActive && _isPlaying)
            {
                float norm = Math.Clamp(_position / _duration, 0f, 1f);
                ApplyEvaluatedProgress(norm, _completedLoops);
                SafeInvoke(_onUpdate);
            }
        }
    }

    internal void DriveFromSequence(float sequenceElapsed, bool isReversing)
    {
        if (!IsActive) return;
        if (CheckAndHandleLink()) return;

        float local = sequenceElapsed - _delay;
        if (local < 0f)
        {
            if (_isStarted && isReversing && _position > 0f)
            {
                _position = 0f;
                ApplyEvaluatedProgress(0f, 0);
                SafeInvoke(_onUpdate);
            }
            return;
        }

        if (!_isStarted)
            EnsureInitializedForPlayback();

        if (_duration <= 0f)
        {
            if (!_isComplete || isReversing)
            {
                _position = 0f;
                ApplyEvaluatedProgress(isReversing ? 0f : 1f, 0);
                SafeInvoke(_onUpdate);
                if (!isReversing && !_isComplete)
                {
                    _isComplete = true;
                    SafeInvoke(_onStepComplete);
                    SignalWaiters(_stepCompleteWaiters);
                    SafeInvoke(_onComplete);
                    SignalWaiters(_completionWaiters);
                }
                else if (isReversing)
                {
                    _isComplete = false;
                }
            }
            return;
        }

        float total = _loops < 0 ? float.PositiveInfinity : _duration * Math.Max(1, _loops);
        if (local >= total)
        {
            if (!_isComplete)
            {
                _completedLoops = Math.Max(1, _loops);
                _position = _duration;
                ApplyFinalLoopValue();
                _isComplete = true;
                SafeInvoke(_onUpdate);
                SafeInvoke(_onStepComplete);
                SignalWaiters(_stepCompleteWaiters);
                SafeInvoke(_onComplete);
                SignalWaiters(_completionWaiters);
            }
            return;
        }

        _isComplete = false;
        int loopIdx = (int)(local / _duration);
        float cyclePos = local - loopIdx * _duration;
        bool crossedStep = loopIdx != _completedLoops && _isStarted;
        _completedLoops = loopIdx;
        _position = cyclePos;

        float norm = Math.Clamp(cyclePos / _duration, 0f, 1f);
        ApplyEvaluatedProgress(norm, loopIdx);
        SafeInvoke(_onUpdate);
        if (crossedStep)
        {
            SafeInvoke(_onStepComplete);
            SignalWaiters(_stepCompleteWaiters);
        }
    }

    private void FinishCycleOrComplete()
    {
        _completedLoops++;
        SafeInvoke(_onStepComplete);
        SignalWaiters(_stepCompleteWaiters);

        if (_loops < 0 || _completedLoops < _loops)
        {
            OnLoopStepInternal(_completedLoops);
            return;
        }

        _isComplete = true;
        _isPlaying = false;
        SafeInvoke(_onComplete);
        SignalWaiters(_completionWaiters);
        if (_isAutoKill)
            Kill(complete: false);
    }

    protected bool CheckAndHandleLink()
    {
        if (_linkedObject == null) return false;

        if (_linkedObject is EngineObject eo && eo.IsDisposed)
        {
            Kill(complete: false);
            return true;
        }

        if (_linkBehaviour == XLinkBehaviour.KillOnDestroy || _linkedObject is not GameObject go)
            return false;

        bool enabled = go.EnabledInHierarchy;
        if (!enabled && !_wasDisabledByLink)
        {
            _wasDisabledByLink = true;
            switch (_linkBehaviour)
            {
                case XLinkBehaviour.PauseOnDisable:
                case XLinkBehaviour.PauseOnDisablePlayOnEnable:
                case XLinkBehaviour.PauseOnDisableRestartOnEnable:
                    Pause();
                    break;
                case XLinkBehaviour.CompleteOnDisable:
                    Complete(withCallbacks: true);
                    return true;
                case XLinkBehaviour.RewindOnDisable:
                    Rewind(includeDelay: true);
                    break;
                case XLinkBehaviour.KillOnDisable:
                    Kill(complete: false);
                    return true;
            }
        }
        else if (enabled && _wasDisabledByLink)
        {
            _wasDisabledByLink = false;
            switch (_linkBehaviour)
            {
                case XLinkBehaviour.PauseOnDisablePlayOnEnable:
                    Play();
                    break;
                case XLinkBehaviour.PauseOnDisableRestartOnEnable:
                    Restart(includeDelay: true);
                    break;
            }
        }

        return false;
    }

    protected void EnsureInitializedForPlayback()
    {
        if (_isStarted) return;
        _isStarted = true;
        OnStartInternal();
        SafeInvoke(_onStart);
    }

    protected float EvaluateLoopProgress(float normalizedCycleTime, int loopIndex, out int incrementalCycles)
    {
        incrementalCycles = 0;
        float t = Math.Clamp(normalizedCycleTime, 0f, 1f);
        switch (_loopType)
        {
            case XLoopType.Yoyo:
                if ((loopIndex & 1) == 1)
                    t = 1f - t;
                break;
            case XLoopType.Incremental:
                incrementalCycles = loopIndex;
                break;
        }
        return XEaseEvaluator.Evaluate(_ease, t, _easeOvershoot, _easePeriod, _customEase);
    }

    protected void ApplyFinalLoopValue()
    {
        int finalLoopIdx = _loops > 0 ? Math.Max(0, _loops - 1) : _completedLoops;
        ApplyEvaluatedProgress(1f, finalLoopIdx);
    }

    internal abstract void OnStartInternal();
    internal abstract void OnRewindInternal(bool resetStart);
    internal abstract void OnLoopStepInternal(int completedLoopCount);
    internal abstract void ApplyEvaluatedProgress(float normalizedCycleTime, int loopIndex);
    internal abstract void OnKillInternal();
    internal abstract void RecycleToPool();

    protected static void SafeInvoke(Action? callback)
    {
        if (callback == null) return;
        try
        {
            callback();
        }
        catch (Exception ex)
        {
            Debug.LogError($"[XTween] Callback threw: {ex.Message}\n{ex.StackTrace}");
        }
    }
}

/// <summary>Fluent configuration and callback extension methods preserving the concrete tween type.</summary>
public static class XTweenFluentExtensions
{
    public static T SetEase<T>(this T tween, XEase ease) where T : XTweenBase
    {
        tween._ease = ease;
        tween._customEase = null;
        return tween;
    }

    public static T SetEase<T>(this T tween, XEase ease, float overshootOrAmplitude, float period = 0f) where T : XTweenBase
    {
        tween._ease = ease;
        tween._easeOvershoot = overshootOrAmplitude;
        tween._easePeriod = period;
        tween._customEase = null;
        return tween;
    }

    public static T SetEase<T>(this T tween, Func<float, float> customEase) where T : XTweenBase
    {
        tween._ease = XEase.Custom;
        tween._customEase = customEase;
        return tween;
    }

    public static T SetEase<T>(this T tween, XEngine.Vector.AnimationCurve curve) where T : XTweenBase
    {
        ArgumentNullException.ThrowIfNull(curve);
        tween._ease = XEase.Custom;
        tween._customEase = curve.Evaluate;
        return tween;
    }

    public static T SetDelay<T>(this T tween, float delay) where T : XTweenBase
    {
        float d = MathF.Max(0f, delay);
        tween._delay = d;
        tween._delayRemaining = d;
        return tween;
    }

    public static T SetLoops<T>(this T tween, int loops, XLoopType loopType = XLoopType.Restart) where T : XTweenBase
    {
        tween._loops = loops < 0 ? -1 : Math.Max(1, loops);
        tween._loopType = loopType;
        return tween;
    }

    public static T SetRelative<T>(this T tween, bool isRelative = true) where T : XTweenBase
    {
        tween._isRelative = isRelative;
        return tween;
    }

    public static T SetFrom<T>(this T tween, bool isRelative = false, bool setImmediately = true) where T : XTweenBase
    {
        tween._isFrom = true;
        tween._isRelative = isRelative;
        tween._fromSetImmediately = setImmediately;
        return tween;
    }

    public static T SetUpdate<T>(this T tween, bool isIndependentUpdate) where T : XTweenBase
    {
        tween._isUnscaledTime = isIndependentUpdate;
        return tween;
    }

    public static T SetUpdate<T>(this T tween, XUpdateType updateType, bool isIndependentUpdate = false) where T : XTweenBase
    {
        tween._updateType = updateType;
        tween._isUnscaledTime = isIndependentUpdate;
        XTweenManager.EnsurePumpRunning(updateType);
        return tween;
    }

    public static T SetSpeedBased<T>(this T tween, bool isSpeedBased = true) where T : XTweenBase
    {
        tween._isSpeedBased = isSpeedBased;
        return tween;
    }

    public static T SetAutoKill<T>(this T tween, bool autoKillOnCompletion = true) where T : XTweenBase
    {
        tween._isAutoKill = autoKillOnCompletion;
        return tween;
    }

    public static T SetRecyclable<T>(this T tween, bool recyclable = true) where T : XTweenBase
    {
        tween._isRecyclable = recyclable;
        return tween;
    }

    public static T SetId<T>(this T tween, object id) where T : XTweenBase
    {
        tween._id = id;
        return tween;
    }

    public static T SetTarget<T>(this T tween, object target) where T : XTweenBase
    {
        tween._target = target;
        return tween;
    }

    public static T SetLink<T>(this T tween, object targetObject, XLinkBehaviour behaviour = XLinkBehaviour.KillOnDestroy) where T : XTweenBase
    {
        tween._linkedObject = targetObject;
        tween._linkBehaviour = behaviour;
        return tween;
    }

    public static T SetSnapping<T>(this T tween, bool snapping = true) where T : XTweenBase
    {
        tween._isSnapping = snapping;
        return tween;
    }

    public static T SetTimeScale<T>(this T tween, float timeScale) where T : XTweenBase
    {
        tween.TimeScale = timeScale;
        return tween;
    }

    public static T OnStart<T>(this T tween, Action action) where T : XTweenBase
    {
        tween._onStart += action;
        return tween;
    }

    public static T OnPlay<T>(this T tween, Action action) where T : XTweenBase
    {
        tween._onPlay += action;
        return tween;
    }

    public static T OnPause<T>(this T tween, Action action) where T : XTweenBase
    {
        tween._onPause += action;
        return tween;
    }

    public static T OnUpdate<T>(this T tween, Action action) where T : XTweenBase
    {
        tween._onUpdate += action;
        return tween;
    }

    public static T OnStepComplete<T>(this T tween, Action action) where T : XTweenBase
    {
        tween._onStepComplete += action;
        return tween;
    }

    public static T OnRewind<T>(this T tween, Action action) where T : XTweenBase
    {
        tween._onRewind += action;
        return tween;
    }

    public static T OnComplete<T>(this T tween, Action action) where T : XTweenBase
    {
        tween._onComplete += action;
        return tween;
    }

    public static T OnKill<T>(this T tween, Action action) where T : XTweenBase
    {
        tween._onKill += action;
        return tween;
    }
}
