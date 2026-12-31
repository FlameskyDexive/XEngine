// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Vector;

namespace XEngine.Runtime.Rendering.VirtualGeometry;

/// <summary>
/// Instance data for a mesh whose positions are quantized in its local
/// bounding box. Compatible with structured buffers and RGBA32F data
/// textures. Decode with ShaderLibrary/VirtualGeometryInstance.
/// </summary>
public static class VirtualGeometryInstance
{
    public const int VectorCount = 4;

    /// <summary>
    /// Supply the world-space box center, a unit rotation, nonzero signed
    /// instance scale and full local box extents. The fourth center component
    /// is available to the caller. Zero local extents (flat meshes) are valid.
    /// </summary>
    public static void Pack(Span<Float4> destination, Float3 center, Quaternion rotation, Float3 scale,
        Float3 extent, float userData = 0)
    {
        if (destination.Length < VectorCount)
            throw new ArgumentException("Need four instance vectors.", nameof(destination));
        if (!Finite(center))
            throw new ArgumentOutOfRangeException(nameof(center));
        if (!(MathF.Abs(Quaternion.LengthSquared(rotation) - 1f) < .0001f))
            throw new ArgumentOutOfRangeException(nameof(rotation), "Expected a unit quaternion.");
        if (!Finite(extent) || extent.X < 0 || extent.Y < 0 || extent.Z < 0)
            throw new ArgumentOutOfRangeException(nameof(extent));
        if (!Finite(scale) || !ValidScale(scale.X) || !ValidScale(scale.Y) || !ValidScale(scale.Z))
            throw new ArgumentOutOfRangeException(nameof(scale), "Expected finite, invertible scale.");
        // Normal columns are R / S. Multiplying each by E * S^2 also
        // yields the corresponding position column R * E * S. Keep the
        // sign of mirrored transforms, even for a degenerate box.
        var k = extent * scale * scale;
        if (!Finite(k))
            throw new ArgumentOutOfRangeException(nameof(scale), "The scaled extent overflows the packed format.");
        destination[0] = new Float4(center, userData);
        destination[1] = new Float4((rotation * Float3.UnitX) / scale.X, k.X);
        destination[2] = new Float4((rotation * Float3.UnitY) / scale.Y, k.Y);
        destination[3] = new Float4((rotation * Float3.UnitZ) / scale.Z, k.Z);
    }

    private static bool ValidScale(float s) => float.IsFinite(1f / s);
    private static bool Finite(Float3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}
