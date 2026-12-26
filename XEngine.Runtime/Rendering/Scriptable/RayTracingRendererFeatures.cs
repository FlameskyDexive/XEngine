// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.Runtime.Rendering.RayTracing;

namespace XEngine.Runtime.Rendering;

/// <summary>
/// RT-5a RendererFeature: Ray-Traced Shadows.
/// Enforces zero-cost disabled gating: allocates zero GPU resources and requests zero prepass
/// inputs when neither the Volume nor any scene light requests ray-traced shadows.
/// </summary>
public sealed class RayTracedShadowsRendererFeature : RendererFeature
{
    public RayTracingBackend PreferredBackend = RayTracingBackend.Auto;
    public bool SkipRasterDirectionalAtlas = true;

    public bool IsActiveForCurrentFrame
    {
        get
        {
            if (!Enabled || !QualitySettings.ImageEffectsEnabled)
                return false;
            if (!RayTracingContext.IsBackendSupported(PreferredBackend))
                return false;
            RayTracedShadowsVolumeComponent? vol = VolumeManager.Instance.Get<RayTracedShadowsVolumeComponent>();
            return vol != null && vol.WantsEffect;
        }
    }

    public override void Create() { }

    public override void AddRenderPasses(ScriptableRenderer renderer, ScriptableRenderContext context)
    {
        if (!IsActiveForCurrentFrame)
            return;
        ConfigureInput(ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Normal);
    }

    /// <summary>
    /// Returns true when raster shadow map generation for <paramref name="light"/> can be skipped
    /// because ray-traced shadows are active for it.
    /// </summary>
    public bool ShouldSkipRasterShadowMap(Light light) =>
        SkipRasterDirectionalAtlas
        && light != null
        && light.UseRayTracedShadows
        && light.GetLightType() == LightType.Directional
        && IsActiveForCurrentFrame;
}

/// <summary>RT-5b RendererFeature: Ray-Traced Ambient Occlusion (RTAO).</summary>
public sealed class RayTracedAORendererFeature : RendererFeature
{
    public RayTracingBackend PreferredBackend = RayTracingBackend.Auto;

    public bool IsActiveForCurrentFrame
    {
        get
        {
            if (!Enabled || !QualitySettings.ImageEffectsEnabled)
                return false;
            if (!RayTracingContext.IsBackendSupported(PreferredBackend))
                return false;
            RayTracedAOVolumeComponent? vol = VolumeManager.Instance.Get<RayTracedAOVolumeComponent>();
            return vol != null && vol.WantsEffect;
        }
    }

    public override void Create() { }

    public override void AddRenderPasses(ScriptableRenderer renderer, ScriptableRenderContext context)
    {
        if (!IsActiveForCurrentFrame)
            return;
        ConfigureInput(ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Normal | ScriptableRenderPassInput.Motion);
    }
}

/// <summary>RT-5c RendererFeature: Ray-Traced Reflections (Hybrid / Pure GGX VNDF).</summary>
public sealed class RayTracedReflectionsRendererFeature : RendererFeature
{
    public RayTracingBackend PreferredBackend = RayTracingBackend.Auto;

    public bool IsActiveForCurrentFrame
    {
        get
        {
            if (!Enabled || !QualitySettings.ImageEffectsEnabled)
                return false;
            if (!RayTracingContext.IsBackendSupported(PreferredBackend))
                return false;
            RayTracedReflectionsVolumeComponent? vol = VolumeManager.Instance.Get<RayTracedReflectionsVolumeComponent>();
            return vol != null && vol.WantsEffect;
        }
    }

    public override void Create() { }

    public override void AddRenderPasses(ScriptableRenderer renderer, ScriptableRenderContext context)
    {
        if (!IsActiveForCurrentFrame)
            return;
        ConfigureInput(ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Normal | ScriptableRenderPassInput.Motion);
    }
}

/// <summary>RT-5d RendererFeature: Per-pixel Ray-Traced Global Illumination (<see cref="GiMethod.RayTraced"/>).</summary>
public sealed class RayTracedGiRendererFeature : RendererFeature
{
    public RayTracingBackend PreferredBackend = RayTracingBackend.Auto;

    public bool IsActiveForCurrentFrame
    {
        get
        {
            if (!Enabled || !QualitySettings.ImageEffectsEnabled)
                return false;
            if (!RayTracingContext.IsBackendSupported(PreferredBackend))
                return false;
            GlobalIlluminationVolumeComponent? vol = VolumeManager.Instance.Get<GlobalIlluminationVolumeComponent>();
            return vol != null && vol.WantsRayTracedGiEffect;
        }
    }

    public override void Create() { }

    public override void AddRenderPasses(ScriptableRenderer renderer, ScriptableRenderContext context)
    {
        if (!IsActiveForCurrentFrame)
            return;
        ConfigureInput(ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Normal | ScriptableRenderPassInput.Motion);
    }
}

/// <summary>RT-5e RendererFeature: Recursive Rendering (glass refraction &amp; multi-bounce mirrors).</summary>
public sealed class RecursiveRenderingRendererFeature : RendererFeature
{
    public RayTracingBackend PreferredBackend = RayTracingBackend.Auto;

    public bool IsActiveForCurrentFrame
    {
        get
        {
            if (!Enabled || !QualitySettings.ImageEffectsEnabled)
                return false;
            if (!RayTracingContext.IsBackendSupported(PreferredBackend))
                return false;
            RecursiveRenderingVolumeComponent? vol = VolumeManager.Instance.Get<RecursiveRenderingVolumeComponent>();
            return vol != null && vol.WantsEffect;
        }
    }

    public override void Create() { }

    public override void AddRenderPasses(ScriptableRenderer renderer, ScriptableRenderContext context)
    {
        if (!IsActiveForCurrentFrame)
            return;
        ConfigureInput(ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Normal);
    }
}

/// <summary>RT-6a RendererFeature: Progressive Monte Carlo Path Tracing (Ground Truth reference).</summary>
public sealed class PathTracingRendererFeature : RendererFeature
{
    public RayTracingBackend PreferredBackend = RayTracingBackend.Auto;

    public bool IsActiveForCurrentFrame
    {
        get
        {
            if (!Enabled || !QualitySettings.ImageEffectsEnabled)
                return false;
            if (!RayTracingContext.IsBackendSupported(PreferredBackend))
                return false;
            PathTracingVolumeComponent? vol = VolumeManager.Instance.Get<PathTracingVolumeComponent>();
            return vol != null && vol.WantsEffect;
        }
    }

    public override void Create() { }

    public override void AddRenderPasses(ScriptableRenderer renderer, ScriptableRenderContext context)
    {
        // Progressive path tracing generates primary rays directly from camera matrices; no prepass needed.
    }
}
