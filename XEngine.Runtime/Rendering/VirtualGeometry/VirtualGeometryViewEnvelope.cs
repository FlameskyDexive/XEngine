// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Vector;

namespace XEngine.Runtime.Rendering.VirtualGeometry;

/// <summary>
/// A symmetric culling frustum enclosing several perspective views while a
/// streamed selection remains on screen. Use the returned tangents for both
/// instance and cluster tests. Expand every sphere by Translation in world
/// space before testing the planes. The optical projection need not change.
/// This covers the supplied samples, not an arbitrary curve between poses.
/// </summary>
public struct VirtualGeometryViewEnvelope
{
    private readonly Float3 _eye, _forward, _right, _up;
    private Float4 _slopes;

    /// <summary>
    /// Compute the support of each side independently, with extra clearance in
    /// world units. Pass the eye positions of all the included samples. The
    /// reference eye itself is included implicitly. Use these planes instead
    /// of the symmetric tangents and translation margin for tighter clipping.
    /// </summary>
    public readonly VirtualGeometryViewBounds ClipBounds(ReadOnlySpan<Float3> eyes, float margin = 0)
        => new(_eye, _forward, _right, _up, _slopes, eyes, margin);

    public float TanHalfWidth { get; private set; }
    public float TanHalfHeight { get; private set; }
    public float Translation { get; private set; }

    // Both operands must have been copied from the same reference pose.
    internal void IncludeAligned(in VirtualGeometryViewEnvelope other)
    {
        var a = _slopes;
        var b = other._slopes;
        _slopes = new Float4(MathF.Max(a.X, b.X), MathF.Max(a.Y, b.Y),
            MathF.Max(a.Z, b.Z), MathF.Max(a.W, b.W));
        TanHalfWidth = MathF.Max(TanHalfWidth, other.TanHalfWidth);
        TanHalfHeight = MathF.Max(TanHalfHeight, other.TanHalfHeight);
        Translation = MathF.Max(Translation, other.Translation);
    }

    /// <summary>Supply orthonormal camera axes. Forward points into the view.</summary>
    public VirtualGeometryViewEnvelope(Float3 eye, Float3 forward, Float3 right, Float3 up,
        float tanHalfWidth, float tanHalfHeight)
    {
        if (!(tanHalfWidth > 0f && tanHalfHeight > 0f) ||
            !float.IsFinite(tanHalfWidth) || !float.IsFinite(tanHalfHeight))
            throw new ArgumentOutOfRangeException(nameof(tanHalfWidth));
        _eye = eye;
        _forward = forward;
        _right = right;
        _up = up;
        _slopes = new Float4(tanHalfWidth, tanHalfWidth, tanHalfHeight, tanHalfHeight);
        TanHalfWidth = tanHalfWidth;
        TanHalfHeight = tanHalfHeight;
    }

    /// <summary>
    /// Add a possible display pose. The extrema of x/z and y/z lie on the
    /// four corner rays as long as the entire lens faces the reference
    /// half-space. Return false without changing the envelope for invalid
    /// or rear-facing views. Subdivide the interval or refresh synchronously
    /// if such a pose is needed.
    /// </summary>
    public bool TryInclude(Float3 eye, Float3 forward, Float3 right, Float3 up,
        float tanHalfWidth, float tanHalfHeight)
    {
        if (!(tanHalfWidth > 0f && tanHalfHeight > 0f)) return false;
        Float3 delta = eye - _eye;
        float distance = MathF.Sqrt(Float3.Dot(delta, delta));
        if (!float.IsFinite(distance)) return false;
        var sides = _slopes;
        Float3 dx = right * tanHalfWidth, dy = up * tanHalfHeight;
        for (int i = 0; i < 4; i++)
        {
            Float3 row = (i & 1) == 0 ? forward - dy : forward + dy;
            Float3 ray = (i & 2) == 0 ? row - dx : row + dx;
            float depth = Float3.Dot(ray, _forward);
            if (!(depth > 1e-5f)) return false;
            float x = Float3.Dot(ray, _right) / depth;
            float y = Float3.Dot(ray, _up) / depth;
            if (!float.IsFinite(x) || !float.IsFinite(y)) return false;
            sides = new Float4(MathF.Max(sides.X, x), MathF.Max(sides.Y, -x),
                MathF.Max(sides.Z, y), MathF.Max(sides.W, -y));
        }
        _slopes = sides;
        TanHalfWidth = MathF.Max(sides.X, sides.Y);
        TanHalfHeight = MathF.Max(sides.Z, sides.W);
        Translation = MathF.Max(Translation, distance);
        return true;
    }
}
