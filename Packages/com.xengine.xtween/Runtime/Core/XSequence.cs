// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

namespace XEngine.XTween;

/// <summary>Composable timeline that sequences and groups tweens, intervals, and callbacks.</summary>
public sealed class XSequence : XTweenBase
{
    private static readonly Stack<XSequence> s_pool = new(16);

    private struct SequenceEntry
    {
        public float StartTime;
        public float EndTime;
        public XTweenBase? Tween;
        public Action? Callback;
        public bool Fired;
    }

    private readonly List<SequenceEntry> _entries = new(8);
    private float _lastInsertStart;
    private float _lastLoopNormalized = -1f;
    private int _lastLoopIndex = -1;

    internal static XSequence Rent()
    {
        XSequence seq = s_pool.Count > 0 ? s_pool.Pop() : new XSequence();
        seq.ResetBase();
        seq._entries.Clear();
        seq._lastInsertStart = 0f;
        seq._lastLoopNormalized = -1f;
        seq._lastLoopIndex = -1;
        seq._isActive = true;
        return seq;
    }

    /// <summary>Appends a tween after the current end of the sequence.</summary>
    public XSequence Append(XTweenBase? tween)
    {
        if (tween == null || !tween.IsActive) return this;
        float start = _duration;
        AddTweenAt(start, tween);
        _lastInsertStart = start;
        return this;
    }

    /// <summary>Starts a tween at the same time as the most recently added tween or interval.</summary>
    public XSequence Join(XTweenBase? tween)
    {
        if (tween == null || !tween.IsActive) return this;
        AddTweenAt(_lastInsertStart, tween);
        return this;
    }

    /// <summary>Inserts a tween at an explicit timestamp in seconds from the start of the sequence.</summary>
    public XSequence Insert(float atPosition, XTweenBase? tween)
    {
        if (tween == null || !tween.IsActive) return this;
        float start = MathF.Max(0f, atPosition);
        AddTweenAt(start, tween);
        _lastInsertStart = start;
        return this;
    }

    /// <summary>Prepends a tween at t = 0, shifting all existing entries forward by its duration.</summary>
    public XSequence Prepend(XTweenBase? tween)
    {
        if (tween == null || !tween.IsActive) return this;
        float shift = ComputeChildSpan(tween);
        ShiftEntries(shift);
        AddTweenAt(0f, tween);
        _lastInsertStart = 0f;
        return this;
    }

    /// <summary>Appends an empty delay interval after the current end of the sequence.</summary>
    public XSequence AppendInterval(float interval)
    {
        float d = MathF.Max(0f, interval);
        _lastInsertStart = _duration;
        _duration += d;
        return this;
    }

    /// <summary>Prepends an empty delay interval at t = 0, shifting all existing entries forward.</summary>
    public XSequence PrependInterval(float interval)
    {
        float d = MathF.Max(0f, interval);
        ShiftEntries(d);
        _lastInsertStart = 0f;
        return this;
    }

    /// <summary>Appends a callback at the current end of the sequence.</summary>
    public XSequence AppendCallback(Action callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        _entries.Add(new SequenceEntry
        {
            StartTime = _duration,
            EndTime = _duration,
            Callback = callback,
        });
        return this;
    }

    /// <summary>Inserts a callback at an explicit timestamp.</summary>
    public XSequence InsertCallback(float atPosition, Action callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        float t = MathF.Max(0f, atPosition);
        _entries.Add(new SequenceEntry
        {
            StartTime = t,
            EndTime = t,
            Callback = callback,
        });
        if (t > _duration) _duration = t;
        return this;
    }

    /// <summary>Prepends a callback at t = 0.</summary>
    public XSequence PrependCallback(Action callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        _entries.Add(new SequenceEntry
        {
            StartTime = 0f,
            EndTime = 0f,
            Callback = callback,
        });
        return this;
    }

    private void AddTweenAt(float start, XTweenBase tween)
    {
        XTweenManager.DetachIntoSequence(tween);
        tween._isInSequence = true;
        tween._isAutoKill = false;
        tween._delay += start;
        tween._delayRemaining = tween._delay;

        float childEnd = tween._delay + (tween._loops < 0 ? tween._duration : tween.FullDuration);
        _entries.Add(new SequenceEntry
        {
            StartTime = start,
            EndTime = childEnd,
            Tween = tween,
        });
        if (childEnd > _duration)
            _duration = childEnd;
    }

    private void ShiftEntries(float delta)
    {
        if (delta <= 0f) return;
        for (int i = 0; i < _entries.Count; i++)
        {
            SequenceEntry e = _entries[i];
            e.StartTime += delta;
            e.EndTime += delta;
            if (e.Tween != null)
            {
                e.Tween._delay += delta;
                e.Tween._delayRemaining = e.Tween._delay;
            }
            _entries[i] = e;
        }
        _duration += delta;
    }

    private static float ComputeChildSpan(XTweenBase tween)
    {
        float body = tween._loops < 0 ? tween._duration : tween.FullDuration;
        return tween._delay + body;
    }

    internal override void OnStartInternal()
    {
    }

    internal override void OnRewindInternal(bool resetStart)
    {
        _lastLoopNormalized = -1f;
        _lastLoopIndex = -1;
        for (int i = 0; i < _entries.Count; i++)
        {
            SequenceEntry e = _entries[i];
            e.Fired = false;
            _entries[i] = e;
            e.Tween?.OnRewindInternal(resetStart);
            if (e.Tween != null)
            {
                e.Tween._isComplete = false;
                e.Tween._position = 0f;
                e.Tween._completedLoops = 0;
            }
        }
    }

    internal override void OnLoopStepInternal(int completedLoopCount)
    {
        _lastLoopNormalized = -1f;
        for (int i = 0; i < _entries.Count; i++)
        {
            SequenceEntry e = _entries[i];
            e.Fired = false;
            _entries[i] = e;
        }
    }

    internal override void ApplyEvaluatedProgress(float normalizedCycleTime, int loopIndex)
    {
        if (loopIndex != _lastLoopIndex)
        {
            for (int i = 0; i < _entries.Count; i++)
            {
                SequenceEntry e = _entries[i];
                e.Fired = false;
                _entries[i] = e;
            }
            _lastLoopIndex = loopIndex;
            _lastLoopNormalized = -1f;
        }

        float eased = EvaluateLoopProgress(normalizedCycleTime, loopIndex, out _);
        float elapsed = eased * _duration;
        bool isReversing = _lastLoopNormalized >= 0f && eased < _lastLoopNormalized;
        _lastLoopNormalized = eased;

        for (int i = 0; i < _entries.Count; i++)
        {
            SequenceEntry e = _entries[i];
            if (e.Callback != null)
            {
                if (!isReversing && !e.Fired && elapsed >= e.StartTime)
                {
                    e.Fired = true;
                    _entries[i] = e;
                    SafeInvoke(e.Callback);
                }
                else if (isReversing && e.Fired && elapsed < e.StartTime)
                {
                    e.Fired = false;
                    _entries[i] = e;
                }
                continue;
            }

            if (e.Tween != null && e.Tween.IsActive)
                e.Tween.DriveFromSequence(elapsed, isReversing);
        }
    }

    internal override void OnKillInternal()
    {
        for (int i = 0; i < _entries.Count; i++)
        {
            XTweenBase? child = _entries[i].Tween;
            if (child != null && child.IsActive)
            {
                child._isInSequence = false;
                child.Kill(complete: false);
            }
        }
    }

    internal override void RecycleToPool()
    {
        bool recyclable = _isRecyclable;
        for (int i = 0; i < _entries.Count; i++)
        {
            XTweenBase? child = _entries[i].Tween;
            if (child != null)
            {
                child._isInSequence = false;
                child.RecycleToPool();
            }
        }
        _entries.Clear();
        _lastInsertStart = 0f;
        _lastLoopNormalized = -1f;
        _lastLoopIndex = -1;
        ResetBase();
        if (recyclable && s_pool.Count < 256)
            s_pool.Push(this);
    }
}
