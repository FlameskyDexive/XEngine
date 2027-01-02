// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using Box2D.NET;
using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>Box2D constraint. The connected end is frame A, the owner is frame B.
/// Positive motor speeds therefore move the owner relative to the connected end.</summary>
[RequireComponent(typeof(Rigidbody2D))]
[ComponentIcon("\uf0c1")]
public abstract class Joint2D : MonoBehaviour
{
    /// <summary>Null pins to the world. Both bodies must belong to the same PhysicsWorld2D.</summary>
    public Rigidbody2D? ConnectedBody;
    public Float2 Anchor;
    /// <summary>Connected body local point, or a world point if ConnectedBody is null.</summary>
    public Float2 ConnectedAnchor;
    public bool EnableCollision;
    /// <summary>Reaction force threshold in N; nonpositive disables this check.</summary>
    public float BreakForce;
    /// <summary>Reaction torque threshold in N·m; nonpositive disables this check.</summary>
    public float BreakTorque;

    public bool IsBroken { get; private set; }
    public bool IsBound => _id.index1 != 0 && B2Worlds.b2Joint_IsValid(_id);
    /// <summary>Reaction at the end of the last step, not the transient peak that triggered a break.</summary>
    public Float2 ReactionForce { get; private set; }
    public float ReactionTorque { get; private set; }
    public Float2 WorldAnchor => ToWorld(Transform, Anchor);
    public Float2 WorldConnectedAnchor => MatchAnchors && !_captured ? WorldAnchor :
        ToWorld(ConnectedBody?.Transform, MatchAnchors ? _automaticAnchor : ConnectedAnchor);

    private PhysicsWorld2D? _world;
    private Rigidbody2D? _owner, _other;
    private B2JointId _id;
    private bool _captured, _wasAutomatic, _collision;
    private Float2 _automaticAnchor, _anchorA, _anchorB;
    private float _referenceAngle, _forceThreshold, _torqueThreshold;
    private bool _exceeded;
    private Settings _settings;
    private Motor _motor;

    // Exact comparisons, not hashes: public field/inspector edits are applied at the next fixed step.
    internal readonly record struct Settings(float Axis = 0, bool Limits = false, float Lower = 0,
        float Upper = 0, float Length = 0, float Frequency = 0, float Damping = 0);
    internal readonly record struct Motor(bool Enabled, float Speed, float Maximum);
    internal virtual bool MatchAnchors => false;
    internal virtual Settings ReadSettings() => default;
    internal virtual Motor ReadMotor() => default;
    internal virtual void ApplyMotor(B2JointId id, Motor motor) { }
    internal abstract B2JointId Create(B2WorldId world, B2JointDef frames, Settings settings);

    public override void OnEnable()
    {
        _owner = GetComponent<Rigidbody2D>();
        _world = GameObject.Scene?.Physics2D;
        _world?.RegisterJoint(this);
    }

    public override void OnDisable()
    {
        Release();
        _world?.UnregisterJoint(this);
        _world = null;
        _owner = _other = null;
        _captured = false;
    }

    public override void OnDispose()
    {
        OnDisable();
        base.OnDispose();
    }

    /// <summary>Rebind at the next fixed step, capturing a new reference pose.</summary>
    public void Repair()
    {
        IsBroken = false;
        _captured = false;
        Release();
    }

    internal void Release()
    {
        if (IsBound) B2Joints.b2DestroyJoint(_id, true);
        _id = default;
        _exceeded = false;
        if (!IsBroken) { ReactionForce = default; ReactionTorque = 0; }
    }

    private static Float2 ToWorld(Transform? transform, Float2 p)
    {
        if (transform is null) return p;
        Float3 v = transform.TransformPoint(new Float3(p.X, p.Y, 0));
        return new(v.X, v.Y);
    }

    internal static Float2 ToLocal(Transform? transform, Float2 p)
    {
        if (transform is null) return p;
        Float3 v = transform.InverseTransformPoint(new Float3(p.X, p.Y, transform.Position.Z));
        return new(v.X, v.Y);
    }

    private static Float2 ScalePoint(Rigidbody2D? body, Float2 p)
    {
        if (body is null) return p;
        Float3 scale = body.Transform.LossyScale;
        return new(p.X * scale.X, p.Y * scale.Y);
    }

    private static bool Ready(Rigidbody2D body, B2WorldId world) =>
        !body.IsDisposed && body.EnabledInHierarchy && body.Simulated && body.HasBody && body.BodyId.world0 == world.index1 - 1;

    [HotPath]
    internal void Sync(PhysicsWorld2D world)
    {
        if (IsBroken) return;
        Rigidbody2D? other = ConnectedBody;
        if (_owner is null || !Ready(_owner, world.WorldId) || ReferenceEquals(_owner, other) ||
            (other is not null && !Ready(other, world.WorldId)) ||
            (_owner.BodyType != RigidbodyType2D.Dynamic && other?.BodyType != RigidbodyType2D.Dynamic))
        {
            Release();
            return;
        }

        bool bind = !_captured || !ReferenceEquals(_other, other) || _wasAutomatic != MatchAnchors;
        if (bind)
        {
            _other = other;
            _referenceAngle = _owner.Rotation - (other?.Rotation ?? 0);
            _wasAutomatic = MatchAnchors;
            if (_wasAutomatic) _automaticAnchor = ToLocal(other?.Transform, WorldAnchor);
            _captured = true;
        }
        Float2 a = ScalePoint(other, MatchAnchors ? _automaticAnchor : ConnectedAnchor);
        Float2 b = ScalePoint(_owner, Anchor);
        Settings settings = ReadSettings();
        Motor motor = ReadMotor();
        if (!float.IsFinite(a.X) || !float.IsFinite(a.Y) || !float.IsFinite(b.X) || !float.IsFinite(b.Y))
        {
            Release();
            _captured = false;
            return;
        }
        if (bind || !IsBound || _settings != settings || a != _anchorA || b != _anchorB)
        {
            Release();
            _anchorA = a;
            _anchorB = b;
            _collision = EnableCollision;
            _settings = settings;
            B2JointDef frames = B2Joints.b2DefaultJointDef();
            frames.bodyIdA = other?.BodyId ?? world.FixedAnchor;
            frames.bodyIdB = _owner.BodyId;
            frames.collideConnected = EnableCollision;
            frames.userData = B2UserData.Ref(this);
            _forceThreshold = _torqueThreshold = float.MaxValue;
            frames.localFrameA.p = new B2Vec2(a.X, a.Y);
            frames.localFrameB.p = new B2Vec2(b.X, b.Y);
            frames.localFrameA.q = B2MathFunction.b2MakeRot(settings.Axis * Maths.Deg2Rad);
            frames.localFrameB.q = B2MathFunction.b2MakeRot((settings.Axis - _referenceAngle) * Maths.Deg2Rad);
            _id = Create(world.WorldId, frames, settings);
            _motor = default;
            B2Joints.b2Joint_WakeBodies(_id);
        }
        if (_collision != EnableCollision)
        {
            B2Joints.b2Joint_SetCollideConnected(_id, EnableCollision);
            _collision = EnableCollision;
            B2Joints.b2Joint_WakeBodies(_id);
        }
        float force = BreakForce > 0 && float.IsFinite(BreakForce) ? BreakForce : float.MaxValue;
        float torque = BreakTorque > 0 && float.IsFinite(BreakTorque) ? BreakTorque : float.MaxValue;
        if (force != _forceThreshold || torque != _torqueThreshold)
        {
            _forceThreshold = force;
            _torqueThreshold = torque;
            B2Joints.b2Joint_SetForceThreshold(_id, force);
            B2Joints.b2Joint_SetTorqueThreshold(_id, torque);
            B2Joints.b2Joint_WakeBodies(_id);
        }
        if (motor != _motor)
        {
            ApplyMotor(_id, motor);
            _motor = motor;
            B2Joints.b2Joint_WakeBodies(_id);
        }
    }

    internal void MarkExceeded(B2JointId id)
    {
        if (_id.index1 == id.index1 && _id.generation == id.generation && _id.world0 == id.world0)
            _exceeded = true;
    }

    internal bool CheckBreak()
    {
        if (!IsBound) return false;
        B2Vec2 f = B2Joints.b2Joint_GetConstraintForce(_id);
        ReactionForce = new(f.X, f.Y);
        ReactionTorque = B2Joints.b2Joint_GetConstraintTorque(_id);
        if (!_exceeded) return false;
        IsBroken = true;
        Release();
        return true;
    }

    public override void DrawGizmosSelected()
    {
        if (ConnectedBody is { IsDisposed: true }) return;
        Float2 local = WorldAnchor, remote = WorldConnectedAnchor;
        Float3 a = new(local.X, local.Y, Transform.Position.Z), b = new(remote.X, remote.Y, a.Z);
        Color color = IsBroken ? Color.Red : Color.Yellow;
        Debug.DrawLine(Transform.Position, a, color);
        Debug.DrawLine(a, b, color);
        Debug.DrawWireCircle(a, Float3.UnitZ, .06f, color);
        Debug.DrawWireCircle(b, Float3.UnitZ, .09f, color);
        if (this is AxisJoint2D)
        {
            Settings settings = ReadSettings();
            float angle = (settings.Axis + (ConnectedBody?.Transform.EulerAngles.Z ?? 0)) * Maths.Deg2Rad;
            Float3 axis = new(MathF.Cos(angle), MathF.Sin(angle), 0);
            Debug.DrawLine(b + axis * (settings.Limits ? settings.Lower : -1),
                b + axis * (settings.Limits ? settings.Upper : 1), color);
        }
    }

    internal static float Finite(float value) => float.IsFinite(value) ? value : 0;
    internal static float NonNegative(float value) => MathF.Max(0, Finite(value));
}
