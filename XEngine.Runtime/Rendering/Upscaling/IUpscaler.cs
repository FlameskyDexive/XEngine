// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Runtime.Rendering;

/// <summary>
/// Selects how an upscaler's render resolution is determined (Unity 7000.0.0b1 Core RP parity).
/// </summary>
public enum UpscalerResolutionMode : byte
{
    /// <summary>The upscaler's quality preset pins a fixed render resolution.</summary>
    QualityMode = 0,
    /// <summary>The pipeline drives render scale / DRS and the upscaler only clamps within supported bounds.</summary>
    CustomScaling = 1,
}

/// <summary>
/// How an upscaler constrains the pipeline's render resolution (Unity 7000.0.0b1 Core RP parity).
/// </summary>
public enum UpscalerResolutionConstraint : byte
{
    /// <summary>Unconstrained: pipeline drives render resolution freely.</summary>
    None = 0,
    /// <summary>Pinned: pipeline renders strictly at <see cref="UpscalerResolutionInfo.QualityModeResolution"/>.</summary>
    Fixed = 1,
    /// <summary>Bounded: pipeline clamps dynamic render resolution to <c>[MinResolution, MaxResolution]</c>.</summary>
    Range = 2,
}

/// <summary>Standardized quality presets shared across STP, FSR 2/3, DLSS, XeSS, and MetalFX plugins.</summary>
public enum UpscalerQualityMode : byte
{
    Native = 0,
    UltraQuality = 1,
    Quality = 2,
    Balanced = 3,
    Performance = 4,
    UltraPerformance = 5,
}

/// <summary>Texture channel from which a temporal upscaler reads its reactive mask.</summary>
public enum ReactiveMaskSource : byte
{
    None = 0,
    Color = 1,
    Stencil = 2,
}

/// <summary>Per-camera upscaler configuration passed into <see cref="IUpscaler"/> each frame.</summary>
public readonly struct UpscalerOptions
{
    public readonly UpscalerResolutionMode ResolutionMode;
    public readonly UpscalerQualityMode QualityMode;
    public readonly bool EnableSharpening;
    public readonly float Sharpness;

    public UpscalerOptions(
        UpscalerResolutionMode resolutionMode = UpscalerResolutionMode.QualityMode,
        UpscalerQualityMode qualityMode = UpscalerQualityMode.Quality,
        bool enableSharpening = false,
        float sharpness = 0.5f)
    {
        ResolutionMode = resolutionMode;
        QualityMode = qualityMode;
        EnableSharpening = enableSharpening;
        Sharpness = Math.Clamp(sharpness, 0f, 1f);
    }

    public static UpscalerOptions Default => new();
}

/// <summary>
/// Resolution bounds reported by an <see cref="IUpscaler"/> for a given display resolution and options
/// (Unity 7000.0.0b1 <c>UpscalerResolutionInfo</c> parity).
/// </summary>
public readonly struct UpscalerResolutionInfo
{
    public readonly Int2 QualityModeResolution;
    public readonly UpscalerResolutionConstraint Constraint;
    public readonly Int2 MinResolution;
    public readonly Int2 MaxResolution;
    public readonly float RecommendedMinScale;

    public UpscalerResolutionInfo(
        Int2 qualityModeResolution,
        UpscalerResolutionConstraint constraint,
        Int2 minResolution,
        Int2 maxResolution,
        float recommendedMinScale = 0f)
    {
        QualityModeResolution = qualityModeResolution;
        Constraint = constraint;
        MinResolution = minResolution;
        MaxResolution = maxResolution;
        RecommendedMinScale = recommendedMinScale;
    }

    public static UpscalerResolutionInfo Fixed(Int2 resolution)
        => new(resolution, UpscalerResolutionConstraint.Fixed, resolution, resolution);

    public static UpscalerResolutionInfo Range(Int2 min, Int2 max, float recommendedMinScale = 0f)
    {
        UpscalerResolutionConstraint constraint = (min.X != max.X || min.Y != max.Y)
            ? UpscalerResolutionConstraint.Range
            : UpscalerResolutionConstraint.None;
        return new UpscalerResolutionInfo(max, constraint, min, max, recommendedMinScale);
    }

    public static UpscalerResolutionInfo Unconstrained(Int2 displayResolution, float recommendedMinScale = 0f)
        => new(displayResolution, UpscalerResolutionConstraint.None, displayResolution, displayResolution, recommendedMinScale);

    /// <summary>Resolves the effective render resolution given a pipeline-requested resolution.</summary>
    public Int2 ResolveRenderResolution(Int2 requested) => Constraint switch
    {
        UpscalerResolutionConstraint.Fixed => QualityModeResolution,
        UpscalerResolutionConstraint.Range => new Int2(
            Math.Clamp(requested.X, MinResolution.X, MaxResolution.X),
            Math.Clamp(requested.Y, MinResolution.Y, MaxResolution.Y)),
        _ => new Int2(Math.Max(1, requested.X), Math.Max(1, requested.Y)),
    };
}

/// <summary>Per-frame GPU inputs and outputs supplied to <see cref="IUpscaler.Record"/>.</summary>
public readonly struct UpscalerDispatchContext
{
    public readonly CommandBuffer Command;
    public readonly RenderTexture InputColor;
    public readonly RenderTexture OutputColor;
    public readonly Texture2D? DepthTexture;
    public readonly Texture2D? MotionVectors;
    public readonly Texture2D? ReactiveMask;
    public readonly Int2 RenderResolution;
    public readonly Int2 DisplayResolution;
    public readonly Float2 JitterOffset;
    public readonly int FrameIndex;
    public readonly UpscalerOptions Options;

    public UpscalerDispatchContext(
        CommandBuffer command,
        RenderTexture inputColor,
        RenderTexture outputColor,
        Int2 renderResolution,
        Int2 displayResolution,
        Float2 jitterOffset,
        int frameIndex,
        in UpscalerOptions options,
        Texture2D? depthTexture = null,
        Texture2D? motionVectors = null,
        Texture2D? reactiveMask = null)
    {
        Command = command;
        InputColor = inputColor;
        OutputColor = outputColor;
        RenderResolution = renderResolution;
        DisplayResolution = displayResolution;
        JitterOffset = jitterOffset;
        FrameIndex = frameIndex;
        Options = options;
        DepthTexture = depthTexture;
        MotionVectors = motionVectors;
        ReactiveMask = reactiveMask;
    }
}

/// <summary>
/// Unified upscaling backend contract aligned with Unity 7000.0.0b1 Core RP <c>IUpscaler</c>.
/// Built-in and plugin upscalers (STP, FSR 2/3, DLSS, XeSS, MetalFX) register against
/// <see cref="UpscalerRegistry"/> with stable serialized IDs.
/// </summary>
public interface IUpscaler
{
    /// <summary>Stable serialized identifier (e.g. <c>"xengine.stp"</c>, <c>"vendor.dlss"</c>).</summary>
    string UpscalerId { get; }

    /// <summary>Human-readable display name shown in render pipeline / camera settings.</summary>
    string Name { get; }

    /// <summary>True when this upscaler can execute on the active hardware and graphics backend.</summary>
    bool IsSupportedOnDevice { get; }

    /// <summary>True when the upscaler accumulates temporal history across frames.</summary>
    bool IsTemporal { get; }

    /// <summary>True when the upscaler supports integrated post-upscale sharpening.</summary>
    bool SupportsSharpening { get; }

    /// <summary>True when the output alpha channel is preserved accurately.</summary>
    bool SupportsAlphaUpscaling { get; }

    /// <summary>True when the upscaler provides quality presets that dictate render resolution.</summary>
    bool HasQualityMode { get; }

    /// <summary>Source channel for reactive mask input, or <see cref="ReactiveMaskSource.None"/>.</summary>
    ReactiveMaskSource ReactiveMaskSource { get; }

    /// <summary>Computes sub-pixel Halton/temporal camera projection jitter for <paramref name="frameIndex"/>.</summary>
    void CalculateJitter(int frameIndex, float upscaleRatio, out Float2 jitter, out bool allowScaling);

    /// <summary>Returns the resolution policy and bounds for <paramref name="displayResolution"/>.</summary>
    UpscalerResolutionInfo GetResolutionInfo(Int2 displayResolution, in UpscalerOptions options);

    /// <summary>Records upscaling commands into <see cref="UpscalerDispatchContext.Command"/>.</summary>
    void Record(in UpscalerDispatchContext context);
}

/// <summary>
/// Built-in cross-backend Spatial-Temporal Post-Processing upscaler (<c>"xengine.stp"</c>).
/// Always available on Vulkan, Direct3D 12, OpenGL, Metal, and WebGPU as the universal fallback.
/// </summary>
public sealed class TemporalSpatialUpscaler : IUpscaler
{
    public const string DefaultUpscalerId = "xengine.stp";

    public static TemporalSpatialUpscaler Instance { get; } = new();

    public string UpscalerId => DefaultUpscalerId;
    public string Name => "Spatial-Temporal Post-Processing (STP)";
    public bool IsSupportedOnDevice => true;
    public bool IsTemporal => true;
    public bool SupportsSharpening => true;
    public bool SupportsAlphaUpscaling => true;
    public bool HasQualityMode => true;
    public ReactiveMaskSource ReactiveMaskSource => ReactiveMaskSource.None;

    public static float GetQualityScale(UpscalerQualityMode mode) => mode switch
    {
        UpscalerQualityMode.Native => 1.0f,
        UpscalerQualityMode.UltraQuality => 0.77f,
        UpscalerQualityMode.Quality => 0.67f,
        UpscalerQualityMode.Balanced => 0.59f,
        UpscalerQualityMode.Performance => 0.50f,
        UpscalerQualityMode.UltraPerformance => 0.33f,
        _ => 1.0f,
    };

    public void CalculateJitter(int frameIndex, float upscaleRatio, out Float2 jitter, out bool allowScaling)
    {
        float ratio = MathF.Max(upscaleRatio, 1.0f);
        int phaseCount = Math.Max(8, (int)MathF.Ceiling(8.0f * ratio * ratio));
        int phase = ((frameIndex % phaseCount) + phaseCount) % phaseCount;
        // Halton(2, 3) centered in [-0.5, 0.5] pixel offsets
        jitter = new Float2(Halton(phase + 1, 2) - 0.5f, Halton(phase + 1, 3) - 0.5f);
        allowScaling = true;
    }

    public UpscalerResolutionInfo GetResolutionInfo(Int2 displayResolution, in UpscalerOptions options)
    {
        int dispW = Math.Max(1, displayResolution.X);
        int dispH = Math.Max(1, displayResolution.Y);
        var display = new Int2(dispW, dispH);

        if (options.ResolutionMode == UpscalerResolutionMode.QualityMode)
        {
            float scale = GetQualityScale(options.QualityMode);
            var target = new Int2(
                Math.Max(1, (int)MathF.Round(dispW * scale)),
                Math.Max(1, (int)MathF.Round(dispH * scale)));
            return UpscalerResolutionInfo.Fixed(target);
        }

        const float minScale = 0.33f;
        var minRes = new Int2(
            Math.Max(1, (int)MathF.Ceiling(dispW * minScale)),
            Math.Max(1, (int)MathF.Ceiling(dispH * minScale)));
        return UpscalerResolutionInfo.Range(minRes, display, recommendedMinScale: minScale);
    }

    public void Record(in UpscalerDispatchContext context)
    {
        if (context.Command == null || context.InputColor == null || context.OutputColor == null)
            return;
        context.Command.Blit(context.InputColor, context.OutputColor, null, 0);
    }

    private static float Halton(int index, int radix)
    {
        float result = 0f;
        float fraction = 1f / radix;
        int i = index;
        while (i > 0)
        {
            result += fraction * (i % radix);
            i /= radix;
            fraction /= radix;
        }
        return result;
    }
}

/// <summary>
/// Thread-safe global registry of available <see cref="IUpscaler"/> backends.
/// Third-party or platform packages (FSR 2/3, DLSS, XeSS, MetalFX) register at module init.
/// </summary>
public static class UpscalerRegistry
{
    private static readonly object s_lock = new();
    private static readonly Dictionary<string, IUpscaler> s_upscalers = new(StringComparer.OrdinalIgnoreCase)
    {
        [TemporalSpatialUpscaler.DefaultUpscalerId] = TemporalSpatialUpscaler.Instance,
    };

    /// <summary>Registers or replaces an upscaler backend by its stable <see cref="IUpscaler.UpscalerId"/>.</summary>
    public static void Register(IUpscaler upscaler)
    {
        ArgumentNullException.ThrowIfNull(upscaler);
        if (string.IsNullOrWhiteSpace(upscaler.UpscalerId))
            throw new ArgumentException("UpscalerId must be non-empty.", nameof(upscaler));

        lock (s_lock)
        {
            s_upscalers[upscaler.UpscalerId] = upscaler;
        }
    }

    /// <summary>Unregisters a non-default upscaler by ID. The built-in STP fallback cannot be removed.</summary>
    public static bool Unregister(string upscalerId)
    {
        if (string.IsNullOrWhiteSpace(upscalerId)
            || string.Equals(upscalerId, TemporalSpatialUpscaler.DefaultUpscalerId, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        lock (s_lock)
        {
            return s_upscalers.Remove(upscalerId);
        }
    }

    public static bool TryGet(string upscalerId, out IUpscaler? upscaler)
    {
        if (string.IsNullOrWhiteSpace(upscalerId))
        {
            upscaler = null;
            return false;
        }

        lock (s_lock)
        {
            return s_upscalers.TryGetValue(upscalerId, out upscaler);
        }
    }

    /// <summary>
    /// Resolves the preferred upscaler if registered and supported on the current device;
    /// otherwise falls back cleanly to <see cref="TemporalSpatialUpscaler.Instance"/>.
    /// </summary>
    public static IUpscaler ResolvePreferred(string? preferredUpscalerId)
    {
        if (!string.IsNullOrWhiteSpace(preferredUpscalerId))
        {
            lock (s_lock)
            {
                if (s_upscalers.TryGetValue(preferredUpscalerId, out IUpscaler? found) && found.IsSupportedOnDevice)
                    return found;
            }
        }
        return TemporalSpatialUpscaler.Instance;
    }

    /// <summary>Populates <paramref name="destination"/> with all registered upscalers supported on this device.</summary>
    public static void GetSupportedUpscalers(List<IUpscaler> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        destination.Clear();
        lock (s_lock)
        {
            foreach (KeyValuePair<string, IUpscaler> kvp in s_upscalers)
            {
                if (kvp.Value.IsSupportedOnDevice)
                    destination.Add(kvp.Value);
            }
        }
    }
}
