// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using Box2D.NET;

using XEngine.Echo;
using XEngine.Vector;

namespace XEngine.Runtime;

[AddComponentMenu("Physics 2D/Polygon Collider 2D")]
[ComponentIcon("\uf0c8")]
public sealed class PolygonCollider2D : Collider2D
{
    [SerializeField] private Float2[] points =
    [
        new Float2(-0.5f, -0.5f),
        new Float2(0.5f, -0.5f),
        new Float2(0.5f, 0.5f),
        new Float2(-0.5f, 0.5f)
    ];

    // Optional multi-path storage (null for single-path colliders to keep serialized scenes compact).
    [SerializeField] private List<Float2[]>? paths;

    private B2ShapeId[] _shapes = new B2ShapeId[4];
    private int _shapeCount;

    /// <summary>
    /// Local-space vertices of path 0. Concave polygons and polygons with more than 8 vertices
    /// are automatically decomposed into Box2D convex hulls.
    /// </summary>
    public Float2[] Points
    {
        get => points;
        set
        {
            points = value ?? [];
            if (paths != null && paths.Count > 0)
                paths[0] = points;
            OnValidate();
            GetComponentInParent<CompositeCollider2D>()?.OnValidate();
        }
    }

    /// <summary>Number of polygon paths defined on this collider.</summary>
    public int PathCount
    {
        get => paths != null && paths.Count > 0 ? paths.Count : (points != null && points.Length > 0 ? 1 : 0);
        set
        {
            int target = Maths.Max(0, value);
            if (target == 0)
            {
                paths = null;
                points = [];
            }
            else if (target == 1)
            {
                if (paths != null && paths.Count > 0)
                    points = paths[0] ?? [];
                paths = null;
            }
            else
            {
                paths ??= points != null && points.Length > 0 ? [points] : [];
                while (paths.Count < target)
                    paths.Add([]);
                while (paths.Count > target)
                    paths.RemoveAt(paths.Count - 1);
                points = paths[0] ?? [];
            }
            OnValidate();
            GetComponentInParent<CompositeCollider2D>()?.OnValidate();
        }
    }

    /// <summary>Number of Box2D convex shapes created from the decomposed polygon paths.</summary>
    public int ShapeCount => _shapeCount;

    public Float2[] GetPath(int index)
    {
        if (paths != null && paths.Count > 0)
            return paths[index];
        if (index == 0)
            return points ?? [];
        throw new ArgumentOutOfRangeException(nameof(index));
    }

    public void SetPath(int index, Float2[] path)
    {
        if (index < 0)
            throw new ArgumentOutOfRangeException(nameof(index));
        Float2[] safe = path ?? [];
        if (index == 0 && (paths == null || paths.Count <= 1))
        {
            points = safe;
            if (paths != null && paths.Count == 1)
                paths[0] = safe;
        }
        else
        {
            paths ??= points != null && points.Length > 0 ? [points] : [];
            while (paths.Count <= index)
                paths.Add([]);
            paths[index] = safe;
            if (index == 0)
                points = safe;
        }

        OnValidate();
        GetComponentInParent<CompositeCollider2D>()?.OnValidate();
    }

    public void SetPaths(IReadOnlyList<Float2[]> newPaths)
    {
        if (newPaths == null || newPaths.Count == 0)
        {
            paths = null;
            points = [];
        }
        else if (newPaths.Count == 1)
        {
            paths = null;
            points = newPaths[0] ?? [];
        }
        else
        {
            paths = new List<Float2[]>(newPaths.Count);
            for (int i = 0; i < newPaths.Count; i++)
                paths.Add(newPaths[i] ?? []);
            points = paths[0];
        }

        OnValidate();
        GetComponentInParent<CompositeCollider2D>()?.OnValidate();
    }

    protected override float ComputeDensity()
    {
        Rigidbody2D? rb = AttachedBody ?? GetComponent<Rigidbody2D>();
        float mass = rb != null ? rb.Mass : 1f;
        float area = ComputeArea();
        return mass / Maths.Max(area, 0.0001f);
    }

    protected override B2ShapeId CreateShape(B2BodyId bodyId, ref B2ShapeDef def)
    {
        _shapeCount = 0;
        int pathCount = PathCount;
        if (pathCount <= 0)
            return default;

        var decomposed = new List<List<Float2>>(4);
        Span<B2Vec2> hullInput = stackalloc B2Vec2[PolygonDecomposer2D.MaxConvexVertices];

        for (int p = 0; p < pathCount; p++)
        {
            Float2[] path = GetPath(p);
            if (path == null || path.Length < 3)
                continue;

            var bodyLocalPts = new Float2[path.Length];
            for (int i = 0; i < path.Length; i++)
                bodyLocalPts[i] = LocalPointToBodyLocal(path[i] + Offset);

            decomposed.Clear();
            PolygonDecomposer2D.Decompose(bodyLocalPts, decomposed);

            for (int h = 0; h < decomposed.Count; h++)
            {
                List<Float2> convex = decomposed[h];
                int count = Maths.Min(convex.Count, PolygonDecomposer2D.MaxConvexVertices);
                if (count < 3)
                    continue;

                for (int k = 0; k < count; k++)
                    hullInput[k] = new B2Vec2(convex[k].X, convex[k].Y);

                B2Hull hull = B2Hulls.b2ComputeHull(hullInput, count);
                if (hull.count < 3)
                    continue;

                B2Polygon polygon = B2Geometries.b2MakePolygon(ref hull, 0f);
                B2ShapeId id = B2Shapes.b2CreatePolygonShape(bodyId, ref def, ref polygon);
                if (!B2Worlds.b2Shape_IsValid(id))
                    continue;

                ConfigureShapeEvents(id, def.enablePreSolveEvents);
                AddShape(id);
            }
        }

        return _shapeCount > 0 ? _shapes[0] : default;
    }

    protected override void DestroyCreatedShapes()
    {
        for (int i = 0; i < _shapeCount; i++)
        {
            if (B2Worlds.b2Shape_IsValid(_shapes[i]))
                B2Shapes.b2DestroyShape(_shapes[i], updateBodyMass: true);
            _shapes[i] = default;
        }

        _shapeCount = 0;
        ClearShapeId();
    }

    public override void DrawGizmosSelected()
    {
        int pathCount = PathCount;
        if (pathCount <= 0)
            return;

        if (!TryPushColliderGizmoMatrix())
            return;

        Color color = GizmoColor;
        for (int p = 0; p < pathCount; p++)
        {
            Float2[] path = GetPath(p);
            if (path == null || path.Length < 2)
                continue;

            int n = path.Length;
            for (int i = 0; i < n; i++)
            {
                Float2 a = path[i] + Offset;
                Float2 b = path[(i + 1) % n] + Offset;
                Debug.DrawLine(new Float3(a.X, a.Y, 0f), new Float3(b.X, b.Y, 0f), color);
            }
        }
        Debug.PopMatrix();
    }

    internal float ComputeArea()
    {
        int pathCount = PathCount;
        if (pathCount <= 0)
            return 0f;

        Float3 scale = Transform != null ? Transform.LossyScale : Float3.One;
        float total = 0f;
        for (int p = 0; p < pathCount; p++)
        {
            Float2[] path = GetPath(p);
            if (path == null || path.Length < 3)
                continue;

            float area = 0f;
            int n = path.Length;
            for (int i = 0; i < n; i++)
            {
                Float2 a = path[i];
                Float2 b = path[(i + 1) % n];
                area += (a.X * scale.X) * (b.Y * scale.Y) - (b.X * scale.X) * (a.Y * scale.Y);
            }
            total += Maths.Abs(area) * 0.5f;
        }
        return total;
    }

    private void AddShape(B2ShapeId id)
    {
        if (_shapeCount >= _shapes.Length)
            Array.Resize(ref _shapes, _shapes.Length * 2);
        _shapes[_shapeCount++] = id;
    }
}
