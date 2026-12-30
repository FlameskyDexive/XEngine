// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

namespace XEngine.Runtime.Rendering.VirtualGeometry;

/// <summary>
/// Estimates when a staged selection will be displayed. Use one clock per
/// independently updated view. Times are in seconds of camera motion. This
/// changes culling and scheduling only. Keep the render camera at the live pose.
/// </summary>
public struct VirtualGeometryUpdateClock
{
    private const float ExtraGuard = .146f, GuardScale = 1.12f;
    private float _period;

    /// <summary>Estimated time between complete selections.</summary>
    public readonly float Period => _period > 0 ? _period : .14f;

    /// <summary>
    /// Report the time from the first selection slice to final publication.
    /// A newly exposed block can get expensive within one update. React to
    /// rising costs immediately and decay gradually when the view contracts.
    /// Ignore time spent paused and samples interrupted by a seek.
    /// </summary>
    public void Observe(float elapsed)
    {
        if (!(elapsed > 0) || !float.IsFinite(elapsed)) return;
        float current = Period;
        float measured = Math.Clamp(elapsed, .035f, .44f);
        _period = measured >= current ? measured : current + .48f * (measured - current);
    }

    /// <summary>
    /// Sample the camera at now + Lead, with additional visibility samples
    /// from -Radius to +Radius around that pose. These are predictions.
    /// Force a fresh whole view for discontinuities or a reversed frustum.
    /// </summary>
    public readonly (float Lead, float Radius) Predict(int segments)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(segments, 1);
        float period = Period;
        return segments == 1
            ? (1.46f * period, .088f + 1.03f * period)
            : (.042f + 1.4f * period, ExtraGuard + GuardScale * period);
    }

    /// <summary>
    /// Offset in seconds to subtract from the predicted pose for the error
    /// projection of a disjoint set. A set is normally held for one whole
    /// update. Its display interval is shifted one slice earlier than the
    /// following set. An atomic view uses the final set with zero lag.
    /// </summary>
    public static float ProjectionLag(float radius, int segment, int segments)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(segments, 1);
        if ((uint)segment >= (uint)segments) throw new ArgumentOutOfRangeException(nameof(segment));
        if (!(radius >= 0) || !float.IsFinite(radius)) throw new ArgumentOutOfRangeException(nameof(radius));
        if (segments == 1 || radius <= ExtraGuard) return 0;
        float period = (radius - ExtraGuard) / GuardScale;
        return (segments - 1 - segment) * period / segments;
    }

    /// <summary>
    /// Select a contiguous range of visibility samples for one zero-based
    /// set. Pass the predicted radius, and an even number of equally spaced
    /// samples on either side of the reference pose, excluding the center.
    /// For views published atomically at the end use the final set. Round
    /// outwards and retain part of the overlap for scheduler jitter.
    /// </summary>
    public static (int First, int Count) SampleRange(int count, float radius, int segment, int segments)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(segments, 1);
        if ((uint)segment >= (uint)segments) throw new ArgumentOutOfRangeException(nameof(segment));
        if (count < 0 || (count & 1) != 0) throw new ArgumentOutOfRangeException(nameof(count));
        if (!(radius >= 0) || !float.IsFinite(radius)) throw new ArgumentOutOfRangeException(nameof(radius));
        if (segments == 1 || count == 0 || radius <= ExtraGuard) return (0, count);
        float interval = (radius - ExtraGuard) / GuardScale;
        float step = interval * .76f / segments * (count / 2) / radius;
        int first = (int)(segment * step);
        return (first, count - first - (int)((segments - 1 - segment) * step));
    }
}
