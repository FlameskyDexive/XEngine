// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Echo;
using XEngine.Runtime.Rendering;

namespace XEngine.Runtime;

/// <summary>
/// Per-camera Standard pipeline overrides.
/// Render type and camera stack stay on <see cref="Camera"/>; this component holds post,
/// shadows, and anti-aliasing. Missing component keeps historical defaults (post and
/// shadows on) so existing scenes and pixel tests stay unchanged.
/// </summary>
[AddComponentMenu("Rendering/Standard Additional Camera Data")]
[ComponentIcon("\uf03e")]
[RequireComponent(typeof(Camera))]
public sealed class StandardAdditionalCameraData : MonoBehaviour
{
    [Header("Rendering")]
    [Tooltip("Draw this camera's shadow casters into the shadow atlas.")]
    [SerializeField] public bool RenderShadows = true;

    [Tooltip("Render global illumination for this camera. Switch off to suspend GI passes and retain the warm surface cache.")]
    [SerializeField] public bool RenderGlobalIllumination = true;

    [Tooltip("Run post-process ImageEffects and Volume-driven Bloom / Tonemap / DoF.")]
    [SerializeField] public bool RenderPostProcessing;

    [Tooltip("Preserve dark tones in a linear project using an 8-bit hardware sRGB camera target. Ignored for HDR.")]
    [SerializeField] public bool UseSrgbLdrTarget;

    [Tooltip("Camera anti-aliasing. None defers to the pipeline asset / QualitySettings.")]
    [SerializeField] public CameraAntialiasing Antialiasing = CameraAntialiasing.None;

    [Tooltip("Force a depth prepass / CopyDepth even when no effect requested it.")]
    [SerializeField] public bool RequiresDepthTexture;

    [Tooltip("Copy opaque scene color to _CameraOpaqueTexture before transparents (water refraction / heat distortion).")]
    [SerializeField] public bool RequiresOpaqueTexture;

    public override void OnValidate()
    {
        int aa = (int)Antialiasing;
        if (aa < 0 || aa > 3)
            Antialiasing = CameraAntialiasing.None;
    }

    /// <summary>Existing component, or null when the camera has none.</summary>
    public static StandardAdditionalCameraData? Find(Camera? camera)
        => camera == null ? null : camera.GetComponent<StandardAdditionalCameraData>();

    /// <summary>Add the component if missing (editor create / inspector, GetOrAdd helper).</summary>
    public static StandardAdditionalCameraData GetOrAdd(Camera camera)
    {
        ArgumentNullException.ThrowIfNull(camera);
        StandardAdditionalCameraData? existing = Find(camera);
        if (existing != null)
            return existing;

        StandardAdditionalCameraData added = camera.AddComponent<StandardAdditionalCameraData>();
        // Match missing-component defaults so inspector/menu GetOrAdd does not silently
        // turn post off on cameras that previously had no additional data.
        added.RenderPostProcessing = true;
        added.RenderShadows = true;
        added.RenderGlobalIllumination = true;
        return added;
    }

    /// <summary>True when no component is present (legacy cameras) or post is enabled.</summary>
    public static bool ShouldRenderPostProcessing(Camera? camera)
    {
        StandardAdditionalCameraData? data = Find(camera);
        return data == null || data.RenderPostProcessing;
    }

    /// <summary>Temporarily skip GI on a camera without changing scene settings.</summary>
    public static bool ShouldRenderGlobalIllumination(Camera? camera)
    {
        StandardAdditionalCameraData? data = Find(camera);
        return data == null || data.RenderGlobalIllumination;
    }

    /// <summary>True when no component is present (legacy cameras) or shadows are enabled.</summary>
    public static bool ShouldRenderShadows(Camera? camera)
    {
        StandardAdditionalCameraData? data = Find(camera);
        return data == null || data.RenderShadows;
    }
}

/// <summary>Camera-level AA. None uses <see cref="StandardRenderPipelineAsset.Antialiasing"/> / QualitySettings.</summary>
public enum CameraAntialiasing : byte
{
    None = 0,
    FXAA = 1,
    SMAA = 2,
    TAA = 3,
}
