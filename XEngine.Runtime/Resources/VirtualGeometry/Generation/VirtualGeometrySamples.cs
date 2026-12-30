// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Runtime.VirtualGeometry.Generation;

/// <summary>Attribute samples on source vertices. Used only at bake time.
/// Source indices are preserved across reductions. Even an exactly planar
/// reduction can omit a UV feature, tint variation or normal highlight.</summary>
internal sealed class VirtualGeometrySamples
{
    internal readonly Float3[]? Normals;
    internal readonly Float4[]? Tangents;
    internal readonly Float2[]? UV, UV2;
    internal readonly Color[]? Colors;

    internal bool Present => UV != null || UV2 != null || Normals != null || Tangents != null || Colors != null;

    internal VirtualGeometrySamples(Mesh mesh)
    {
        if (mesh.HasUV) UV = mesh.UVForEngine;
        if (mesh.HasUV2) UV2 = mesh.UV2ForEngine;
        if (mesh.HasNormals) Normals = mesh.NormalsForEngine;
        if (mesh.HasTangents) Tangents = mesh.TangentsForEngine;
        if (mesh.HasColors) Colors = mesh.ColorsForEngine;
        else if (mesh.HasColors32)
        {
            Color32[] bytes = mesh.Colors32ForEngine;
            Colors = new Color[bytes.Length];
            for (int i = 0; i < bytes.Length; i++) Colors[i] = bytes[i];
        }
    }

    // Evaluate the removed sample on the closest face of the replacement
    // fan. Search only the live triangles touching the retained endpoint.
    // Inputs are patch-local indices. Attribute lookup uses source indices.
    internal float DeviationSquared(int removed, int retained, Float3[] positions, int[] origin,
        List<int> fan, int[] triA, int[] triB, int[] triC, bool[] live)
    {
        Float3 delta = positions[removed] - positions[retained];
        float span = Float3.LengthSquared(delta);
        if (span <= 0) return 0;
        int a = origin[retained], p = origin[removed];
        int b = -1, c = -1;
        Float3 u = default, v = default;
        float best = float.PositiveInfinity, s = 0, t = 0;
        foreach (int index in fan)
        {
            if (!live[index]) continue;
            int i = triA[index], j = triB[index], k = triC[index];
            if (j == retained) (i, j, k) = (j, k, i);
            else if (k == retained) (i, j, k) = (k, i, j);
            Float3 e = positions[j] - positions[i], f = positions[k] - positions[i];
            Project(delta, e, f, out float x, out float y);
            float d = Float3.LengthSquared(delta - e * x - f * y);
            if (d >= best) continue;
            best = d;
            b = origin[j];
            c = origin[k];
            u = e;
            v = f;
            s = x;
            t = y;
            if (d == 0) break;
        }

        if (b < 0) return span;
        float error = best;
        if (UV != null) error = Math.Max(error, TextureError(UV));
        if (UV2 != null) error = Math.Max(error, TextureError(UV2));
        // Weight differences in unit attributes by the support of the
        // omitted sample. This distance estimate scales with the mesh.
        if (Normals != null)
        {
            Float3 n = Normals[a];
            Float3 diff = Normals[p] - n - (Normals[b] - n) * s - (Normals[c] - n) * t;
            error = Math.Max(error, span * .0625f * Float3.LengthSquared(diff));
        }
        if (Tangents != null) Accumulate(Tangents[a], Tangents[b], Tangents[c], Tangents[p]);
        if (Colors != null) Accumulate(Colors[a], Colors[b], Colors[c], Colors[p]);
        return float.IsFinite(error) ? Math.Min(span, error) : span;

        void Accumulate(Float4 start, Float4 endU, Float4 endV, Float4 source)
        {
            Float4 diff = source - start - (endU - start) * s - (endV - start) * t;
            error = Math.Max(error, span * .0625f * Float4.Dot(diff, diff));
        }

        float TextureError(Float2[] uv)
        {
            Float2 du = uv[b] - uv[a], dv = uv[c] - uv[a];
            Float2 residual = uv[p] - uv[a] - du * s - dv * t;
            // Invert the local chart, so a change in texture tiling does
            // not alter geometric refinement. Fall back to the dominant
            // axis for nearly singular charts, including one-dimensional UVs.
            float det = du.X * dv.Y - du.Y * dv.X;
            float scale = Math.Max(Float2.Dot(du, du), Float2.Dot(dv, dv));
            if (Math.Abs(det) > scale * 1e-6f)
            {
                float x = (residual.X * dv.Y - residual.Y * dv.X) / det;
                float y = (du.X * residual.Y - du.Y * residual.X) / det;
                return Float3.LengthSquared(u * x + v * y);
            }
            float diff = Float2.Dot(residual, residual);
            if (scale == 0) return diff == 0 ? 0 : span;
            return diff / scale * Math.Max(Float3.LengthSquared(u), Float3.LengthSquared(v));
        }
    }

    // Closest point to p in the triangle (0,u,v). Test all edges for
    // projections outside the face, including degenerate input triangles.
    private static void Project(Float3 p, Float3 u, Float3 v, out float x, out float y)
    {
        Float3 normal = Float3.Cross(u, v);
        float area = Float3.LengthSquared(normal);
        if (area > 0)
        {
            x = Float3.Dot(Float3.Cross(p, v), normal) / area;
            y = Float3.Dot(Float3.Cross(u, p), normal) / area;
            if (x >= 0 && y >= 0 && x + y <= 1) return;
        }
        x = Segment(p, u);
        y = 0;
        float d = Float3.LengthSquared(p - u * x);
        float q = Segment(p, v);
        float test = Float3.LengthSquared(p - v * q);
        if (test < d) { x = 0; y = q; d = test; }
        q = Segment(p - u, v - u);
        if (Float3.LengthSquared(p - u - (v - u) * q) < d) { x = 1 - q; y = q; }

        static float Segment(Float3 point, Float3 edge)
        {
            float size = Float3.LengthSquared(edge);
            return size > 0 ? Math.Clamp(Float3.Dot(point, edge) / size, 0f, 1f) : 0;
        }
    }
}
