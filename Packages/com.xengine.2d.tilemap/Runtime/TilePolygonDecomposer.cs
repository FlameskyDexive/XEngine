// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Tilemaps.External.LibTessDotNet;
using XEngine.Vector;
using XEngine.Runtime;

namespace XEngine.Tilemaps;

/// <summary>
/// 2D polygon decomposition into Box2D-compatible convex polygons
/// (CCW winding, at most <see cref="MaxConvexVertices"/> vertices per hull).
/// Uses ear clipping for simple polygons and LibTess for nested contours.
/// Cold-path only (called on collider creation / edit).
/// </summary>
internal static class TilePolygonDecomposer
{
    /// <summary>Maximum vertices in each Box2D polygon.</summary>
    public const int MaxConvexVertices = 8;
    private const float PointEpsilonSq = 1e-8f;
    private const float CrossEpsilon = 1e-6f;

    /// <summary>
    /// Append convex pieces for disjoint or nested simple contours. Each boundary toggles
    /// solid/empty, independent of winding. Callers must exclude touching or crossing edges.
    /// Set preserveBoundaryVertices to retain the endpoints of collinear edges for surface attribution.
    /// </summary>
    public static void DecomposeContours(ReadOnlySpan<Float2[]> contours, List<List<Float2>> outputPolygons,
        bool preserveBoundaryVertices = false)
    {
        if (contours.IsEmpty) return;
        if (contours.Length == 1 && !preserveBoundaryVertices)
        {
            Decompose(contours[0], outputPolygons);
            return;
        }

        var tess = new Tess { NoEmptyPolygons = true };
        foreach (var ring in contours)
        {
            var vertices = new ContourVertex[ring.Length];
            for (int i = 0; i < ring.Length; i++)
                vertices[i].Position = new Vec3 { X = ring[i].X, Y = ring[i].Y };
            tess.AddContour(vertices);
        }

        // Merge neighbouring triangles inside the tessellator, without crossing a hole.
        tess.Tessellate(WindingRule.EvenOdd, ElementType.Polygons, MaxConvexVertices);
        for (int face = 0; face < tess.ElementCount; face++)
        {
            var part = new List<Float2>(MaxConvexVertices);
            for (int i = 0; i < MaxConvexVertices; i++)
            {
                int index = tess.Elements[face * MaxConvexVertices + i];
                if (index < 0) break;
                var p = tess.Vertices[index].Position;
                part.Add(new Float2(p.X, p.Y));
            }
            if (!preserveBoundaryVertices) RemoveCollinearVertices(part);
            if (part.Count < 3) continue;
            if (SignedArea2(part) < 0f) part.Reverse();
            outputPolygons.Add(part);
        }
    }

    /// <summary>
    /// Decomposes <paramref name="input"/> into convex CCW polygons each containing 3..8 vertices.
    /// Appends results into <paramref name="outputPolygons"/>.
    /// </summary>
    public static void Decompose(ReadOnlySpan<Float2> input, List<List<Float2>> outputPolygons)
    {
        if (input.Length < 3)
            return;

        // 1. Clean consecutive duplicate vertices (and closing vertex equal to first).
        var clean = new List<Float2>(input.Length);
        for (int i = 0; i < input.Length; i++)
        {
            Float2 p = input[i];
            if (clean.Count > 0 && DistSq(clean[clean.Count - 1], p) <= PointEpsilonSq)
                continue;
            clean.Add(p);
        }
        while (clean.Count >= 2 && DistSq(clean[0], clean[clean.Count - 1]) <= PointEpsilonSq)
            clean.RemoveAt(clean.Count - 1);

        if (clean.Count < 3)
            return;

        // 2. Ensure counter-clockwise winding (positive signed area).
        float signedArea2 = SignedArea2(clean);
        if (Maths.Abs(signedArea2) <= 1e-7f)
            return;
        if (signedArea2 < 0f)
            clean.Reverse();

        // 3. Remove strictly collinear redundant vertices along straight edges.
        RemoveCollinearVertices(clean);
        if (clean.Count < 3)
            return;

        // 4. Fast path: already convex and within Box2D's 8-vertex hull limit.
        if (clean.Count <= MaxConvexVertices && IsConvexCcw(clean))
        {
            outputPolygons.Add(clean);
            return;
        }

        // 5. Ear-clipping triangulation.
        var polygons = new List<List<Float2>>(clean.Count - 2);
        TriangulateEarClipping(clean, polygons);
        if (polygons.Count == 0)
            return;

        // 6. Hertel-Mehlhorn convex merge (up to MaxConvexVertices vertices per hull).
        MergeConvexPolygons(polygons);

        for (int i = 0; i < polygons.Count; i++)
        {
            if (polygons[i].Count >= 3)
                outputPolygons.Add(polygons[i]);
        }
    }

    private static void RemoveCollinearVertices(List<Float2> pts)
    {
        bool removed = true;
        while (removed && pts.Count >= 3)
        {
            removed = false;
            for (int i = 0; i < pts.Count; i++)
            {
                Float2 prev = pts[(i - 1 + pts.Count) % pts.Count];
                Float2 cur = pts[i];
                Float2 next = pts[(i + 1) % pts.Count];
                float cross = Cross(cur - prev, next - cur);
                if (Maths.Abs(cross) <= CrossEpsilon && Dot(cur - prev, next - cur) >= 0f)
                {
                    pts.RemoveAt(i);
                    removed = true;
                    break;
                }
            }
        }
    }

    private static void TriangulateEarClipping(List<Float2> poly, List<List<Float2>> triangles)
    {
        var indices = new List<int>(poly.Count);
        for (int i = 0; i < poly.Count; i++)
            indices.Add(i);

        int guard = poly.Count * poly.Count + 16;
        while (indices.Count > 3 && guard-- > 0)
        {
            bool earFound = false;
            int n = indices.Count;
            for (int i = 0; i < n; i++)
            {
                int prevIdx = indices[(i - 1 + n) % n];
                int curIdx = indices[i];
                int nextIdx = indices[(i + 1) % n];

                Float2 a = poly[prevIdx];
                Float2 b = poly[curIdx];
                Float2 c = poly[nextIdx];

                if (Cross(b - a, c - a) <= CrossEpsilon)
                    continue; // Reflex or collinear corner — cannot be an ear.

                bool containsOther = false;
                for (int j = 0; j < n; j++)
                {
                    int testIdx = indices[j];
                    if (testIdx == prevIdx || testIdx == curIdx || testIdx == nextIdx)
                        continue;
                    if (PointInTriangleCcw(poly[testIdx], a, b, c))
                    {
                        containsOther = true;
                        break;
                    }
                }

                if (containsOther)
                    continue;

                triangles.Add([a, b, c]);
                indices.RemoveAt(i);
                earFound = true;
                break;
            }

            if (!earFound)
            {
                // Fallback for nearly degenerate / mildly self-touching authored shapes:
                // clip the most convex positive-area ear so we never drop geometry or stall.
                int best = -1;
                float bestCross = 0f;
                for (int i = 0; i < n; i++)
                {
                    Float2 a = poly[indices[(i - 1 + n) % n]];
                    Float2 b = poly[indices[i]];
                    Float2 c = poly[indices[(i + 1) % n]];
                    float cr = Cross(b - a, c - a);
                    if (cr > bestCross)
                    {
                        bestCross = cr;
                        best = i;
                    }
                }
                if (best < 0)
                    break;

                Float2 pa = poly[indices[(best - 1 + n) % n]];
                Float2 pb = poly[indices[best]];
                Float2 pc = poly[indices[(best + 1) % n]];
                triangles.Add([pa, pb, pc]);
                indices.RemoveAt(best);
            }
        }

        if (indices.Count == 3)
        {
            Float2 a = poly[indices[0]];
            Float2 b = poly[indices[1]];
            Float2 c = poly[indices[2]];
            if (Cross(b - a, c - a) > CrossEpsilon)
                triangles.Add([a, b, c]);
        }
    }

    private static void MergeConvexPolygons(List<List<Float2>> polygons)
    {
        bool mergedAny = true;
        while (mergedAny)
        {
            mergedAny = false;
            for (int i = 0; i < polygons.Count && !mergedAny; i++)
            {
                List<Float2> polyA = polygons[i];
                for (int j = i + 1; j < polygons.Count && !mergedAny; j++)
                {
                    List<Float2> polyB = polygons[j];
                    // Shared edge eliminates 2 edge traversals, so merged vertex count <= A + B - 2.
                    if (polyA.Count + polyB.Count - 2 > MaxConvexVertices)
                        continue;

                    if (TryMergeSharedEdge(polyA, polyB, out List<Float2>? merged))
                    {
                        polygons[i] = merged!;
                        polygons.RemoveAt(j);
                        mergedAny = true;
                    }
                }
            }
        }
    }

    private static bool TryMergeSharedEdge(List<Float2> a, List<Float2> b, out List<Float2>? merged)
    {
        merged = null;
        int na = a.Count;
        int nb = b.Count;

        for (int ia = 0; ia < na; ia++)
        {
            int iaNext = (ia + 1) % na;
            Float2 a0 = a[ia];
            Float2 a1 = a[iaNext];

            for (int ib = 0; ib < nb; ib++)
            {
                int ibNext = (ib + 1) % nb;
                // Adjacent CCW polygons traverse their shared edge in opposite directions:
                // a0 -> a1 matches b[ibNext] -> b[ib].
                if (DistSq(a0, b[ibNext]) > PointEpsilonSq || DistSq(a1, b[ib]) > PointEpsilonSq)
                    continue;

                var candidate = new List<Float2>(na + nb - 2);
                // Walk A starting from iaNext around to ia (inclusive of both endpoints).
                for (int k = 0; k < na; k++)
                    candidate.Add(a[(iaNext + k) % na]);
                // Walk B excluding the shared edge vertices ibNext and ib.
                for (int k = 1; k < nb - 1; k++)
                    candidate.Add(b[(ibNext + k) % nb]);

                RemoveCollinearVertices(candidate);
                if (candidate.Count >= 3 && candidate.Count <= MaxConvexVertices && IsConvexCcw(candidate))
                {
                    merged = candidate;
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsConvexCcw(List<Float2> pts)
    {
        int n = pts.Count;
        if (n < 3)
            return false;
        for (int i = 0; i < n; i++)
        {
            Float2 a = pts[i];
            Float2 b = pts[(i + 1) % n];
            Float2 c = pts[(i + 2) % n];
            if (Cross(b - a, c - b) <= CrossEpsilon)
                return false;
        }
        return true;
    }

    private static bool PointInTriangleCcw(Float2 p, Float2 a, Float2 b, Float2 c)
    {
        float c1 = Cross(b - a, p - a);
        float c2 = Cross(c - b, p - b);
        float c3 = Cross(a - c, p - c);
        return c1 >= -CrossEpsilon && c2 >= -CrossEpsilon && c3 >= -CrossEpsilon;
    }

    /// <summary>Twice the signed area, positive for counterclockwise winding.</summary>
    public static float SignedArea2(IReadOnlyList<Float2> pts)
    {
        float area2 = 0f;
        int n = pts.Count;
        for (int i = 0; i < n; i++)
        {
            Float2 a = pts[i];
            Float2 b = pts[(i + 1) % n];
            area2 += a.X * b.Y - b.X * a.Y;
        }
        return area2;
    }

    private static float Cross(Float2 u, Float2 v) => u.X * v.Y - u.Y * v.X;
    private static float Dot(Float2 u, Float2 v) => u.X * v.X + u.Y * v.Y;
    private static float DistSq(Float2 a, Float2 b)
    {
        float dx = a.X - b.X;
        float dy = a.Y - b.Y;
        return dx * dx + dy * dy;
    }
}
