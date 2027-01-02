// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Vector;

namespace XEngine.Runtime;

public enum CharacterMotionMode2D { Platformer, TopDown }

/// <summary>
/// Kinematic mover using the actual non-trigger shapes of the attached Rigidbody2D.
/// Set Velocity in world units per second and call MoveAndSlide in FixedUpdate.
/// Gravity and jumps are controlled by the caller.
/// </summary>
[AddComponentMenu("Physics 2D/Character Controller 2D")]
[ComponentIcon("\uf70c")]
[RequireComponent(typeof(Rigidbody2D))]
public sealed class CharacterController2D : MonoBehaviour
{
    public CharacterMotionMode2D MotionMode;
    public LayerMask CollisionLayerMask = LayerMask.Everything;
    public float SkinWidth = .015f;
    public float SlopeLimit = 45;
    public float FloorSnapLength = .1f;
    public int MaxSlides = 4;
    public bool FollowMovingPlatforms = true;

    [NonSerialized] public Float2 Velocity;
    /// <summary>Velocity from the most recent Move, including motion from a moving platform.</summary>
    public Float2 RealVelocity { get; private set; }
    /// <summary>Last non-zero measured velocity. Retains facing across stationary physics steps.</summary>
    public Float2 LastMoveVelocity { get; private set; }
    /// <summary>Changes on each movement submission, including multiple moves within one physics step.</summary>
    public uint MoveVersion { get; private set; }
    /// <summary>True when Move was submitted since the last physics step, including an explicit zero move.
    /// Remains true across render frames without a physics step.</summary>
    public bool HasMoveThisStep => _moveStep >= 0 && GameObject.Scene?.Physics2D.StepCount == _moveStep;
    public Float2 PositionDelta { get; private set; }
    public Rigidbody2D.SlideResults LastSlide { get; private set; }
    public bool IsGrounded => LastSlide.IsGrounded;
    public bool IsOnFloor => IsGrounded;
    public bool IsOnWall => LastSlide.IsOnWall;
    public bool IsOnCeiling => LastSlide.IsOnCeiling;
    public Float2 GroundNormal => LastSlide.SurfaceHit.Normal;
    public Collider2D? GroundCollider => LastSlide.SurfaceHit.Collider;
    public int SlideCount => LastSlide.HitCount;

    private Rigidbody2D? _body;
    private long _moveStep = -1;
    private Float3 _platformAnchor, _previousAnchor;
    private float _dropTime;

    public override void OnEnable()
    {
        _body = GetComponent<Rigidbody2D>();
        if (_body == null) return;
        _body.BodyType = RigidbodyType2D.Kinematic;
        _body.FixedRotation = true;
        // A trigger for pickups or a child with its own body cannot serve as the movement shape.
        foreach (var shape in GameObject.GetComponentsInChildren<Collider2D>(includeInactive: true))
        {
            if (!shape.IsTrigger && ReferenceEquals(shape.GameObject.GetComponentInParent<Rigidbody2D>(includeInactive: true), _body))
                return;
        }
        GameObject.AddComponent<CapsuleCollider2D>();
    }

    public override void OnDisable()
    {
        _body = null;
        LastSlide = default;
        Velocity = RealVelocity = LastMoveVelocity = PositionDelta = default;
        _moveStep = -1;
        _dropTime = 0;
    }

    /// <summary>Temporarily pass through one-way platforms. Continue applying downward velocity.</summary>
    public void DropThrough(float seconds = .2f)
    {
        _dropTime = MathF.Max(0, seconds);
        LastSlide = default;
    }

    public bool MoveAndSlide() => MoveAndSlide(Time.FixedDeltaTime);
    public bool MoveAndSlide(Span<RaycastHit2D> results) => MoveAndSlide(Time.FixedDeltaTime, results);

    /// <summary>Slide using Velocity. Returns true on contact. LastSlide.ResultsWritten counts valid entries.</summary>
    [HotPath]
    public bool MoveAndSlide(float deltaTime, Span<RaycastHit2D> results = default)
        => PerformMove(Velocity, deltaTime, results, false, MotionMode == CharacterMotionMode2D.TopDown);

    /// <summary>Slide by an explicit world displacement, preserving Z.</summary>
    public bool Move(Float2 motion, Span<RaycastHit2D> results = default)
        => Move(motion, Time.FixedDeltaTime, results);

    public bool Move(Float2 motion, float deltaTime, Span<RaycastHit2D> results = default)
        => PerformMove(deltaTime > 0 ? motion / deltaTime : default, deltaTime, results, false,
            MotionMode == CharacterMotionMode2D.TopDown);

    /// <summary>XY movement for grid agents. No floor snapping, even when MotionMode is Platformer.</summary>
    public bool MoveTopDown(Float2 motion, float deltaTime, Span<RaycastHit2D> results = default)
        => PerformMove(deltaTime > 0 ? motion / deltaTime : default, deltaTime, results, false, true);

    /// <summary>Stop at the first obstacle without sliding.</summary>
    public bool MoveAndCollide(Float2 motion, out RaycastHit2D hit)
    {
        hit = default;
        return PerformMove(motion / Time.FixedDeltaTime, Time.FixedDeltaTime, new Span<RaycastHit2D>(ref hit),
            true, MotionMode == CharacterMotionMode2D.TopDown);
    }

    [HotPath]
    private bool PerformMove(Float2 velocity, float dt, Span<RaycastHit2D> results, bool stop, bool topDown)
    {
        MoveVersion++;
        if (_body is not { IsDisposed: false, HasBody: true, Simulated: true } body || !(dt > 0))
        {
            _moveStep = -1;
            LastSlide = default;
            RealVelocity = PositionDelta = default;
            return false;
        }
        var start = Transform.Position;
        var settings = new Rigidbody2D.SlideMovement
        {
            MaxIterations = MaxSlides, SkinWidth = SkinWidth, SlopeLimit = SlopeLimit,
            TopDown = topDown, LayerMask = CollisionLayerMask, UseLayerMask = true,
            StopOnHit = stop, IgnoreOneWayPlatforms = _dropTime > 0,
            FloorSnapLength = IsGrounded ? FloorSnapLength : 0
        };
        _dropTime = MathF.Max(0, _dropTime - dt);
        if (!topDown && FollowMovingPlatforms && GroundCollider is { IsDisposed: false, EnabledInHierarchy: true } ground)
        {
            var carry = ground.Transform.TransformPoint(_platformAnchor) - _previousAnchor;
            if (carry.X != 0 || carry.Y != 0)
                body.Slide(new Float2(carry.X, carry.Y) / dt, dt, settings with { TopDown = true });
        }
        LastSlide = body.Slide(velocity, dt, settings, results);
        PositionDelta = LastSlide.Position - new Float2(start.X, start.Y);
        RealVelocity = PositionDelta / dt;
        _moveStep = GameObject.Scene?.Physics2D.StepCount ?? -1;
        if (RealVelocity.X != 0 || RealVelocity.Y != 0) LastMoveVelocity = RealVelocity;
        Velocity = LastSlide.RemainingVelocity;
        if (FollowMovingPlatforms && GroundCollider is { } platform)
        {
            _previousAnchor = Transform.Position;
            _platformAnchor = platform.Transform.InverseTransformPoint(_previousAnchor);
        }
        return LastSlide.HitCount > 0;
    }
}
