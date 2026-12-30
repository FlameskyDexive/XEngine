// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Runtime.CompilerServices;
using XEngine.Vector;
using static XEngine.Runtime.Rendering.VirtualGeometry.VirtualGeometryBatchData;

namespace XEngine.Runtime.Rendering.VirtualGeometry;

/// <summary>Screen-space error in the local axes of an instance. Create once
/// per visible instance, then reuse for all of its material ranges. Bounds
/// remain conservative with non-uniform or reflected transforms.</summary>
public readonly struct VirtualGeometryProjection
{
    private readonly Float3 _eye, _scale, _forward;
    private readonly float _edgeScale;
    private readonly float _stretch, _pixels, _near;

    public VirtualGeometryProjection(Float3 camera, Float3 translation, Quaternion rotation, Float3 scale,
        float unitsPerPixelAtUnitDepth, float allowedPixels, float nearPlane)
        : this(camera, translation, rotation, scale, unitsPerPixelAtUnitDepth, allowedPixels, nearPlane, default, 0, 0)
    {
    }

    /// <summary>A perspective raster. Pass the normalized optical axis pointing
    /// from the camera into the scene, and the tangents of the horizontal and
    /// vertical half-angles (including any culling guard band). These bounds
    /// limit refinement for spheres that extend outside the visible lens.</summary>
    public VirtualGeometryProjection(Float3 camera, Float3 translation, Quaternion rotation, Float3 scale,
        float unitsPerPixelAtUnitDepth, float allowedPixels, float nearPlane, Float3 forward,
        float tanHalfWidth, float tanHalfHeight)
    {
        var inverse = Quaternion.Inverse(rotation);
        _eye = inverse * (camera - translation);
        _forward = inverse * forward;
        _edgeScale = 1f + tanHalfWidth * tanHalfWidth + tanHalfHeight * tanHalfHeight;
        _scale = scale;
        _stretch = MathF.Max(MathF.Abs(scale.X), MathF.Max(MathF.Abs(scale.Y), MathF.Abs(scale.Z)));
        _pixels = _stretch / MathF.Max(1e-10f, unitsPerPixelAtUnitDepth * allowedPixels);
        _near = MathF.Max(0, nearPlane);
    }

    // E / max(near, |c-eye| - r) projected onto the current raster.
    // Enter at the requested error. Keep a refined group for a small extra
    // interval when pulling back to avoid flicker at a stationary threshold.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool Wants(Level level, bool previouslyActive)
    {
        float reach = level.Error * _pixels * (previouslyActive ? 1.16f : 1f);
        if (reach <= _near && reach * reach * _edgeScale <= _near * _near) return false;
        Float3 delta = level.Center * _scale - _eye;
        float radius = level.Radius * _stretch;
        float distanceSq = Float3.Dot(delta, delta);
        float radial = reach + radius;
        if (distanceSq < radial * radial) return true;
        if (_edgeScale <= 1f) return false;

        // The largest singular value of the perspective projection at p
        // (in focal-length units) is |p| / z^2. The sphere gives an upper
        // bound (|center| + radius) / (center.z - radius)^2. Outside the
        // frustum, clamp to sec^2 of the corner angle to bound extra work.
        // Both comparisons avoid square roots in the per-group loop.
        float corner = reach * _edgeScale + radius;
        if (distanceSq >= corner * corner) return false;
        float depth = MathF.Max(_near, Float3.Dot(_forward, delta) - radius);
        float test = depth * depth - reach * radius;
        return test <= 0 || test * test < reach * reach * distanceSq;
    }
}

/// <summary>Allocation-free DAG frontier. Keep one byte per group in persistent
/// instance storage. A zeroed/new span is valid. The span is also scratch for
/// evaluating parent dependencies in topological order. Consume the result
/// before reusing its history. A cluster is either drawn or fully replaced.</summary>
public readonly ref struct VirtualGeometryClusterCut
{
    private readonly Level[] _levels;
    private readonly ReadOnlySpan<byte> _active;
    public int Count => _levels.Length;

    public VirtualGeometryClusterCut(Part part, in VirtualGeometryProjection projection,
        Span<byte> history, VirtualGeometryBatchStream? stream = null, int priority = 1)
    {
        if (!part.HasHierarchy || history.Length < part.Levels.Length)
            throw new ArgumentException("A v2 part and one history byte per group are required.");
        var levels = part.Levels;
        _levels = levels;
        _active = history[..levels.Length];
        history[levels.Length - 1] = 1;
        for (int i = levels.Length - 2; i >= 0; i--)
        {
            Level level = levels[i];
            bool wanted = projection.Wants(level, history[i] == 1);
            // Request the full path concurrently. Rendering still waits for
            // every parent that carries a piece of this group's approximation.
            bool available = wanted && (stream != null ? stream.RequestGroup(level, priority) : level.Ready);
            if (available)
            {
                foreach (int parent in level.Parents)
                    if (history[parent] != 1) { available = false; break; }
            }
            history[i] = available ? (byte)1 : (byte)0;
            if (available) stream?.PinGroup(level);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Active(int group) => _active[group] == 1;

    /// <summary>Test a cluster only after checking that its group is active.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Draws(int child) => child < 0 || _active[child] != 1;

    /// <summary>Enumerate consecutive visible index spans, optionally separating
    /// every meshlet for debugging or additional frustum / occlusion tests.</summary>
    public Enumerator Ranges(bool separateClusters = false) => new(_levels, _active, separateClusters, null);

    /// <summary>Coalesce visible spans within a group after optional frustum
    /// and occlusion tests. Debug views can still request one span per cluster.</summary>
    public Enumerator Ranges(bool separateClusters, VirtualGeometryClusterFilter? filter)
        => new(_levels, _active, separateClusters, filter);

    public readonly record struct Range(Level Level, int FirstCluster, int ClusterCount, int FirstIndex, int IndexCount);

    public ref struct Enumerator
    {
        private readonly Level[] _levels;
        private readonly ReadOnlySpan<byte> _active;
        private readonly bool _separate;
        private readonly VirtualGeometryClusterFilter? _filter;
        private int _group, _cluster, _offset;
        public Range Current { get; private set; }
        internal Enumerator(Level[] levels, ReadOnlySpan<byte> active, bool separate, VirtualGeometryClusterFilter? filter)
        {
            _levels = levels;
            _active = active;
            _separate = separate;
            _filter = filter;
        }
        public readonly Enumerator GetEnumerator() => this;

        public bool MoveNext()
        {
            for (; _group < _levels.Length; _group++, _cluster = _offset = 0)
            {
                if (_active[_group] == 0) continue;
                var level = _levels[_group];
                while (_cluster < level.Clusters.Length)
                {
                    int start = _cluster, first = _offset, count = 0;
                    do
                    {
                        int k = _cluster++;
                        int child = level.Refines[k];
                        ref readonly var cluster = ref level.Clusters[k];
                        int indices = (int)cluster.Count;
                        _offset += indices;
                        if ((child >= 0 && _active[child] == 1) || (_filter != null && !_filter.Visible(in cluster)))
                            break;
                        count += indices;
                    } while (!_separate && _cluster < level.Clusters.Length);
                    if (count == 0) continue;
                    // A hidden cluster consumed while finding the end of a run
                    // advances the next start, but is never part of this span.
                    int end = first + count == _offset ? _cluster : _cluster - 1;
                    Current = new Range(level, start, end - start, level.First + first, count);
                    return true;
                }
            }
            return false;
        }
    }
}
