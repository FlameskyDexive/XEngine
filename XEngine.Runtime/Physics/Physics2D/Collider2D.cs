// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using Box2D.NET;

using XEngine.Echo;
using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>Base for 2D colliders attached to a <see cref="Rigidbody2D"/> (or a static body of their own).</summary>
public abstract partial class Collider2D : MonoBehaviour
{
    [SerializeField] private Float2 offset;

    /// <summary>Center offset of the shape in the collider's local space (meters). Recreates the shape.</summary>
    public Float2 Offset
    {
        get => offset;
        set
        {
            offset = value;
            OnValidate();
            GetComponentInParent<CompositeCollider2D>()?.OnValidate();
        }
    }

    [SerializeField] private bool isTrigger;
    [SerializeField] private bool usedByComposite;
    [SerializeField] private bool usedByEffector;
    [SerializeField] private PhysicsMaterial2D? sharedMaterial;

    private Rigidbody2D? _attachedBody;
    private B2BodyId _ownedStaticBody;
    private uint _lastSyncedStaticTransformVersion;
    private B2ShapeId _shapeId;
    private PlatformEffector2D? _platformEffector;

    internal Rigidbody2D? AttachedBody => _attachedBody;
    internal B2ShapeId ShapeId => _shapeId;
    internal bool HasOwnedStaticBody => B2Worlds.b2Body_IsValid(_ownedStaticBody);
    internal PlatformEffector2D? PlatformEffector => _platformEffector;

    /// <summary>Effective Box2D body owning this collider's shapes (attached Rigidbody2D or owned static body).</summary>
    internal B2BodyId ActiveBodyId => _attachedBody != null && _attachedBody.HasBody
        ? _attachedBody.BodyId
        : _ownedStaticBody;

    public PhysicsMaterial2D? SharedMaterial
    {
        get => sharedMaterial;
        set
        {
            sharedMaterial = value;
            OnValidate();
        }
    }

    public bool UsedByComposite
    {
        get => usedByComposite;
        set
        {
            if (usedByComposite == value)
                return;
            usedByComposite = value;
            if (usedByComposite)
            {
                DestroyShape();
                DestroyOwnedStaticBody();
                _attachedBody = null;
            }
            else if (Enabled && GameObject?.Scene != null && _attachedBody == null && !HasOwnedStaticBody)
            {
                AttachToBodyOrStatic();
            }

            OnValidate();
            GetComponentInParent<CompositeCollider2D>()?.OnValidate();
        }
    }

    /// <summary>When true, sibling effector components (e.g. <see cref="PlatformEffector2D"/>) filter contacts via PreSolve.</summary>
    public bool UsedByEffector
    {
        get => usedByEffector;
        set
        {
            if (usedByEffector == value)
                return;
            usedByEffector = value;
            OnValidate();
        }
    }

    public bool IsTrigger
    {
        get => isTrigger;
        set
        {
            if (isTrigger == value)
                return;
            isTrigger = value;
            OnValidate();
        }
    }

    public event Action<Collision2D>? CollisionEnter;
    public event Action<Collision2D>? CollisionStay;
    public event Action<Collision2D>? CollisionExit;
    public event Action<Collision2D>? TriggerEnter;
    public event Action<Collision2D>? TriggerStay;
    public event Action<Collision2D>? TriggerExit;

    public override void OnEnable()
    {
        _platformEffector = GameObject?.GetComponent<PlatformEffector2D>();
        if (usedByComposite)
            return;

        AttachToBodyOrStatic();
    }

    public override void OnDisable()
    {
        DestroyShape();
        DestroyOwnedStaticBody();
        _attachedBody = null;
    }

    public override void OnValidate()
    {
        if (usedByComposite)
            return;
        if (_attachedBody != null && _attachedBody.HasBody)
            RecreateShape(_attachedBody.BodyId);
        else if (HasOwnedStaticBody)
            RecreateShape(_ownedStaticBody);
    }

    internal void SetCachedPlatformEffector(PlatformEffector2D? effector)
    {
        _platformEffector = effector;
        if (!usedByComposite && Enabled)
            OnValidate();
    }

    internal bool TryAttachTo(Rigidbody2D body)
    {
        if (usedByComposite)
            return false;
        if (_attachedBody != null && _attachedBody != body)
            return false;
        if (ReferenceEquals(_attachedBody, body) && B2Worlds.b2Shape_IsValid(_shapeId))
            return true;

        // If this collider previously stood on its own static body, release it before joining the Rigidbody2D.
        if (HasOwnedStaticBody)
        {
            DestroyShape();
            DestroyOwnedStaticBody();
        }

        _attachedBody = body;
        if (body.HasBody)
            RecreateShape(body.BodyId);
        return true;
    }

    internal void Detach()
    {
        DestroyShape();
        _attachedBody = null;
    }

    internal void SyncStaticTransformToBody()
    {
        if (!HasOwnedStaticBody || Transform == null)
            return;

        uint ver = Transform.Version;
        if (ver == _lastSyncedStaticTransformVersion)
            return;

        Float3 p = Transform.Position;
        B2Rot rot = B2MathFunction.b2MakeRot(Maths.Deg2Rad * Transform.EulerAngles.Z);
        B2Bodies.b2Body_SetTransform(_ownedStaticBody, new B2Vec2(p.X, p.Y), rot);
        _lastSyncedStaticTransformVersion = ver;
    }

    internal void RecreateShape(B2BodyId bodyId)
    {
        if (usedByComposite)
        {
            DestroyShape();
            return;
        }

        DestroyShape();
        if (!B2Worlds.b2Body_IsValid(bodyId))
            return;

        if (_platformEffector == null && GameObject != null)
            _platformEffector = GameObject.GetComponent<PlatformEffector2D>();

        bool hasActiveEffector = _platformEffector is { IsDisposed: false, Enabled: true };
        bool enablePreSolve = !isTrigger && (usedByEffector || hasActiveEffector);

        B2ShapeDef def = B2Types.b2DefaultShapeDef();
        def.density = ComputeDensity();
        def.updateBodyMass = true;
        def.userData = B2UserData.Ref(this);
        def.isSensor = isTrigger;
        def.enableContactEvents = !isTrigger;
        def.enableSensorEvents = true;
        def.enableCustomFiltering = true;
        def.enablePreSolveEvents = enablePreSolve;
        if (sharedMaterial != null)
        {
            def.material.friction = sharedMaterial.Friction;
            def.material.restitution = sharedMaterial.Restitution;
        }

        _shapeId = CreateShape(bodyId, ref def);
        if (B2Worlds.b2Shape_IsValid(_shapeId))
            ConfigureShapeEvents(_shapeId, enablePreSolve);

        if (PhysicsWorld2D.DebugShapeCreation)
            Debug.Log($"[Phys2D] RecreateShape go={GameObject.Name} type={GetType().Name} body={_attachedBody?.GameObject.Name ?? "(static)"} sensor={isTrigger} preSolve={enablePreSolve} ownerScene={GameObject.Scene?.Name}");
    }

    protected void ConfigureShapeEvents(B2ShapeId shapeId, bool enablePreSolve)
    {
        if (!B2Worlds.b2Shape_IsValid(shapeId))
            return;
        B2Shapes.b2Shape_EnableSensorEvents(shapeId, true);
        B2Shapes.b2Shape_EnableContactEvents(shapeId, !isTrigger);
        B2Shapes.b2Shape_EnablePreSolveEvents(shapeId, enablePreSolve);
    }

    protected abstract B2ShapeId CreateShape(B2BodyId bodyId, ref B2ShapeDef def);

    protected abstract float ComputeDensity();

    private void AttachToBodyOrStatic()
    {
        Rigidbody2D? rb = GetComponentInParent<Rigidbody2D>();
        if (rb != null)
            rb.AttachCollider(this);
        else
            AttachAsStatic();
    }

    private void AttachAsStatic()
    {
        if (HasOwnedStaticBody)
            return;

        PhysicsWorld2D? world = GameObject?.Scene?.Physics2D;
        if (world == null || !world.IsValid)
            return;

        B2BodyDef def = B2Types.b2DefaultBodyDef();
        def.type = B2BodyType.b2_staticBody;
        if (Transform != null)
        {
            Float3 p = Transform.Position;
            def.position = new B2Vec2(p.X, p.Y);
            def.rotation = B2MathFunction.b2MakeRot(Maths.Deg2Rad * Transform.EulerAngles.Z);
        }
        def.userData = B2UserData.Ref(this);

        _ownedStaticBody = B2Bodies.b2CreateBody(world.WorldId, ref def);
        _lastSyncedStaticTransformVersion = Transform != null ? Transform.Version : 0;
        world.RegisterStaticCollider(this);
        RecreateShape(_ownedStaticBody);
    }

    private void DestroyOwnedStaticBody()
    {
        if (!HasOwnedStaticBody)
            return;

        PhysicsWorld2D? world = GameObject?.Scene?.Physics2D;
        world?.UnregisterStaticCollider(this);
        B2Bodies.b2DestroyBody(_ownedStaticBody);
        _ownedStaticBody = default;
    }

    private void DestroyShape() => DestroyCreatedShapes();

    protected virtual void DestroyCreatedShapes()
    {
        if (B2Worlds.b2Shape_IsValid(_shapeId))
            B2Shapes.b2DestroyShape(_shapeId, updateBodyMass: true);
        _shapeId = default;
    }

    protected void ClearShapeId() => _shapeId = default;

    /// <summary>Transform of the owning Box2D body (attached Rigidbody2D or this collider's own static body).</summary>
    protected Transform? GetBodyTransform() => _attachedBody?.Transform ?? Transform;

    /// <summary>
    /// Converts a point in this collider's local space into the owning Box2D body's unscaled local frame
    /// (meters, rotated by the body's Z angle). Handles nested child colliders, parent scales, and
    /// negative X/Y sprite flips accurately.
    /// </summary>
    protected Float2 LocalPointToBodyLocal(Float2 localPoint)
    {
        Transform? child = Transform;
        Transform? body = GetBodyTransform();
        if (child == null || body == null)
            return localPoint;

        Float3 world = child.TransformPoint(new Float3(localPoint.X, localPoint.Y, 0f));
        return WorldPointToBodyLocal(body, new Float2(world.X, world.Y));
    }

    protected static Float2 WorldPointToBodyLocal(Transform body, Float2 worldPoint)
    {
        Float3 bp = body.Position;
        float dx = worldPoint.X - bp.X;
        float dy = worldPoint.Y - bp.Y;
        float bodyAngleRad = Maths.Deg2Rad * body.EulerAngles.Z;
        if (bodyAngleRad == 0f)
            return new Float2(dx, dy);

        float c = Maths.Cos(bodyAngleRad);
        float s = Maths.Sin(bodyAngleRad);
        return new Float2(dx * c + dy * s, -dx * s + dy * c);
    }

    protected float GetBodyLocalAngleRad()
    {
        Transform? child = Transform;
        Transform? body = GetBodyTransform();
        if (child == null || body == null || ReferenceEquals(child, body))
            return 0f;
        return Maths.Deg2Rad * (child.EulerAngles.Z - body.EulerAngles.Z);
    }

    internal void RaiseCollisionEnter(in Collision2D collision) => CollisionEnter?.Invoke(collision);
    internal void RaiseCollisionStay(in Collision2D collision) => CollisionStay?.Invoke(collision);
    internal void RaiseCollisionExit(in Collision2D collision) => CollisionExit?.Invoke(collision);
    internal void RaiseTriggerEnter(in Collision2D collision) => TriggerEnter?.Invoke(collision);
    internal void RaiseTriggerStay(in Collision2D collision) => TriggerStay?.Invoke(collision);
    internal void RaiseTriggerExit(in Collision2D collision) => TriggerExit?.Invoke(collision);

    protected Color GizmoColor => IsTrigger ? Color.Cyan : Color.Green;

    protected bool TryPushColliderGizmoMatrix()
    {
        if (Transform == null)
            return false;
        Debug.PushMatrix(Float4x4.CreateTRS(Transform.Position, Transform.Rotation, Transform.LossyScale));
        return true;
    }
}
