// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using Box2D.NET;

using XEngine.Echo;
using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>
/// Polyline 2D collider made of connected line segments (or rounded capsules when
/// <see cref="EdgeRadius"/> &gt; 0). Ideal for terrain outlines, thin floors, and one-way platforms.
/// </summary>
[AddComponentMenu("Physics 2D/Edge Collider 2D")]
[ComponentIcon("\uf547")]
public sealed class EdgeCollider2D : Collider2D
{
    [SerializeField] private Float2[] points =
    [
        new Float2(-0.5f, 0f),
        new Float2(0.5f, 0f)
    ];

    [SerializeField] private float edgeRadius;

    private B2ShapeId[] _shapes = new B2ShapeId[4];
    private int _shapeCount;

    /// <summary>Local-space polyline vertices (at least 2 points for 1 edge).</summary>
    public Float2[] Points
    {
        get => points;
        set
        {
            points = value ?? [];
            OnValidate();
        }
    }

    /// <summary>Optional capsule thickness around each edge segment, in engine units (meters).</summary>
    public float EdgeRadius
    {
        get => edgeRadius;
        set
        {
            edgeRadius = Maths.Max(0f, value);
            OnValidate();
        }
    }

    public int PointCount => points?.Length ?? 0;
    public int EdgeCount => points != null && points.Length >= 2 ? points.Length - 1 : 0;
    public int ShapeCount => _shapeCount;

    protected override float ComputeDensity() => 0f;

    protected override B2ShapeId CreateShape(B2BodyId bodyId, ref B2ShapeDef def)
    {
        _shapeCount = 0;
        if (points == null || points.Length < 2)
            return default;

        Float3 scale = Transform != null ? Transform.LossyScale : Float3.One;
        float radiusScale = Maths.Max(Maths.Abs(scale.X), Maths.Abs(scale.Y));
        float worldRadius = edgeRadius * radiusScale;
        bool useCapsule = worldRadius > 0.001f;

        for (int i = 0; i < points.Length - 1; i++)
        {
            Float2 a = LocalPointToBodyLocal(points[i] + Offset);
            Float2 b = LocalPointToBodyLocal(points[i + 1] + Offset);
            float dx = b.X - a.X;
            float dy = b.Y - a.Y;
            if (dx * dx + dy * dy < 1e-10f)
                continue;

            B2ShapeId id;
            if (useCapsule)
            {
                var capsule = new B2Capsule(new B2Vec2(a.X, a.Y), new B2Vec2(b.X, b.Y), worldRadius);
                id = B2Shapes.b2CreateCapsuleShape(bodyId, ref def, ref capsule);
            }
            else
            {
                var segment = new B2Segment
                {
                    point1 = new B2Vec2(a.X, a.Y),
                    point2 = new B2Vec2(b.X, b.Y)
                };
                id = B2Shapes.b2CreateSegmentShape(bodyId, ref def, ref segment);
            }

            if (!B2Worlds.b2Shape_IsValid(id))
                continue;

            ConfigureShapeEvents(id, def.enablePreSolveEvents);
            AddShape(id);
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
        if (points == null || points.Length < 2)
            return;

        if (!TryPushColliderGizmoMatrix())
            return;

        Color color = GizmoColor;
        for (int i = 0; i < points.Length - 1; i++)
        {
            Float2 a = points[i] + Offset;
            Float2 b = points[i + 1] + Offset;
            Float3 pa = new(a.X, a.Y, 0f);
            Float3 pb = new(b.X, b.Y, 0f);
            if (edgeRadius > 0.001f)
                Debug.DrawWireCapsule(pa, pb, edgeRadius, color);
            else
                Debug.DrawLine(pa, pb, color);
        }
        Debug.PopMatrix();
    }

    private void AddShape(B2ShapeId id)
    {
        if (_shapeCount >= _shapes.Length)
            Array.Resize(ref _shapes, _shapes.Length * 2);
        _shapes[_shapeCount++] = id;
    }
}
