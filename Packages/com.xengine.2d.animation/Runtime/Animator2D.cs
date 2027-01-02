// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using XEngine.Animation;
using XEngine.Echo;

namespace XEngine.Runtime;

/// <summary>Plays root sprites and descendant Bone2D transform tracks. Movement selection is optional.</summary>
[AddComponentMenu("2D/Animator 2D")]
[RequireComponent(typeof(SpriteRenderer))]
[ExecutionOrder(100)]
[Preserve]
public sealed partial class Animator2D : MonoBehaviour, IAnimationClipSource
{
    public AssetRef<AnimationClip>[] Clips = [];
    [HideInInspector] public string DefaultAnimation = "";
    public bool PlayAutomatically = true;
    public float SpeedScale = 1f;
    /// <summary>Optional owner-local time scale and hit stop shared with effects.</summary>
    public ActionClock2D? Clock;

    /// <summary>Let a fixed action timeline own the pose until ReleaseTimeline.</summary>
    public bool TimelineControlled { get; private set; }

    /// <summary>Start a timeline action, including its zero-time events.</summary>
    public bool BeginTimeline(AnimationClip clip)
    {
        if (!Play(clip)) return false;
        TimelineControlled = true;
        if (_events.TryGetValue(clip, out var events)) Dispatch(events, -1, 0, _generation);
        return true;
    }

    /// <summary>Advance in authored seconds. The ability already applied rate and hit stop.</summary>
    public void AdvanceTimeline(float seconds)
    {
        if (TimelineControlled) AdvanceClock(seconds);
    }

    /// <summary>Return to movement selection, or the first pose for a standalone action.</summary>
    public void ReleaseTimeline()
    {
        if (!TimelineControlled) return;
        TimelineControlled = false;
        _manual = false;
        _started = false;
        _stopped = false;
        ++_generation;
        SeekSeconds(0);
    }

    private SpritePlayback2D _player;
    private bool _started, _stopped, _manual;
    private float _rate = 1;
    private readonly Dictionary<AnimationClip, AnimationClipEvent[]> _events = new();
    private int _generation;

    public AnimationClip? CurrentClip => _player.Clip;
    public string Animation => CurrentClip is { IsDisposed: false } clip ? clip.Name : "";
    public int Frame { get => _player.Frame; set => SetFrameAndProgress(value, 0); }
    public float Position => _player.Position;
    public float FrameProgress => _player.FrameProgress;
    public int FrameCount => _player.FrameCount;
    public float PlaybackSpeed => SpeedScale * _rate * ActionClock2D.Rate(Clock);
    public bool IsPlaying => _started && !_stopped && !_player.Finished;

    ReadOnlySpan<AssetRef<AnimationClip>> IAnimationClipSource.GetAnimationClips() => Clips;

    void IAnimationClipSource.AddAnimationClip(AnimationClip clip)
    {
        Clips ??= [];
        for (int i = 0; i < Clips.Length; ++i)
            if (ReferenceEquals(Clips[i].Res, clip) ||
                (clip.AssetID != Guid.Empty && Clips[i].AssetID == clip.AssetID)) return;
        Array.Resize(ref Clips, Clips.Length + 1);
        Clips[^1] = clip;
        if (Clips.Length == 1) DefaultAnimation = clip.Name;
        Rebind();
    }

    public override void OnEnable()
    {
        if (!Application.IsPlaying) return;
        Rebind();
        if (PlayAutomatically) StartDefault();
    }

    private void StartDefault()
    {
        if (Clips is not { Length: > 0 }) return;
        if (!string.IsNullOrEmpty(DefaultAnimation))
        {
            if (_byName.TryGetValue(DefaultAnimation, out var selected) && StartClip(selected, false)) return;
            if (_retryIn > 0) return;
        }
        for (int i = 0; i < Clips.Length; ++i)
            if (Clips[i].ResWeak is { IsDisposed: false } clip && StartClip(clip, false)) return;
    }

    public bool Play(string name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        RefreshComponents();
        if (!ReferenceEquals(_boundClips, Clips) || _retryIn > 0 ||
            (_byName.TryGetValue(name, out var cached) && cached.IsDisposed)) BindClips();
        return _byName.TryGetValue(name, out var clip) && StartClip(clip, true);
    }

    public bool Play(AnimationClip clip)
    {
        RefreshComponents();
        return StartClip(clip, true);
    }

    /// <summary>Resume a paused animation or start the default animation.</summary>
    public void Play()
    {
        RefreshComponents();
        if (CurrentClip is { IsDisposed: false } clip)
        {
            if (_player.Finished) StartClip(clip, _manual);
            else _stopped = false;
            return;
        }
        if (!ReferenceEquals(_boundClips, Clips)) BindClips();
        _stopped = false;
        StartDefault();
    }

    public void Pause() => _stopped = true;

    public void Stop()
    {
        _stopped = true;
        SetFrameAndProgress(0, 0);
    }

    public void SetFrameAndProgress(int frame, float progress)
    {
        _player.SeekFrame(frame, progress);
        ApplyFrame();
    }

    public void SeekSeconds(float seconds)
    {
        _player.SeekSeconds(seconds);
        ApplyFrame();
    }

    private bool StartClip(AnimationClip clip, bool manual)
    {
        var next = new SpritePlayback2D();
        if (!next.Select(clip)) return false;
        var bindings = BindBones(clip);
        if (next.FrameCount == 0 && bindings.Length == 0) return false;
        _player = next;
        _bones = bindings;
        _manual = manual;
        _started = true;
        _stopped = false;
        _generation++;
        _rate = 1;
        CacheEvents(clip);
        ApplyFrame();
        return true;
    }

    private void CacheEvents(AnimationClip clip)
    {
        if (clip.Events.Count != 0 && !_events.ContainsKey(clip))
            _events.Add(clip, AnimationEventBinder.Bind(clip, Transform));
    }

    private void ApplyFrame()
    {
        SampleBones();
        if (_sprite is { IsDisposed: false } && _player.FrameCount > 0) _sprite.Sprite = _player.Sprite;
    }

    [HotPath]
    public override void Update()
    {
        if (TimelineControlled) return;
        RefreshComponents();
        if (!ReferenceEquals(_boundClips, Clips) || (_retryIn > 0 && --_retryIn == 0)) BindClips();
        if (CurrentClip is { IsDisposed: true })
        {
            _player = default;
            _started = _manual = false;
            BindClips();
        }
        if (_controller is not null || _agent is not null || IsMoving || IsGrounded || IsOnWall || IsBlocked)
            UpdateMotion();
        if (!_started && PlayAutomatically && !_stopped) StartDefault();
        Advance(Time.DeltaTime);
    }

    /// <summary>Step only the playback clock, independently of motion selection.</summary>
    [HotPath]
    public void Advance(float deltaTime) => AdvanceClock(deltaTime * PlaybackSpeed);

    private void AdvanceClock(float dt)
    {
        if (!IsPlaying || CurrentClip is not { IsDisposed: false } clip) return;
        if (dt == 0 || !float.IsFinite(dt)) return;
        float before = _player.Position;
        int frame = _player.Frame;
        bool wrapped = _player.Advance(dt);
        if (frame != _player.Frame) ApplyFrame();
        else SampleBones();
        if (dt < 0 || !_events.TryGetValue(clip, out var events)) return;
        int generation = _generation;
        float after = _player.Position;
        if (wrapped) Dispatch(events, before, clip.Duration, generation);
        Dispatch(events, wrapped ? -1 : before, after, generation);
    }

    private void Dispatch(AnimationClipEvent[] events, float from, float to, int generation)
    {
        for (int i = 0; i < events.Length && generation == _generation && !_stopped; ++i)
            if (events[i].Time > from && events[i].Time <= to) events[i].Callback?.Invoke();
    }
}

internal static class SpritePlayerTypeRedirects
{
    // The player must recognize serialized names before it deserializes the first scene.
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2255", Justification = "Register legacy component names before scene loading.")]
    [ModuleInitializer]
    [OnAssemblyLoad(Order = -1000)]
    internal static void Register()
    {
        var type = typeof(Animator2D);
        string target = type.FullName + ", " + type.Assembly.GetName().Name;
        RuntimeTypeRegistry.RegisterAlias("XEngine.Runtime.AnimatorDriver2D", target);
        RuntimeTypeRegistry.RegisterAlias("XEngine.Runtime.AnimatorDriver2D, XEngine.2D.Animation.Runtime", target);
    }
}
