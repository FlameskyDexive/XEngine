// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Vector;

namespace XEngine.Runtime.Rendering.VirtualGeometry;

/// <summary>
/// Reusable sampled frusta around one reference pose. Cache the four extremal
/// slopes of each lens once, then combine any consecutive samples for side
/// clipping, reflection apertures and swept occlusion. The reference pose is
/// always included. A path bounds the supplied poses only.
/// </summary>
public sealed class VirtualGeometryViewPath
{
    private readonly Float3[] _eyes;
    private readonly VirtualGeometryViewEnvelope[] _poses;
    private VirtualGeometryViewEnvelope _reference, _all;
    private bool _initialized;

    public VirtualGeometryViewPath(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _eyes = new Float3[capacity];
        _poses = new VirtualGeometryViewEnvelope[capacity];
    }

    public int Capacity => _eyes.Length;
    public int Count { get; private set; }
    public ReadOnlySpan<Float3> Eyes => _eyes.AsSpan(0, Count);
    public float Translation => _all.Translation;

    /// <summary>Culling angles relative to the reference pose.</summary>
    public float TanHalfWidth => _all.TanHalfWidth;
    public float TanHalfHeight => _all.TanHalfHeight;

    /// <summary>Largest optical half-angle tangents, independent of camera turn.</summary>
    public float LensWidth { get; private set; }
    public float LensHeight { get; private set; }

    /// <summary>Discard the previous samples. No storage is reallocated.</summary>
    public void Clear()
    {
        Count = 0;
        _reference = _all = default;
        _initialized = false;
        LensWidth = LensHeight = 0;
    }

    public void Begin(Float3 eye, Float3 forward, Float3 right, Float3 up, float tanHalfWidth, float tanHalfHeight)
    {
        _reference = _all = new VirtualGeometryViewEnvelope(eye, forward, right, up, tanHalfWidth, tanHalfHeight);
        Count = 0;
        _initialized = true;
        LensWidth = tanHalfWidth;
        LensHeight = tanHalfHeight;
    }

    /// <summary>Append one sample. Returns false for an invalid or rear-facing
    /// frustum without changing the previous path. Split or rebuild the view.</summary>
    public bool TryAppend(Float3 eye, Float3 forward, Float3 right, Float3 up, float tanHalfWidth, float tanHalfHeight)
    {
        if (!_initialized || Count == Capacity) throw new InvalidOperationException("Begin a path with space for another sample.");
        var pose = _reference;
        if (!pose.TryInclude(eye, forward, right, up, tanHalfWidth, tanHalfHeight)) return false;
        _eyes[Count] = eye;
        _poses[Count++] = pose;
        _all.IncludeAligned(in pose);
        LensWidth = MathF.Max(LensWidth, tanHalfWidth);
        LensHeight = MathF.Max(LensHeight, tanHalfHeight);
        return true;
    }

    /// <summary>Use the corresponding slice of Eyes for swept occlusion.
    /// A cleared path has no additional clip planes.</summary>
    public VirtualGeometryViewBounds ClipBounds(int first, int count, float margin = 0)
    {
        var samples = Eyes.Slice(first, count);
        if (!_initialized) return default;
        if (count == Count) return _all.ClipBounds(samples, margin);
        var pose = _reference;
        for (int i = first; i < first + count; i++) pose.IncludeAligned(in _poses[i]);
        return pose.ClipBounds(samples, margin);
    }
}
