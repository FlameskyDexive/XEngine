// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using Box2D.NET;

using XEngine.Echo;
using XEngine.Vector;

namespace XEngine.Runtime;

[AddComponentMenu("Physics 2D/Rigidbody 2D")]
[ComponentIcon("\uf1b2")]
public sealed partial class Rigidbody2D : MonoBehaviour
{
    [SerializeField] private RigidbodyType2D bodyType = RigidbodyType2D.Dynamic;
    [SerializeField] private float mass = 1f;
    [SerializeField] private float gravityScale = 1f;
    [SerializeField] private float linearDamping;
    [SerializeField] private float angularDamping;
    [SerializeField] private bool fixedRotation;
    [SerializeField] private RigidbodyConstraints2D constraints = RigidbodyConstraints2D.None;
    [SerializeField] private bool simulated = true;
    [SerializeField] private bool isBullet;
    [SerializeField] private RigidbodyInterpolation interpolation = RigidbodyInterpolation.None;

    private B2BodyId _bodyId;
    private uint _lastSyncedTransformVersion;
    private Float2 _lastSyncedPosition;
    private float _lastSyncedAngleDeg;
    private bool _hasPendingMoveTarget;
    private Float2 _pendingTargetPos;
    private float _pendingTargetAngleRad;
    private bool _hasPoseHistory;
    private Float2 _previousPosition;
    private Float2 _currentPosition;
    private float _previousAngleDeg;
    private float _currentAngleDeg;

    internal B2BodyId BodyId => _bodyId;
    internal bool HasBody => B2Worlds.b2Body_IsValid(_bodyId);

    /// <summary>
    /// Locks Z rotation via native Box2D <c>B2MotionLocks.angularZ</c>.
    /// Synchronized with <see cref="RigidbodyConstraints2D.FreezeRotation"/>.
    /// </summary>
    public bool FixedRotation
    {
        get => fixedRotation || (constraints & RigidbodyConstraints2D.FreezeRotation) != 0;
        set
        {
            fixedRotation = value;
            if (value)
                constraints |= RigidbodyConstraints2D.FreezeRotation;
            else
                constraints &= ~RigidbodyConstraints2D.FreezeRotation;
            ApplyMotionLocks();
        }
    }

    /// <summary>
    /// Controls which linear/angular axes are frozen via native Box2D <c>B2MotionLocks</c>.
    /// </summary>
    public RigidbodyConstraints2D Constraints
    {
        get => fixedRotation ? (constraints | RigidbodyConstraints2D.FreezeRotation) : constraints;
        set
        {
            constraints = value;
            fixedRotation = (value & RigidbodyConstraints2D.FreezeRotation) != 0;
            ApplyMotionLocks();
        }
    }

    public RigidbodyType2D BodyType
    {
        get => bodyType;
        set
        {
            bodyType = value;
            if (HasBody)
                B2Bodies.b2Body_SetType(_bodyId, ToBox2D(value));
        }
    }

    /// <summary>Convenience alias for <see cref="BodyType"/> == <see cref="RigidbodyType2D.Kinematic"/>.</summary>
    public bool IsKinematic
    {
        get => bodyType == RigidbodyType2D.Kinematic;
        set => BodyType = value ? RigidbodyType2D.Kinematic : RigidbodyType2D.Dynamic;
    }

    public float Mass
    {
        get => mass;
        set
        {
            if (value <= 0f)
                throw new ArgumentException("Mass can not be zero or negative.", nameof(value));
            mass = value;
            RebuildShapes();
        }
    }

    public float GravityScale
    {
        get => gravityScale;
        set
        {
            gravityScale = value;
            if (HasBody)
                B2Bodies.b2Body_SetGravityScale(_bodyId, value);
        }
    }

    public float LinearDamping
    {
        get => linearDamping;
        set
        {
            linearDamping = Maths.Max(0f, value);
            if (HasBody)
                B2Bodies.b2Body_SetLinearDamping(_bodyId, linearDamping);
        }
    }

    /// <summary>Alias for <see cref="LinearDamping"/>.</summary>
    public float Drag
    {
        get => LinearDamping;
        set => LinearDamping = value;
    }

    public float AngularDamping
    {
        get => angularDamping;
        set
        {
            angularDamping = Maths.Max(0f, value);
            if (HasBody)
                B2Bodies.b2Body_SetAngularDamping(_bodyId, angularDamping);
        }
    }

    /// <summary>Alias for <see cref="AngularDamping"/>.</summary>
    public float AngularDrag
    {
        get => AngularDamping;
        set => AngularDamping = value;
    }

    /// <summary>Enables or disables simulation of this body in Box2D without destroying it.</summary>
    public bool Simulated
    {
        get => simulated;
        set
        {
            if (simulated == value)
                return;
            simulated = value;
            if (!HasBody)
                return;
            if (simulated)
                B2Bodies.b2Body_Enable(_bodyId);
            else
                B2Bodies.b2Body_Disable(_bodyId);
        }
    }

    /// <summary>Continuous collision detection (CCD) flag for fast-moving projectiles/characters.</summary>
    public bool IsBullet
    {
        get => isBullet;
        set
        {
            isBullet = value;
            if (HasBody)
                B2Bodies.b2Body_SetBullet(_bodyId, value);
        }
    }

    /// <summary>
    /// Controls how this body smooths its <see cref="Transform"/> between fixed physics steps.
    /// Matches the 3D <see cref="Rigidbody3D.Interpolation"/> behavior.
    /// </summary>
    public RigidbodyInterpolation Interpolation
    {
        get => interpolation;
        set
        {
            if (interpolation == value)
                return;
            interpolation = value;
            _hasPoseHistory = false;
        }
    }

    public bool IsAwake => HasBody && B2Bodies.b2Body_IsAwake(_bodyId);

    /// <summary>
    /// Solver-level state straight from Box2D (body type, gravity scale, world gravity, velocity)
    /// for physics debugging — unlike the C# properties above, which may cache desired values.
    /// </summary>
    public string DumpB2State()
    {
        if (!HasBody)
            return "no-body";
        B2WorldId bodyWorld = B2Bodies.b2Body_GetWorld(_bodyId);
        B2Vec2 g = B2Worlds.b2World_GetGravity(bodyWorld);
        B2Vec2 v = B2Bodies.b2Body_GetLinearVelocity(_bodyId);
        B2MotionLocks locks = B2Bodies.b2Body_GetMotionLocks(_bodyId);
        return $"b2type={B2Bodies.b2Body_GetType(_bodyId)} b2gravScale={B2Bodies.b2Body_GetGravityScale(_bodyId)} "
             + $"mass={B2Bodies.b2Body_GetMass(_bodyId)} shapes={B2Bodies.b2Body_GetShapeCount(_bodyId)} "
             + $"locks=({locks.linearX},{locks.linearY},{locks.angularZ}) "
             + $"sleepEnabled={B2Bodies.b2Body_IsSleepEnabled(_bodyId)} b2awake={B2Bodies.b2Body_IsAwake(_bodyId)} "
             + $"worldGravity=({g.X},{g.Y}) b2vel=({v.X},{v.Y}) "
             + $"bodyWorldHash={bodyWorld.GetHashCode()}";
    }

    /// <summary>
    /// World-space linear velocity in units per second. Reading on a body that has not
    /// entered a physics world yet returns zero; writing creates the body (like Teleport).
    /// </summary>
    public Float2 LinearVelocity
    {
        get
        {
            if (!HasBody)
                return default;

            B2Vec2 v = B2Bodies.b2Body_GetLinearVelocity(_bodyId);
            return new Float2(v.X, v.Y);
        }
        set
        {
            EnsureBody();
            if (!HasBody)
                return;

            B2MotionLocks locks = BuildMotionLocks();
            float vx = locks.linearX ? 0f : value.X;
            float vy = locks.linearY ? 0f : value.Y;
            B2Bodies.b2Body_SetLinearVelocity(_bodyId, new B2Vec2(vx, vy));
            B2Bodies.b2Body_SetAwake(_bodyId, true);
        }
    }

    /// <summary>Alias for <see cref="LinearVelocity"/>.</summary>
    public Float2 Velocity
    {
        get => LinearVelocity;
        set => LinearVelocity = value;
    }

    /// <summary>Angular velocity in degrees per second.</summary>
    public float AngularVelocity
    {
        get
        {
            if (!HasBody)
                return 0f;
            return Maths.Rad2Deg * B2Bodies.b2Body_GetAngularVelocity(_bodyId);
        }
        set
        {
            EnsureBody();
            if (!HasBody)
                return;

            float radPerSec = FixedRotation ? 0f : Maths.Deg2Rad * value;
            B2Bodies.b2Body_SetAngularVelocity(_bodyId, radPerSec);
            B2Bodies.b2Body_SetAwake(_bodyId, true);
        }
    }

    /// <summary>World-space 2D position of the body.</summary>
    public Float2 Position
    {
        get
        {
            if (HasBody)
            {
                B2Vec2 p = B2Bodies.b2Body_GetPosition(_bodyId);
                return new Float2(p.X, p.Y);
            }
            return Transform != null ? new Float2(Transform.Position.X, Transform.Position.Y) : Float2.Zero;
        }
        set => Teleport(value);
    }

    /// <summary>World-space Z rotation in degrees.</summary>
    public float Rotation
    {
        get
        {
            if (HasBody)
            {
                B2Rot rot = B2Bodies.b2Body_GetRotation(_bodyId);
                return Maths.Rad2Deg * B2MathFunction.b2Rot_GetAngle(ref rot);
            }
            return Transform != null ? Transform.EulerAngles.Z : 0f;
        }
        set
        {
            _hasPendingMoveTarget = false;
            if (Transform != null)
                Transform.EulerAngles = new Float3(0f, 0f, value);
            EnsureBody();
            if (!HasBody)
                return;
            SyncTransformToBody(force: true, forStep: false);
            B2Bodies.b2Body_SetAwake(_bodyId, true);
        }
    }

    /// <summary>Applies a force or impulse at the body's center of mass.</summary>
    public void AddForce(Float2 force, ForceMode2D mode = ForceMode2D.Force)
    {
        EnsureBody();
        if (!HasBody)
            return;

        var v = new B2Vec2(force.X, force.Y);
        if (mode == ForceMode2D.Impulse)
            B2Bodies.b2Body_ApplyLinearImpulseToCenter(_bodyId, v, true);
        else
            B2Bodies.b2Body_ApplyForceToCenter(_bodyId, v, true);
    }

    /// <summary>Applies a force or impulse at a world-space point (inducing torque when off-center).</summary>
    public void AddForceAtPosition(Float2 force, Float2 position, ForceMode2D mode = ForceMode2D.Force)
    {
        EnsureBody();
        if (!HasBody)
            return;

        var f = new B2Vec2(force.X, force.Y);
        var p = new B2Vec2(position.X, position.Y);
        if (mode == ForceMode2D.Impulse)
            B2Bodies.b2Body_ApplyLinearImpulse(_bodyId, f, p, true);
        else
            B2Bodies.b2Body_ApplyForce(_bodyId, f, p, true);
    }

    /// <summary>Convenience helper equivalent to <see cref="AddForce(Float2, ForceMode2D)"/> with <see cref="ForceMode2D.Impulse"/>.</summary>
    public void AddImpulse(Float2 impulse) => AddForce(impulse, ForceMode2D.Impulse);

    /// <summary>Applies a torque (or angular impulse) around the Z axis.</summary>
    public void AddTorque(float torque, ForceMode2D mode = ForceMode2D.Force)
    {
        EnsureBody();
        if (!HasBody)
            return;

        if (mode == ForceMode2D.Impulse)
            B2Bodies.b2Body_ApplyAngularImpulse(_bodyId, torque, true);
        else
            B2Bodies.b2Body_ApplyTorque(_bodyId, torque, true);
    }

    /// <summary>
    /// Moves the rigidbody to <paramref name="position"/>. For Kinematic bodies, schedules a swept
    /// <c>b2Body_SetTargetTransform</c> on the next physics step so dynamic riders receive accurate velocity.
    /// </summary>
    public void MovePosition(Float2 position)
    {
        EnsureBody();
        if (bodyType == RigidbodyType2D.Kinematic && HasBody)
        {
            if (!_hasPendingMoveTarget)
            {
                B2Rot curRot = B2Bodies.b2Body_GetRotation(_bodyId);
                _pendingTargetAngleRad = B2MathFunction.b2Rot_GetAngle(ref curRot);
            }
            _pendingTargetPos = position;
            _hasPendingMoveTarget = true;
            return;
        }

        Teleport(position);
    }

    /// <summary>
    /// Rotates the rigidbody to <paramref name="angleDegrees"/>. For Kinematic bodies, schedules a swept
    /// <c>b2Body_SetTargetTransform</c> on the next physics step.
    /// </summary>
    public void MoveRotation(float angleDegrees)
    {
        EnsureBody();
        if (bodyType == RigidbodyType2D.Kinematic && HasBody)
        {
            if (!_hasPendingMoveTarget)
            {
                B2Vec2 curPos = B2Bodies.b2Body_GetPosition(_bodyId);
                _pendingTargetPos = new Float2(curPos.X, curPos.Y);
            }
            _pendingTargetAngleRad = Maths.Deg2Rad * angleDegrees;
            _hasPendingMoveTarget = true;
            return;
        }

        Rotation = angleDegrees;
    }

    /// <summary>
    /// Instantly sets the XY pose and wakes the body. Does not interpolate.
    /// </summary>
    public void Teleport(Float2 position)
    {
        _hasPendingMoveTarget = false;
        _hasPoseHistory = false;
        if (Transform != null)
            Transform.Position = new Float3(position.X, position.Y, Transform.Position.Z);

        EnsureBody();
        if (!HasBody)
            return;

        SyncTransformToBody(force: true, forStep: false);
        B2Bodies.b2Body_SetAwake(_bodyId, true);
    }

    /// <summary>
    /// Applies an immediate world-space translation and moves both interpolation
    /// samples by the same amount. Use for relative corrections during motion.
    /// Cancels any pending kinematic move. Use <see cref="Teleport"/> to snap
    /// to an unrelated pose and discard history.
    /// </summary>
    public void OffsetPosition(Float2 offset)
    {
        if (offset.X == 0f && offset.Y == 0f)
            return;

        if (!HasBody || Transform == null || bodyType != RigidbodyType2D.Dynamic)
        {
            Teleport(Position + offset);
            return;
        }

        // Respect explicit transform edits. In particular, the rendered position
        // of an interpolated body may legitimately lag the simulation position.
        SyncTransformToBody(force: false, forStep: false);
        _hasPendingMoveTarget = false;
        B2Vec2 p = B2Bodies.b2Body_GetPosition(_bodyId);
        B2Rot rotation = B2Bodies.b2Body_GetRotation(_bodyId);
        B2Bodies.b2Body_SetTransform(_bodyId, new B2Vec2(p.X + offset.X, p.Y + offset.Y), rotation);
        B2Bodies.b2Body_SetAwake(_bodyId, true);
        if (_hasPoseHistory)
        {
            _previousPosition += offset;
            _currentPosition += offset;
        }

        Float3 display = Transform.Position;
        Transform.Position = new Float3(display.X + offset.X, display.Y + offset.Y, display.Z);
        _lastSyncedPosition = new Float2(display.X + offset.X, display.Y + offset.Y);
        _lastSyncedTransformVersion = Transform.Version;
    }

    public override void OnEnable()
    {
        EnsureBody();
        ClaimChildColliders();
    }

    public override void OnDisable()
    {
        _hasPendingMoveTarget = false;
        if (GameObject != null)
        {
            foreach (Collider2D collider in GetComponentsInChildren<Collider2D>())
            {
                if (ReferenceEquals(collider.AttachedBody, this))
                    collider.Detach();
            }
        }

        PhysicsWorld2D? world = GameObject?.Scene?.Physics2D;
        world?.UnregisterBody(this);

        if (HasBody)
            B2Bodies.b2DestroyBody(_bodyId);
        _bodyId = default;
    }

    internal void AttachCollider(Collider2D collider)
    {
        EnsureBody();
        collider.TryAttachTo(this);
    }

    internal void EnsureBody()
    {
        if (HasBody)
            return;

        PhysicsWorld2D? world = GameObject?.Scene?.Physics2D;
        if (world == null || !world.IsValid)
            return;

        B2BodyDef def = B2Types.b2DefaultBodyDef();
        def.type = ToBox2D(bodyType);
        def.gravityScale = gravityScale;
        def.linearDamping = linearDamping;
        def.angularDamping = angularDamping;
        def.motionLocks = BuildMotionLocks();
        def.isEnabled = simulated;
        def.isBullet = isBullet;
        def.isAwake = true;
        if (Transform != null)
        {
            Float3 p = Transform.Position;
            def.position = new B2Vec2(p.X, p.Y);
            def.rotation = B2MathFunction.b2MakeRot(Maths.Deg2Rad * Transform.EulerAngles.Z);
            _lastSyncedPosition = new Float2(p.X, p.Y);
            _lastSyncedAngleDeg = Transform.EulerAngles.Z;
        }

        def.userData = B2UserData.Ref(this);
        _bodyId = B2Bodies.b2CreateBody(world.WorldId, ref def);
        world.RegisterBody(this);
        _lastSyncedTransformVersion = Transform != null ? Transform.Version : 0;
        RebuildShapes();
    }

    internal void SyncTransformToBody(bool force, bool forStep)
    {
        if (!HasBody || Transform == null)
            return;

        if (!force && forStep && bodyType == RigidbodyType2D.Kinematic && _hasPendingMoveTarget)
        {
            float dt = Time.FixedDeltaTime;
            B2Transform target = new()
            {
                p = new B2Vec2(_pendingTargetPos.X, _pendingTargetPos.Y),
                q = B2MathFunction.b2MakeRot(_pendingTargetAngleRad)
            };
            if (dt > 1e-6f)
                B2Bodies.b2Body_SetTargetTransform(_bodyId, ref target, dt, wake: true);
            else
                B2Bodies.b2Body_SetTransform(_bodyId, target.p, target.q);
            return;
        }

        bool versionChanged = Transform.Version != _lastSyncedTransformVersion;
        // Repeated queries between simulation steps must not reinsert unchanged kinematic bodies.
        if (!force && !forStep && !versionChanged) return;
        Float3 p = Transform.Position;
        float angleZ = Transform.EulerAngles.Z;
        bool poseEdited = versionChanged && (
            MathF.Abs(p.X - _lastSyncedPosition.X) > 1e-5f ||
            MathF.Abs(p.Y - _lastSyncedPosition.Y) > 1e-5f ||
            MathF.Abs(angleZ - _lastSyncedAngleDeg) > 1e-4f);

        // Static and kinematic always push before the step; dynamic only when XY or Z-rotation actually changed
        // (ignoring pure LocalScale/Z changes such as horizontal sprite flip so interpolated XY is never pushed back).
        if (!force && bodyType == RigidbodyType2D.Dynamic && !poseEdited)
        {
            if (versionChanged)
                _lastSyncedTransformVersion = Transform.Version;
            return;
        }

        if (poseEdited)
        {
            _hasPendingMoveTarget = false;
            _hasPoseHistory = false;
        }

        B2Rot rot = B2MathFunction.b2MakeRot(Maths.Deg2Rad * angleZ);
        B2Bodies.b2Body_SetTransform(_bodyId, new B2Vec2(p.X, p.Y), rot);
        _lastSyncedPosition = new Float2(p.X, p.Y);
        _lastSyncedAngleDeg = angleZ;
        _lastSyncedTransformVersion = Transform.Version;
    }

    internal void CapturePreStepPose()
    {
        if (!HasBody || interpolation == RigidbodyInterpolation.None || bodyType == RigidbodyType2D.Static)
            return;

        B2Vec2 p = B2Bodies.b2Body_GetPosition(_bodyId);
        B2Rot rot = B2Bodies.b2Body_GetRotation(_bodyId);
        _previousPosition = new Float2(p.X, p.Y);
        _previousAngleDeg = Maths.Rad2Deg * B2MathFunction.b2Rot_GetAngle(ref rot);
    }

    internal void WriteBodyToTransform()
    {
        if (!HasBody || Transform == null)
            return;

        if (bodyType == RigidbodyType2D.Kinematic)
        {
            if (!_hasPendingMoveTarget)
                return;
            _hasPendingMoveTarget = false;
            B2Vec2 kp = B2Bodies.b2Body_GetPosition(_bodyId);
            B2Rot krot = B2Bodies.b2Body_GetRotation(_bodyId);
            float kAngle = Maths.Rad2Deg * B2MathFunction.b2Rot_GetAngle(ref krot);
            _currentPosition = new Float2(kp.X, kp.Y);
            _currentAngleDeg = kAngle;
            _hasPoseHistory = true;
            if (interpolation == RigidbodyInterpolation.None)
            {
                Transform.Position = new Float3(kp.X, kp.Y, Transform.Position.Z);
                Transform.EulerAngles = new Float3(0f, 0f, kAngle);
                _lastSyncedPosition = _currentPosition;
                _lastSyncedAngleDeg = kAngle;
                _lastSyncedTransformVersion = Transform.Version;
            }
            return;
        }

        if (bodyType != RigidbodyType2D.Dynamic)
            return;

        B2Vec2 p = B2Bodies.b2Body_GetPosition(_bodyId);
        B2Rot rot = B2Bodies.b2Body_GetRotation(_bodyId);
        float angleDeg = Maths.Rad2Deg * B2MathFunction.b2Rot_GetAngle(ref rot);
        _currentPosition = new Float2(p.X, p.Y);
        _currentAngleDeg = angleDeg;
        _hasPoseHistory = true;

        if (interpolation == RigidbodyInterpolation.None)
        {
            Transform.Position = new Float3(p.X, p.Y, Transform.Position.Z);
            Transform.EulerAngles = new Float3(0f, 0f, angleDeg);
            _lastSyncedPosition = _currentPosition;
            _lastSyncedAngleDeg = angleDeg;
            _lastSyncedTransformVersion = Transform.Version;
        }
    }

    public override void Update()
    {
        if (!HasBody || Transform == null || interpolation == RigidbodyInterpolation.None || bodyType == RigidbodyType2D.Static)
            return;

        // If gameplay explicitly moved XY/rotation since our last write, preserve that edit for
        // SyncTransformToBody; scale-only flips (e.g. facing left/right) must still interpolate.
        if (Transform.Version != _lastSyncedTransformVersion)
        {
            Float3 cur = Transform.Position;
            if (MathF.Abs(cur.X - _lastSyncedPosition.X) > 1e-5f ||
                MathF.Abs(cur.Y - _lastSyncedPosition.Y) > 1e-5f ||
                MathF.Abs(Transform.EulerAngles.Z - _lastSyncedAngleDeg) > 1e-4f)
            {
                return;
            }
        }

        Float2 pos;
        float angleDeg;
        float alpha = Time.FixedAlpha;
        if (interpolation == RigidbodyInterpolation.Interpolate && _hasPoseHistory)
        {
            pos = new Float2(
                _previousPosition.X + (_currentPosition.X - _previousPosition.X) * alpha,
                _previousPosition.Y + (_currentPosition.Y - _previousPosition.Y) * alpha);
            float deltaAngle = ((_currentAngleDeg - _previousAngleDeg + 540f) % 360f) - 180f;
            angleDeg = _previousAngleDeg + deltaAngle * alpha;
        }
        else if (interpolation == RigidbodyInterpolation.Extrapolate)
        {
            B2Vec2 p = B2Bodies.b2Body_GetPosition(_bodyId);
            B2Vec2 v = B2Bodies.b2Body_GetLinearVelocity(_bodyId);
            B2Rot rot = B2Bodies.b2Body_GetRotation(_bodyId);
            float dt = alpha * Time.FixedDeltaTime;
            pos = new Float2(p.X + v.X * dt, p.Y + v.Y * dt);
            angleDeg = Maths.Rad2Deg * (B2MathFunction.b2Rot_GetAngle(ref rot) + B2Bodies.b2Body_GetAngularVelocity(_bodyId) * dt);
        }
        else
        {
            B2Vec2 p = B2Bodies.b2Body_GetPosition(_bodyId);
            B2Rot rot = B2Bodies.b2Body_GetRotation(_bodyId);
            pos = new Float2(p.X, p.Y);
            angleDeg = Maths.Rad2Deg * B2MathFunction.b2Rot_GetAngle(ref rot);
        }

        Transform.Position = new Float3(pos.X, pos.Y, Transform.Position.Z);
        Transform.EulerAngles = new Float3(0f, 0f, angleDeg);
        _lastSyncedPosition = pos;
        _lastSyncedAngleDeg = angleDeg;
        _lastSyncedTransformVersion = Transform.Version;
    }

    private B2MotionLocks BuildMotionLocks() => new()
    {
        linearX = (constraints & RigidbodyConstraints2D.FreezePositionX) != 0,
        linearY = (constraints & RigidbodyConstraints2D.FreezePositionY) != 0,
        angularZ = fixedRotation || (constraints & RigidbodyConstraints2D.FreezeRotation) != 0,
    };

    private void ApplyMotionLocks()
    {
        if (!HasBody)
            return;

        B2MotionLocks locks = BuildMotionLocks();
        B2Bodies.b2Body_SetMotionLocks(_bodyId, locks);
        if (locks.angularZ)
            B2Bodies.b2Body_SetAngularVelocity(_bodyId, 0f);
        if (locks.linearX || locks.linearY)
        {
            B2Vec2 v = B2Bodies.b2Body_GetLinearVelocity(_bodyId);
            B2Bodies.b2Body_SetLinearVelocity(_bodyId, new B2Vec2(locks.linearX ? 0f : v.X, locks.linearY ? 0f : v.Y));
        }
        B2Bodies.b2Body_SetAwake(_bodyId, true);
    }

    private void ClaimChildColliders()
    {
        foreach (Collider2D collider in GetComponentsInChildren<Collider2D>())
        {
            if (collider.GetComponentInParent<Rigidbody2D>() != this)
                continue;
            collider.TryAttachTo(this);
        }
    }

    private void RebuildShapes()
    {
        if (!HasBody)
            return;

        foreach (Collider2D collider in GetComponentsInChildren<Collider2D>())
        {
            if (collider.UsedByComposite)
                continue;
            if (collider.GetComponentInParent<Rigidbody2D>() != this)
                continue;
            if (collider.AttachedBody == null)
                collider.TryAttachTo(this);
            else if (ReferenceEquals(collider.AttachedBody, this))
                collider.RecreateShape(_bodyId);
        }
    }

    private static B2BodyType ToBox2D(RigidbodyType2D type) => type switch
    {
        RigidbodyType2D.Kinematic => B2BodyType.b2_kinematicBody,
        RigidbodyType2D.Static => B2BodyType.b2_staticBody,
        _ => B2BodyType.b2_dynamicBody
    };
}
