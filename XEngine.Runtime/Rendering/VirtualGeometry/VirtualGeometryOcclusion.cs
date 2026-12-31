// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

using XEngine.Vector;

namespace XEngine.Runtime.Rendering.VirtualGeometry;

/// <summary>A two-sided vertical rectangle in world space. Author only inside solid, opaque geometry.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly struct VerticalOccluder(Float2 startXZ, Float2 endXZ, float bottom, float top)
{
    public readonly Float2 StartXZ = startXZ;
    public readonly Float2 EndXZ = endXZ;
    public readonly float Bottom = bottom;
    public readonly float Top = top;
}

/// <summary>
/// Conservative software depth buffer around a viewpoint. It covers the full azimuth,
/// independent of camera rotation, and spends most of its elevation bins near the
/// horizon. Each bin stores the farthest possible depth on one completely covering
/// occluder. Partial bins never hide geometry, including at doorways and roof lines.
/// Rebuild on a visibility job before testing object or meshlet bounds. A reflected
/// eye needs a separate buffer. Does not affect lighting, shadow or ray visibility.
/// </summary>
public sealed class VirtualGeometryOcclusion
{
    private const int Columns = 1024;
    private const int Rows = 256;
    private const float PerRadian = Columns / (2f * MathF.PI);
    private static readonly Float2[] s_directions = Directions();
    private readonly float[] _depth = new float[Columns * Rows];
    private const int Shift = 3;
    private readonly float[] _nearest = new float[Columns >> Shift];
    private Float3 _eye;
    private float _margin;
    private bool _valid;

    /// <summary>
    /// Gather potential blocking panels once for a world-upright view and
    /// all its horizontal reflections. They share a horizontal wedge even
    /// when their virtual eyes lie at different heights. Supply the swept
    /// half-angle tangents and a bound on the camera's translation.
    /// Returns the number of panels copied into the provided scratch span.
    /// </summary>
    public static int Gather(ReadOnlySpan<VerticalOccluder> walls, Span<VerticalOccluder> scratch,
        in Float3 eye, in Float3 forward, float tanHalfWidth, float tanHalfHeight, float travel)
    {
        if (scratch.Length < walls.Length) throw new ArgumentException("Insufficient wall scratch.", nameof(scratch));
        if (walls.Overlaps(scratch, out int offset) && offset > 0)
            throw new ArgumentException("Scratch would overwrite unread walls.", nameof(scratch));
        float horizontal = MathF.Sqrt(forward.X * forward.X + forward.Z * forward.Z);
        float width = horizontal - MathF.Abs(forward.Y) * tanHalfHeight;
        if (!(width > 1e-4f && tanHalfWidth > 0 && tanHalfHeight > 0 && travel >= 0) ||
            !float.IsFinite(width + tanHalfWidth + travel))
        {
            walls.CopyTo(scratch);
            return walls.Length;
        }

        // The least horizontal depth among the four corner rays occurs
        // at the top or bottom edge of the image. Bound both signs before
        // dropping Y. Drop a segment only if both endpoints are behind the
        // camera or outside the same side plane.
        float tx = tanHalfWidth / width;
        float x = forward.X / horizontal, z = forward.Z / horizontal;
        float lx = x * tx + z, lz = z * tx - x;
        float rx = x * tx - z, rz = z * tx + x;
        float limit = -(travel + .01f) * MathF.Sqrt(1f + tx * tx);
        int count = 0;
        foreach (ref readonly var wall in walls)
        {
            float ax = wall.StartXZ.X - eye.X, az = wall.StartXZ.Y - eye.Z;
            float bx = wall.EndXZ.X - eye.X, bz = wall.EndXZ.Y - eye.Z;
            if (ax*x + az*z < -travel-.01f && bx*x + bz*z < -travel-.01f) continue;
            if (ax*lx + az*lz < limit && bx*lx + bz*lz < limit) continue;
            if (ax*rx + az*rz < limit && bx*rx + bz*rz < limit) continue;
            scratch[count++] = wall;
        }
        return count;
    }

    private static Float2[] Directions()
    {
        var result = new Float2[Columns];
        for (int i = 0; i < result.Length; ++i)
        {
            var (sin, cos) = MathF.SinCos(i / PerRadian);
            result[i] = new Float2(sin, cos);
        }
        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Row(float slope) => (Rows * .5f) * (1f + slope / (.26f + MathF.Abs(slope)));

    /// <summary>
    /// Constructs polar depth intervals for nearby walls. The margin reserves
    /// space at each edge and also inflates the bounds of the queried objects.
    /// </summary>
    public void Build(in Float3 eye, ReadOnlySpan<VerticalOccluder> walls,
        float maxDistance = 180f, float margin = .6f)
        => BuildDepth(eye, walls, maxDistance, margin, null);

    /// <summary>
    /// Build a view for an opaque horizontal reflector seen from above.
    /// Pass the virtual eye below the reflector. A ray can hit a solid wall
    /// either before reaching the surface or after reflecting off it. Both
    /// intervals share the same azimuth and horizontal distance. A gap at
    /// the base of a raised wall stays open. Allow margin for surface warp.
    /// </summary>
    public void BuildReflection(in Float3 reflectedEye, float height, ReadOnlySpan<VerticalOccluder> walls,
        float maxDistance = 180f, float margin = .6f)
    {
        if (!(reflectedEye.Y < height) || !float.IsFinite(height))
        {
            _valid = false;
            return;
        }
        BuildDepth(reflectedEye, walls, maxDistance, margin, height);
    }

    /// <summary>
    /// Cull only through the part of each wall that remains opaque for the
    /// eye and every position in the convex hull of the supplied world eyes.
    /// Rotation does not affect this full-azimuth test.
    /// </summary>
    public void BuildSwept(in Float3 eye, ReadOnlySpan<VerticalOccluder> walls,
        ReadOnlySpan<Float3> additionalEyes, float maxDistance = 180f, float margin = .6f)
        => BuildDepth(eye, walls, maxDistance, margin, null, additionalEyes);

    /// <summary>
    /// Moving planar view. Supply the original world eyes, including the
    /// central one, before reflection. Crossing the receiver disables culling.
    /// </summary>
    public void BuildSweptReflection(in Float3 eye, float height, ReadOnlySpan<VerticalOccluder> walls,
        ReadOnlySpan<Float3> additionalEyes, float maxDistance = 180f, float margin = .6f)
    {
        _valid = false;
        if (!(eye.Y > height) || !float.IsFinite(height)) return;
        foreach (ref readonly var sample in additionalEyes)
            if (!(sample.Y > height)) return;
        var reflected = new Float3(eye.X, 2f * height - eye.Y, eye.Z);
        BuildDepth(reflected, walls, maxDistance, margin, height, additionalEyes);
    }

    /// <summary>
    /// Visibility for a planar image sampled with ripples, a roughness kernel or
    /// other UV offsets. The ray to a neighbouring texel need not pass through
    /// the visible receiver. Only opaque panels in the reflected render survive
    /// this test. Supply world eyes before reflection and the shader's minimum
    /// height above the plane. An empty path represents a stationary camera.
    /// </summary>
    public void BuildDistortedReflection(in Float3 eye, float height, ReadOnlySpan<VerticalOccluder> walls,
        ReadOnlySpan<Float3> additionalEyes, float maxDistance = 180f, float margin = .6f,
        float clipOffset = 0)
    {
        _valid = false;
        if (!(eye.Y > height) || !float.IsFinite(height) ||
            !(clipOffset >= 0) || !float.IsFinite(height + clipOffset)) return;
        foreach (ref readonly var sample in additionalEyes)
            if (!(sample.Y > height)) return;
        var reflected = new Float3(eye.X, 2f * height - eye.Y, eye.Z);
        BuildDepth(reflected, walls, maxDistance, margin, height, additionalEyes, height + clipOffset);
    }

    private void BuildDepth(in Float3 eye, ReadOnlySpan<VerticalOccluder> walls,
        float maxDistance, float margin, float? reflector, ReadOnlySpan<Float3> additionalEyes = default,
        float? clipAt = null)
    {
        _eye = eye;
        _margin = MathF.Max(0f, margin);
        _valid = false;
        if (walls.Length == 0 || !(maxDistance > 0f)) return;
        Array.Fill(_depth, float.PositiveInfinity);
        Array.Fill(_nearest, float.PositiveInfinity);
        var origin = new Float2(eye.X, eye.Z);
        float far2 = maxDistance * maxDistance;
        foreach (ref readonly var wall in walls)
        {
            Float2 a = wall.StartXZ - origin, b = wall.EndXZ - origin;
            float dx = b.X - a.X, dz = b.Y - a.Y;
            float length2 = dx * dx + dz * dz;
            float a2 = a.X * a.X + a.Y * a.Y, b2 = b.X * b.X + b.Y * b.Y;
            if (MathF.Min(a2, b2) > far2 || !(length2 > 4f * _margin * _margin)) continue;
            float signedArea = a.Y * b.X - a.X * b.Y;
            if (signedArea < 0f)
            {
                (a, b) = (b, a);
                (a2, b2) = (b2, a2);
                dx = -dx;
                dz = -dz;
                signedArea = -signedArea;
            }
            float invLength = 1f / MathF.Sqrt(length2);
            float plane = signedArea * invLength;
            if (!(plane > _margin + .4f)) continue;
            // Keep only the solid portion above the reflector. If it reaches
            // the surface, the two intervals meet without an artificial seam.
            float low = wall.Bottom;
            if (clipAt.HasValue)
                low = MathF.Max(low, clipAt.Value);
            else if (reflector is { } h)
            {
                if (!(wall.Top > h)) continue;
                if (low <= h) low = 2 * h - wall.Top;
            }
            float bottom = low - eye.Y + _margin;
            float top = wall.Top - eye.Y - _margin;
            if (!(top > bottom)) continue;
            var normal = new Float2(-dz * invLength, dx * invLength);
            bool gap = !clipAt.HasValue && reflector is { } level && wall.Bottom > level;
            float secondLow = gap ? 2 * reflector.GetValueOrDefault() - wall.Top - eye.Y + _margin : 0;
            float secondHigh = gap ? 2 * reflector.GetValueOrDefault() - wall.Bottom - eye.Y - _margin : 0;
            if (!additionalEyes.IsEmpty)
            {
                // For a point at infinity on a ray through this plane, project
                // each eye's valid slopes back to the original eye's plane.
                // For any finite point behind it the intersection on the wall
                // lies between the nominal hit and the infinity hit. Intersect
                // these rectangles once per wall, leaving queries unchanged.
                var tangent = new Float2(dx * invLength, dz * invLength);
                float u0 = tangent.X * a.X + tangent.Y * a.Y;
                float u1 = tangent.X * b.X + tangent.Y * b.Y;
                float leftEdge = u0, rightEdge = u1;
                float minY = bottom, maxY = top;
                float lower = secondLow, upper = secondHigh;
                foreach (ref readonly var sample in additionalEyes)
                {
                    float sx = sample.X - eye.X, sz = sample.Z - eye.Z;
                    float sy = (reflector is { } surface ? 2 * surface - sample.Y : sample.Y) - eye.Y;
                    float distance = plane - (normal.X * sx + normal.Y * sz);
                    if (!(distance > _margin + .4f) || !float.IsFinite(distance) || !float.IsFinite(sy))
                    {
                        rightEdge = leftEdge;
                        break;
                    }
                    float scale = plane / distance;
                    float du = tangent.X * sx + tangent.Y * sz;
                    leftEdge = MathF.Max(leftEdge, (u0 - du) * scale);
                    rightEdge = MathF.Min(rightEdge, (u1 - du) * scale);
                    if (!(rightEdge > leftEdge)) break;
                    minY = MathF.Max(minY, (bottom - sy) * scale);
                    maxY = MathF.Min(maxY, (top - sy) * scale);
                    if (gap)
                    {
                        lower = MathF.Max(lower, (secondLow - sy) * scale);
                        upper = MathF.Min(upper, (secondHigh - sy) * scale);
                    }
                }
                if (!(rightEdge > leftEdge) || !(maxY > minY || upper > lower)) continue;
                a += tangent * (leftEdge - u0);
                b += tangent * (rightEdge - u1);
                a2 = a.X * a.X + a.Y * a.Y;
                b2 = b.X * b.X + b.Y * b.Y;
                bottom = minY;
                top = maxY;
                secondLow = lower;
                secondHigh = upper;
            }
            float a0 = MathF.Atan2(a.X, a.Y);
            float a1 = MathF.Atan2(b.X, b.Y);
            if (a1 < a0) a1 += MathF.PI * 2f;
            // Shift the silhouette inward. A column must have both angular
            // edges and both elevation edges entirely covered by the panel.
            float left = a0 + MathF.Asin(_margin / MathF.Sqrt(a2));
            float right = a1 - MathF.Asin(_margin / MathF.Sqrt(b2));
            int first = (int)MathF.Ceiling(left * PerRadian);
            int end = (int)MathF.Floor(right * PerRadian);
            if (first >= end) continue;
            if (top > bottom) Rasterize(first, end, normal, plane, bottom, top);
            if (secondHigh > secondLow) Rasterize(first, end, normal, plane, secondLow, secondHigh);
        }
        _valid = true;
    }

    private void Rasterize(int first, int end, Float2 n, float plane, float bottom, float top)
    {
        Float2 axis = s_directions[first & (Columns - 1)];
        float dot = axis.X * n.X + axis.Y * n.Y;
        for (int i = first; i < end; i++)
        {
            axis = s_directions[(i + 1) & (Columns - 1)];
            float previous = dot;
            dot = axis.X * n.X + axis.Y * n.Y;
            float min = MathF.Min(previous, dot);
            if (min < .18f) continue; // edge-on
            // The peak of cos(theta) may lie between the endpoints.
            float max = MathF.Min(1f, MathF.Max(previous, dot) + .0001f);
            float zFar = plane / min;
            float zNear = plane / max;
            float lo = bottom / (bottom >= 0 ? zNear : zFar);
            float hi = top / (top >= 0 ? zFar : zNear);
            int row0 = (int)MathF.Ceiling(Row(lo));
            int row1 = (int)MathF.Floor(Row(hi));
            int column = (i & (Columns - 1)) * Rows;
            if (row0 >= row1) continue;
            ref float nearest = ref _nearest[(i & (Columns - 1)) >> Shift];
            nearest = MathF.Min(nearest, zFar);
            // Both bounds come from Row and the interval is half-open.
            // Vector loads stay inside the column. Keep the scalar tail.
            int row = row0;
            if (Vector128.IsHardwareAccelerated && row1 - row >= 4)
            {
                var value = Vector128.Create(zFar);
                ref float rowBase = ref _depth[column];
                for (; row + 4 <= row1; row += 4)
                {
                    var depths = Vector128.LoadUnsafe(ref rowBase, (nuint)row);
                    Vector128.StoreUnsafe(Vector128.Min(value, depths),
                        ref rowBase, (nuint)row);
                }
            }
            for (; row < row1; row++)
            {
                ref float depth = ref _depth[column + row];
                depth = MathF.Min(depth, zFar);
            }
        }
    }

    /// <summary>
    /// Can any meshlet whose center lies inside this world sphere be hidden?
    /// A false result lets a visible instance skip further occlusion queries.
    /// A true result is inconclusive. Keep the individual tests in that case.
    /// </summary>
    public bool MayHideCenters(in Float3 center, float radius)
    {
        if (!_valid) return false;
        Float3 v = center - _eye;
        float d = MathF.Sqrt(v.X * v.X + v.Z * v.Z);
        if (!float.IsFinite(d) || !(radius >= 0f)) return true;
        // A hidden sphere must be blocked in the column through its center.
        // Cover every such column, including at the azimuth wrap. Inflate
        // for roundoff close to the eye. Enlarging the meshlet itself can
        // only bring its front nearer, so it needs no additional allowance.
        float r = radius + (d + radius + 1f) * 1e-5f;
        if (!(d > r)) return true;
        float far = d + r;
        float angle = MathF.Atan2(v.X, v.Z) * PerRadian;
        float extent = PerRadian * MathF.Min(MathF.PI * .5f, r / (d - r)) + .001f;
        int first = (int)MathF.Floor(angle - extent) >> Shift;
        int last = (int)MathF.Floor(angle + extent) >> Shift;
        for (int i = first; i <= last; ++i)
            if (_nearest[i & (_nearest.Length - 1)] < far) return true;
        return false;
    }

    /// <summary>True only if every bin touched by the sphere has a nearer blocker.</summary>
    public bool IsOccluded(in Float3 center, float radius)
    {
        if (!_valid || !(radius >= 0f)) return false;
        Float3 v = center - _eye;
        float r = radius + _margin;
        float d2 = v.X * v.X + v.Z * v.Z;
        if (!(d2 > 1.125f * r * r) || !float.IsFinite(d2) || !float.IsFinite(v.Y)) return false;
        float d = MathF.Sqrt(d2);
        float front = d - r;
        // Tangents to the sphere in a vertical plane through its center.
        // Bounding a sphere by its axial box overestimates the occupied
        // rows, especially for high angles looking down on a building.
        float q = d2 - r * r;
        float middle = v.Y * d;
        float delta = r * MathF.Sqrt(q + v.Y * v.Y);
        float low = (middle - delta) / q;
        float high = (middle + delta) / q;
        if (!float.IsFinite(low) || !float.IsFinite(high)) return false;
        // Round towards visibility at a bin boundary.
        int row0 = Math.Clamp((int)(Row(low) - .002f), 0, Rows-1);
        int row1 = Math.Clamp((int)(Row(high) + .002f), 0, Rows-1);
        float angle = MathF.Atan2(v.X, v.Z) * PerRadian;
        float extent = PerRadian * r / MathF.Sqrt(q) + .002f; // tan(asin(r/d)) >= asin(r/d)
        int start = (int)MathF.Floor(angle - extent);
        int end = (int)MathF.Floor(angle + extent);
        // Reject a visible upper corner before scanning the interior.
        int right = (end & (Columns - 1)) * Rows;
        if (_depth[right + row1] >= front) return false;
        // For spans of at least four rows the final vector ends on row1.
        // Overlapping a prior vector is harmless for this read-only maximum.
        if (Vector128.IsHardwareAccelerated && row1 - row0 >= 3)
        {
            var nearest = Vector128.Create(front);
            for (int col = start; col <= end; ++col)
            {
                int index = (col & (Columns - 1)) * Rows;
                ref float rowBase = ref _depth[index];
                for (int row = row0; row < row1 - 3; row += 4)
                    if (Vector128.GreaterThanOrEqualAny(
                        Vector128.LoadUnsafe(ref rowBase, (nuint)row), nearest)) return false;
                if (Vector128.GreaterThanOrEqualAny(
                    Vector128.LoadUnsafe(ref rowBase, (nuint)(row1 - 3)), nearest)) return false;
            }
            return true;
        }
        for (int col = start; col <= end; ++col)
        {
            int index = (col & (Columns - 1)) * Rows;
            for (int row = row0; row <= row1; row++)
                if (_depth[index + row] >= front) return false;
        }
        return true;
    }
}
