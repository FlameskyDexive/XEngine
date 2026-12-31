// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Runtime.Rendering.VirtualGeometry;
using XEngine.Vector;

namespace XEngine.Editor.Build.Profiles;

/// <summary>
/// Authoring helper for opaque, non-enterable structures. Intersect filled
/// horizontal sections of the mesh, then fit vertical panels to the common
/// interior. This is a placement heuristic, not a proof of solid coverage.
/// The caller must materialize the returned rectangles as permanent opaque
/// geometry before using them as occluders. Never feed foliage or interiors
/// with traversable doorways into this bake.
/// </summary>
public static class WorldOccluderBuilder
{
    public readonly record struct Core(Float3 Center, Float3 HalfSize)
    {
        /// <summary>Fit two upright diagonals, even for sloping foundations,
        /// negative scales and non-uniform transforms. All four corners stay
        /// within the transformed box. A steep tilt may yield no panels.</summary>
        public void AppendPanels(Float3 translation, Quaternion rotation, Float3 scale,
            List<VerticalOccluder> panels)
        {
            Float3 center = translation + rotation * (Center * scale);
            Float3 size = HalfSize * new Float3(MathF.Abs(scale.X), MathF.Abs(scale.Y), MathF.Abs(scale.Z));
            if (!(size.X > 0 && size.Y > 0 && size.Z > 0)) return;
            var inverse = Quaternion.Inverse(rotation);
            var up = inverse * Float3.UnitY;
            float height = size.Y * .91f;
            for (int sign = -1; sign <= 1; sign += 2)
            {
                Float3 diagonal = rotation * new Float3(size.X, 0, size.Z * sign);
                Float3 flat = new(diagonal.X, 0, diagonal.Z);
                Float3 local = inverse * flat;
                // |local| * f + |up| * height <= size independently on each axis.
                float Fit(float radius, float axis, float y) =>
                    (radius - height * MathF.Abs(y)) / MathF.Max(MathF.Abs(axis), 1e-6f);
                float f = MathF.Min(1, MathF.Min(Fit(size.X, local.X, up.X),
                    MathF.Min(Fit(size.Y, local.Y, up.Y), Fit(size.Z, local.Z, up.Z))));
                if (!(f >= .4f)) continue;
                Float3 a = center - flat * f, b = center + flat * f;
                panels.Add(new(new(a.X, a.Z), new(b.X, b.Z), center.Y - height, center.Y + height));
            }
        }
    }

    /// <summary>Fit the reusable local cores once, before instancing.
    /// Minimum span is in mesh coordinates. A flat facade or a completely
    /// open section produces no panel. Memory per grid is bounded.</summary>
    public static Core[] Fit(ReadOnlySpan<Float3> vertices, ReadOnlySpan<uint> indices, float minSpan = 7f)
    {
        if (!(minSpan > 0) || !float.IsFinite(minSpan)) throw new ArgumentOutOfRangeException(nameof(minSpan));
        if (indices.Length % 3 != 0) throw new ArgumentException("Expected triangles.", nameof(indices));
        if (indices.Length == 0) return [];
        Float3 low = new(float.PositiveInfinity), high = new(float.NegativeInfinity);
        foreach (uint index in indices)
        {
            if (index >= vertices.Length) throw new ArgumentOutOfRangeException(nameof(indices));
            Float3 p = vertices[(int)index];
            low = new(MathF.Min(low.X,p.X), MathF.Min(low.Y,p.Y), MathF.Min(low.Z,p.Z));
            high = new(MathF.Max(high.X,p.X), MathF.Max(high.Y,p.Y), MathF.Max(high.Z,p.Z));
        }
        Float3 span = high - low;
        if (!(span.X >= minSpan && span.Y >= minSpan && span.Z >= minSpan) ||
            !float.IsFinite(span.X + span.Y + span.Z)) return [];

        float spacing = MathF.Max(minSpan / 70, MathF.Max(span.X, span.Z) / 1000);
        int width = 12 + (int)MathF.Ceiling(span.X / spacing);
        int depth = 12 + (int)MathF.Ceiling(span.Z / spacing);
        var interior = new bool[width * depth];
        Array.Fill(interior, true);
        var grid = new byte[interior.Length];
        var queue = new int[interior.Length];
        // Ignore foundations and roof silhouettes. The additional inset below
        // keeps the backing well behind the facade, even across tiny seams.
        float bottom = low.Y + span.Y * .1f, top = low.Y + span.Y * .72f;
        for (int k = 0; k <= 30; ++k)
        {
            float y = bottom + (top - bottom) * (k / 30f);
            Array.Clear(grid);
            for (int i = 0; i < indices.Length; i += 3)
            {
                Float3 a = vertices[(int)indices[i]];
                Float3 b = vertices[(int)indices[i+1]];
                Float3 c = vertices[(int)indices[i+2]];
                if ((a.Y > y) == (b.Y > y))
                {
                    if ((a.Y > y) == (c.Y > y)) continue;
                    (a,c) = (c,a);
                }
                else if ((a.Y > y) == (c.Y > y)) (a,b) = (b,a);
                // A is on the opposite side from both B and C.
                Float3 first = a + (b-a) * ((y-a.Y)/(b.Y-a.Y));
                Float3 last = a + (c-a) * ((y-a.Y)/(c.Y-a.Y));
                Line((first-low) * (1f/spacing), (last-low) * (1f/spacing));
            }

            int head = 0, end = 0;
            Visit(0);
            while (head < end)
            {
                int index = queue[head++];
                if (index % width != 0) Visit(index - 1);
                if (index % width != width - 1) Visit(index + 1);
                if (index >= width) Visit(index - width);
                if (index < grid.Length - width) Visit(index + width);
            }

            void Visit(int cell)
            {
                if (grid[cell] != 0) return;
                grid[cell] = 2;
                interior[cell] = false;
                queue[end++] = cell;
            }
        }
        // Erode by more than the thickness of a rasterized section. Use
        // a summed-area table so the margin does not multiply bake time.
        int inset = Math.Max(8, (int)MathF.Ceiling(minSpan * .1f / spacing));
        var sums = new int[(width + 1) * (depth + 1)];
        int stride = width + 1;
        for (int z = 0; z < depth; ++z)
        {
            int running = 0;
            for (int x = 0; x < width; ++x)
            {
                if (interior[z*width+x]) ++running;
                sums[(z+1)*stride+x+1] = sums[z*stride+x+1] + running;
            }
        }
        Array.Clear(interior);
        int filled = 0;
        for (int z = inset; z < depth - inset; ++z)
        for (int x = inset; x < width - inset; ++x)
        {
            int l = x-inset, r = x+inset+1, t = (z-inset)*stride, b = (z+inset+1)*stride;
            int sum = sums[b+r]-sums[b+l]-sums[t+r]+sums[t+l];
            if (sum != (r-l)*(r-l)) continue;
            interior[z*width+x] = true;
            ++filled;
        }
        if (filled < .21f * interior.Length) return [];

        var cores = new List<Core>(2);
        int minCells = Math.Max(3, (int)MathF.Ceiling(.7f * minSpan / spacing));
        for (int pass = 0; pass < 2; ++pass)
        {
            var rect = Largest(interior, width, depth, minCells);
            if (rect.Area < .1f * interior.Length || rect.Area * spacing * spacing < minSpan * minSpan) break;
            for (int z = rect.T; z < rect.B; ++z)
                Array.Clear(interior, z * width + rect.L, rect.R - rect.L);
            Float3 first = new(low.X+(rect.L-5)*spacing, bottom, low.Z+(rect.T-5)*spacing);
            Float3 last = new(low.X+(rect.R-6)*spacing, top, low.Z+(rect.B-6)*spacing);
            cores.Add(new((first+last)*.5f, (last-first)*.5f));
        }
        return cores.ToArray();

        void Line(Float3 a, Float3 b)
        {
            float dx = b.X-a.X, dz = b.Z-a.Z;
            int n = Math.Max(1,(int)MathF.Ceiling(MathF.Max(MathF.Abs(dx),MathF.Abs(dz))));
            for (int t = 0; t <= n; ++t)
            {
                float f = t/(float)n;
                int x = Math.Clamp(5+(int)MathF.Round(a.X+f*dx), 2, width-3);
                int z = Math.Clamp(5+(int)MathF.Round(a.Z+f*dz), 2, depth-3);
                // A small seal handles hairline gaps in triangle soups.
                for (int row = z-2; row <= z+2; ++row)
                    grid.AsSpan(row * width + x - 2, 5).Fill(1);
            }
        }
    }

    private readonly record struct Rect(int L, int T, int R, int B)
    {
        public int Area => (R-L)*(B-T);
    }

    // Largest rectangular run of interior cells via a monotone histogram stack.
    private static Rect Largest(bool[] mask, int width, int depth, int minCells)
    {
        var heights = new int[width+1];
        var stack = new (int Left,int Height)[width+1];
        Rect best = default;
        for (int z = 0; z < depth; ++z)
        {
            int top = 0;
            for (int x = 0; x <= width; ++x)
            {
                int h = heights[x] = x < width && mask[z*width+x] ? heights[x]+1 : 0;
                int start = x;
                while (top > 0 && stack[top-1].Height > h)
                {
                    var entry = stack[--top];
                    start = entry.Left;
                    var r = new Rect(start, z+1-entry.Height, x, z+1);
                    if (x-start >= minCells && entry.Height >= minCells && r.Area > best.Area)
                        best = r;
                }
                if (h > 0 && (top == 0 || stack[top-1].Height < h)) stack[top++] = (start,h);
            }
        }
        return best;
    }
}
