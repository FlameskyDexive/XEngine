// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Animation;
using XEngine.Echo;
using XEngine.Vector;

namespace XEngine.Runtime;

public enum Animator2DMode { Platformer, TopDown4, TopDown8, Auto }

public sealed partial class Animator2D
{
    /// <summary>Leave empty for this object. For a separate visual child, assign its moving parent.</summary>
    public GameObject? MotionSource;
    /// <summary>Auto uses four directions for a navigation agent or top-down character.</summary>
    public Animator2DMode Mode = Animator2DMode.Auto;
    /// <summary>Turn off to measure motion without changing playback or facing the renderer.</summary>
    [FormerlySerializedAs("AutoPlay")]
    public bool FollowMotion = true;
    /// <summary>Mirror right-facing art when a dedicated left-facing state is missing.</summary>
    public bool FlipX = true;
    /// <summary>Velocity dead zone in world units per second.</summary>
    public float MoveThreshold = .01f;
    /// <summary>Walking speed at which the movement clip plays at its authored rate. Zero disables scaling.</summary>
    public float ReferenceSpeed;

    /// <summary>Measured world-space displacement per second, including vertical motion.</summary>
    public Float2 Velocity { get; private set; }
    /// <summary>Horizontal speed for platformers, planar speed for top-down motion.</summary>
    public float Speed { get; private set; }
    /// <summary>Last facing direction, preserved when stopped.</summary>
    public Float2 Direction { get; private set; }
    public bool IsMoving { get; private set; }
    public bool IsGrounded { get; private set; }
    public bool IsOnWall { get; private set; }
    public bool IsBlocked { get; private set; }

    private GameObject? _source;
    private SpriteRenderer? _sprite;
    private CharacterController2D? _controller;
    private INavigationMotion2D? _agent;
    private readonly List<MonoBehaviour> _components = new(8);
    private int _sourceCount, _visualCount;
    private AssetRef<AnimationClip>[]? _boundClips;
    private readonly Dictionary<string, AnimationClip> _byName = new(StringComparer.OrdinalIgnoreCase);
    private int _retryIn;
    private Animator2DMode _lastMode;
    private int _direction = -1;

    public override void OnDisable()
    {
        _source = null;
        _controller = null;
        _agent = null;
        _sprite = null;
        TimelineControlled = false;
        _player = default;
        _manual = _started = _stopped = false;
        _generation++;
        ClearClips();
        _direction = -1;
        Direction = Velocity = default;
        Speed = 0;
        IsMoving = IsGrounded = IsOnWall = IsBlocked = false;
    }

    // Component additions can happen without changing the scene hierarchy. Read
    // the live list's count without enumerating or retaining the list itself.
    private static int CountComponents(GameObject obj) =>
        obj.GetComponents() is IReadOnlyCollection<MonoBehaviour> list ? list.Count : -1;

    /// <summary>Refresh after changing a clip name or editing an array element in place.
    /// Replacing the Clips array or MotionSource is detected automatically.</summary>
    public void Rebind()
    {
        var source = MotionSource is { IsDisposed: false } target ? target : GameObject;
        BindComponents(source);
        BindClips();
    }

    private void BindComponents(GameObject source)
    {
        if (!ReferenceEquals(_source, source)) _direction = -1;
        _source = source;
        _sprite = null;
        _agent = null;
        _controller = null;
        GameObject.GetComponents(_components);
        _visualCount = _components.Count;
        for (int i = 0; i < _components.Count; ++i)
        {
            if (_components[i] is SpriteRenderer sprite) _sprite ??= sprite;
        }
        if (!ReferenceEquals(source, GameObject)) source.GetComponents(_components);
        _sourceCount = _components.Count;
        for (int i = 0; i < _components.Count; ++i)
        {
            if (_components[i] is CharacterController2D character) _controller ??= character;
            if (_components[i] is INavigationMotion2D agent) _agent ??= agent;
        }
        _components.Clear();
    }

    private void RefreshComponents()
    {
        var source = MotionSource is { IsDisposed: false } target ? target : GameObject;
        if (!ReferenceEquals(_source, source) || _sourceCount != CountComponents(source)
            || (!ReferenceEquals(source, GameObject) && _visualCount != CountComponents(GameObject))
            || _sprite is { IsDisposed: true }
            || _controller is { IsDisposed: true } || _agent is MonoBehaviour { IsDisposed: true })
            BindComponents(source);
    }

    [HotPath]
    private void UpdateMotion()
    {
        var agent = _agent is MonoBehaviour { EnabledInHierarchy: true } ? _agent : null;
        var character = _controller is { EnabledInHierarchy: true } ? _controller : null;
        var mode = Mode;
        if (mode == Animator2DMode.Auto)
            mode = agent is not null || character?.MotionMode == CharacterMotionMode2D.TopDown
                ? Animator2DMode.TopDown4 : Animator2DMode.Platformer;
        if (character is null && agent is null && _direction >= 0) mode = _lastMode;
        // An idle or paused agent must not hide a newer manual Move. A physics sample
        // stays valid across render frames only until the next physics step.
        Float2 heading;
        if (agent is not null && (character is null || agent.OwnsMotion(character)))
        {
            var measured = agent.Velocity;
            var last = agent.LastMoveVelocity;
            Velocity = agent.IsStopped ? default : new Float2(measured.X, measured.Y);
            heading = new Float2(last.X, last.Y);
        }
        else
        {
            agent = null;
            Velocity = character is { HasMoveThisStep: true } ? character.RealVelocity : default;
            heading = character?.LastMoveVelocity ?? default;
        }
        bool platformer = mode == Animator2DMode.Platformer;
        IsGrounded = character is { IsGrounded: true };
        IsOnWall = character is { IsOnWall: true };
        IsBlocked = agent is { IsBlocked: true, IsStopped: false };
        Speed = platformer ? MathF.Abs(Velocity.X) : MathF.Sqrt(Velocity.X * Velocity.X + Velocity.Y * Velocity.Y);
        float threshold = MathF.Max(0, MoveThreshold);
        IsMoving = Speed > threshold;
        if (_direction < 0 || mode != _lastMode)
            _direction = platformer ? Right : Down;
        _lastMode = mode;
        // The last fixed step may be stationary even though an earlier step turned.
        if (platformer)
        {
            if (MathF.Abs(heading.X) > threshold) _direction = heading.X < 0 ? Left : Right;
        }
        else if (heading.X * heading.X + heading.Y * heading.Y > threshold * threshold)
            _direction = Facing(heading, mode == Animator2DMode.TopDown8);
        else if (IsMoving)
            _direction = Facing(Velocity, mode == Animator2DMode.TopDown8);
        Direction = Directions[_direction];

        if (!FollowMotion || _stopped || (!_started && !PlayAutomatically) ||
            (character is null && agent is null && _controller is null && _agent is null)) return;
        if (_manual && !_player.Finished) return;
        var current = CurrentClip;
        AnimationClip? clip = null;
        bool mirror = Direction.X < 0;
        if (platformer && !IsGrounded && character is not null)
        {
            if (Velocity.Y > threshold) clip = _jump;
            else if (Velocity.Y < -threshold) clip = _fall ?? _jump;
            else if (ReferenceEquals(current, _jump) || ReferenceEquals(current, _fall))
                clip = current; // Keep the airborne pose at the apex.
        }
        float rate = 1f;
        if (clip is null && IsMoving)
        {
            clip = Resolve(_run, ref mirror);
            if (clip is not null && ReferenceSpeed > 0) rate = Speed / ReferenceSpeed;
        }
        clip ??= Resolve(_idle, ref mirror);
        if (clip is null) return;
        if (clip.IsDisposed) { BindClips(); return; }
        if (FlipX && _sprite is not null) _sprite.FlipX = mirror;
        if (_manual || !ReferenceEquals(clip, current)) StartClip(clip, false);
        _rate = float.IsFinite(rate) ? rate : 1f;
    }

    // Rows follow counter-clockwise 45-degree sectors. Each table has an extra
    // slot for undirected art. Names are resolved only at bind time.
    private const int Right = 0, Up = 2, Left = 4, Down = 6, Any = 8;
    private const float Diagonal = .70710678f;
    private static readonly Float2[] Directions =
    [
        new(1, 0), new(Diagonal, Diagonal), new(0, 1), new(-Diagonal, Diagonal),
        new(-1, 0), new(-Diagonal, -Diagonal), new(0, -1), new(Diagonal, -Diagonal)
    ];
    private static readonly string[] Suffixes =
        ["Right", "UpRight", "Up", "UpLeft", "Left", "DownLeft", "Down", "DownRight"];
    private readonly AnimationClip?[] _idle = new AnimationClip?[9], _run = new AnimationClip?[9];
    private AnimationClip? _jump, _fall;

    private static int Facing(Float2 v, bool eight)
    {
        float x = MathF.Abs(v.X), y = MathF.Abs(v.Y);
        if (eight && MathF.Min(x, y) > MathF.Max(x, y) * .41421356f) // tan(22.5 degrees)
            return v.Y > 0 ? (v.X > 0 ? 1 : 3) : (v.X > 0 ? 7 : 5);
        return x >= y ? (v.X > 0 ? Right : Left) : (v.Y > 0 ? Up : Down);
    }

    private AnimationClip? Resolve(AnimationClip?[] states, ref bool mirror)
    {
        if (_lastMode == Animator2DMode.Platformer && states[Any] is not null) return states[Any];
        if (states[_direction] is not null) { mirror = false; return states[_direction]; }
        int reflected = (Left - _direction) & 7;
        if (FlipX && states[reflected] is not null) { mirror = true; return states[reflected]; }
        if ((_direction & 1) != 0)
        {
            int vertical = _direction < Left ? Up : Down;
            if (states[vertical] is not null) { mirror = false; return states[vertical]; }
            int horizontal = Directions[_direction].X < 0 ? Left : Right;
            if (states[horizontal] is not null) { mirror = false; return states[horizontal]; }
            int opposite = horizontal == Right ? Left : Right;
            if (FlipX && states[opposite] is not null) { mirror = true; return states[opposite]; }
        }
        if (states[Any] is not null) return states[Any];
        // A partial sprite sheet should still return to an idle pose when the
        // requested direction is missing instead of looping a stale run clip.
        if (states[Down] is not null) { mirror = false; return states[Down]; }
        for (int i = 0; i < Any; ++i)
            if (states[i] is not null) { mirror = false; return states[i]; }
        return null;
    }

    private void ClearClips()
    {
        _boundClips = null;
        _byName.Clear();
        _events.Clear();
        _boneCache.Clear();
        _bones = CurrentClip is { IsDisposed: false } active ? BindBones(active) : [];
        _retryIn = 0;
        Array.Clear(_idle);
        Array.Clear(_run);
        _jump = _fall = null;
    }

    private void BindClips()
    {
        ClearClips();
        if (Clips is null) return;
        _boundClips = Clips;
        for (int i = 0; i < Clips.Length; ++i)
        {
            if (Clips[i].IsExplicitNull) continue;
            if (Clips[i].Res is not { IsDisposed: false } clip)
            {
                // AssetRef.Res starts a nonblocking load. Leave available clips usable
                // and retry missing entries periodically, even after a failed import.
                _retryIn = 6;
                continue;
            }
            if (string.IsNullOrEmpty(clip.Name) || !_byName.TryAdd(clip.Name, clip)) continue;
            CacheEvents(clip);
            ReadOnlySpan<char> name = clip.Name;
            int split = name.IndexOf('_');
            int direction = Any;
            if (split >= 0)
            {
                var suffix = name[(split + 1)..];
                direction = 0;
                while (direction < Any && !suffix.Equals(Suffixes[direction], StringComparison.OrdinalIgnoreCase)) direction++;
                if (direction == Any) continue;
                name = name[..split];
            }
            if (name.Equals("Idle", StringComparison.OrdinalIgnoreCase)) _idle[direction] = clip;
            else if (name.Equals("Run", StringComparison.OrdinalIgnoreCase)) _run[direction] = clip;
            else if (name.Equals("Walk", StringComparison.OrdinalIgnoreCase)) _run[direction] ??= clip;
            else if (direction == Any && name.Equals("Jump", StringComparison.OrdinalIgnoreCase)) _jump = clip;
            else if (direction == Any && name.Equals("Fall", StringComparison.OrdinalIgnoreCase)) _fall = clip;
        }
    }
}
