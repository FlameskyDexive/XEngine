// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Runtime.CompilerServices;
using XEngine.Vector;

namespace XEngine.Runtime.Rendering.VirtualGeometry;

/// <summary>
/// Five planes of a swept perspective view, expressed in coordinates relative
/// to its reference camera. Each side has an independent slope and offset.
/// The caller applies the far plane. The default value leaves clipping off.
/// </summary>
public readonly struct VirtualGeometryViewBounds
{
    private readonly Float4 _slope, _length, _offset;
    private readonly float _back;
    public bool Enabled => _length.X > 0f;

    internal VirtualGeometryViewBounds(in Float3 eye, in Float3 forward, in Float3 right, in Float3 up,
        Float4 slopes, ReadOnlySpan<Float3> eyes, float margin)
    {
        if (margin < 0 || !float.IsFinite(margin)) throw new ArgumentOutOfRangeException(nameof(margin));
        _slope = slopes;
        static float Length(float t) => MathF.Sqrt(1f + t * t);
        _length = new(Length(slopes.X), Length(slopes.Y), Length(slopes.Z), Length(slopes.W));
        float r = 0, l = 0, t = 0, b = 0, back = 0;
        foreach (ref readonly var sample in eyes)
        {
            var d = sample - eye;
            float x = Float3.Dot(d, right), y = Float3.Dot(d, up), z = Float3.Dot(d, forward);
            if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z))
                throw new ArgumentOutOfRangeException(nameof(eyes));
            // Each plane has a nonpositive dot product with every lens
            // direction. Its support value therefore occurs at an eye.
            r = MathF.Max(r,  x - z * slopes.X);
            l = MathF.Max(l, -x - z * slopes.Y);
            t = MathF.Max(t,  y - z * slopes.Z);
            b = MathF.Max(b, -y - z * slopes.W);
            back = MathF.Max(back, -z);
        }
        _back = back + margin;
        _offset = new Float4(r, l, t, b) + _length * margin;
    }

    /// <summary>Signed right, up and forward coordinates in world units.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Intersects(float x, float y, float z, float radius) =>
        !Enabled || Inside(x, y, z, radius);

    /// <summary>True if a sphere cannot cross any of the five clipping planes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Contains(float x, float y, float z, float radius) =>
        Enabled && Inside(x, y, z, -radius);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool Inside(float x, float y, float z, float radius) =>
        z >= -_back - radius &&
         x <= _slope.X * z + _offset.X + _length.X * radius &&
        -x <= _slope.Y * z + _offset.Y + _length.Y * radius &&
         y <= _slope.Z * z + _offset.Z + _length.Z * radius &&
        -y <= _slope.W * z + _offset.W + _length.W * radius;
}
