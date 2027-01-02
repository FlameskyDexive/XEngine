// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Vector;
using XEngine.Runtime.Resources;
using static XEngine.Runtime.Rendering.ShadowEdge2D;

namespace XEngine.Runtime.Rendering;

/// <summary>One spatial index per camera, one contiguous set of projected quads per light.</summary>
internal sealed class ShadowBatch2D
{
    private readonly List<ShadowGeometry2D> _shapes = [];
    private readonly Dictionary<(int, int), int> _heads = [];
    private readonly List<(int Shape, int Next)> _links = [];
    private readonly List<int> _large = [];
    private readonly List<int> _visited = [];
    private readonly List<float> _cuts = [];
    internal readonly List<InstanceData> Quads = [];
    private int _stamp;
    private Float2 _light;
    private float _radius;
    private uint _mask;

    // Avoid enormous loops (and overflow) for giant, sparse or far-from-origin geometry.
    private static int Bucket(float x) => (int)Math.Clamp(MathF.Floor(x / 16), -100_000_000, 100_000_000);

    public void Prepare(Scene? scene = null, bool managed = false)
    {
        ShadowCaster2DSystem.Instance.Collect(_shapes, scene, managed);
        _heads.Clear();
        _links.Clear();
        _large.Clear();
        _visited.Clear();
        _stamp = 0;
        for (int i = 0; i < _shapes.Count; i++)
        {
            _visited.Add(0);
            var shape = _shapes[i];
            int x0 = Bucket(shape.Min.X), y0 = Bucket(shape.Min.Y);
            int x1 = Bucket(shape.Max.X), y1 = Bucket(shape.Max.Y);
            if ((long)(x1 - x0 + 1) * (y1 - y0 + 1) > 64)
            {
                _large.Add(i);
                continue;
            }
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    var key = (x, y);
                    _links.Add((i, _heads.GetValueOrDefault(key, -1)));
                    _heads[key] = _links.Count - 1;
                }
        }
    }

    public void Finish() => _shapes.Clear();

    public int Project(Light2D light)
    {
        Quads.Clear();
        _stamp++;
        Float3 position = light.Transform.Position;
        _light = new(position.X, position.Y);
        _radius = light.OuterRadius;
        _mask = light.ShadowLayers.Mask;
        int x0 = Bucket(_light.X - _radius), y0 = Bucket(_light.Y - _radius);
        int x1 = Bucket(_light.X + _radius), y1 = Bucket(_light.Y + _radius);
        if ((long)(x1 - x0 + 1) * (y1 - y0 + 1) > _shapes.Count)
        {
            for (int i = 0; i < _shapes.Count; i++) Visit(i);
        }
        else
        {
            for (int i = 0; i < _large.Count; i++) Visit(_large[i]);
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                    for (int k = _heads.GetValueOrDefault((x, y), -1); k >= 0; k = _links[k].Next)
                        Visit(_links[k].Shape);
        }
        return Quads.Count;
    }

    private void Visit(int index)
    {
        if (_visited[index] == _stamp) return;
        _visited[index] = _stamp;
        var shape = _shapes[index];
        if ((shape.Layers & _mask) == 0 || _light.X + _radius < shape.Min.X || _light.Y + _radius < shape.Min.Y ||
            _light.X - _radius > shape.Max.X || _light.Y - _radius > shape.Max.Y) return;
        if (shape.Contains(_light)) return;
        for (int i = 0; i < shape.Count; i++)
        {
            var edge = shape[i];
            // Self-shadow starts at entry; otherwise start at the ray's exit from solid.
            float side = edge.Side(_light);
            if (side == 0 || (side < 0) != shape.SelfShadows || !edge.InRange(_light, _radius * _radius)) continue;
            if (shape.SelfShadows || shape.Convex) Extrude(edge.A, edge.B);
            else ClipAgainstSelf(shape, edge);
        }
    }

    // A ray can re-enter a concave caster. Split an exit edge at projected vertices;
    // between consecutive rays the next entry edge (if any) cannot change.
    private void ClipAgainstSelf(ShadowGeometry2D shape, ShadowEdge2D exit)
    {
        _cuts.Clear();
        _cuts.Add(0);
        _cuts.Add(1);
        Float2 span = exit.B - exit.A;
        for (int i = 0; i < shape.Count; i++)
        {
            Float2 vertex = shape[i].A;
            if (exit.Side(vertex) >= 0) continue;
            Float2 ray = vertex - _light;
            float u = Cross(ray, _light - exit.A) / Cross(ray, span);
            if (u > 0 && u < 1) _cuts.Add(u);
        }
        _cuts.Sort();
        for (int k = 1; k < _cuts.Count; k++)
        {
            if (_cuts[k - 1] == _cuts[k]) continue;
            Float2 a = exit.A + span * _cuts[k - 1], b = exit.A + span * _cuts[k];
            Float2 ray = (a + b) * .5f - _light;
            int next = -1;
            float closest = float.PositiveInfinity;
            for (int j = 0; j < shape.Count; j++)
            {
                var edge = shape[j];
                if (edge.Side(_light) >= 0) continue;
                Float2 d = edge.B - edge.A;
                float det = Cross(ray, d);
                if (det == 0) continue;
                float u = Cross(edge.A - _light, ray) / det;
                float t = Cross(edge.A - _light, d) / det;
                if (u >= 0 && u <= 1 && t > 1 && t < closest) { next = j; closest = t; }
            }
            if (next < 0) Extrude(a, b);
            else Add(a, b, Intersect(a, shape[next]), Intersect(b, shape[next]));
        }
    }

    private Float2 Intersect(Float2 p, ShadowEdge2D edge)
    {
        Float2 ray = p - _light, d = edge.B - edge.A;
        return edge.A + d * Maths.Clamp(Cross(edge.A - _light, ray) / Cross(ray, d), 0, 1);
    }

    private void Extrude(Float2 a, Float2 b)
    {
        // Split very wide wedges so the far chord always lies outside the light disk,
        // even for a light a fraction of a pixel away from a very long wall.
        if (Float2.Dot(a - _light, b - _light) < 0)
        {
            Float2 d = b - a;
            Float2 foot = a + d * (Float2.Dot(_light - a, d) / Float2.Dot(d, d));
            Float2 far = Far(foot);
            Add(a, foot, Far(a), far);
            Add(foot, b, far, Far(b));
        }
        else Add(a, b, Far(a), Far(b));
    }

    private Float2 Far(Float2 point) => point + (point - _light) *
        (2 * _radius / MathF.Max(1e-10f, Float2.Distance(point, _light)));

    // Both instance channels are uncompressed float4s. Use them as corner pairs.
    private void Add(Float2 a, Float2 b, Float2 c, Float2 d) => Quads.Add(new(Float4x4.Identity,
        new Color(c.X, c.Y, d.X, d.Y), new Float4(a.X, a.Y, b.X, b.Y)));
}
