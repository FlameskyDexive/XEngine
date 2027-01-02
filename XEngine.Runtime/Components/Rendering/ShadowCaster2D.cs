// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Echo;
using XEngine.Runtime.Rendering;
using XEngine.Vector;

namespace XEngine.Runtime;

public enum ShadowShape2D { Box, Polygon, Sprite, Collider }

/// <summary>Local XY outlines. Nested paths alternate solid / hole regardless of winding.</summary>
[ExecuteAlways]
[AddComponentMenu("Rendering/Shadow Caster 2D")]
[ComponentIcon("\uf1ad")]
public sealed class ShadowCaster2D : MonoBehaviour
{
    [SerializeField] public ShadowShape2D Shape;
    [SerializeField, ShowIf(nameof(Shape), ShadowShape2D.Box)] public Float2 Size = new(1f, 1f);
    [SerializeField, ShowIf(nameof(Shape), ShadowShape2D.Polygon)]
    public Float2[] Points = [new(-.5f, -.5f), new(.5f, -.5f), new(.5f, .5f), new(-.5f, .5f)];
    [SerializeField, ShowIf(nameof(Shape), ShadowShape2D.Polygon)] public List<Float2[]> AdditionalPaths = [];
    [SerializeField] public bool CastsShadows = true;
    [SerializeField] public bool SelfShadows;
    [SerializeField] public RenderingLayerMask ShadowLayers = RenderingLayerMask.Everything;

    [NonSerialized] private readonly ShadowGeometry2D _geometry = new();
    [NonSerialized] private readonly List<Float2[]> _paths = [];
    [NonSerialized] private readonly Float2[] _box = new Float2[4];
    [NonSerialized] private readonly List<SpriteRenderer> _renderers = [];
    [NonSerialized] private readonly List<Collider2D> _colliders = [];
    [NonSerialized] private Float2[]? _round;
    [NonSerialized] private Float2 _scale, _offset;
    [NonSerialized] private Float4x4 _lastBoxTransform;
    [NonSerialized] private Float2 _lastSize;

    public override void OnEnable() => ShadowCaster2DSystem.Instance.Register(this);
    public override void OnDisable() => ShadowCaster2DSystem.Instance.Unregister(this);

    public override void OnDispose()
    {
        // Direct Scene.Dispose can bypass OnDisable when the scene is already disposed.
        ShadowCaster2DSystem.Instance.Unregister(this);
        base.OnDispose();
    }

    public override void OnValidate()
    {
        Size = new(MathF.Max(.01f, float.IsFinite(Size.X) ? Size.X : 1),
                   MathF.Max(.01f, float.IsFinite(Size.Y) ? Size.Y : 1));
    }

    private void Box(Float2 min, Float2 max)
    {
        _box[0] = min;
        _box[1] = new(max.X, min.Y);
        _box[2] = max;
        _box[3] = new(min.X, max.Y);
        _paths.Add(_box);
    }

    private void Round(float radius, float height, bool horizontal)
    {
        _round ??= new Float2[26];
        float half = MathF.Max(0, height * .5f - radius);
        for (int i = 0; i < 13; i++)
        {
            float a = i * MathF.PI / 12;
            float x = radius * MathF.Cos(a), y = half + radius * MathF.Sin(a);
            _round[i] = horizontal ? new(y, x) : new(x, y);
            _round[i + 13] = -_round[i];
        }
        _paths.Add(_round);
    }

    private void ReadPaths()
    {
        _paths.Clear();
        _scale = new(1, 1);
        _offset = default;
        switch (Shape)
        {
            case ShadowShape2D.Box:
                Box(Size * -.5f, Size * .5f);
                break;
            case ShadowShape2D.Polygon:
                _paths.Add(Points);
                _paths.AddRange(AdditionalPaths);
                break;
            case ShadowShape2D.Sprite:
                GameObject.GetComponents(_renderers);
                if (_renderers.Count == 0 || _renderers[0] is not { DisplayedSprite: { } sprite } renderer ||
                    sprite.Rect.Width <= 0 || sprite.Rect.Height <= 0) break;
                Float2 size = renderer.GetDrawSize(sprite);
                _scale = new(renderer.FlipX ? -1 : 1, renderer.FlipY ? -1 : 1);
                if (sprite.PhysicsShape is { Length: > 0 } outline)
                {
                    float ppu = sprite.PixelsPerUnit > 0 ? sprite.PixelsPerUnit : 100;
                    _scale *= size * new Float2(ppu / sprite.Rect.Width, ppu / sprite.Rect.Height);
                    _paths.AddRange(outline);
                }
                else Box(-sprite.Pivot * size, (new Float2(1, 1) - sprite.Pivot) * size);
                break;
            case ShadowShape2D.Collider:
                GameObject.GetComponents(_colliders);
                if (_colliders.Count == 0) break;
                var collider = _colliders[0];
                _offset = collider.Offset;
                switch (collider)
                {
                    case BoxCollider2D b: Box(b.Size * -.5f, b.Size * .5f); break;
                    case CircleCollider2D c: Round(c.Radius, 0, false); break;
                    case CapsuleCollider2D c: Round(c.Radius, c.Height, c.Direction == CapsuleDirection2D.Horizontal); break;
                    case PolygonCollider2D p:
                        for (int i = 0; i < p.PathCount; i++) _paths.Add(p.GetPath(i));
                        break;
                }
                break;
        }
    }

    /// <summary>Freeze the live source as editable local polygons without modifying the asset.</summary>
    public bool BakePolygon()
    {
        ReadPaths();
        if (_paths.Count == 0) return false;
        for (int i = 0; i < _paths.Count; i++)
            if (_paths[i] is not { Length: >= 3 }) return false;
        AdditionalPaths = [];
        for (int i = 0; i < _paths.Count; i++)
        {
            Float2[] copy = (Float2[])_paths[i].Clone();
            for (int j = 0; j < copy.Length; j++) copy[j] = copy[j] * _scale + _offset;
            if (i == 0) Points = copy;
            else AdditionalPaths.Add(copy);
        }
        Shape = ShadowShape2D.Polygon;
        return true;
    }

    internal ShadowGeometry2D Geometry()
    {
        OnValidate();
        Float4x4 m = Transform.LocalToWorldMatrix;
        _geometry.Layers = ShadowLayers.Mask;
        _geometry.SelfShadows = SelfShadows;
        if (Shape == ShadowShape2D.Box && _lastSize == Size && _lastBoxTransform.Equals(m)) return _geometry;
        _lastSize = Shape == ShadowShape2D.Box ? Size : default;
        _lastBoxTransform = m;
        _geometry.Clear();
        ReadPaths();
        Float2 dx = new(m.c0.X * _scale.X, m.c0.Y * _scale.X);
        Float2 dy = new(m.c1.X * _scale.Y, m.c1.Y * _scale.Y);
        Float3 origin = Float4x4.TransformPoint(new Float3(_offset.X, _offset.Y, 0), m);
        Float2 Project(Float2 point) => new Float2(origin.X, origin.Y) + dx * point.X + dy * point.Y;
        float determinant = ShadowEdge2D.Cross(dx, dy);
        if (determinant == 0) return _geometry;
        for (int i = 0; i < _paths.Count; i++)
        {
            var path = _paths[i];
            if (path is not { Length: >= 3 }) continue;
            float area = 0;
            bool left = false, right = false, hole = false;
            for (int k = 0; k < _paths.Count; k++)
                if (k != i && ShadowGeometry2D.Contains(_paths[k], path[0])) hole = !hole;
            for (int j = 0; j < path.Length; j++)
            {
                Float2 a = path[j], b = path[(j + 1) % path.Length];
                area += ShadowEdge2D.Cross(a, b);
                float turn = ShadowEdge2D.Cross(b - a, path[(j + 2) % path.Length] - b);
                left |= turn > 0;
                right |= turn < 0;
            }
            if (!float.IsFinite(area) || area == 0) continue;
            _geometry.Convex = _paths.Count == 1 && !(left && right);
            bool reverse = (area * determinant < 0) != hole;
            Float2 previous = Project(path[^1]);
            for (int j = 0; j < path.Length; j++)
            {
                Float2 next = Project(path[j]);
                if (reverse) _geometry.AddEdge(next, previous);
                else _geometry.AddEdge(previous, next);
                previous = next;
            }
        }
        return _geometry;
    }

    public void GetWorldAabb(out Float2 min, out Float2 max)
    {
        var geometry = Geometry();
        min = geometry.Min;
        max = geometry.Max;
    }

    public bool Occludes(Float2 lightXy, Float2 sampleXy) => CastsShadows && Geometry().Occludes(lightXy, sampleXy);

    public override void DrawGizmosSelected()
    {
        var geometry = Geometry();
        float z = Transform.Position.Z;
        for (int i = 0; i < geometry.Count; i++)
        {
            var edge = geometry[i];
            Debug.DrawLine(new(edge.A.X, edge.A.Y, z), new(edge.B.X, edge.B.Y, z), new Color(.9f, .5f, .1f, 1));
        }
    }
}
