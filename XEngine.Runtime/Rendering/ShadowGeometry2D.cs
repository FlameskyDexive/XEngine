// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Vector;

namespace XEngine.Runtime.Rendering;

/// <summary>Directed world-space boundary. The solid is on the left, including on hole boundaries.</summary>
public readonly record struct ShadowEdge2D(Float2 A, Float2 B)
{
    internal static float Cross(Float2 a, Float2 b) => a.X * b.Y - a.Y * b.X;
    internal float Side(Float2 p) => Cross(B - A, p - A);

    internal bool Crosses(Float2 origin, Float2 end)
    {
        Float2 ray = end - origin;
        float a = Cross(ray, A - origin), b = Cross(ray, B - origin);
        if ((a > 0) == (b > 0)) return false;
        return (Side(origin) > 0) != (Side(end) > 0);
    }

    internal bool InRange(Float2 origin, float radiusSquared)
    {
        Float2 edge = B - A;
        float t = Maths.Clamp(Float2.Dot(origin - A, edge) / Float2.Dot(edge, edge), 0, 1);
        return Float2.DistanceSquared(A + edge * t, origin) <= radiusSquared;
    }
}

/// <summary>One reusable closed caster, or a chunk of a larger continuous wall.</summary>
public sealed class ShadowGeometry2D
{
    internal readonly List<ShadowEdge2D> Edges = new();
    public int Count => Edges.Count;
    public ShadowEdge2D this[int index] => Edges[index];
    public Float2 Min { get; private set; }
    public Float2 Max { get; private set; }
    public uint Layers { get; set; } = RenderingLayerMask.Everything.Mask;
    public bool SelfShadows { get; set; } = true;
    /// <summary>Chunk boundaries need not close within this geometry.</summary>
    public bool IsChunk { get; init; }
    internal bool Convex;

    public void Clear()
    {
        Edges.Clear();
        Min = Max = default;
        Convex = false;
    }

    public void AddEdge(Float2 a, Float2 b)
    {
        if (a == b || !float.IsFinite(a.X) || !float.IsFinite(a.Y) || !float.IsFinite(b.X) || !float.IsFinite(b.Y)) return;
        if (Count == 0) Min = Max = a;
        Min = new(MathF.Min(Min.X, MathF.Min(a.X, b.X)), MathF.Min(Min.Y, MathF.Min(a.Y, b.Y)));
        Max = new(MathF.Max(Max.X, MathF.Max(a.X, b.X)), MathF.Max(Max.Y, MathF.Max(a.Y, b.Y)));
        Edges.Add(new(a, b));
    }

    internal static bool Contains(ReadOnlySpan<Float2> path, Float2 p)
    {
        bool inside = false;
        for (int i = 0, j = path.Length - 1; i < path.Length; j = i++)
            if (CrossesRight(path[j], path[i], p)) inside = !inside;
        return inside;
    }

    private static bool CrossesRight(Float2 a, Float2 b, Float2 p) =>
        (a.Y > p.Y) != (b.Y > p.Y) && (ShadowEdge2D.Cross(b - a, p - a) > 0) == (b.Y > a.Y);

    internal bool Contains(Float2 point)
    {
        if (IsChunk || point.X < Min.X || point.X > Max.X || point.Y < Min.Y || point.Y > Max.Y) return false;
        bool inside = false;
        for (int i = 0; i < Count; i++)
            if (CrossesRight(Edges[i].A, Edges[i].B, point)) inside = !inside;
        return inside;
    }

    public bool Occludes(Float2 light, Float2 sample)
    {
        if (Count == 0 || Contains(light)) return false;
        if (Contains(sample)) return SelfShadows;
        for (int i = 0; i < Count; i++)
        {
            var edge = Edges[i];
            if ((edge.Side(light) < 0) == SelfShadows && edge.Crosses(light, sample)) return true;
        }
        return false;
    }
}

/// <summary>Optional packages append cached world geometry, never one component per cell.</summary>
public interface IShadowSource2D
{
    void CollectShadows(List<ShadowGeometry2D> output);
}
