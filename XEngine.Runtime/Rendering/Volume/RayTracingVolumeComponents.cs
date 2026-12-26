// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

namespace XEngine.Runtime.Rendering;

/// <summary>Selects how Ray-Traced Reflections combine with screen-space reflections.</summary>
public enum RayTracedReflectionMode : byte
{
    /// <summary>Use SSR where valid and fall back to ray tracing on screen-space misses or grazing hits.</summary>
    Hybrid = 0,
    /// <summary>Trace reflections directly via UnifiedRayTracing without screen-space artifacts.</summary>
    Pure = 1,
}

/// <summary>Blendable Volume override controlling RT-5a Ray-Traced Shadows.</summary>
public sealed class RayTracedShadowsVolumeComponent : VolumeComponent
{
    public bool OverrideEnable;
    public bool Enable;

    public bool OverrideSampleCount;
    public int SampleCount = 2;

    public bool OverrideMaxRayLength;
    public float MaxRayLength = 100f;

    public bool OverrideNormalBias;
    public float NormalBias = 0.005f;

    public bool OverrideDenoise;
    public bool Denoise = true;

    public bool OverridePenumbraScale;
    public float PenumbraScale = 1.0f;

    public bool WantsEffect => Active && OverrideEnable && Enable;

    public override void Interp(VolumeComponent state, float interpFactor)
    {
        if (state is not RayTracedShadowsVolumeComponent other) return;
        InterpBool(ref Enable, ref OverrideEnable, other.Enable, other.OverrideEnable, interpFactor);
        InterpInt(ref SampleCount, ref OverrideSampleCount, other.SampleCount, other.OverrideSampleCount, interpFactor);
        InterpFloat(ref MaxRayLength, ref OverrideMaxRayLength, other.MaxRayLength, other.OverrideMaxRayLength, interpFactor);
        InterpFloat(ref NormalBias, ref OverrideNormalBias, other.NormalBias, other.OverrideNormalBias, interpFactor);
        InterpBool(ref Denoise, ref OverrideDenoise, other.Denoise, other.OverrideDenoise, interpFactor);
        InterpFloat(ref PenumbraScale, ref OverridePenumbraScale, other.PenumbraScale, other.OverridePenumbraScale, interpFactor);
    }

    public override void ResetToDefault()
    {
        OverrideEnable = false; Enable = false;
        OverrideSampleCount = false; SampleCount = 2;
        OverrideMaxRayLength = false; MaxRayLength = 100f;
        OverrideNormalBias = false; NormalBias = 0.005f;
        OverrideDenoise = false; Denoise = true;
        OverridePenumbraScale = false; PenumbraScale = 1.0f;
    }
}

/// <summary>Blendable Volume override controlling RT-5b Ray-Traced Ambient Occlusion (RTAO).</summary>
public sealed class RayTracedAOVolumeComponent : VolumeComponent
{
    public bool OverrideEnable;
    public bool Enable;

    public bool OverrideIntensity;
    public float Intensity = 1.0f;

    public bool OverrideRadius;
    public float Radius = 1.5f;

    public bool OverrideSampleCount;
    public int SampleCount = 2;

    public bool OverrideOccluderBias;
    public float OccluderBias = 0.005f;

    public bool OverrideDenoise;
    public bool Denoise = true;

    public bool WantsEffect => Active && OverrideEnable && Enable;

    public override void Interp(VolumeComponent state, float interpFactor)
    {
        if (state is not RayTracedAOVolumeComponent other) return;
        InterpBool(ref Enable, ref OverrideEnable, other.Enable, other.OverrideEnable, interpFactor);
        InterpFloat(ref Intensity, ref OverrideIntensity, other.Intensity, other.OverrideIntensity, interpFactor);
        InterpFloat(ref Radius, ref OverrideRadius, other.Radius, other.OverrideRadius, interpFactor);
        InterpInt(ref SampleCount, ref OverrideSampleCount, other.SampleCount, other.OverrideSampleCount, interpFactor);
        InterpFloat(ref OccluderBias, ref OverrideOccluderBias, other.OccluderBias, other.OverrideOccluderBias, interpFactor);
        InterpBool(ref Denoise, ref OverrideDenoise, other.Denoise, other.OverrideDenoise, interpFactor);
    }

    public override void ResetToDefault()
    {
        OverrideEnable = false; Enable = false;
        OverrideIntensity = false; Intensity = 1.0f;
        OverrideRadius = false; Radius = 1.5f;
        OverrideSampleCount = false; SampleCount = 2;
        OverrideOccluderBias = false; OccluderBias = 0.005f;
        OverrideDenoise = false; Denoise = true;
    }
}

/// <summary>Blendable Volume override controlling RT-5c Ray-Traced Reflections (RTR).</summary>
public sealed class RayTracedReflectionsVolumeComponent : VolumeComponent
{
    public bool OverrideEnable;
    public bool Enable;

    public bool OverrideMode;
    public RayTracedReflectionMode Mode = RayTracedReflectionMode.Pure;

    public bool OverrideMaxRoughness;
    public float MaxRoughness = 0.65f;

    public bool OverrideMaxRayLength;
    public float MaxRayLength = 60f;

    public bool OverrideMaxBounces;
    public int MaxBounces = 2;

    public bool OverrideSampleCount;
    public int SampleCount = 1;

    public bool OverrideClampValue;
    public float ClampValue = 16f;

    public bool OverrideDenoise;
    public bool Denoise = true;

    public bool WantsEffect => Active && OverrideEnable && Enable;

    public override void Interp(VolumeComponent state, float interpFactor)
    {
        if (state is not RayTracedReflectionsVolumeComponent other) return;
        InterpBool(ref Enable, ref OverrideEnable, other.Enable, other.OverrideEnable, interpFactor);
        int mode = (int)Mode;
        InterpInt(ref mode, ref OverrideMode, (int)other.Mode, other.OverrideMode, interpFactor);
        Mode = (RayTracedReflectionMode)mode;
        InterpFloat(ref MaxRoughness, ref OverrideMaxRoughness, other.MaxRoughness, other.OverrideMaxRoughness, interpFactor);
        InterpFloat(ref MaxRayLength, ref OverrideMaxRayLength, other.MaxRayLength, other.OverrideMaxRayLength, interpFactor);
        InterpInt(ref MaxBounces, ref OverrideMaxBounces, other.MaxBounces, other.OverrideMaxBounces, interpFactor);
        InterpInt(ref SampleCount, ref OverrideSampleCount, other.SampleCount, other.OverrideSampleCount, interpFactor);
        InterpFloat(ref ClampValue, ref OverrideClampValue, other.ClampValue, other.OverrideClampValue, interpFactor);
        InterpBool(ref Denoise, ref OverrideDenoise, other.Denoise, other.OverrideDenoise, interpFactor);
    }

    public override void ResetToDefault()
    {
        OverrideEnable = false; Enable = false;
        OverrideMode = false; Mode = RayTracedReflectionMode.Pure;
        OverrideMaxRoughness = false; MaxRoughness = 0.65f;
        OverrideMaxRayLength = false; MaxRayLength = 60f;
        OverrideMaxBounces = false; MaxBounces = 2;
        OverrideSampleCount = false; SampleCount = 1;
        OverrideClampValue = false; ClampValue = 16f;
        OverrideDenoise = false; Denoise = true;
    }
}

/// <summary>Blendable Volume override controlling RT-5e Recursive Rendering (glass refraction &amp; multi-bounce mirrors).</summary>
public sealed class RecursiveRenderingVolumeComponent : VolumeComponent
{
    public bool OverrideEnable;
    public bool Enable;

    public bool OverrideMaxDepth;
    public int MaxDepth = 4;

    public bool OverrideRayLength;
    public float RayLength = 60f;

    public bool OverrideMinSmoothness;
    public float MinSmoothness = 0.5f;

    public bool OverrideLayerMask;
    public uint LayerMask = 0xFFu;

    public bool WantsEffect => Active && OverrideEnable && Enable;

    public override void Interp(VolumeComponent state, float interpFactor)
    {
        if (state is not RecursiveRenderingVolumeComponent other) return;
        InterpBool(ref Enable, ref OverrideEnable, other.Enable, other.OverrideEnable, interpFactor);
        InterpInt(ref MaxDepth, ref OverrideMaxDepth, other.MaxDepth, other.OverrideMaxDepth, interpFactor);
        InterpFloat(ref RayLength, ref OverrideRayLength, other.RayLength, other.OverrideRayLength, interpFactor);
        InterpFloat(ref MinSmoothness, ref OverrideMinSmoothness, other.MinSmoothness, other.OverrideMinSmoothness, interpFactor);
        if (other.OverrideLayerMask && interpFactor >= 0.5f)
        {
            LayerMask = other.LayerMask;
            OverrideLayerMask = true;
        }
    }

    public override void ResetToDefault()
    {
        OverrideEnable = false; Enable = false;
        OverrideMaxDepth = false; MaxDepth = 4;
        OverrideRayLength = false; RayLength = 60f;
        OverrideMinSmoothness = false; MinSmoothness = 0.5f;
        OverrideLayerMask = false; LayerMask = 0xFFu;
    }
}

/// <summary>Blendable Volume override controlling RT-6a Progressive Monte Carlo Path Tracing.</summary>
public sealed class PathTracingVolumeComponent : VolumeComponent
{
    public bool OverrideEnable;
    public bool Enable;

    public bool OverrideMaxSamples;
    public int MaxSamples = 256;

    public bool OverrideMinDepth;
    public int MinDepth = 1;

    public bool OverrideMaxDepth;
    public int MaxDepth = 4;

    public bool OverrideMaxIntensity;
    public float MaxIntensity = 10f;

    public bool OverrideEnableSky;
    public bool EnableSky = true;

    public bool OverrideApertureRadius;
    public float ApertureRadius = 0f;

    public bool OverrideFocusDistance;
    public float FocusDistance = 5f;

    public bool WantsEffect => Active && OverrideEnable && Enable;

    public override void Interp(VolumeComponent state, float interpFactor)
    {
        if (state is not PathTracingVolumeComponent other) return;
        InterpBool(ref Enable, ref OverrideEnable, other.Enable, other.OverrideEnable, interpFactor);
        InterpInt(ref MaxSamples, ref OverrideMaxSamples, other.MaxSamples, other.OverrideMaxSamples, interpFactor);
        InterpInt(ref MinDepth, ref OverrideMinDepth, other.MinDepth, other.OverrideMinDepth, interpFactor);
        InterpInt(ref MaxDepth, ref OverrideMaxDepth, other.MaxDepth, other.OverrideMaxDepth, interpFactor);
        InterpFloat(ref MaxIntensity, ref OverrideMaxIntensity, other.MaxIntensity, other.OverrideMaxIntensity, interpFactor);
        InterpBool(ref EnableSky, ref OverrideEnableSky, other.EnableSky, other.OverrideEnableSky, interpFactor);
        InterpFloat(ref ApertureRadius, ref OverrideApertureRadius, other.ApertureRadius, other.OverrideApertureRadius, interpFactor);
        InterpFloat(ref FocusDistance, ref OverrideFocusDistance, other.FocusDistance, other.OverrideFocusDistance, interpFactor);
    }

    public override void ResetToDefault()
    {
        OverrideEnable = false; Enable = false;
        OverrideMaxSamples = false; MaxSamples = 256;
        OverrideMinDepth = false; MinDepth = 1;
        OverrideMaxDepth = false; MaxDepth = 4;
        OverrideMaxIntensity = false; MaxIntensity = 10f;
        OverrideEnableSky = false; EnableSky = true;
        OverrideApertureRadius = false; ApertureRadius = 0f;
        OverrideFocusDistance = false; FocusDistance = 5f;
    }
}
