using System;
using System.Collections.Generic;
using System.Linq;
using Jitter2;
using Jitter2.Collision;
using Jitter2.Collision.Shapes;
using Jitter2.DataStructures;
using Jitter2.Dynamics;
using Jitter2.LinearMath;

namespace XEngine.Ecs.Physics;

/// <summary>
/// Production Jitter2 backend for the ECS physics bridge:
/// - Skips redundant BVH updates on unchanged static bodies.
/// - Steps Jitter2 multi-threaded when active dynamic body count exceeds threshold.
/// - Collects contacts only from active rigid bodies (zero work for sleeping/static bodies).
/// - Uses zero-allocation O(log N) <see cref="DynamicTree.Query{TSink}"/> BVH traversal for
///   multi-hit Raycast, OverlapSphere, OverlapBox, and OverlapCapsule queries.
/// </summary>
public sealed class Jitter2EcsPhysicsBackend : IEcsPhysicsBackend, IEcsPhysicsBatchBackend, IEcsPhysicsBatchReadBackend,
    IEcsPhysicsMetadataBackend, IEcsPhysicsQueryBackend, IEcsPhysicsShapeQueryBackend,
    IEcsPhysicsBackendEventSource, IEcsPhysicsBackendTriggerEventSource, IDisposable
{
    private readonly Jitter2.World _world;
    private readonly Dictionary<int, RigidBody> _bodies = new();
    private readonly Dictionary<RigidBody, int> _bodyIds = new();
    private readonly Dictionary<int, RigidBodyShape[]> _shapes = new();
    private readonly Dictionary<int, PhysicsGeometry> _geometries = new();
    private readonly Dictionary<int, PhysicsCollider> _colliders = new();
    private readonly Dictionary<int, PhysicsMaterial> _materials = new();
    private readonly Dictionary<int, PhysicsLayerFilter> _layerFilters = new();
    private PhysicsBackendContactEvent[] _contactEvents = Array.Empty<PhysicsBackendContactEvent>();
    private int _contactEventCount;
    private PhysicsBackendTriggerEvent[] _triggerEvents = Array.Empty<PhysicsBackendTriggerEvent>();
    private readonly HashSet<Arbiter> _seenArbiters = new();
    private readonly HashSet<int> _querySeenBodyIds = new();
    private int _triggerEventCount;
    private int _nextId;
    private int _nextGeometryId;
    private bool _disposed;

    public Jitter2EcsPhysicsBackend(Jitter2.World? world = null)
    {
        _world = world ?? new Jitter2.World();
        _world.BroadPhaseFilter = new EcsLayerFilter();
        _world.DynamicTree.Filter = StaticAwareDynamicTreeFilter;
    }

    private static bool StaticAwareDynamicTreeFilter(IDynamicTreeProxy proxyA, IDynamicTreeProxy proxyB)
    {
        if (proxyA is RigidBodyShape shapeA && proxyB is RigidBodyShape shapeB)
        {
            if (shapeA.RigidBody == shapeB.RigidBody) return false;
            if (shapeA.RigidBody.MotionType == MotionType.Static &&
                shapeB.RigidBody.MotionType == MotionType.Static &&
                !shapeA.IsSensor && !shapeB.IsSensor)
                return false;
        }
        return true;
    }

    public Jitter2.World JitterWorld => _world;
    public bool UseMultiThreading { get; set; } = true;
    public int BodyCount => _bodies.Count;
    public int ShapeCount => _shapes.Values.Sum(static shapes => shapes.Length);
    public int GeometryCount => _geometries.Count;
    public int LayerFilterCount => _layerFilters.Count;
    public int BackendEventCount => _contactEventCount;
    public int BackendTriggerEventCount => _triggerEventCount;
    public int BatchWriteCallCount { get; private set; }
    public int BatchReadCallCount { get; private set; }

    public int CreateBody(in PhysicsBody body)
    {
        ThrowIfDisposed();
        RigidBody rigidBody = _world.CreateRigidBody();
        rigidBody.Position = new JVector(body.Position.X, body.Position.Y, body.Position.Z);
        rigidBody.Orientation = ToJQuaternion(body.Rotation);
        rigidBody.MotionType = body.IsStatic ? MotionType.Static : MotionType.Dynamic;
        rigidBody.AffectedByGravity = !body.IsStatic;
        if (body.IsStatic)
        {
            // Immediately sleep the newly created static island so subsequent AddShapes registers
            // inactive BVH proxies and avoids 2-frame CheckDeactivation / inactivateIslands churn.
            _world.ForceSleepIsland(rigidBody.Island);
        }
        else
        {
            rigidBody.SetMassInertia(MathF.Max(0.001f, body.Mass));
            rigidBody.Velocity = new JVector(body.LinearVelocity.X, body.LinearVelocity.Y, body.LinearVelocity.Z);
            rigidBody.AngularVelocity = new JVector(body.AngularVelocity.X, body.AngularVelocity.Y, body.AngularVelocity.Z);
        }
        int id = ++_nextId;
        _bodies.Add(id, rigidBody);
        _bodyIds.Add(rigidBody, id);
        return id;
    }

    public int RegisterConvexGeometry(ReadOnlySpan<XEngine.Vector.Float3> vertices)
    {
        if (vertices.Length < 4) throw new ArgumentException("Convex geometry needs at least four vertices.", nameof(vertices));
        return RegisterGeometry(vertices, ReadOnlySpan<int>.Empty, isMesh: false);
    }

    public int RegisterMeshGeometry(ReadOnlySpan<XEngine.Vector.Float3> vertices, ReadOnlySpan<int> indices)
    {
        if (vertices.Length < 3) throw new ArgumentException("Mesh geometry needs at least three vertices.", nameof(vertices));
        if (indices.Length == 0 || indices.Length % 3 != 0) throw new ArgumentException("Mesh indices must contain complete triangles.", nameof(indices));
        return RegisterGeometry(vertices, indices, isMesh: true);
    }

    public bool ReleaseGeometry(int geometryId) => _geometries.Remove(geometryId);

    public void DestroyBody(int backendId)
    {
        if (_bodies.Remove(backendId, out RigidBody? body))
        {
            _shapes.Remove(backendId);
            _colliders.Remove(backendId);
            _materials.Remove(backendId);
            _layerFilters.Remove(backendId);
            _bodyIds.Remove(body);
            _world.Remove(body);
        }
    }

    public void WriteBody(int backendId, in PhysicsBody body)
    {
        ThrowIfDisposed();
        if (!_bodies.TryGetValue(backendId, out RigidBody? rigidBody)) return;
        var pos = new JVector(body.Position.X, body.Position.Y, body.Position.Z);
        JQuaternion ori = ToJQuaternion(body.Rotation);
        if (rigidBody.MotionType == MotionType.Static)
        {
            // Avoid unnecessary BVH re-insertion on unchanged static bodies.
            if (rigidBody.Position != pos) rigidBody.Position = pos;
            if (rigidBody.Orientation != ori) rigidBody.Orientation = ori;
            return;
        }
        rigidBody.Position = pos;
        rigidBody.Orientation = ori;
        rigidBody.Velocity = new JVector(body.LinearVelocity.X, body.LinearVelocity.Y, body.LinearVelocity.Z);
        rigidBody.AngularVelocity = new JVector(body.AngularVelocity.X, body.AngularVelocity.Y, body.AngularVelocity.Z);
    }

    public void WriteBodies(ReadOnlySpan<int> backendIds, ReadOnlySpan<PhysicsBody> bodies)
    {
        ThrowIfDisposed();
        if (backendIds.Length != bodies.Length) throw new ArgumentException("Body id and body spans must have the same length.");
        BatchWriteCallCount++;
        for (int i = 0; i < backendIds.Length; i++) WriteBody(backendIds[i], bodies[i]);
    }

    public void ReadBodies(ReadOnlySpan<int> backendIds, Span<PhysicsPose> poses)
    {
        ThrowIfDisposed();
        if (backendIds.Length != poses.Length) throw new ArgumentException("Body id and pose spans must have the same length.");
        BatchReadCallCount++;
        for (int i = 0; i < backendIds.Length; i++)
            poses[i] = TryReadBody(backendIds[i], out PhysicsPose pose) ? pose : default;
    }

    public void Step(float fixedDeltaTime)
    {
        ThrowIfDisposed();
        if (fixedDeltaTime < 0 || float.IsNaN(fixedDeltaTime) || float.IsInfinity(fixedDeltaTime))
            throw new ArgumentOutOfRangeException(nameof(fixedDeltaTime));

        bool mt = UseMultiThreading && _world.RigidBodies.Active.Length >= 64;
        _world.Step(fixedDeltaTime, multiThread: mt);
        CollectContactEvents();
        CollectTriggerEvents();
    }

    public bool TryReadBody(int backendId, out PhysicsPose pose)
    {
        if (_bodies.TryGetValue(backendId, out RigidBody? rigidBody))
        {
            JVector position = rigidBody.Position;
            JVector velocity = rigidBody.Velocity;
            JQuaternion orientation = rigidBody.Orientation;
            JVector angular = rigidBody.AngularVelocity;
            pose = new PhysicsPose(
                new XEngine.Vector.Float3((float)position.X, (float)position.Y, (float)position.Z),
                new XEngine.Vector.Float3((float)velocity.X, (float)velocity.Y, (float)velocity.Z),
                new XEngine.Vector.Float4((float)orientation.X, (float)orientation.Y, (float)orientation.Z, (float)orientation.W),
                new XEngine.Vector.Float3((float)angular.X, (float)angular.Y, (float)angular.Z));
            return true;
        }
        pose = default;
        return false;
    }

    public void SetCollider(int backendId, in PhysicsCollider collider)
    {
        ThrowIfDisposed();
        if (!_bodies.TryGetValue(backendId, out RigidBody? body)) return;
        if (_colliders.TryGetValue(backendId, out PhysicsCollider previous) && previous.Equals(collider)) return;

        if (collider.Shape == PhysicsShapeType.Mesh && body.MotionType != MotionType.Static)
            throw new InvalidOperationException("Triangle mesh colliders must be attached to static bodies.");
        RigidBodyShape[] shapes = CreateShapes(collider);
        foreach (RigidBodyShape shape in shapes)
        {
            shape.IsSensor = collider.IsTrigger;
            shape.ReportsPairEvents = collider.IsTrigger;
        }
        body.ClearShapes(MassInertiaUpdateMode.Preserve);
        body.AddShapes(shapes, collider.Shape == PhysicsShapeType.Mesh
            ? MassInertiaUpdateMode.Preserve
            : MassInertiaUpdateMode.Update);
        if (body.MotionType == MotionType.Static)
        {
            foreach (RigidBodyShape shape in shapes)
                _world.DynamicTree.DeactivateProxy(shape);
        }
        _shapes[backendId] = shapes;
        _colliders[backendId] = collider;
        if (_materials.TryGetValue(backendId, out PhysicsMaterial material))
            foreach (RigidBodyShape shape in shapes) ApplyMaterial(shape, material);
        if (_layerFilters.TryGetValue(backendId, out PhysicsLayerFilter filter))
            foreach (RigidBodyShape shape in shapes) ApplyLayerFilter(shape, filter);
    }

    public void SetMaterial(int backendId, in PhysicsMaterial material)
    {
        ThrowIfDisposed();
        _materials[backendId] = material;
        if (_shapes.TryGetValue(backendId, out RigidBodyShape[]? shapes))
            foreach (RigidBodyShape shape in shapes) ApplyMaterial(shape, material);
    }

    public void SetLayerFilter(int backendId, in PhysicsLayerFilter filter)
    {
        ThrowIfDisposed();
        _layerFilters[backendId] = filter;
        if (_shapes.TryGetValue(backendId, out RigidBodyShape[]? shapes))
            foreach (RigidBodyShape shape in shapes) ApplyLayerFilter(shape, filter);
    }

    public void CopyBackendEvents(Span<PhysicsBackendContactEvent> destination)
    {
        if (destination.Length < _contactEventCount) throw new ArgumentException("Destination is too small.", nameof(destination));
        _contactEvents.AsSpan(0, _contactEventCount).CopyTo(destination);
    }

    public void CopyBackendTriggerEvents(Span<PhysicsBackendTriggerEvent> destination)
    {
        if (destination.Length < _triggerEventCount) throw new ArgumentException("Destination is too small.", nameof(destination));
        _triggerEvents.AsSpan(0, _triggerEventCount).CopyTo(destination);
    }

    // --- O(log N) Zero-Allocation BVH DynamicTree Queries ---

    private unsafe struct RayBvhSink : ISink<IDynamicTreeProxy>
    {
        public Jitter2EcsPhysicsBackend Owner;
        public JVector Origin;
        public JVector Direction;
        public float MaxDistance;
        public PhysicsRaycastHitBackend* Hits;
        public int Capacity;
        public int Count;

        public void Add(in IDynamicTreeProxy proxy)
        {
            if (Count >= Capacity) return;
            if (proxy is not RigidBodyShape shape || !Owner.TryResolveBackendId(shape, out int backendId)) return;
            if (!Owner._querySeenBodyIds.Add(backendId)) return;
            if (!shape.RayCast(in Origin, in Direction, out JVector hitNormal, out float distance)
                || distance < 0f || distance > MaxDistance)
                return;
            JVector pt = Origin + Direction * distance;
            Hits[Count++] = new PhysicsRaycastHitBackend(
                backendId,
                new XEngine.Vector.Float3((float)pt.X, (float)pt.Y, (float)pt.Z),
                new XEngine.Vector.Float3((float)hitNormal.X, (float)hitNormal.Y, (float)hitNormal.Z),
                distance);
        }
    }

    private unsafe struct AabbBvhSink : ISink<IDynamicTreeProxy>
    {
        public Jitter2EcsPhysicsBackend Owner;
        public int* BackendIds;
        public int Capacity;
        public int Count;
        public bool CheckSphere;
        public XEngine.Vector.Float3 SphereCenter;
        public float SphereRadiusSquared;

        public void Add(in IDynamicTreeProxy proxy)
        {
            if (Count >= Capacity) return;
            if (proxy is not RigidBodyShape shape || !Owner.TryResolveBackendId(shape, out int backendId)) return;
            if (!Owner._querySeenBodyIds.Add(backendId)) return;
            if (CheckSphere)
            {
                JBoundingBox bounds = shape.WorldBoundingBox;
                float cx = Math.Clamp(SphereCenter.X, (float)bounds.Min.X, (float)bounds.Max.X) - SphereCenter.X;
                float cy = Math.Clamp(SphereCenter.Y, (float)bounds.Min.Y, (float)bounds.Max.Y) - SphereCenter.Y;
                float cz = Math.Clamp(SphereCenter.Z, (float)bounds.Min.Z, (float)bounds.Max.Z) - SphereCenter.Z;
                if (cx * cx + cy * cy + cz * cz > SphereRadiusSquared) return;
            }
            BackendIds[Count++] = backendId;
        }
    }

    public unsafe int Raycast(in PhysicsRay ray, Span<PhysicsRaycastHitBackend> hits)
    {
        ThrowIfDisposed();
        if (hits.Length == 0) return 0;
        if (!float.IsFinite(ray.MaxDistance) || ray.MaxDistance <= 0) return 0;
        if (!IsFinite(ray.Origin) || !IsFinite(ray.Direction)) return 0;

        float directionLengthSquared = XEngine.Vector.Float3.LengthSquared(ray.Direction);
        if (!float.IsFinite(directionLengthSquared) || directionLengthSquared <= 1e-12f) return 0;
        float inverseLength = 1f / MathF.Sqrt(directionLengthSquared);
        var origin = new JVector(ray.Origin.X, ray.Origin.Y, ray.Origin.Z);
        var direction = new JVector(ray.Direction.X * inverseLength, ray.Direction.Y * inverseLength, ray.Direction.Z * inverseLength);

        if (hits.Length == 1)
        {
            if (!_world.DynamicTree.RayCast(origin, direction, ray.MaxDistance, AcceptAllRayProxy, AcceptAllRayHit,
                out IDynamicTreeProxy? proxy, out JVector normal, out float distance)) return 0;
            if (proxy is not RigidBodyShape shape || !TryResolveBackendId(shape, out int backendId)) return 0;
            WriteRaycastHit(hits, 0, backendId, origin + direction * distance, normal, distance);
            return 1;
        }

        _querySeenBodyIds.Clear();
        int count;
        fixed (PhysicsRaycastHitBackend* hitsPtr = hits)
        {
            var sink = new RayBvhSink
            {
                Owner = this,
                Origin = origin,
                Direction = direction,
                MaxDistance = ray.MaxDistance,
                Hits = hitsPtr,
                Capacity = hits.Length,
                Count = 0,
            };
            _world.DynamicTree.Query(ref sink, in origin, in direction);
            count = sink.Count;
        }

        for (int i = 1; i < count; i++)
        {
            PhysicsRaycastHitBackend value = hits[i];
            int j = i - 1;
            while (j >= 0 && (hits[j].Distance > value.Distance ||
                (hits[j].Distance == value.Distance && hits[j].BackendId > value.BackendId)))
            {
                hits[j + 1] = hits[j];
                j--;
            }
            hits[j + 1] = value;
        }
        return count;
    }

    public unsafe int OverlapSphere(XEngine.Vector.Float3 center, float radius, Span<int> backendIds)
    {
        ThrowIfDisposed();
        if (backendIds.Length == 0 || !float.IsFinite(radius) || radius < 0 || !IsFinite(center)) return 0;

        float radiusSquared = radius * radius;
        if (!float.IsFinite(radiusSquared)) return 0;

        var box = new JBoundingBox(
            new JVector(center.X - radius, center.Y - radius, center.Z - radius),
            new JVector(center.X + radius, center.Y + radius, center.Z + radius));

        _querySeenBodyIds.Clear();
        int count;
        fixed (int* ptr = backendIds)
        {
            var sink = new AabbBvhSink
            {
                Owner = this,
                BackendIds = ptr,
                Capacity = backendIds.Length,
                CheckSphere = true,
                SphereCenter = center,
                SphereRadiusSquared = radiusSquared,
            };
            _world.DynamicTree.Query(ref sink, in box);
            count = sink.Count;
        }
        SortInts(backendIds, count);
        return count;
    }

    public int OverlapBox(in PhysicsBoxQuery query, Span<int> backendIds)
    {
        ThrowIfDisposed();
        if (backendIds.Length == 0 || !IsFinite(query.Center) || !IsFiniteNonNegative(query.HalfExtents)) return 0;
        JQuaternion rotation = ToJQuaternion(query.Rotation);
        float xx = (float)(rotation.X * rotation.X), yy = (float)(rotation.Y * rotation.Y), zz = (float)(rotation.Z * rotation.Z);
        float xy = (float)(rotation.X * rotation.Y), xz = (float)(rotation.X * rotation.Z), yz = (float)(rotation.Y * rotation.Z);
        float wx = (float)(rotation.W * rotation.X), wy = (float)(rotation.W * rotation.Y), wz = (float)(rotation.W * rotation.Z);
        float ex = MathF.Abs(1 - 2 * (yy + zz)) * query.HalfExtents.X
            + MathF.Abs(2 * (xy - wz)) * query.HalfExtents.Y
            + MathF.Abs(2 * (xz + wy)) * query.HalfExtents.Z;
        float ey = MathF.Abs(2 * (xy + wz)) * query.HalfExtents.X
            + MathF.Abs(1 - 2 * (xx + zz)) * query.HalfExtents.Y
            + MathF.Abs(2 * (yz - wx)) * query.HalfExtents.Z;
        float ez = MathF.Abs(2 * (xz - wy)) * query.HalfExtents.X
            + MathF.Abs(2 * (yz + wx)) * query.HalfExtents.Y
            + MathF.Abs(1 - 2 * (xx + yy)) * query.HalfExtents.Z;
        var center = new JVector(query.Center.X, query.Center.Y, query.Center.Z);
        return CollectAabb(new JVector(center.X - ex, center.Y - ey, center.Z - ez),
            new JVector(center.X + ex, center.Y + ey, center.Z + ez), backendIds);
    }

    public int OverlapCapsule(in PhysicsCapsuleQuery query, Span<int> backendIds)
    {
        ThrowIfDisposed();
        if (backendIds.Length == 0 || !IsFinite(query.PointA) || !IsFinite(query.PointB) ||
            !float.IsFinite(query.Radius) || query.Radius < 0) return 0;
        float minX = MathF.Min(query.PointA.X, query.PointB.X) - query.Radius;
        float minY = MathF.Min(query.PointA.Y, query.PointB.Y) - query.Radius;
        float minZ = MathF.Min(query.PointA.Z, query.PointB.Z) - query.Radius;
        float maxX = MathF.Max(query.PointA.X, query.PointB.X) + query.Radius;
        float maxY = MathF.Max(query.PointA.Y, query.PointB.Y) + query.Radius;
        float maxZ = MathF.Max(query.PointA.Z, query.PointB.Z) + query.Radius;
        return CollectAabb(new JVector(minX, minY, minZ), new JVector(maxX, maxY, maxZ), backendIds);
    }

    public void Dispose()
    {
        if (_disposed) return;
        foreach (RigidBody body in _bodies.Values) _world.Remove(body);
        _bodies.Clear();
        _bodyIds.Clear();
        _shapes.Clear();
        _colliders.Clear();
        _materials.Clear();
        _layerFilters.Clear();
        _geometries.Clear();
        _contactEvents = Array.Empty<PhysicsBackendContactEvent>();
        _contactEventCount = 0;
        _triggerEvents = Array.Empty<PhysicsBackendTriggerEvent>();
        _triggerEventCount = 0;
        _world.Dispose();
        _disposed = true;
    }

    private RigidBodyShape[] CreateShapes(in PhysicsCollider collider)
    {
        return collider.Shape switch
        {
            PhysicsShapeType.Sphere => new RigidBodyShape[] { new SphereShape(Positive(collider.Radius, nameof(collider.Radius))) },
            PhysicsShapeType.Box => new RigidBodyShape[] { new BoxShape(PositiveComponents(collider.Size, nameof(collider.Size))) },
            PhysicsShapeType.Capsule => new RigidBodyShape[] { new CapsuleShape(Positive(collider.Radius, nameof(collider.Radius)), NonNegative(collider.Height, nameof(collider.Height))) },
            PhysicsShapeType.Convex => new RigidBodyShape[] { new PointCloudShape(GetGeometry(collider, isMesh: false).Vertices) },
            PhysicsShapeType.Mesh => CreateMeshShapes(GetGeometry(collider, isMesh: true)),
            _ => throw new ArgumentOutOfRangeException(nameof(collider), collider.Shape, "Unknown ECS physics shape.")
        };
    }

    private static RigidBodyShape[] CreateMeshShapes(PhysicsGeometry geometry)
    {
        var mesh = new TriangleMesh(geometry.Vertices, geometry.Indices);
        return TriangleShape.CreateAllShapes(mesh).Cast<RigidBodyShape>().ToArray();
    }

    private PhysicsGeometry GetGeometry(in PhysicsCollider collider, bool isMesh)
    {
        if (collider.GeometryId <= 0 || !_geometries.TryGetValue(collider.GeometryId, out PhysicsGeometry? geometry))
            throw new InvalidOperationException($"Physics geometry handle {collider.GeometryId} is not registered.");
        if (geometry.IsMesh != isMesh)
            throw new InvalidOperationException($"Physics geometry handle {collider.GeometryId} has the wrong geometry kind.");
        return geometry;
    }

    private int RegisterGeometry(ReadOnlySpan<XEngine.Vector.Float3> vertices, ReadOnlySpan<int> indices, bool isMesh)
    {
        var converted = new JVector[vertices.Length];
        for (int i = 0; i < vertices.Length; i++)
        {
            XEngine.Vector.Float3 vertex = vertices[i];
            if (!IsFinite(vertex)) throw new ArgumentException("Geometry vertices must be finite.", nameof(vertices));
            converted[i] = new JVector(vertex.X, vertex.Y, vertex.Z);
        }
        if (isMesh)
            for (int i = 0; i < indices.Length; i++)
                if ((uint)indices[i] >= (uint)vertices.Length)
                    throw new ArgumentException("Mesh index is outside the vertex buffer.", nameof(indices));
        int id = ++_nextGeometryId;
        _geometries.Add(id, new PhysicsGeometry(converted, indices.ToArray(), isMesh));
        return id;
    }

    private static void ApplyMaterial(RigidBodyShape shape, in PhysicsMaterial material)
    {
        if (material.Friction < 0 || float.IsNaN(material.Friction) || float.IsInfinity(material.Friction)) throw new ArgumentOutOfRangeException(nameof(material), "Friction must be finite and non-negative.");
        if (material.Restitution < 0 || material.Restitution > 1 || float.IsNaN(material.Restitution) || float.IsInfinity(material.Restitution)) throw new ArgumentOutOfRangeException(nameof(material), "Restitution must be finite and in [0, 1].");
        shape.Friction = material.Friction;
        shape.Restitution = material.Restitution;
    }

    private static void ApplyLayerFilter(RigidBodyShape shape, in PhysicsLayerFilter filter)
        => shape.Owner = new EcsShapeMetadata(filter);

    private static float Positive(float value, string name)
    {
        if (value <= 0 || float.IsNaN(value) || float.IsInfinity(value)) throw new ArgumentOutOfRangeException(name, "Value must be finite and positive.");
        return value;
    }

    private static float NonNegative(float value, string name)
    {
        if (value < 0 || float.IsNaN(value) || float.IsInfinity(value)) throw new ArgumentOutOfRangeException(name, "Value must be finite and non-negative.");
        return value;
    }

    private static JVector PositiveComponents(in XEngine.Vector.Float3 value, string name)
        => new(Positive(value.X, name), Positive(value.Y, name), Positive(value.Z, name));

    private static JQuaternion ToJQuaternion(in XEngine.Vector.Float4 value)
    {
        if (value.X == 0 && value.Y == 0 && value.Z == 0 && value.W == 0) return JQuaternion.Identity;
        var quaternion = new JQuaternion(value.X, value.Y, value.Z, value.W);
        return JQuaternion.Normalize(quaternion);
    }

    private void CollectContactEvents()
    {
        _contactEventCount = 0;
        // Only active (awake dynamic/kinematic) bodies can generate new contacts; static-only scenes do 0 work!
        ReadOnlySpan<RigidBody> activeBodies = _world.RigidBodies.Active;
        if (activeBodies.Length == 0) return;

        _seenArbiters.Clear();
        for (int i = 0; i < activeBodies.Length; i++)
        {
            RigidBody body = activeBodies[i];
            if (body.Contacts.Count == 0) continue;
            foreach (Arbiter arbiter in body.Contacts)
            {
                if (!_seenArbiters.Add(arbiter)) continue;
                ContactData data = arbiter.Handle.Data;
                AddContact(arbiter, data, data.Contact0, ContactData.MaskContact0);
                AddContact(arbiter, data, data.Contact1, ContactData.MaskContact1);
                AddContact(arbiter, data, data.Contact2, ContactData.MaskContact2);
                AddContact(arbiter, data, data.Contact3, ContactData.MaskContact3);
            }
        }
    }

    private void AddContact(Arbiter arbiter, ContactData data, ContactData.Contact contact, uint mask)
    {
        if ((data.UsageMask & mask) == 0) return;
        if (!_bodyIds.TryGetValue(arbiter.Body1, out int bodyA) || !_bodyIds.TryGetValue(arbiter.Body2, out int bodyB)) return;
        if (_contactEvents.Length == _contactEventCount) Array.Resize(ref _contactEvents, Math.Max(4, _contactEvents.Length * 2));
        JVector position = arbiter.Body1.Position + contact.RelativePosition1;
        JVector normal = contact.Normal;
        _contactEvents[_contactEventCount++] = new PhysicsBackendContactEvent(
            bodyA, bodyB,
            new XEngine.Vector.Float3((float)position.X, (float)position.Y, (float)position.Z),
            new XEngine.Vector.Float3((float)normal.X, (float)normal.Y, (float)normal.Z), 0);
    }

    private void CollectTriggerEvents()
    {
        _triggerEventCount = 0;
        if (_world.SensorOverlaps.Count == 0) return;
        foreach (SensorOverlap overlap in _world.SensorOverlaps)
        {
            if (!_bodyIds.TryGetValue(overlap.ShapeA.RigidBody, out int bodyA) ||
                !_bodyIds.TryGetValue(overlap.ShapeB.RigidBody, out int bodyB)) continue;
            if (_triggerEvents.Length == _triggerEventCount)
                Array.Resize(ref _triggerEvents, Math.Max(4, _triggerEvents.Length * 2));
            JVector a = overlap.ShapeA.RigidBody.Position;
            JVector b = overlap.ShapeB.RigidBody.Position;
            _triggerEvents[_triggerEventCount++] = new PhysicsBackendTriggerEvent(
                bodyA, bodyB,
                new XEngine.Vector.Float3((float)((a.X + b.X) * 0.5), (float)((a.Y + b.Y) * 0.5), (float)((a.Z + b.Z) * 0.5)),
                XEngine.Vector.Float3.Zero);
        }
    }

    private void ThrowIfDisposed() { if (_disposed) throw new ObjectDisposedException(nameof(Jitter2EcsPhysicsBackend)); }

    private static bool AcceptAllRayProxy(IDynamicTreeProxy proxy) => proxy is RigidBodyShape;
    private static bool AcceptAllRayHit(DynamicTree.RayCastResult result) => true;

    private unsafe int CollectAabb(in JVector min, in JVector max, Span<int> backendIds)
    {
        _querySeenBodyIds.Clear();
        JBoundingBox queryBounds = new(min, max);
        int count;
        fixed (int* ptr = backendIds)
        {
            var sink = new AabbBvhSink
            {
                Owner = this,
                BackendIds = ptr,
                Capacity = backendIds.Length,
                CheckSphere = false,
            };
            _world.DynamicTree.Query(ref sink, in queryBounds);
            count = sink.Count;
        }
        SortInts(backendIds, count);
        return count;
    }

    private static void SortInts(Span<int> values, int count)
    {
        for (int i = 1; i < count; i++)
        {
            int value = values[i];
            int j = i - 1;
            while (j >= 0 && values[j] > value)
            {
                values[j + 1] = values[j];
                j--;
            }
            values[j + 1] = value;
        }
    }

    private static bool IsFinite(in XEngine.Vector.Float3 value)
        => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    private static bool IsFiniteNonNegative(in XEngine.Vector.Float3 value)
        => IsFinite(value) && value.X >= 0 && value.Y >= 0 && value.Z >= 0;

    private static void WriteRaycastHit(Span<PhysicsRaycastHitBackend> hits, int index, int backendId,
        in JVector point, in JVector normal, float distance)
        => hits[index] = new PhysicsRaycastHitBackend(backendId,
            new XEngine.Vector.Float3(point.X, point.Y, point.Z),
            new XEngine.Vector.Float3(normal.X, normal.Y, normal.Z), distance);

    private bool TryResolveBackendId(RigidBodyShape shape, out int backendId)
    {
        if (_bodyIds.TryGetValue(shape.RigidBody, out backendId)) return true;
        foreach (var pair in _shapes)
        {
            RigidBodyShape[] shapes = pair.Value;
            for (int i = 0; i < shapes.Length; i++)
            {
                if (!ReferenceEquals(shapes[i], shape)) continue;
                backendId = pair.Key;
                return true;
            }
        }
        backendId = 0;
        return false;
    }

    private sealed class EcsShapeMetadata
    {
        public EcsShapeMetadata(PhysicsLayerFilter filter) => Filter = filter;
        public PhysicsLayerFilter Filter { get; }
    }

    private sealed class PhysicsGeometry
    {
        public PhysicsGeometry(JVector[] vertices, int[] indices, bool isMesh)
        {
            Vertices = vertices;
            Indices = indices;
            IsMesh = isMesh;
        }
        public JVector[] Vertices { get; }
        public int[] Indices { get; }
        public bool IsMesh { get; }
    }

    private sealed class EcsLayerFilter : IBroadPhaseFilter
    {
        public bool Filter(IDynamicTreeProxy proxyA, IDynamicTreeProxy proxyB)
        {
            if (proxyA is not RigidBodyShape shapeA || proxyB is not RigidBodyShape shapeB)
                return true;
            if (shapeA.Owner is not EcsShapeMetadata metadataA || shapeB.Owner is not EcsShapeMetadata metadataB)
                return true;

            PhysicsLayerFilter a = metadataA.Filter;
            PhysicsLayerFilter b = metadataB.Filter;
            if (a.GroupIndex != 0 && a.GroupIndex == b.GroupIndex)
                return a.GroupIndex > 0;
            return (a.BelongsTo & b.CollidesWith) != 0 && (b.BelongsTo & a.CollidesWith) != 0;
        }
    }
}
