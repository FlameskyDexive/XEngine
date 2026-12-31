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
    private const float Hysteresis = 1.16f;
    private readonly float _edgeScale;
    private readonly float _stretch, _pixels, _near;

    /// <summary>Zero allowed pixels requests the original triangles, including
    /// topological changes with zero measured error. Page availability still
    /// applies. For a reference render, first verify full residency.</summary>
    public bool RequestsOriginal { get; }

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
        RequestsOriginal = allowedPixels == 0;
        _pixels = _stretch / MathF.Max(1e-10f, unitsPerPixelAtUnitDepth * allowedPixels);
        _near = MathF.Max(0, nearPlane);
    }

    /// <summary>Can the diameter of a world-space sphere reach the pixel
    /// tolerance? Use the optical depth and squared distance from the same
    /// view, including for planar reflections. The tolerance is the world
    /// size of the allowed number of pixels at unit depth. Test the frustum
    /// separately. Returns a conservative answer even for a clipped sphere.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool MayCoverPixels(float radius, float depth, float distanceSquared,
        float nearPlane, float toleranceAtUnitDepth)
    {
        // The maximum magnification of perspective projection is |p| / z².
        // Bound |p| by the farthest point in the sphere, and z by its nearest
        // visible depth. A purely radial cutoff loses objects near corners.
        float z = MathF.Max(nearPlane, depth - radius);
        float diameter = 2 * radius;
        float unit = z * toleranceAtUnitDepth;
        if (diameter >= unit) return true;
        float bound = z * unit - diameter * radius;
        return bound <= 0 || diameter * diameter * distanceSquared >= bound * bound;
    }

    // E / max(near, |c-eye| - r) projected onto the current raster.
    // Enter at the requested error. Keep a refined group for a small extra
    // interval when pulling back to avoid flicker at a stationary threshold.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool Wants(Level level, bool previouslyActive)
    {
        float reach = level.Error * _pixels * (previouslyActive ? Hysteresis : 1f);
        if (reach <= _near && reach * reach * _edgeScale <= _near * _near) return false;
        Float3 delta = level.Center * _scale - _eye;
        float radius = level.Radius * _stretch;
        float distanceSq = Float3.Dot(delta, delta);
        float radial = reach + radius;
        if (distanceSq < radial * radial) return true;
        if (_edgeScale <= 1f) return false;

        // The largest singular value of perspective projection at p in
        // focal-length units is |p| / z^2. Clip the bound at the corner of
        // the visible lens and reject obviously distant spheres first.
        float corner = reach * _edgeScale + radius;
        if (distanceSq >= corner * corner) return false;
        float axial = Float3.Dot(_forward, delta);
        float depth = MathF.Max(_near, axial - radius);
        float test = depth * depth - reach * radius;
        if (test > 0 && test * test >= reach * reach * distanceSq) return false;
        if (depth <= reach || radius <= 0) return true;

        // The nearest and most distant points of a sphere cannot coincide.
        // For p = c + v, |v| <= r, refine if |p|^2 - z^4 / reach^2 > 0.
        // A tangent to z^4 at depth is a global lower bound. Maximizing
        // the remaining linear term over v costs one support test against
        // c - u * forward. No square root is needed, even off-axis.
        float ratio = depth / reach;
        float u = 2f * depth * ratio * ratio;
        float margin = (2f * axial - 1.5f * depth) * u - (distanceSq + radius * radius);
        // Inflate the support slightly for rounding in large world coordinates.
        margin -= 2e-5f * (distanceSq + u * u + radius * radius);
        if (!(margin > 0) || !float.IsFinite(margin)) return true;
        Float3 axis = delta - u * _forward;
        float limit = 4f * radius * radius * Float3.Dot(axis, axis);
        return !(margin * margin > limit);
    }

    // Use the same radial, angular and depth bounds as Wants, enclosing
    // every group in the prefix and assuming all were previously refined.
    // Both radius and error are nondecreasing, so binary search is safe.
    // Pad the sphere for roundoff when subtracting large model pivots.
    internal int InactivePrefix(Part part)
    {
        var bounds = part.Prefixes;
        if (bounds.Length == 0) return 0;
        Float3 center = part.Levels[^1].Center * _scale;
        Float3 delta = center - _eye;
        float distance = MathF.Sqrt(Float3.Dot(delta, delta));
        float pivot = MathF.Max(MathF.Abs(center.X), MathF.Max(MathF.Abs(center.Y), MathF.Abs(center.Z)));
        float guard = 1e-5f * (pivot + distance + 1);
        // Disable the tighter depth bound when the supplied axis has
        // length greater than one beyond normalization noise.
        float depth = Float3.Dot(_forward, _forward) <= 1.00001f ? Float3.Dot(_forward, delta) : 0;
        float factor = Hysteresis * _pixels;
        int low = 0, high = bounds.Length;
        while (low < high)
        {
            int mid = (low + high) >> 1;
            var bound = bounds[mid];
            float radius = bound.Radius * _stretch + guard;
            float reach = bound.Error * factor;
            float near = MathF.Max(_near, depth - radius);
            if (reach * _edgeScale + radius < distance ||
                reach + radius < distance && reach * (distance + radius) < near * near)
                low = mid + 1;
            else high = mid;
        }
        return low * Part.BlockSize;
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
    private readonly int _first;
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
        bool original = projection.RequestsOriginal;
        _first = original ? 0 : projection.InactivePrefix(part);
        if (_first != 0) history[.._first].Clear();
        bool anticipate = stream is { CanAnticipate: true };
        for (int i = levels.Length - 2; i >= _first; i--)
        {
            Level level = levels[i];
            bool wanted = original || projection.Wants(level, history[i] == 1);
            // Reuse the same conservative projection and hysteresis band as
            // retreat. Warm pages on approach without moving the cut early.
            if (anticipate && !wanted && projection.Wants(level, true))
                stream!.Anticipate(level);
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
    public Enumerator Ranges(bool separateClusters = false) => new(_levels, _active, separateClusters, null, _first);

    /// <summary>Coalesce visible spans within a group after optional frustum
    /// and occlusion tests. Debug views can still request one span per cluster.</summary>
    public Enumerator Ranges(bool separateClusters, VirtualGeometryClusterFilter? filter)
        => new(_levels, _active, separateClusters, filter, _first);

    /// <summary>Coalesce neighboring visible clusters only while their displayed
    /// depth stays equal. A group may contain both terminal and simplified
    /// clusters, so grouping by level alone changes the inspection image.</summary>
    public Enumerator RangesByDepth(VirtualGeometryClusterFilter? filter = null)
        => new(_levels, _active, false, filter, _first, true);

    public readonly record struct Range(Level Level, int FirstCluster, int ClusterCount, int FirstIndex, int IndexCount);

    public ref struct Enumerator
    {
        private readonly Level[] _levels;
        private readonly ReadOnlySpan<byte> _active;
        private readonly bool _separate, _byDepth;
        private readonly VirtualGeometryClusterFilter? _filter;
        private int _group, _cluster, _offset;
        public Range Current { get; private set; }
        internal Enumerator(Level[] levels, ReadOnlySpan<byte> active, bool separate, VirtualGeometryClusterFilter? filter, int first, bool byDepth = false)
        {
            _group = first;
            _levels = levels;
            _active = active;
            _separate = separate;
            _byDepth = byDepth;
            _filter = filter;
        }
        public readonly Enumerator GetEnumerator() => this;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private readonly int Depth(int child) => child < 0 ? 0 : _levels[child].Depth + 1;

        public bool MoveNext()
        {
            for (; _group < _levels.Length; _group++, _cluster = _offset = 0)
            {
                if (_active[_group] == 0) continue;
                var level = _levels[_group];
                if (_cluster == 0 && level.CommonChild != Level.Mixed)
                {
                    // The same decision and depth apply to every cluster.
                    // Per-cluster inspection still needs separate indices.
                    if (level.CommonChild >= 0 && _active[level.CommonChild] == 1) continue;
                    if (!_separate && _filter == null)
                    {
                        Current = new Range(level, 0, level.Clusters.Length, level.First, level.Count);
                        _group++;
                        return true;
                    }
                }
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
                    } while (!_separate && _cluster < level.Clusters.Length &&
                        (!_byDepth || Depth(level.Refines[start]) == Depth(level.Refines[_cluster])));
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
