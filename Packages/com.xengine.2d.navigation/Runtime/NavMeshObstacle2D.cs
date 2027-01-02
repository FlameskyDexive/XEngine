// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Echo;
using XEngine.Vector;

namespace XEngine.Runtime;

public enum NavMeshObstacleShape2D { Circle, Box }

/// <summary>Moving blocker on one navigation layer. A child inherits the layer unless Grid is assigned.</summary>
[AddComponentMenu("AI/NavMesh Obstacle 2D")]
[Preserve]
public sealed class NavMeshObstacle2D : MonoBehaviour
{
    public GridLayer2D? Grid;
    public NavMeshObstacleShape2D Shape = NavMeshObstacleShape2D.Box;
    public Float2 Center;
    public Float2 Size = Float2.One;
    public float Radius = .5f;
    /// <summary>Change routes around this shape. Turn off for transient local steering only.</summary>
    public bool Carving = true;

    internal NavMeshObstacle2D? NextInBucket;
    internal int BinX, BinY;
    private GridLayer2D? _layer;
    private Geometry _last;
    private Int2 _min, _max;

    internal readonly record struct Geometry(Float2 Position, Float2 Axis, Float2 Half, bool Circle, bool Carve)
    {
        internal float Extent => Circle ? Half.X : Float2.Length(Half);

        private Float2 Local(Float2 point)
        {
            var d = point - Position;
            return new(Float2.Dot(d, Axis), d.Y * Axis.X - d.X * Axis.Y);
        }

        internal bool Intersects(Float2 from, Float2 to, float radius)
        {
            if (Circle)
            {
                var line = to - from;
                float length = Float2.LengthSquared(line);
                float t = length > 0 ? Math.Clamp(Float2.Dot(Position - from, line) / length, 0, 1) : 0;
                float r = Half.X + radius;
                return Float2.DistanceSquared(Position, from + line * t) < r * r;
            }
            var a = Local(from);
            var step = Local(to) - a;
            float first = 0, last = 1;
            return Clip(a.X, step.X, Half.X + radius, ref first, ref last)
                && Clip(a.Y, step.Y, Half.Y + radius, ref first, ref last);
        }

        private static bool Clip(float start, float delta, float half, ref float first, ref float last)
        {
            if (MathF.Abs(delta) < 1e-7f) return MathF.Abs(start) < half;
            float a = (-half - start) / delta, b = (half - start) / delta;
            first = Math.Max(first, Math.Min(a, b));
            last = Math.Min(last, Math.Max(a, b));
            return first < last;
        }
    }

    private Geometry Current()
    {
        var scale = Transform.LossyScale;
        float x = MathF.Abs(scale.X), y = MathF.Abs(scale.Y);
        var origin = Transform.TransformPoint(new Float3(Center.X, Center.Y, 0));
        var center = new Float2(origin.X, origin.Y);
        if (Shape == NavMeshObstacleShape2D.Circle)
            return new(center, Float2.UnitX, Float2.One * (MathF.Max(0, Radius) * Math.Max(x, y)), true, Carving);
        var half = new Float2(MathF.Abs(Size.X) * x, MathF.Abs(Size.Y) * y) * .5f;
        var right = Transform.TransformDirection(Float3.UnitX);
        var axis = new Float2(right.X, right.Y);
        return new(center, axis, half, false, Carving);
    }

    internal Geometry Bounds => _last;

    public override void OnEnable() => Refresh();
    public override void OnDisable() => Detach();

    [HotPath]
    public override void Update() => Refresh();

    /// <summary>Publish a transform or property edit immediately, before a same-tick query.</summary>
    public void Refresh()
    {
        var layer = Grid ?? GameObject.GetComponentInParent<GridLayer2D>();
        if (!EnabledInHierarchy || layer is not { IsDisposed: false }) { Detach(); return; }
        var value = Current();
        if (ReferenceEquals(_layer, layer) && _last == value) return;
        if (!ReferenceEquals(_layer, layer))
        {
            Detach();
            _layer = layer;
            NavigationSpace2D.Get(layer).Add(this, value);
        }
        else
        {
            Invalidate();
            NavigationSpace2D.Get(layer).Move(this, value);
        }
        _last = value;
        if (!value.Carve) return;
        var center = value.Position;
        float r = value.Extent;
        _min = new(int.MaxValue, int.MaxValue);
        _max = new(int.MinValue, int.MinValue);
        for (int i = 0; i < 4; i++)
        {
            var cell = layer.WorldToCell(new Float3(center.X + ((i & 1) == 0 ? -r : r),
                center.Y + ((i & 2) == 0 ? -r : r), Transform.Position.Z));
            _min = new(Math.Min(_min.X, cell.X), Math.Min(_min.Y, cell.Y));
            _max = new(Math.Max(_max.X, cell.X), Math.Max(_max.Y, cell.Y));
        }
        Invalidate();
    }

    private void Invalidate()
    {
        if (_last.Carve && _layer is { IsDisposed: false }) _layer.NotifyNavigationChanged(_min, _max);
    }

    private void Detach()
    {
        if (_layer is null) return;
        Invalidate();
        NavigationSpace2D.Get(_layer).Remove(this);
        _layer = null;
    }

    public override void DrawGizmosSelected()
    {
        var value = Current();
        var p = new Float3(value.Position.X, value.Position.Y, Transform.Position.Z);
        var color = Carving ? Color.Red : Color.Cyan;
        if (value.Circle) Debug.DrawWireCircle(p, Float3.UnitZ, value.Half.X, color);
        else
        {
            var x = new Float3(value.Axis.X, value.Axis.Y, 0) * value.Half.X;
            var y = new Float3(-value.Axis.Y, value.Axis.X, 0) * value.Half.Y;
            Debug.DrawLine(p - x - y, p + x - y, color);
            Debug.DrawLine(p + x - y, p + x + y, color);
            Debug.DrawLine(p + x + y, p - x + y, color);
            Debug.DrawLine(p - x + y, p - x - y, color);
        }
    }
}
