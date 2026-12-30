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
    public float TanHalfWidth { get; private set; }
    public float TanHalfHeight { get; private set; }
    public float Translation { get; private set; }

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
        float x = TanHalfWidth, y = TanHalfHeight;
        Float3 dx = right * tanHalfWidth, dy = up * tanHalfHeight;
        for (int i = 0; i < 4; i++)
        {
            Float3 row = (i & 1) == 0 ? forward - dy : forward + dy;
            Float3 ray = (i & 2) == 0 ? row - dx : row + dx;
            float depth = Float3.Dot(ray, _forward);
            if (!(depth > 1e-5f)) return false;
            x = MathF.Max(x, MathF.Abs(Float3.Dot(ray, _right)) / depth);
            y = MathF.Max(y, MathF.Abs(Float3.Dot(ray, _up)) / depth);
        }
        if (!float.IsFinite(x) || !float.IsFinite(y)) return false;
        TanHalfWidth = x;
        TanHalfHeight = y;
        Translation = MathF.Max(Translation, distance);
        return true;
    }
}
