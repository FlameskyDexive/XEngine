// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

using Box2D.NET;

using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>
/// Per-scene Box2D.NET world. One engine unit is one meter. Stepped from
/// <see cref="Resources.Scene.FixedUpdate"/> at <see cref="Time.FixedDeltaTime"/>.
/// Queries write into caller <see cref="Span{T}"/> buffers and reuse retained lists (0 alloc after warmup).
/// </summary>
public sealed partial class PhysicsWorld2D
{
    public Float2 Gravity = new(0f, -9.81f);
    public int SubstepCount = 4;
    public bool AutoSyncTransforms = true;

    /// <summary>Global default for whether Physics2D queries hit trigger (sensor) colliders. Default is true.</summary>
    public bool QueriesHitTriggers = true;

    private B2WorldId _worldId;
    private readonly List<Rigidbody2D> _bodies = [];
    private readonly List<Collider2D> _staticColliders = [];
    private readonly List<RaycastHit2D> _rayHits = new(16);
    private readonly List<Collider2D> _overlapHits = new(16);

    private Collision2D[] _eventQueue = new Collision2D[32];
    private byte[] _eventKinds = new byte[32];
    private int _eventCount;

    private struct ActiveContactPair
    {
        public B2ShapeId ShapeA;
        public B2ShapeId ShapeB;
        public B2ContactId ContactId;
        public Collider2D? ColliderA;
        public Collider2D? ColliderB;
        public bool EnteredThisStep;
    }

    private struct ActiveSensorPair
    {
        public B2ShapeId SensorShape;
        public B2ShapeId VisitorShape;
        public Collider2D? Sensor;
        public Collider2D? Visitor;
        public bool EnteredThisStep;
    }

    private ActiveContactPair[] _activeContacts = new ActiveContactPair[16];
    private int _activeContactCount;
    private ActiveSensorPair[] _activeSensors = new ActiveSensorPair[16];
    private int _activeSensorCount;

    private readonly b2CastResultFcn _castFcn;
    private readonly b2OverlapResultFcn _overlapFcn;
    private readonly b2CustomFilterFcn _customFilterFcn;
    private readonly b2PreSolveFcn _preSolveFcn;
    private B2DebugDraw? _debugDraw;

    private float _rayLength;
    private uint _queryMask = uint.MaxValue;
    private bool _queryHitTriggers = true;
    private bool _queryTestPoint;
    private B2Vec2 _queryPoint;

    internal B2WorldId WorldId => _worldId;

    public PhysicsWorld2D()
    {
        _castFcn = OnCastHit;
        _overlapFcn = OnOverlapHit;
        _customFilterFcn = OnCustomFilter;
        _preSolveFcn = OnPreSolve;
        CreateWorld();
    }

    private void CreateWorld()
    {
        B2WorldDef def = B2Types.b2DefaultWorldDef();
        def.gravity = new B2Vec2(Gravity.X, Gravity.Y);
        _worldId = B2Worlds.b2CreateWorld(ref def);
        B2Worlds.b2World_SetCustomFilterCallback(_worldId, _customFilterFcn, this);
        B2Worlds.b2World_SetPreSolveCallback(_worldId, _preSolveFcn, this);
    }

    internal bool IsValid => B2Worlds.b2World_IsValid(_worldId);

    /// <summary>Total steps executed by this world (diagnostics/telemetry; <c>IsValid</c> worlds only).</summary>
    public long StepCount { get; private set; }

    /// <summary>Number of rigidbodies registered on this world (diagnostics/telemetry).</summary>
    public int BodyCount => _bodies.Count;

    /// <summary>Number of standalone static colliders registered on this world.</summary>
    public int StaticColliderCount => _staticColliders.Count;

    /// <summary>b2-level world identity (diagnostics: pair against <see cref="Rigidbody2D.DumpB2State"/>).</summary>
    public string DumpWorldId => $"worldHash={_worldId.GetHashCode()} valid={B2Worlds.b2World_IsValid(_worldId)}";

    /// <summary>Diagnostics: log every shape creation (see Collider2D.RecreateShape).</summary>
    public static bool DebugShapeCreation;

    internal void RegisterBody(Rigidbody2D body)
    {
        if (!_bodies.Contains(body))
            _bodies.Add(body);
    }

    internal void UnregisterBody(Rigidbody2D body) => _bodies.Remove(body);

    internal void RegisterStaticCollider(Collider2D collider)
    {
        if (!_staticColliders.Contains(collider))
            _staticColliders.Add(collider);
    }

    internal void UnregisterStaticCollider(Collider2D collider) => _staticColliders.Remove(collider);

    /// <summary>
    /// Pushes Static/Kinematic poses, standalone static colliders, and any Dynamic Transform the user
    /// edited into Box2D. Always runs before the solver step.
    /// </summary>
    public void SyncTransforms() => SyncTransformsInternal(forStep: false);

    private void SyncTransformsInternal(bool forStep)
    {
        for (int i = 0; i < _bodies.Count; i++)
            _bodies[i].SyncTransformToBody(force: false, forStep);
        for (int i = 0; i < _staticColliders.Count; i++)
            _staticColliders[i].SyncStaticTransformToBody();
    }

    private static readonly Profiling.ProfilerMarker s_physics2dStepMarker = new(Profiling.ProfilerCategory.Physics, "Physics2D.Step");
    private static readonly Profiling.ProfilerCounterValue<int> s_bodies2dCounter = new(Profiling.ProfilerCategory.Physics, "Physics2D.Bodies", Profiling.ProfilerMarkerDataUnit.Count);
    private static readonly Profiling.ProfilerCounterValue<int> s_contacts2dCounter = new(Profiling.ProfilerCategory.Physics, "Physics2D.Contacts", Profiling.ProfilerMarkerDataUnit.Count);

    [HotPath]
    public void Update()
    {
        if (!B2Worlds.b2World_IsValid(_worldId))
            return;

        using var _scope = s_physics2dStepMarker.Auto();
        B2Worlds.b2World_SetGravity(_worldId, new B2Vec2(Gravity.X, Gravity.Y));

        SyncTransformsInternal(forStep: true);
        for (int i = 0; i < _joints.Count; i++) _joints[i].Sync(this);
        for (int i = 0; i < _bodies.Count; i++)
            _bodies[i].CapturePreStepPose();
        B2Worlds.b2World_Step(_worldId, Time.FixedDeltaTime, SubstepCount);

        for (int i = 0; i < _bodies.Count; i++)
            _bodies[i].WriteBodyToTransform();

        StepCount++;

        CollectJointBreaks();
        DrainContactEvents();
        if (_broken.Count > 0) DispatchJointBreaks();
        s_bodies2dCounter.Value = _bodies.Count;
        s_contacts2dCounter.Value = _activeContactCount;
    }

    // ── Raycast / Linecast ─────────────────────────────────────────────────

    public bool Raycast(Float2 origin, Float2 direction, float maxDistance, out RaycastHit2D hit)
        => Raycast(origin, direction, maxDistance, out hit, LayerMask.Everything, QueryTriggerInteraction.UseGlobal);

    public bool Raycast(Float2 origin, Float2 direction, float maxDistance, out RaycastHit2D hit, LayerMask layerMask)
        => Raycast(origin, direction, maxDistance, out hit, layerMask, QueryTriggerInteraction.UseGlobal);

    public bool Raycast(
        Float2 origin,
        Float2 direction,
        float maxDistance,
        out RaycastHit2D hit,
        LayerMask layerMask,
        QueryTriggerInteraction triggerInteraction)
    {
        hit = default;
        if (!PrepareQuery() || maxDistance <= 0f || !TryMakeTranslation(direction, maxDistance, out B2Vec2 translation))
            return false;

        return CastRayPrepared(origin, translation, maxDistance, out hit, layerMask, triggerInteraction);
    }

    // A particle step reads one snapshot. Synchronizing all bodies again for every spark
    // would turn a linear series of casts into a particles × colliders transform scan.
    internal bool PrepareParticleCasts() => PrepareQuery();

    internal bool CastParticle(Float2 origin, Float2 delta, float radius, float distance,
        LayerMask layers, QueryTriggerInteraction triggers, out RaycastHit2D hit)
    {
        var translation = new B2Vec2(delta.X, delta.Y);
        if (radius <= 0)
            return CastRayPrepared(origin, translation, distance, out hit, layers, triggers);
        RunCircleCast(origin, radius, translation, distance, layers, triggers);
        return TryPickClosestRayHit(out hit);
    }

    private bool CastRayPrepared(Float2 origin, B2Vec2 translation, float maxDistance,
        out RaycastHit2D hit, LayerMask layerMask, QueryTriggerInteraction triggerInteraction)
    {
        hit = default;
        bool hitTriggers = ShouldHitTriggers(triggerInteraction);
        if (layerMask.Mask == uint.MaxValue && hitTriggers)
        {
            B2QueryFilter filter = B2Types.b2DefaultQueryFilter();
            B2RayResult result = B2Worlds.b2World_CastRayClosest(_worldId, new B2Vec2(origin.X, origin.Y), translation, ref filter);
            if (!result.hit)
                return false;

            hit = MakeHit(result.shapeId, result.point, result.normal, result.fraction, maxDistance);
            return true;
        }

        _rayHits.Clear();
        _rayLength = maxDistance;
        _queryMask = layerMask.Mask;
        _queryHitTriggers = hitTriggers;
        B2QueryFilter masked = B2Types.b2DefaultQueryFilter();
        B2Worlds.b2World_CastRay(_worldId, new B2Vec2(origin.X, origin.Y), translation, ref masked, _castFcn, this);
        ResetQueryState();

        return TryPickClosestRayHit(out hit);
    }

    public int Raycast(Float2 origin, Float2 direction, float maxDistance, Span<RaycastHit2D> results)
        => Raycast(origin, direction, maxDistance, results, LayerMask.Everything, QueryTriggerInteraction.UseGlobal);

    public int Raycast(Float2 origin, Float2 direction, float maxDistance, Span<RaycastHit2D> results, LayerMask layerMask)
        => Raycast(origin, direction, maxDistance, results, layerMask, QueryTriggerInteraction.UseGlobal);

    public int Raycast(
        Float2 origin,
        Float2 direction,
        float maxDistance,
        Span<RaycastHit2D> results,
        LayerMask layerMask,
        QueryTriggerInteraction triggerInteraction)
        => Raycast(origin, direction, maxDistance, results, QueryFilter(layerMask, triggerInteraction));

    public int Raycast(Float2 origin, Float2 direction, float maxDistance,
        Span<RaycastHit2D> results, ContactFilter2D contactFilter)
    {
        if (float.IsPositiveInfinity(maxDistance)) maxDistance = 100_000;
        var layerMask = contactFilter.UseLayerMask ? contactFilter.LayerMask : LayerMask.Everything;
        var triggerInteraction = contactFilter.UseTriggers ? QueryTriggerInteraction.Collide : QueryTriggerInteraction.Ignore;
        _rayHits.Clear();
        if (!PrepareQuery() || maxDistance <= 0f || results.Length == 0
            || !TryMakeTranslation(direction, maxDistance, out B2Vec2 translation))
            return 0;

        _rayLength = maxDistance;
        _queryMask = layerMask.Mask;
        _queryHitTriggers = ShouldHitTriggers(triggerInteraction);
        B2QueryFilter filter = B2Types.b2DefaultQueryFilter();
        B2Worlds.b2World_CastRay(_worldId, new B2Vec2(origin.X, origin.Y), translation, ref filter, _castFcn, this);
        ResetQueryState();

        return CopySortedRayHits(results, contactFilter);
    }

    public bool Linecast(Float2 start, Float2 end, out RaycastHit2D hit)
        => Linecast(start, end, out hit, LayerMask.Everything, QueryTriggerInteraction.UseGlobal);

    public bool Linecast(
        Float2 start,
        Float2 end,
        out RaycastHit2D hit,
        LayerMask layerMask,
        QueryTriggerInteraction triggerInteraction = QueryTriggerInteraction.UseGlobal)
    {
        Float2 delta = new(end.X - start.X, end.Y - start.Y);
        float len = Maths.Sqrt(delta.X * delta.X + delta.Y * delta.Y);
        if (len < 1e-6f)
        {
            hit = default;
            return false;
        }
        return Raycast(start, delta, len, out hit, layerMask, triggerInteraction);
    }

    // ── Shape Casts (BoxCast / CircleCast) ─────────────────────────────────

    public bool BoxCast(Float2 origin, Float2 size, float angleDegrees, Float2 direction, float maxDistance, out RaycastHit2D hit)
        => BoxCast(origin, size, angleDegrees, direction, maxDistance, out hit, LayerMask.Everything, QueryTriggerInteraction.UseGlobal);

    public bool BoxCast(
        Float2 origin,
        Float2 size,
        float angleDegrees,
        Float2 direction,
        float maxDistance,
        out RaycastHit2D hit,
        LayerMask layerMask,
        QueryTriggerInteraction triggerInteraction = QueryTriggerInteraction.UseGlobal)
    {
        hit = default;
        if (!PrepareQuery() || maxDistance <= 0f || !TryMakeTranslation(direction, maxDistance, out B2Vec2 translation))
            return false;

        RunBoxCast(origin, size, angleDegrees, translation, maxDistance, layerMask, triggerInteraction);
        return TryPickClosestRayHit(out hit);
    }

    public int BoxCast(Float2 origin, Float2 size, float angleDegrees, Float2 direction, float maxDistance, Span<RaycastHit2D> results)
        => BoxCast(origin, size, angleDegrees, direction, maxDistance, results, LayerMask.Everything, QueryTriggerInteraction.UseGlobal);

    public int BoxCast(
        Float2 origin,
        Float2 size,
        float angleDegrees,
        Float2 direction,
        float maxDistance,
        Span<RaycastHit2D> results,
        LayerMask layerMask,
        QueryTriggerInteraction triggerInteraction = QueryTriggerInteraction.UseGlobal)
        => BoxCast(origin, size, angleDegrees, direction, maxDistance, results, QueryFilter(layerMask, triggerInteraction));

    public int BoxCast(Float2 origin, Float2 size, float angleDegrees, Float2 direction, float maxDistance,
        Span<RaycastHit2D> results, ContactFilter2D contactFilter)
    {
        if (float.IsPositiveInfinity(maxDistance)) maxDistance = 100_000;
        var layerMask = contactFilter.UseLayerMask ? contactFilter.LayerMask : LayerMask.Everything;
        var triggerInteraction = contactFilter.UseTriggers ? QueryTriggerInteraction.Collide : QueryTriggerInteraction.Ignore;
        _rayHits.Clear();
        if (!PrepareQuery() || maxDistance <= 0f || results.Length == 0
            || !TryMakeTranslation(direction, maxDistance, out B2Vec2 translation))
            return 0;

        RunBoxCast(origin, size, angleDegrees, translation, maxDistance, layerMask, triggerInteraction);
        return CopySortedRayHits(results, contactFilter);
    }

    public bool CircleCast(Float2 origin, float radius, Float2 direction, float maxDistance, out RaycastHit2D hit)
        => CircleCast(origin, radius, direction, maxDistance, out hit, LayerMask.Everything, QueryTriggerInteraction.UseGlobal);

    public bool CircleCast(
        Float2 origin,
        float radius,
        Float2 direction,
        float maxDistance,
        out RaycastHit2D hit,
        LayerMask layerMask,
        QueryTriggerInteraction triggerInteraction = QueryTriggerInteraction.UseGlobal)
    {
        hit = default;
        if (!PrepareQuery() || radius <= 0f || maxDistance <= 0f || !TryMakeTranslation(direction, maxDistance, out B2Vec2 translation))
            return false;

        RunCircleCast(origin, radius, translation, maxDistance, layerMask, triggerInteraction);
        return TryPickClosestRayHit(out hit);
    }

    public int CircleCast(Float2 origin, float radius, Float2 direction, float maxDistance, Span<RaycastHit2D> results)
        => CircleCast(origin, radius, direction, maxDistance, results, LayerMask.Everything, QueryTriggerInteraction.UseGlobal);

    public int CircleCast(
        Float2 origin,
        float radius,
        Float2 direction,
        float maxDistance,
        Span<RaycastHit2D> results,
        LayerMask layerMask,
        QueryTriggerInteraction triggerInteraction = QueryTriggerInteraction.UseGlobal)
        => CircleCast(origin, radius, direction, maxDistance, results, QueryFilter(layerMask, triggerInteraction));

    public int CircleCast(Float2 origin, float radius, Float2 direction, float maxDistance,
        Span<RaycastHit2D> results, ContactFilter2D contactFilter)
    {
        if (float.IsPositiveInfinity(maxDistance)) maxDistance = 100_000;
        var layerMask = contactFilter.UseLayerMask ? contactFilter.LayerMask : LayerMask.Everything;
        var triggerInteraction = contactFilter.UseTriggers ? QueryTriggerInteraction.Collide : QueryTriggerInteraction.Ignore;
        _rayHits.Clear();
        if (!PrepareQuery() || radius <= 0f || maxDistance <= 0f || results.Length == 0
            || !TryMakeTranslation(direction, maxDistance, out B2Vec2 translation))
            return 0;

        RunCircleCast(origin, radius, translation, maxDistance, layerMask, triggerInteraction);
        return CopySortedRayHits(results, contactFilter);
    }

    // ── Overlaps (Point / Circle / Box / Area) ─────────────────────────────

    public Collider2D? OverlapPoint(Float2 point)
        => OverlapPoint(point, LayerMask.Everything, QueryTriggerInteraction.UseGlobal);

    public Collider2D? OverlapPoint(
        Float2 point,
        LayerMask layerMask,
        QueryTriggerInteraction triggerInteraction = QueryTriggerInteraction.UseGlobal)
    {
        RunOverlapPoint(point, layerMask, triggerInteraction);
        return _overlapHits.Count > 0 ? _overlapHits[0] : null;
    }

    public int OverlapPoint(Float2 point, Span<Collider2D> results)
        => OverlapPoint(point, results, LayerMask.Everything, QueryTriggerInteraction.UseGlobal);

    public int OverlapPoint(
        Float2 point,
        Span<Collider2D> results,
        LayerMask layerMask,
        QueryTriggerInteraction triggerInteraction = QueryTriggerInteraction.UseGlobal)
    {
        if (results.Length == 0)
            return 0;
        RunOverlapPoint(point, layerMask, triggerInteraction);
        return CopyOverlaps(results);
    }

    public Collider2D? OverlapCircle(Float2 point, float radius)
        => OverlapCircle(point, radius, LayerMask.Everything, QueryTriggerInteraction.UseGlobal);

    public Collider2D? OverlapCircle(
        Float2 point,
        float radius,
        LayerMask layerMask,
        QueryTriggerInteraction triggerInteraction = QueryTriggerInteraction.UseGlobal)
    {
        RunOverlapCircle(point, radius, layerMask, triggerInteraction);
        return _overlapHits.Count > 0 ? _overlapHits[0] : null;
    }

    public int OverlapCircle(Float2 point, float radius, Span<Collider2D> results)
        => OverlapCircle(point, radius, results, LayerMask.Everything, QueryTriggerInteraction.UseGlobal);

    public int OverlapCircle(Float2 point, float radius, Span<Collider2D> results, LayerMask layerMask)
        => OverlapCircle(point, radius, results, layerMask, QueryTriggerInteraction.UseGlobal);

    public int OverlapCircle(
        Float2 point,
        float radius,
        Span<Collider2D> results,
        LayerMask layerMask,
        QueryTriggerInteraction triggerInteraction)
    {
        if (results.Length == 0)
            return 0;
        RunOverlapCircle(point, radius, layerMask, triggerInteraction);
        return CopyOverlaps(results);
    }

    /// <summary>Exact convex XY overlap. Supply 1–8 world points in any order, plus an optional rounding
    /// radius. One or two points with a positive radius describe a circle or capsule. Returns entries written.</summary>
    [HotPath]
    public int OverlapConvex(ReadOnlySpan<Float2> points, float radius, Span<Collider2D> results,
        LayerMask layers, QueryTriggerInteraction triggers = QueryTriggerInteraction.UseGlobal)
    {
        if (points.Length is < 1 or > 8 || results.IsEmpty || !float.IsFinite(radius) ||
            radius < 0 || (points.Length < 3 && radius == 0)) return 0;
        Span<B2Vec2> vertices = stackalloc B2Vec2[8];
        for (int i = 0; i < points.Length; ++i)
        {
            if (!float.IsFinite(points[i].X) || !float.IsFinite(points[i].Y)) return 0;
            vertices[i] = new B2Vec2(points[i].X, points[i].Y);
        }
        if (!PrepareQuery()) return 0;
        _overlapHits.Clear();
        _queryMask = layers.Mask;
        _queryHitTriggers = ShouldHitTriggers(triggers);
        var proxy = B2Distances.b2MakeProxy(vertices, points.Length, radius);
        var filter = B2Types.b2DefaultQueryFilter();
        _convexCapacity = results.Length;
        try { B2Worlds.b2World_OverlapShape(_worldId, ref proxy, ref filter, _overlapFcn, this); }
        finally { _convexCapacity = 0; _convexSeen.Clear(); ResetQueryState(); }
        return CopyOverlaps(results);
    }

    public Collider2D? OverlapBox(Float2 point, Float2 size, float angleDegrees)
        => OverlapBox(point, size, angleDegrees, LayerMask.Everything, QueryTriggerInteraction.UseGlobal);

    public Collider2D? OverlapBox(
        Float2 point,
        Float2 size,
        float angleDegrees,
        LayerMask layerMask,
        QueryTriggerInteraction triggerInteraction = QueryTriggerInteraction.UseGlobal)
    {
        RunOverlapBox(point, size, angleDegrees, layerMask, triggerInteraction);
        return _overlapHits.Count > 0 ? _overlapHits[0] : null;
    }

    public int OverlapBox(Float2 point, Float2 size, float angleDegrees, Span<Collider2D> results)
        => OverlapBox(point, size, angleDegrees, results, LayerMask.Everything, QueryTriggerInteraction.UseGlobal);

    public int OverlapBox(Float2 point, Float2 size, float angleDegrees, Span<Collider2D> results, LayerMask layerMask)
        => OverlapBox(point, size, angleDegrees, results, layerMask, QueryTriggerInteraction.UseGlobal);

    public int OverlapBox(
        Float2 point,
        Float2 size,
        float angleDegrees,
        Span<Collider2D> results,
        LayerMask layerMask,
        QueryTriggerInteraction triggerInteraction)
    {
        if (results.Length == 0)
            return 0;
        RunOverlapBox(point, size, angleDegrees, layerMask, triggerInteraction);
        return CopyOverlaps(results);
    }

    public Collider2D? OverlapArea(Float2 pointA, Float2 pointB)
        => OverlapArea(pointA, pointB, LayerMask.Everything, QueryTriggerInteraction.UseGlobal);

    public Collider2D? OverlapArea(
        Float2 pointA,
        Float2 pointB,
        LayerMask layerMask,
        QueryTriggerInteraction triggerInteraction = QueryTriggerInteraction.UseGlobal)
    {
        RunOverlapArea(pointA, pointB, layerMask, triggerInteraction);
        return _overlapHits.Count > 0 ? _overlapHits[0] : null;
    }

    public int OverlapArea(Float2 pointA, Float2 pointB, Span<Collider2D> results)
        => OverlapArea(pointA, pointB, results, LayerMask.Everything, QueryTriggerInteraction.UseGlobal);

    public int OverlapArea(
        Float2 pointA,
        Float2 pointB,
        Span<Collider2D> results,
        LayerMask layerMask,
        QueryTriggerInteraction triggerInteraction = QueryTriggerInteraction.UseGlobal)
    {
        if (results.Length == 0)
            return 0;
        RunOverlapArea(pointA, pointB, layerMask, triggerInteraction);
        return CopyOverlaps(results);
    }

    /// <summary>
    /// Draws live Box2D shapes into <see cref="Debug"/> gizmos (editor / debug views).
    /// </summary>
    public void DrawDebug() => DrawDebug(true, false, false);

    public void DrawDebug(bool shapes, bool joints, bool contacts)
    {
        if (!(shapes || joints || contacts) || !B2Worlds.b2World_IsValid(_worldId))
            return;
        if (AutoSyncTransforms)
            SyncTransforms();

        var draw = EnsureDebugDraw();
        draw.drawShapes = shapes;
        draw.drawJoints = joints;
        draw.drawContactPoints = draw.drawContactNormals = contacts;
        B2Worlds.b2World_Draw(_worldId, draw);
    }

    public void Clear()
    {
        ClearJoints();
        _bodies.Clear();
        _staticColliders.Clear();
        _rayHits.Clear();
        _overlapHits.Clear();
        _eventCount = 0;
        _activeContactCount = 0;
        _activeSensorCount = 0;
        if (B2Worlds.b2World_IsValid(_worldId))
            B2Worlds.b2DestroyWorld(_worldId);
        _worldId = default;
        _debugDraw = null;
    }

    private void RunBoxCast(
        Float2 origin,
        Float2 size,
        float angleDegrees,
        B2Vec2 translation,
        float maxDistance,
        LayerMask layerMask,
        QueryTriggerInteraction triggerInteraction)
    {
        _rayHits.Clear();
        float hx = 0.5f * Maths.Max(Maths.Abs(size.X), 0.001f);
        float hy = 0.5f * Maths.Max(Maths.Abs(size.Y), 0.001f);
        float rad = Maths.Deg2Rad * angleDegrees;
        float c = Maths.Cos(rad);
        float s = Maths.Sin(rad);
        Span<B2Vec2> corners = stackalloc B2Vec2[4];
        corners[0] = Rotate(origin, -hx, -hy, c, s);
        corners[1] = Rotate(origin, hx, -hy, c, s);
        corners[2] = Rotate(origin, hx, hy, c, s);
        corners[3] = Rotate(origin, -hx, hy, c, s);
        B2ShapeProxy proxy = B2Distances.b2MakeProxy(corners, 4, 0f);

        _rayLength = maxDistance;
        _queryMask = layerMask.Mask;
        _queryHitTriggers = ShouldHitTriggers(triggerInteraction);
        B2QueryFilter filter = B2Types.b2DefaultQueryFilter();
        B2Worlds.b2World_CastShape(_worldId, ref proxy, translation, ref filter, _castFcn, this);
        ResetQueryState();
    }

    private void RunCircleCast(
        Float2 origin,
        float radius,
        B2Vec2 translation,
        float maxDistance,
        LayerMask layerMask,
        QueryTriggerInteraction triggerInteraction)
    {
        _rayHits.Clear();
        B2ShapeProxy proxy = B2Distances.b2MakeProxy(new B2Vec2(origin.X, origin.Y), 1, radius);
        _rayLength = maxDistance;
        _queryMask = layerMask.Mask;
        _queryHitTriggers = ShouldHitTriggers(triggerInteraction);
        B2QueryFilter filter = B2Types.b2DefaultQueryFilter();
        B2Worlds.b2World_CastShape(_worldId, ref proxy, translation, ref filter, _castFcn, this);
        ResetQueryState();
    }

    private void RunOverlapPoint(Float2 point, LayerMask layerMask, QueryTriggerInteraction triggerInteraction)
    {
        _overlapHits.Clear();
        if (!PrepareQuery())
            return;

        _queryMask = layerMask.Mask;
        _queryHitTriggers = ShouldHitTriggers(triggerInteraction);
        _queryTestPoint = true;
        _queryPoint = new B2Vec2(point.X, point.Y);

        const float eps = 0.0005f;
        B2AABB aabb = new()
        {
            lowerBound = new B2Vec2(point.X - eps, point.Y - eps),
            upperBound = new B2Vec2(point.X + eps, point.Y + eps)
        };
        B2QueryFilter filter = B2Types.b2DefaultQueryFilter();
        B2Worlds.b2World_OverlapAABB(_worldId, ref aabb, ref filter, _overlapFcn, this);
        ResetQueryState();
    }

    private void RunOverlapCircle(Float2 point, float radius, LayerMask layerMask, QueryTriggerInteraction triggerInteraction)
    {
        _overlapHits.Clear();
        if (!PrepareQuery() || radius <= 0f)
            return;

        _queryMask = layerMask.Mask;
        _queryHitTriggers = ShouldHitTriggers(triggerInteraction);
        B2ShapeProxy proxy = B2Distances.b2MakeProxy(new B2Vec2(point.X, point.Y), 1, radius);
        B2QueryFilter filter = B2Types.b2DefaultQueryFilter();
        B2Worlds.b2World_OverlapShape(_worldId, ref proxy, ref filter, _overlapFcn, this);
        ResetQueryState();
    }

    private void RunOverlapBox(Float2 point, Float2 size, float angleDegrees, LayerMask layerMask, QueryTriggerInteraction triggerInteraction)
    {
        _overlapHits.Clear();
        if (!PrepareQuery())
            return;

        _queryMask = layerMask.Mask;
        _queryHitTriggers = ShouldHitTriggers(triggerInteraction);
        float hx = 0.5f * Maths.Abs(size.X);
        float hy = 0.5f * Maths.Abs(size.Y);
        B2QueryFilter filter = B2Types.b2DefaultQueryFilter();

        if (angleDegrees == 0f)
        {
            B2AABB aabb = new()
            {
                lowerBound = new B2Vec2(point.X - hx, point.Y - hy),
                upperBound = new B2Vec2(point.X + hx, point.Y + hy)
            };
            B2Worlds.b2World_OverlapAABB(_worldId, ref aabb, ref filter, _overlapFcn, this);
        }
        else
        {
            float rad = Maths.Deg2Rad * angleDegrees;
            float c = Maths.Cos(rad);
            float s = Maths.Sin(rad);
            Span<B2Vec2> corners = stackalloc B2Vec2[4];
            corners[0] = Rotate(point, -hx, -hy, c, s);
            corners[1] = Rotate(point, hx, -hy, c, s);
            corners[2] = Rotate(point, hx, hy, c, s);
            corners[3] = Rotate(point, -hx, hy, c, s);
            B2ShapeProxy proxy = B2Distances.b2MakeProxy(corners, 4, 0f);
            B2Worlds.b2World_OverlapShape(_worldId, ref proxy, ref filter, _overlapFcn, this);
        }

        ResetQueryState();
    }

    private void RunOverlapArea(Float2 pointA, Float2 pointB, LayerMask layerMask, QueryTriggerInteraction triggerInteraction)
    {
        _overlapHits.Clear();
        if (!PrepareQuery())
            return;

        _queryMask = layerMask.Mask;
        _queryHitTriggers = ShouldHitTriggers(triggerInteraction);
        B2AABB aabb = new()
        {
            lowerBound = new B2Vec2(Maths.Min(pointA.X, pointB.X), Maths.Min(pointA.Y, pointB.Y)),
            upperBound = new B2Vec2(Maths.Max(pointA.X, pointB.X), Maths.Max(pointA.Y, pointB.Y))
        };
        B2QueryFilter filter = B2Types.b2DefaultQueryFilter();
        B2Worlds.b2World_OverlapAABB(_worldId, ref aabb, ref filter, _overlapFcn, this);
        ResetQueryState();
    }

    private bool ShouldHitTriggers(QueryTriggerInteraction interaction) => interaction switch
    {
        QueryTriggerInteraction.Collide => true,
        QueryTriggerInteraction.Ignore => false,
        _ => QueriesHitTriggers
    };

    private int _convexCapacity;
    private readonly HashSet<Collider2D> _convexSeen = new(128);

    private void ResetQueryState()
    {
        _queryMask = uint.MaxValue;
        _queryHitTriggers = true;
        _queryTestPoint = false;
    }

    private bool TryPickClosestRayHit(out RaycastHit2D hit)
    {
        int best = -1;
        float bestFraction = 2f;
        for (int i = 0; i < _rayHits.Count; i++)
        {
            float fraction = _rayHits[i].Fraction;
            if (fraction < bestFraction)
            {
                bestFraction = fraction;
                best = i;
            }
        }

        if (best < 0)
        {
            hit = default;
            return false;
        }

        hit = _rayHits[best];
        return true;
    }

    private ContactFilter2D QueryFilter(LayerMask mask, QueryTriggerInteraction triggers)
        => new() { UseTriggers = ShouldHitTriggers(triggers), UseLayerMask = true, LayerMask = mask };

    private int CopySortedRayHits(Span<RaycastHit2D> results, ContactFilter2D filter = default)
    {
        if (results.IsEmpty) return 0;
        // Keep only the nearest k entries. Long casts with short buffers need not sort all n hits.
        int count = 0;
        for (int i = 0; i < _rayHits.Count; i++)
        {
            var hit = _rayHits[i];
            if (filter.UseDepth && (hit.Collider is not { } collider || !filter.Accepts(collider))) continue;
            if (!filter.AcceptsNormal(hit.Normal)) continue;
            if (count == results.Length && hit.Fraction >= results[count - 1].Fraction) continue;
            if (count < results.Length) count++;
            int index = count - 1;
            while (index > 0 && results[index - 1].Fraction > hit.Fraction)
            {
                results[index] = results[index - 1];
                index--;
            }
            results[index] = hit;
        }
        return count;
    }

    private B2DebugDraw EnsureDebugDraw()
    {
        if (_debugDraw != null)
            return _debugDraw;

        B2DebugDraw draw = B2Types.b2DefaultDebugDraw();
        draw.DrawPointFcn = DrawPoint;
        draw.drawingBounds = new B2AABB
        {
            lowerBound = new B2Vec2(-1_000_000f, -1_000_000f),
            upperBound = new B2Vec2(1_000_000f, 1_000_000f)
        };
        draw.DrawPolygonFcn = DrawPolygon;
        draw.DrawSolidPolygonFcn = DrawSolidPolygon;
        draw.DrawCircleFcn = DrawCircleOutline;
        draw.DrawSolidCircleFcn = DrawSolidCircle;
        draw.DrawSolidCapsuleFcn = DrawSolidCapsule;
        draw.drawLineFcn = DrawSegment;
        _debugDraw = draw;
        return draw;
    }

    private static void DrawPolygon(ReadOnlySpan<B2Vec2> vertices, int count, B2HexColor color, object context)
    {
        Color c = ToColor(color);
        int n = Maths.Min(count, vertices.Length);
        for (int i = 0; i < n; i++)
        {
            B2Vec2 a = vertices[i];
            B2Vec2 b = vertices[(i + 1) % n];
            Debug.DrawLine(new Float3(a.X, a.Y, 0f), new Float3(b.X, b.Y, 0f), c);
        }
    }

    private static void DrawSolidPolygon(in B2Transform xf, ReadOnlySpan<B2Vec2> vertices, int count, float radius, B2HexColor color, object context)
    {
        Color c = ToColor(color);
        int n = Maths.Min(count, vertices.Length);
        if (n < 2)
            return;

        Float3 prev = TransformPoint(in xf, vertices[n - 1]);
        for (int i = 0; i < n; i++)
        {
            Float3 cur = TransformPoint(in xf, vertices[i]);
            Debug.DrawLine(prev, cur, c);
            prev = cur;
        }
    }

    private static void DrawCircleOutline(in B2Vec2 center, float radius, B2HexColor color, object context)
        => Debug.DrawWireCircle(new Float3(center.X, center.Y, 0f), Float3.UnitZ, radius, ToColor(color));

    private static void DrawSolidCircle(in B2Transform xf, float radius, B2HexColor color, object context)
        => Debug.DrawWireCircle(new Float3(xf.p.X, xf.p.Y, 0f), Float3.UnitZ, radius, ToColor(color));

    private static void DrawSolidCapsule(in B2Vec2 p1, in B2Vec2 p2, float radius, B2HexColor color, object context)
        => Debug.DrawWireCapsule(new Float3(p1.X, p1.Y, 0f), new Float3(p2.X, p2.Y, 0f), radius, ToColor(color));

    private static void DrawPoint(in B2Vec2 point, float size, B2HexColor color, object context)
        => Debug.DrawWireCircle(new Float3(point.X, point.Y, 0f), Float3.UnitZ, size * .008f, ToColor(color));

    private static void DrawSegment(in B2Vec2 p1, in B2Vec2 p2, B2HexColor color, object context)
        => Debug.DrawLine(new Float3(p1.X, p1.Y, 0f), new Float3(p2.X, p2.Y, 0f), ToColor(color));

    private static Float3 TransformPoint(in B2Transform xf, B2Vec2 v)
        => new(xf.q.c * v.X - xf.q.s * v.Y + xf.p.X, xf.q.s * v.X + xf.q.c * v.Y + xf.p.Y, 0f);

    private static Color ToColor(B2HexColor hex)
    {
        uint v = (uint)hex;
        return new Color(((v >> 16) & 0xFFu) / 255f, ((v >> 8) & 0xFFu) / 255f, (v & 0xFFu) / 255f, 1f);
    }

    private bool PrepareQuery()
    {
        if (!B2Worlds.b2World_IsValid(_worldId))
            return false;
        if (AutoSyncTransforms)
            SyncTransformsInternal(forStep: false);
        return true;
    }

    private static bool TryMakeTranslation(Float2 direction, float maxDistance, out B2Vec2 translation)
    {
        float lenSq = direction.X * direction.X + direction.Y * direction.Y;
        if (lenSq < 1e-12f)
        {
            translation = default;
            return false;
        }

        float inv = 1f / Maths.Sqrt(lenSq);
        translation = new B2Vec2(direction.X * inv * maxDistance, direction.Y * inv * maxDistance);
        return true;
    }

    private float OnCastHit(B2ShapeId shapeId, B2Vec2 point, B2Vec2 normal, float fraction, object context)
    {
        if (!_queryHitTriggers && B2Worlds.b2Shape_IsValid(shapeId) && B2Shapes.b2Shape_IsSensor(shapeId))
            return 1f;

        Collider2D? collider = ColliderFromShape(shapeId);
        if (!MatchesQueryMask(collider))
            return 1f;

        _rayHits.Add(MakeHit(shapeId, point, normal, fraction, _rayLength));
        return 1f;
    }

    private bool OnOverlapHit(B2ShapeId shapeId, object context)
    {
        if (!B2Worlds.b2Shape_IsValid(shapeId))
            return true;
        if (!_queryHitTriggers && B2Shapes.b2Shape_IsSensor(shapeId))
            return true;
        if (_queryTestPoint && !B2Shapes.b2Shape_TestPoint(shapeId, _queryPoint))
            return true;

        Collider2D? collider = ColliderFromShape(shapeId);
        if (_convexCapacity > 0)
        {
            if (collider != null && MatchesQueryMask(collider) && _convexSeen.Add(collider)) _overlapHits.Add(collider);
            return _overlapHits.Count < _convexCapacity;
        }
        if (collider != null && MatchesQueryMask(collider) && !_overlapHits.Contains(collider))
            _overlapHits.Add(collider);
        return true;
    }

    private bool MatchesQueryMask(Collider2D? collider)
    {
        if (_queryMask == uint.MaxValue)
            return true;

        GameObject? go = collider?.GameObject;
        if (go == null)
            return false;

        int layer = go.LayerIndex;
        if ((uint)layer >= 32u)
            return false;

        return (_queryMask & (1u << layer)) != 0;
    }

    private int CopyOverlaps(Span<Collider2D> results)
    {
        int count = Maths.Min(_overlapHits.Count, results.Length);
        for (int i = 0; i < count; i++)
            results[i] = _overlapHits[i];
        return count;
    }

    private static RaycastHit2D MakeHit(B2ShapeId shapeId, B2Vec2 point, B2Vec2 normal, float fraction, float rayLength)
    {
        Collider2D? collider = ColliderFromShape(shapeId);
        Rigidbody2D? body = collider?.AttachedBody;
        if (body == null && B2Worlds.b2Shape_IsValid(shapeId))
            body = B2Bodies.b2Body_GetUserData(B2Shapes.b2Shape_GetBody(shapeId)).oValue as Rigidbody2D;

        return new RaycastHit2D
        {
            Hit = true,
            Point = new Float2(point.X, point.Y),
            Normal = new Float2(normal.X, normal.Y),
            Fraction = fraction,
            Distance = fraction * rayLength,
            Collider = collider,
            Rigidbody = body
        };
    }

    private static Collider2D? ColliderFromShape(B2ShapeId shapeId)
    {
        if (!B2Worlds.b2Shape_IsValid(shapeId))
            return null;
        return B2Shapes.b2Shape_GetUserData(shapeId).oValue as Collider2D;
    }

    /// <summary>
    /// Live CollisionMatrix check. Reads GameObject.LayerIndex so matrix edits after shape
    /// creation still apply (same contract as 3D LayerFilter).
    /// </summary>
    private static bool OnCustomFilter(B2ShapeId shapeA, B2ShapeId shapeB, object context)
    {
        Collider2D? a = ColliderFromShape(shapeA);
        Collider2D? b = ColliderFromShape(shapeB);
        if (a == null || b == null)
            return true;

        GameObject? ga = a.GameObject;
        GameObject? gb = b.GameObject;
        if (ga == null || gb == null)
            return true;

        return CollisionMatrix.GetLayerCollision(ga.LayerIndex, gb.LayerIndex);
    }

    /// <summary>
    /// Box2D PreSolve callback for <see cref="PlatformEffector2D"/> one-way platforms (zero allocation).
    /// Box2D <paramref name="normal"/> points from <paramref name="shapeA"/> toward <paramref name="shapeB"/>.
    /// </summary>
    private static bool OnPreSolve(B2ShapeId shapeA, B2ShapeId shapeB, B2Vec2 point, B2Vec2 normal, object context)
    {
        Collider2D? colA = ColliderFromShape(shapeA);
        Collider2D? colB = ColliderFromShape(shapeB);
        if (colA == null || colB == null)
            return true;

        PlatformEffector2D? effA = colA.PlatformEffector;
        PlatformEffector2D? effB = colB.PlatformEffector;
        if (effA == null && effB == null)
            return true;

        B2BodyId bodyA = B2Shapes.b2Shape_GetBody(shapeA);
        B2BodyId bodyB = B2Shapes.b2Shape_GetBody(shapeB);
        B2Vec2 velA = B2Worlds.b2Body_IsValid(bodyA) ? B2Bodies.b2Body_GetLinearVelocity(bodyA) : default;
        B2Vec2 velB = B2Worlds.b2Body_IsValid(bodyB) ? B2Bodies.b2Body_GetLinearVelocity(bodyB) : default;

        if (effA != null && !effA.ShouldCollide(colA, colB, normal, velA, velB))
            return false;

        if (effB != null)
        {
            var reversedNormal = new B2Vec2(-normal.X, -normal.Y);
            if (!effB.ShouldCollide(colB, colA, reversedNormal, velB, velA))
                return false;
        }

        return true;
    }

    private static B2Vec2 Rotate(Float2 center, float lx, float ly, float cos, float sin)
        => new(center.X + lx * cos - ly * sin, center.Y + lx * sin + ly * cos);

    private const byte KindCollisionEnter = 0;
    private const byte KindCollisionStay = 1;
    private const byte KindCollisionExit = 2;
    private const byte KindTriggerEnter = 3;
    private const byte KindTriggerStay = 4;
    private const byte KindTriggerExit = 5;

    private void DrainContactEvents()
    {
        _eventCount = 0;

        B2ContactEvents contacts = B2Worlds.b2World_GetContactEvents(_worldId);
        B2ContactBeginTouchEvent[] begins = contacts.beginEvents;
        int beginCount = contacts.beginCount;
        if (begins != null)
        {
            for (int i = 0; i < beginCount; i++)
            {
                B2ContactBeginTouchEvent b = begins[i];
                Collider2D? colA = ColliderFromShape(b.shapeIdA);
                Collider2D? colB = ColliderFromShape(b.shapeIdB);
                Collision2D ev = BuildCollision(b.shapeIdA, b.shapeIdB, b.contactId, colA, colB);
                if (ev.Collider != null || ev.OtherCollider != null)
                {
                    EnqueueEvent(in ev, KindCollisionEnter);
                    AddOrUpdateActiveContact(b.shapeIdA, b.shapeIdB, b.contactId, colA, colB);
                }
            }
        }

        B2ContactEndTouchEvent[] ends = contacts.endEvents;
        int endCount = contacts.endCount;
        if (ends != null)
        {
            for (int i = 0; i < endCount; i++)
            {
                B2ContactEndTouchEvent e = ends[i];
                bool hadActive = RemoveActiveContact(e.shapeIdA, e.shapeIdB, out Collider2D? cachedA, out Collider2D? cachedB);
                Collider2D? colA = ColliderFromShape(e.shapeIdA) ?? (hadActive ? cachedA : null);
                Collider2D? colB = ColliderFromShape(e.shapeIdB) ?? (hadActive ? cachedB : null);
                if (colA != null || colB != null)
                {
                    Collision2D ev = BuildSimplePair(colA, colB);
                    EnqueueEvent(in ev, KindCollisionExit);
                }
            }
        }

        // Emit CollisionStay for every active contact that persisted across steps.
        for (int i = _activeContactCount - 1; i >= 0; i--)
        {
            ref ActiveContactPair pair = ref _activeContacts[i];
            if (pair.EnteredThisStep)
            {
                pair.EnteredThisStep = false;
                continue;
            }

            if (pair.ColliderA is not { IsDisposed: false }
                || pair.ColliderB is not { IsDisposed: false }
                || !B2Worlds.b2Shape_IsValid(pair.ShapeA)
                || !B2Worlds.b2Shape_IsValid(pair.ShapeB)
                || !B2Worlds.b2Contact_IsValid(pair.ContactId))
            {
                RemoveActiveContactAt(i);
                continue;
            }

            Collision2D stayEv = BuildCollision(pair.ShapeA, pair.ShapeB, pair.ContactId, pair.ColliderA, pair.ColliderB);
            EnqueueEvent(in stayEv, KindCollisionStay);
        }

        B2SensorEvents sensors = B2Worlds.b2World_GetSensorEvents(_worldId);
        B2SensorBeginTouchEvent[] sensorBegins = sensors.beginEvents;
        int sensorBeginCount = sensors.beginCount;
        if (sensorBegins != null)
        {
            for (int i = 0; i < sensorBeginCount; i++)
            {
                B2SensorBeginTouchEvent sb = sensorBegins[i];
                Collider2D? sensor = ColliderFromShape(sb.sensorShapeId);
                Collider2D? visitor = ColliderFromShape(sb.visitorShapeId);
                if (sensor != null || visitor != null)
                {
                    Collision2D ev = BuildSimplePair(sensor, visitor);
                    EnqueueEvent(in ev, KindTriggerEnter);
                    AddOrUpdateActiveSensor(sb.sensorShapeId, sb.visitorShapeId, sensor, visitor);
                }
            }
        }

        B2SensorEndTouchEvent[] sensorEnds = sensors.endEvents;
        int sensorEndCount = sensors.endCount;
        if (sensorEnds != null)
        {
            for (int i = 0; i < sensorEndCount; i++)
            {
                B2SensorEndTouchEvent se = sensorEnds[i];
                bool hadActive = RemoveActiveSensor(se.sensorShapeId, se.visitorShapeId, out Collider2D? cachedSensor, out Collider2D? cachedVisitor);
                Collider2D? sensor = ColliderFromShape(se.sensorShapeId) ?? (hadActive ? cachedSensor : null);
                Collider2D? visitor = ColliderFromShape(se.visitorShapeId) ?? (hadActive ? cachedVisitor : null);
                if (sensor != null || visitor != null)
                {
                    Collision2D ev = BuildSimplePair(sensor, visitor);
                    EnqueueEvent(in ev, KindTriggerExit);
                }
            }
        }

        // Emit TriggerStay for every active sensor overlap that persisted across steps.
        for (int i = _activeSensorCount - 1; i >= 0; i--)
        {
            ref ActiveSensorPair pair = ref _activeSensors[i];
            if (pair.EnteredThisStep)
            {
                pair.EnteredThisStep = false;
                continue;
            }

            if (pair.Sensor is not { IsDisposed: false }
                || pair.Visitor is not { IsDisposed: false }
                || !B2Worlds.b2Shape_IsValid(pair.SensorShape)
                || !B2Worlds.b2Shape_IsValid(pair.VisitorShape))
            {
                RemoveActiveSensorAt(i);
                continue;
            }

            Collision2D stayEv = BuildSimplePair(pair.Sensor, pair.Visitor);
            EnqueueEvent(in stayEv, KindTriggerStay);
        }

        for (int i = 0; i < _eventCount; i++)
        {
            Collision2D ev = _eventQueue[i];
            byte kind = _eventKinds[i];
            Dispatch2D(kind, ev);
            Swap(ref ev);
            Dispatch2D(kind, ev);
            _eventQueue[i] = default;
        }
    }

    // Snapshot receivers before calling scripts. A handler may remove a sibling or destroy the object.
    private readonly List<MonoBehaviour> _receivers = new(8);

    private void Dispatch2D(byte kind, in Collision2D ev)
    {
        if (ev.Collider is not { IsDisposed: false } collider) return;
        var owner = collider.GameObject;
        var root = ev.Rigidbody?.GameObject;
        _receivers.Clear();
        if (owner != null) _receivers.AddRange(owner._components);
        if (root != null && !ReferenceEquals(owner, root)) _receivers.AddRange(root._components);
        PhysicsEventPhase phase;
        bool trigger = false;
        switch (kind)
        {
            case KindCollisionEnter: phase = PhysicsEventPhase.Enter; collider.RaiseCollisionEnter(ev); break;
            case KindCollisionStay: phase = PhysicsEventPhase.Stay; collider.RaiseCollisionStay(ev); break;
            case KindCollisionExit: phase = PhysicsEventPhase.Exit; collider.RaiseCollisionExit(ev); break;
            case KindTriggerEnter: trigger = true; phase = PhysicsEventPhase.Enter; collider.RaiseTriggerEnter(ev); break;
            case KindTriggerStay: trigger = true; phase = PhysicsEventPhase.Stay; collider.RaiseTriggerStay(ev); break;
            case KindTriggerExit: trigger = true; phase = PhysicsEventPhase.Exit; collider.RaiseTriggerExit(ev); break;
            default: return;
        }
        for (int i = 0; i < _receivers.Count; i++)
        {
            var receiver = _receivers[i];
            if (!receiver.IsDisposed && receiver.EnabledInHierarchy)
                receiver.InternalPhysics2D(phase, trigger, ev);
        }
        _receivers.Clear();
    }

    private static Collision2D BuildSimplePair(Collider2D? a, Collider2D? b)
    {
        Rigidbody2D? rbA = a?.AttachedBody;
        Rigidbody2D? rbB = b?.AttachedBody;
        Float2 velA = rbA != null ? rbA.LinearVelocity : Float2.Zero;
        Float2 velB = rbB != null ? rbB.LinearVelocity : Float2.Zero;
        return new Collision2D
        {
            Collider = a,
            OtherCollider = b,
            Rigidbody = rbA,
            OtherRigidbody = rbB,
            RelativeVelocity = new Float2(velB.X - velA.X, velB.Y - velA.Y)
        };
    }

    private static Collision2D BuildCollision(
        B2ShapeId shapeA,
        B2ShapeId shapeB,
        B2ContactId contactId,
        Collider2D? a,
        Collider2D? b)
    {
        Collision2D ev = BuildSimplePair(a, b);
        if (!B2Worlds.b2Contact_IsValid(contactId))
            return ev;

        B2ContactData data = B2Contacts.b2Contact_GetData(contactId);
        return WithManifold(ev, shapeA, data);
    }

    private static Collision2D WithManifold(Collision2D ev, B2ShapeId shapeA, in B2ContactData data)
    {
        var a = ev.Collider;
        var b = ev.OtherCollider;
        // Box2D manifold.normal points from data.shapeIdA -> data.shapeIdB.
        // The reported Collision2D.Normal points from OtherCollider -> Collider (so -normal for shapeA, +normal for shapeB).
        bool flipped = !ShapeIdEquals(data.shapeIdA, shapeA);
        float sign = flipped ? 1f : -1f;
        Float2 normal = new(data.manifold.normal.X * sign, data.manifold.normal.Y * sign);
        ev.Normal = normal;

        int ptCount = Maths.Min(data.manifold.pointCount, 2);
        ev.ContactCount = ptCount;
        if (ptCount > 0)
        {
            B2ManifoldPoint mp0 = data.manifold.points[0];
            ev.Contact0 = new ContactPoint2D
            {
                Point = new Float2(mp0.point.X, mp0.point.Y),
                Normal = normal,
                Separation = mp0.separation,
                NormalImpulse = mp0.normalImpulse,
                TangentImpulse = mp0.tangentImpulse,
                Collider = a,
                OtherCollider = b
            };
        }
        if (ptCount > 1)
        {
            B2ManifoldPoint mp1 = data.manifold.points[1];
            ev.Contact1 = new ContactPoint2D
            {
                Point = new Float2(mp1.point.X, mp1.point.Y),
                Normal = normal,
                Separation = mp1.separation,
                NormalImpulse = mp1.normalImpulse,
                TangentImpulse = mp1.tangentImpulse,
                Collider = a,
                OtherCollider = b
            };
        }

        return ev;
    }

    private void EnqueueEvent(in Collision2D ev, byte kind)
    {
        if (_eventCount >= _eventQueue.Length)
            GrowEventQueue();

        _eventQueue[_eventCount] = ev;
        _eventKinds[_eventCount] = kind;
        _eventCount++;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void GrowEventQueue()
    {
        int next = _eventQueue.Length * 2;
        Array.Resize(ref _eventQueue, next);
        Array.Resize(ref _eventKinds, next);
    }

    private void AddOrUpdateActiveContact(B2ShapeId shapeA, B2ShapeId shapeB, B2ContactId contactId, Collider2D? colA, Collider2D? colB)
    {
        for (int i = 0; i < _activeContactCount; i++)
        {
            if (PairEquals(_activeContacts[i].ShapeA, _activeContacts[i].ShapeB, shapeA, shapeB))
            {
                _activeContacts[i].ContactId = contactId;
                _activeContacts[i].ColliderA = colA;
                _activeContacts[i].ColliderB = colB;
                _activeContacts[i].EnteredThisStep = true;
                return;
            }
        }

        if (_activeContactCount >= _activeContacts.Length)
            Array.Resize(ref _activeContacts, _activeContacts.Length * 2);

        _activeContacts[_activeContactCount++] = new ActiveContactPair
        {
            ShapeA = shapeA,
            ShapeB = shapeB,
            ContactId = contactId,
            ColliderA = colA,
            ColliderB = colB,
            EnteredThisStep = true
        };
    }

    private bool RemoveActiveContact(B2ShapeId shapeA, B2ShapeId shapeB, out Collider2D? colA, out Collider2D? colB)
    {
        for (int i = 0; i < _activeContactCount; i++)
        {
            ref ActiveContactPair p = ref _activeContacts[i];
            if (ShapeIdEquals(p.ShapeA, shapeA) && ShapeIdEquals(p.ShapeB, shapeB))
            {
                colA = p.ColliderA;
                colB = p.ColliderB;
                RemoveActiveContactAt(i);
                return true;
            }
            if (ShapeIdEquals(p.ShapeA, shapeB) && ShapeIdEquals(p.ShapeB, shapeA))
            {
                colA = p.ColliderB;
                colB = p.ColliderA;
                RemoveActiveContactAt(i);
                return true;
            }
        }
        colA = null;
        colB = null;
        return false;
    }

    private void RemoveActiveContactAt(int index)
    {
        int last = --_activeContactCount;
        if (index < last)
            _activeContacts[index] = _activeContacts[last];
        _activeContacts[last] = default;
    }

    private void AddOrUpdateActiveSensor(B2ShapeId sensorShape, B2ShapeId visitorShape, Collider2D? sensor, Collider2D? visitor)
    {
        for (int i = 0; i < _activeSensorCount; i++)
        {
            if (ShapeIdEquals(_activeSensors[i].SensorShape, sensorShape)
                && ShapeIdEquals(_activeSensors[i].VisitorShape, visitorShape))
            {
                _activeSensors[i].Sensor = sensor;
                _activeSensors[i].Visitor = visitor;
                _activeSensors[i].EnteredThisStep = true;
                return;
            }
        }

        if (_activeSensorCount >= _activeSensors.Length)
            Array.Resize(ref _activeSensors, _activeSensors.Length * 2);

        _activeSensors[_activeSensorCount++] = new ActiveSensorPair
        {
            SensorShape = sensorShape,
            VisitorShape = visitorShape,
            Sensor = sensor,
            Visitor = visitor,
            EnteredThisStep = true
        };
    }

    private bool RemoveActiveSensor(B2ShapeId sensorShape, B2ShapeId visitorShape, out Collider2D? sensor, out Collider2D? visitor)
    {
        for (int i = 0; i < _activeSensorCount; i++)
        {
            ref ActiveSensorPair p = ref _activeSensors[i];
            if (ShapeIdEquals(p.SensorShape, sensorShape) && ShapeIdEquals(p.VisitorShape, visitorShape))
            {
                sensor = p.Sensor;
                visitor = p.Visitor;
                RemoveActiveSensorAt(i);
                return true;
            }
        }
        sensor = null;
        visitor = null;
        return false;
    }

    private void RemoveActiveSensorAt(int index)
    {
        int last = --_activeSensorCount;
        if (index < last)
            _activeSensors[index] = _activeSensors[last];
        _activeSensors[last] = default;
    }

    private static bool ShapeIdEquals(B2ShapeId a, B2ShapeId b)
        => a.index1 == b.index1 && a.world0 == b.world0 && a.generation == b.generation;

    private static bool PairEquals(B2ShapeId a1, B2ShapeId b1, B2ShapeId a2, B2ShapeId b2)
        => (ShapeIdEquals(a1, a2) && ShapeIdEquals(b1, b2))
        || (ShapeIdEquals(a1, b2) && ShapeIdEquals(b1, a2));

    private static void Swap(ref Collision2D ev)
    {
        (ev.Collider, ev.OtherCollider) = (ev.OtherCollider, ev.Collider);
        (ev.Rigidbody, ev.OtherRigidbody) = (ev.OtherRigidbody, ev.Rigidbody);
        ev.RelativeVelocity = new Float2(-ev.RelativeVelocity.X, -ev.RelativeVelocity.Y);
        ev.Normal = new Float2(-ev.Normal.X, -ev.Normal.Y);
        if (ev.ContactCount > 0)
        {
            ev.Contact0.Normal = new Float2(-ev.Contact0.Normal.X, -ev.Contact0.Normal.Y);
            (ev.Contact0.Collider, ev.Contact0.OtherCollider) = (ev.Contact0.OtherCollider, ev.Contact0.Collider);
        }
        if (ev.ContactCount > 1)
        {
            ev.Contact1.Normal = new Float2(-ev.Contact1.Normal.X, -ev.Contact1.Normal.Y);
            (ev.Contact1.Collider, ev.Contact1.OtherCollider) = (ev.Contact1.OtherCollider, ev.Contact1.Collider);
        }
    }
}
