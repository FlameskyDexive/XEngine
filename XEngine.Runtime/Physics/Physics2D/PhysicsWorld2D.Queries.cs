// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using Box2D.NET;
using XEngine.Vector;

namespace XEngine.Runtime;

public sealed partial class PhysicsWorld2D
{
    // Per-world scratch, just like the raycast buffers. Fetch the shape list once per slide, not per iteration.
    private B2ShapeId[] _sourceShapes = new B2ShapeId[8];
    private B2ShapeId[] _otherShapes = new B2ShapeId[8];

    private static ReadOnlySpan<B2ShapeId> Shapes(B2BodyId body, ref B2ShapeId[] scratch)
    {
        if (!B2Worlds.b2Body_IsValid(body)) return default;
        int count = B2Bodies.b2Body_GetShapeCount(body);
        if (count > scratch.Length) Array.Resize(ref scratch, Math.Max(count, scratch.Length * 2));
        return scratch.AsSpan(0, B2Bodies.b2Body_GetShapes(body, scratch, count));
    }

    private B2ShapeProxy Proxy(B2ShapeId id, in B2Transform pose, Float2 offset)
    {
        var world = B2Worlds.b2GetWorldFromId(_worldId);
        var proxy = B2Shapes.b2MakeShapeDistanceProxy(world.shapes.data[id.index1 - 1]);
        for (int i = 0; i < proxy.count; i++)
        {
            var p = B2MathFunction.b2TransformPoint(pose, proxy.points[i]);
            proxy.points[i] = new B2Vec2(p.X + offset.X, p.Y + offset.Y);
        }
        return proxy;
    }

    internal Float2 ClosestPoint(Collider2D collider, Float2 point)
    {
        if (!PrepareQuery()) return point;
        Float2 best = point;
        float min = float.PositiveInfinity;
        var p = new B2Vec2(point.X, point.Y);
        foreach (var id in Shapes(collider.ActiveBodyId, ref _sourceShapes))
        {
            if (!ReferenceEquals(ColliderFromShape(id), collider)) continue;
            var q = B2Shapes.b2Shape_GetClosestPoint(id, p);
            float dx = q.X - p.X, dy = q.Y - p.Y;
            float d = dx * dx + dy * dy;
            if (d < min) { best = new Float2(q.X, q.Y); min = d; }
        }
        return best;
    }

    internal ColliderDistance2D Distance(Collider2D a, Collider2D b)
    {
        if (ReferenceEquals(a, b) || a.GameObject?.Scene != b.GameObject?.Scene || !PrepareQuery()) return default;
        var shapesA = Shapes(a.ActiveBodyId, ref _sourceShapes);
        var shapesB = Shapes(b.ActiveBodyId, ref _otherShapes);
        if (shapesA.IsEmpty || shapesB.IsEmpty) return default;
        var poseA = B2Bodies.b2Body_GetTransform(a.ActiveBodyId);
        var poseB = B2Bodies.b2Body_GetTransform(b.ActiveBodyId);
        ColliderDistance2D best = default;
        foreach (var sa in shapesA)
        {
            if (!ReferenceEquals(ColliderFromShape(sa), a)) continue;
            var pa = Proxy(sa, poseA, default);
            foreach (var sb in shapesB)
            {
                if (!ReferenceEquals(ColliderFromShape(sb), b)) continue;
                var pb = Proxy(sb, poseB, default);
                var result = Separation(ref pa, ref pb);
                if (!best.IsValid || result.Distance < best.Distance) best = result;
            }
        }
        return best;
    }

    private static ColliderDistance2D Separation(ref B2ShapeProxy a, ref B2ShapeProxy b)
    {
        var identity = new B2Transform { q = B2MathFunction.b2MakeRot(0) };
        var input = new B2DistanceInput { proxyA = a, proxyB = b, transformA = identity, transformB = identity };
        B2SimplexCache cache = default;
        var d = B2Distances.b2ShapeDistance(ref input, ref cache, default, 0);
        Float2 normal, pointA;
        float distance = d.distance - a.radius - b.radius;
        if (d.distance > 1e-6f)
        {
            normal = new Float2(d.pointA.X - d.pointB.X, d.pointA.Y - d.pointB.Y) / d.distance;
            pointA = new Float2(d.pointA.X, d.pointA.Y) - normal * a.radius;
        }
        else
        {
            // GJK reports zero when the convex cores intersect. Find the shallowest separating axis.
            normal = new Float2(1, 0);
            float depth = float.PositiveInfinity;
            TestAxes(ref a, ref a, ref b, ref depth, ref normal);
            TestAxes(ref b, ref a, ref b, ref depth, ref normal);
            if (float.IsFinite(depth)) distance -= depth;
            Project(ref a, normal, out float minA, out _);
            var witness = new Float2(d.pointA.X, d.pointA.Y);
            pointA = witness + normal * (minA - a.radius - Dot(witness, normal));
        }
        return new ColliderDistance2D { IsValid = true, PointA = pointA, PointB = pointA - normal * distance,
            Normal = normal, Distance = distance };
    }

    private static float Dot(Float2 a, Float2 b) => a.X * b.X + a.Y * b.Y;

    private static void Project(ref B2ShapeProxy proxy, Float2 axis, out float min, out float max)
    {
        min = float.PositiveInfinity;
        max = float.NegativeInfinity;
        for (int i = 0; i < proxy.count; i++)
        {
            var p = proxy.points[i];
            float v = p.X * axis.X + p.Y * axis.Y;
            min = MathF.Min(min, v);
            max = MathF.Max(max, v);
        }
    }

    private static void TestAxes(ref B2ShapeProxy edges, ref B2ShapeProxy a, ref B2ShapeProxy b,
        ref float depth, ref Float2 normal)
    {
        for (int i = 0; i < edges.count; i++)
        {
            var p = edges.points[i];
            var q = edges.points[(i + 1) % edges.count];
            var n = new Float2(q.Y - p.Y, p.X - q.X);
            float length = MathF.Sqrt(Dot(n, n));
            if (length <= 1e-6f) continue;
            n /= length;
            Project(ref a, n, out float minA, out float maxA);
            Project(ref b, n, out float minB, out float maxB);
            if (maxB - minA < depth) { depth = maxB - minA; normal = n; }
            if (maxA - minB < depth) { depth = maxA - minB; normal = -n; }
        }
    }

    public int CapsuleCast(Float2 origin, Float2 size, CapsuleDirection2D capsuleDirection, float angleDegrees,
        Float2 direction, float distance, Span<RaycastHit2D> results, LayerMask layerMask,
        QueryTriggerInteraction triggerInteraction = QueryTriggerInteraction.UseGlobal)
    {
        return CapsuleCast(origin, size, capsuleDirection, angleDegrees, direction, distance, results,
            QueryFilter(layerMask, triggerInteraction));
    }

    public int CapsuleCast(Float2 origin, Float2 size, CapsuleDirection2D capsuleDirection, float angleDegrees,
        Float2 direction, float distance, Span<RaycastHit2D> results, ContactFilter2D filter)
    {
        if (float.IsPositiveInfinity(distance)) distance = 100_000;
        if (results.IsEmpty || !(size.X > 0 && size.Y > 0 && distance > 0) || !PrepareQuery()
            || !TryMakeTranslation(direction, distance, out var translation)) return 0;
        bool vertical = capsuleDirection == CapsuleDirection2D.Vertical;
        float r = (vertical ? size.X : size.Y) * .5f;
        float half = MathF.Max(0, (vertical ? size.Y : size.X) * .5f - r);
        var (sin, cos) = MathF.SinCos(angleDegrees * Maths.Deg2Rad);
        float dx = (vertical ? -sin : cos) * half, dy = (vertical ? cos : sin) * half;
        var proxy = B2Distances.b2MakeProxy(new B2Vec2(origin.X - dx, origin.Y - dy),
            new B2Vec2(origin.X + dx, origin.Y + dy), half > 0 ? 2 : 1, r);
        _rayHits.Clear();
        _sweep = new Sweep { Filter = filter, Length = distance };
        CastProxy(ref proxy, translation);
        _sweep = default;
        return CopySortedRayHits(results);
    }

    internal int Cast(B2BodyId body, Collider2D? only, Float2 direction, float distance,
        Span<RaycastHit2D> results, ContactFilter2D? filter, bool ignoreSiblings)
    {
        if (float.IsPositiveInfinity(distance)) distance = 100_000;
        if (results.IsEmpty || !(distance > 0) || !PrepareQuery()
            || !TryMakeTranslation(direction, distance, out var translation)) return 0;
        var shapes = Shapes(body, ref _sourceShapes);
        if (shapes.IsEmpty) return 0;
        _rayHits.Clear();
        _sweep = new Sweep { Filter = filter ?? new ContactFilter2D { UseTriggers = ShouldHitTriggers(QueryTriggerInteraction.UseGlobal) },
            IgnoreBody = ignoreSiblings ? body : default, UseMatrix = !filter.HasValue, Length = distance };
        SweepShapes(shapes, B2Bodies.b2Body_GetTransform(body), default, translation, only);
        _sweep = default;
        return CopySortedRayHits(results);
    }

    private struct Sweep
    {
        public ContactFilter2D Filter;
        public B2BodyId IgnoreBody;
        public Collider2D? Source;
        public bool UseMatrix, Moving, DropThrough;
        public float Length;
        public B2Vec2 Velocity;
        public RaycastHit2D Nearest;
        public B2ShapeProxy InitialProxy;
        public float Recovery;
    }

    private Sweep _sweep;
    private static readonly b2CastResultFcn SweepCallback = OnSweepHit;

    private void SweepShapes(ReadOnlySpan<B2ShapeId> shapes, in B2Transform pose, Float2 offset,
        B2Vec2 translation, Collider2D? only)
    {
        foreach (var id in shapes)
        {
            var source = ColliderFromShape(id);
            if (source == null || (only != null && !ReferenceEquals(source, only))
                || (_sweep.Moving && source.IsTrigger)) continue;
            _sweep.Source = source;
            var proxy = Proxy(id, pose, offset);
            CastProxy(ref proxy, translation);
        }
    }

    private void CastProxy(ref B2ShapeProxy proxy, B2Vec2 translation)
    {
        var query = B2Types.b2DefaultQueryFilter();
        // Box2D shape casts deliberately skip initial overlaps, including flush faces.
        // Query the starting pose within linear slop and reject contacts moving apart.
        if (_sweep.Moving)
        {
            _sweep.InitialProxy = proxy;
            var inflated = proxy;
            inflated.radius += .005f;
            B2Worlds.b2World_OverlapShape(_worldId, ref inflated, in query, InitialContactCallback, this);
            if (_sweep.Nearest.Hit && _sweep.Nearest.Fraction == 0) return;
        }
        B2Worlds.b2World_CastShape(_worldId, ref proxy, translation, in query, SweepCallback, this);
    }

    private static readonly b2OverlapResultFcn InitialContactCallback = OnInitialContact;

    private static bool OnInitialContact(B2ShapeId id, object context)
    {
        var world = (PhysicsWorld2D)context;
        ref var sweep = ref world._sweep;
        var body = B2Shapes.b2Shape_GetBody(id);
        if (body == sweep.IgnoreBody || B2Shapes.b2Shape_IsSensor(id)) return true;
        var target = world.Proxy(id, B2Bodies.b2Body_GetTransform(body), default);
        var separation = Separation(ref sweep.InitialProxy, ref target);
        if (separation.Distance > .0051f) return true;
        if (separation.Distance < -.025f && ColliderFromShape(id)?.IsOneWayShape(id.index1) == true)
            return true;
        var p = separation.PointB;
        var n = separation.Normal;
        if (OnSweepHit(id, new B2Vec2(p.X, p.Y), new B2Vec2(n.X, n.Y), 0, context) == 0)
        {
            sweep.Recovery = MathF.Max(0, -separation.Distance);
            return false;
        }
        return true;
    }

    private static float OnSweepHit(B2ShapeId id, B2Vec2 point, B2Vec2 normal, float fraction, object context)
    {
        ref var sweep = ref ((PhysicsWorld2D)context)._sweep;
        var target = ColliderFromShape(id);
        if ((!sweep.Filter.UseTriggers && B2Shapes.b2Shape_IsSensor(id)) ||
            target == null || ReferenceEquals(target, sweep.Source) || target.ActiveBodyId == sweep.IgnoreBody
            || !sweep.Filter.Accepts(target) || !sweep.Filter.AcceptsNormal(new Float2(normal.X, normal.Y))) return 1;
        if (sweep.UseMatrix && sweep.Source != null &&
            !CollisionMatrix.GetLayerCollision(sweep.Source.GameObject.LayerIndex, target.GameObject.LayerIndex)) return 1;
        if (!sweep.Moving)
        {
            ((PhysicsWorld2D)context)._rayHits.Add(MakeHit(id, point, normal, fraction, sweep.Length));
            return 1;
        }
        if (sweep.Nearest.Hit && fraction >= sweep.Nearest.Fraction) return sweep.Nearest.Fraction;
        if (normal.X * sweep.Velocity.X + normal.Y * sweep.Velocity.Y >= -1e-6f) return 1;
        if (target.PlatformEffector is { } effector &&
            !effector.ShouldCollide(target, sweep.Source!, normal, B2Bodies.b2Body_GetLinearVelocity(target.ActiveBodyId), sweep.Velocity))
            return 1;
        if (target.IsOneWayShape(id.index1))
        {
            if (sweep.DropThrough) return 1;
            if (target.PlatformEffector == null)
            {
                var (sin, cos) = MathF.SinCos(target.Transform.EulerAngles.Z * Maths.Deg2Rad);
                if (normal.Y * cos - normal.X * sin < .01f ||
                    sweep.Velocity.Y * cos - sweep.Velocity.X * sin > .05f) return 1;
            }
        }
        sweep.Nearest = MakeHit(id, point, normal, fraction, sweep.Length);
        return fraction;
    }

    // A scene may have thousands of unrelated contacts. Fetch only the source body's manifolds.
    private B2ContactData[] _contactScratch = new B2ContactData[8];

    internal int Contacts(Collider2D? source, Rigidbody2D? body, Collider2D? other,
        ContactFilter2D filter, Span<ContactPoint2D> results, bool touching)
    {
        if (!touching && results.IsEmpty) return 0;
        var id = source != null ? source.ActiveBodyId : body!.BodyId;
        if (!B2Worlds.b2Body_IsValid(id)) return 0;
        int capacity = B2Bodies.b2Body_GetContactCapacity(id);
        if (capacity > _contactScratch.Length)
            Array.Resize(ref _contactScratch, Math.Max(capacity, _contactScratch.Length * 2));
        int count = capacity == 0 ? 0 : B2Bodies.b2Body_GetContactData(id, _contactScratch, capacity);
        int written = 0;
        for (int i = 0; i < count; i++)
        {
            ref var data = ref _contactScratch[i];
            if (ColliderFromShape(data.shapeIdA) is not { IsDisposed: false } a ||
                ColliderFromShape(data.shapeIdB) is not { IsDisposed: false } b) continue;
            bool reverse = !MatchesSource(a, source, body);
            if (reverse && !MatchesSource(b, source, body)) continue;
            var target = reverse ? a : b;
            if ((other != null && !ReferenceEquals(other, target)) || !filter.Accepts(target)) continue;
            if (touching && !filter.UseNormalAngle) return 1;
            var pair = new Collision2D { Collider = reverse ? b : a, OtherCollider = target };
            var collision = WithManifold(pair, reverse ? data.shapeIdB : data.shapeIdA, data);
            if (!filter.AcceptsNormal(collision.Normal)) continue;
            if (touching) return 1;
            written += collision.GetContacts(results[written..]);
            if (written >= results.Length) break;
        }
        if (touching && filter.UseTriggers && !filter.UseNormalAngle)
        {
            for (int i = 0; i < _activeSensorCount; i++)
            {
                ref var p = ref _activeSensors[i];
                if (p.Sensor is not { IsDisposed: false } a || p.Visitor is not { IsDisposed: false } b) continue;
                bool reverse = !MatchesSource(a, source, body);
                if (reverse && !MatchesSource(b, source, body)) continue;
                var target = reverse ? a : b;
                if ((other == null || ReferenceEquals(other, target)) && filter.Accepts(target)
                    && B2Worlds.b2Shape_IsValid(p.SensorShape) && B2Worlds.b2Shape_IsValid(p.VisitorShape)) return 1;
            }
        }
        return written;
    }

    private static bool MatchesSource(Collider2D c, Collider2D? source, Rigidbody2D? body)
        => source != null ? ReferenceEquals(source, c) : ReferenceEquals(body, c.AttachedBody);
}
