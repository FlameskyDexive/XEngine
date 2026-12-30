// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Runtime.CompilerServices;
using XEngine.Vector;
using static XEngine.Runtime.Rendering.VirtualGeometry.VirtualGeometryBatchData;

namespace XEngine.Runtime.Rendering.VirtualGeometry;

/// <summary>
/// Optional visibility tests on a completed geometry cut. These tests can discard
/// fully hidden meshlets without changing refinement, history or paging. Reuse a
/// filter per worker and view. Consume the ranges before changing the instance.
/// </summary>
public sealed class VirtualGeometryClusterFilter
{
    private Float3 _eye, _forward, _right, _up;
    private float _width, _height, _widthFactor, _heightFactor, _margin;
    private Float3 _position, _scale;
    private Quaternion _rotation;
    private float _stretch;
    private bool _clip;
    private VirtualGeometryViewBounds _swept;
    private PlanarReflectionVolume _reflection;
    private float _reflectionPad;
    private VirtualGeometryOcclusion? _occlusion;

    /// <summary>Set normalized camera axes and half-angle tangents including the
    /// angular guard band. Margin is an additional world-space allowance for
    /// camera motion between selection and presentation.</summary>
    public void SetFrustum(Float3 eye, Float3 forward, Float3 right, Float3 up,
        float tanHalfWidth, float tanHalfHeight, float margin)
    {
        _eye = eye;
        _forward = forward;
        _right = right;
        _up = up;
        _width = tanHalfWidth;
        _height = tanHalfHeight;
        _widthFactor = MathF.Sqrt(1 + _width * _width);
        _heightFactor = MathF.Sqrt(1 + _height * _height);
        _margin = MathF.Max(0, margin);
        _reflection = default;
        _swept = default;
    }

    /// <summary>
    /// Replace the symmetric frustum test with independent side bounds after
    /// configuring the same reference eye and axes using SetFrustum. For a
    /// reflected camera mirror the axes, retaining the original side bounds.
    /// </summary>
    public void SetClipBounds(in VirtualGeometryViewBounds bounds) => _swept = bounds;

    /// <summary>Clip the reflected view against the receiver as well as the
    /// frustum. Configure after SetFrustum. A new frustum clears this window.
    /// A default volume keeps aperture clipping disabled.</summary>
    public void SetReflection(in PlanarReflectionVolume volume, float margin)
    {
        _reflection = volume;
        _reflectionPad = MathF.Max(0, margin);
    }

    /// <summary>A fully enclosed instance may skip the frustum and reflection
    /// tests if its bounds fit both volumes. Pass an
    /// occlusion buffer built at this eye to check individual cluster bounds
    /// against opaque walls. Non-uniform scale inflates the enclosing radius.</summary>
    public void SetInstance(Float3 position, Quaternion rotation, Float3 scale,
        bool testFrustum, VirtualGeometryOcclusion? occlusion = null)
    {
        _position = position;
        _rotation = rotation;
        _scale = scale;
        _stretch = MathF.Max(MathF.Abs(scale.X), MathF.Max(MathF.Abs(scale.Y), MathF.Abs(scale.Z)));
        _clip = testFrustum;
        _occlusion = occlusion;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool Visible(in Cluster cluster)
    {
        Float3 center = _position + _rotation * (cluster.Center * _scale);
        float radius = cluster.Radius * _stretch;
        if (_clip)
        {
            if (_reflection.Valid && !_reflection.Intersects(center, radius + _reflectionPad))
                return false;
            Float3 point = center - _eye;
            float z = Float3.Dot(point, _forward);
            if (_swept.Enabled)
            {
                if (!_swept.Intersects(Float3.Dot(point, _right), Float3.Dot(point, _up), z, radius))
                    return false;
            }
            else
            {
                float padded = radius + _margin;
                if (z < -padded ||
                    MathF.Abs(Float3.Dot(point, _right)) > _width * z + _widthFactor * padded ||
                    MathF.Abs(Float3.Dot(point, _up)) > _height * z + _heightFactor * padded)
                    return false;
            }
        }
        return _occlusion == null || !_occlusion.IsOccluded(center, radius);
    }
}
