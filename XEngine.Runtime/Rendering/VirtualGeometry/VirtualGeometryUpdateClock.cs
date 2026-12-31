// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Diagnostics;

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

    // One clock per independently staged view. Keep wall time separate from
    // simulation time: an offline capture, a paused camera or variable time
    // scale must not change the update period used to predict camera motion.
    private long _lastYield;

    /// <summary>Mark the end of the single-threaded update on every frame,
    /// including frames spent only publishing previous work.</summary>
    public void MarkYield() => _lastYield = Stopwatch.GetTimestamp();

    /// <summary>Bound the work in this frame using time spent outside selection
    /// since the previous yield. A slower traversal gets a larger minimum share
    /// to keep the next cut inside the prediction window under GPU backpressure.
    /// The pixel error and the requested set of pages are unchanged.</summary>
    public readonly double SliceMilliseconds(in WorldRenderBudget budget,
        double frameBudgetMilliseconds = 1000d / 60)
        => ScheduleSlice(budget.GeometrySliceMilliseconds,
            _lastYield == 0 ? 0 : Stopwatch.GetElapsedTime(_lastYield).TotalMilliseconds,
            frameBudgetMilliseconds);

    internal readonly double ScheduleSlice(double ceiling, double elapsed, double target)
    {
        if (!(target > 0) || !double.IsFinite(target))
            throw new ArgumentOutOfRangeException(nameof(target));
        if (!(ceiling > 0) || !double.IsFinite(ceiling))
            throw new ArgumentOutOfRangeException(nameof(ceiling));
        if (!(elapsed > 0) || !double.IsFinite(elapsed) || elapsed >= target * 8) return ceiling;

        // Reserve a tenth of the interval for a final partial batch and
        // variations in post-update work. Cutting the slice to zero on a
        // full frame would starve the selector as the camera keeps moving.
        double pressure = Math.Clamp((Period - .14) / (.44 - .14), 0, 1);
        double minimum = ceiling * (.46 + .36 * pressure);
        return Math.Clamp(.9 * target - elapsed, minimum, ceiling);
    }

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
    /// A worker evaluates one whole set between submissions. Estimate a
    /// shorter interval than a time-sliced browser walk. Bound prediction
    /// after pauses and protect the displayed pose on both sides of the
    /// estimate. This interval uses the same central error sample for each
    /// set, with the full swept frustum for conservative visibility.
    /// </summary>
    public readonly (float Lead, float Radius) PredictWorker()
    {
        float period = MathF.Min(.0625f, Period);
        return (1.08f * period, .05f + period * 1.36f);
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
