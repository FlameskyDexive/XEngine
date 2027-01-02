// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

namespace XEngine.Runtime.Resources;

/// <summary>
/// Default shaders embedded in the runtime
/// </summary>
public enum DefaultShader
{
    Standard,
    StandardTransparent,
    StandardAnisotropic,
    Unlit,
    Sprite,
    SpriteMask,
    SpriteDiffuse,
    SpriteAdditive,
    SpriteSoftAdditive,
    SpriteMultiply,
    SpritePMA,
    SpriteDivide,
    SpriteRefract2D,
    Line,
    Invalid,
    UI,
    Gizmos,
    Blit,
    Particle,
    Refraction,
    DefaultUI,
    DefaultText,
    DefaultTextMesh,

    ProceduralSkybox,
    GradientSkybox,
    CubemapSkybox,
    Tonemapper,
    SSR,
    FXAA,
    SMAA,
    Bloom,
    BokehDoF,
    GTAO,
    Grid,
    CinematicEffects,
    VolumetricFog,
    TAA,
    MotionBlur,
    GizmoIcon,
    AutoExposure,
    ScreenSpaceDecal,
    ScreenSpaceShadows,
    DeferredLighting,
    SpriteLit,
    Light2D,
    Shadow2D,
    SSGI,
    VirtualGeometryCull,
    SurfaceCacheCompute,
    FrameDebugPreview,
    /// <summary>★ M7 — Screen-space selection outline composite (reads a silhouette mask).</summary>
    SelectionOutline,
    /// <summary>★ B7 — World-space WebSurface variant of DefaultUI with scene depth test on
    /// (ZTest LEqual, ZWrite Off): the panel is occluded by scene geometry instead of always
    /// drawing on top. Same cbuffer/properties as DefaultUI so material packing is shared.</summary>
    DefaultUIWorld,
    /// <summary>K3 — World-space SDF text variant of DefaultText with scene depth test (ZTest LEqual).</summary>
    DefaultTextWorld,
    /// <summary>K3 — Additive-blended UI shader (SrcAlpha One) with nested RectMask clip.</summary>
    UIAdditive,
    /// <summary>K3 — Grayscale UI shader (defaults _Grayscale=1) with nested RectMask clip.</summary>
    UIGrayscale,
    /// <summary>K3 — Premultiplied-alpha UI shader (One OneMinusSrcAlpha) with nested RectMask clip.</summary>
    UIPMA,
    /// <summary>Configurable UI post-effect shader (tone/grayscale/sepia/negative/color/blur/dissolve) with nested RectMask clip.</summary>
    UIEffect,
    /// <summary>E1.7 — strip color-grading LUT with A→B crossfade (jws2 Lut0..5 parity).</summary>
    ColorGradingLut,
    /// <summary>E1.7 — radial blur + hit flash / dark screen / grayscale / letterbox.</summary>
    ScreenEffects,
    /// <summary>E3 — single-pass UberPost combining Bloom composite, Tonemap, and strip LUT grading.</summary>
    UberPost,
    /// <summary>RT-3 — GPU compute vertex skinning directly into unified ray-tracing vertex buffers for BLAS refit.</summary>
    RayTracingSkinning,
    /// <summary>RT-3 — Unified Ray Tracing Surface Cache GI estimator (Hardware RayQuery + Compute SAH BVH).</summary>
    SurfaceCacheUnified,
    /// <summary>RT-4 — Shared GPU Compute spatio-temporal SVGF / penumbra / bilateral ray tracing denoiser.</summary>
    RayTracingDenoiser,
    /// <summary>RT-5a — Unified Ray Tracing soft area shadows (directional/point/spot).</summary>
    RayTracedShadows,
    /// <summary>RT-5b — Unified Ray Tracing hemisphere ambient occlusion.</summary>
    RayTracedAO,
    /// <summary>RT-5c — Unified Ray Tracing GGX VNDF specular reflections.</summary>
    RayTracedReflections,
    /// <summary>RT-5d — Unified Ray Tracing per-pixel diffuse indirect illumination (RTGI).</summary>
    RayTracedGI,
    /// <summary>RT-5e — Unified Ray Tracing multi-bounce mirror reflection and Snell glass refraction.</summary>
    RecursiveRendering,
    /// <summary>RT-6a — Progressive Monte Carlo Path Tracer (Ground Truth reference, Hardware &amp; Compute).</summary>
    PathTracing,
    /// <summary>RT-6b — Unified GPU Lightmap and L2 SH Light Probe Baker (Hardware &amp; Compute).</summary>
    LightmapBake,
    /// <summary>Reconstruct camera velocity from depth when the prepass has a single color attachment.</summary>
    CameraMotion,
}

/// <summary>
/// Default models/meshes embedded in the runtime
/// </summary>
public enum DefaultModel
{
    Cube,
    Sphere,
    Cylinder,
    Plane,
    SkyDome,
}

/// <summary>
/// Default materials embedded in the runtime
/// </summary>
public enum DefaultMaterial
{
    Standard,
    Particle,
}

/// <summary>
/// Default sprites embedded in the runtime
/// </summary>
public enum DefaultSprite
{
    /// <summary>A rounded nine-slice panel (white fill, subtle border) used as the default UI background.</summary>
    UIPanel,
}

/// <summary>
/// Default textures embedded in the runtime
/// </summary>
public enum DefaultTexture
{
    White,
    Gray18, // Also accessible as Gray
    Normal,
    Surface,
    Emission,
    Grid,
    Noise,

    // UI
    UIPanel,

    // Scene helpers
    Handle,

    // Gizmo icons
    IconCamera,
    IconLight,
    IconAudioSource,
    IconParticleSystem,
    IconDecal,
}

/// <summary>
/// Default fonts embedded in the runtime
/// </summary>
public enum DefaultFont
{
    Default, // Geist-Regular
}

/// <summary>
/// Default shader include files (GLSL)
/// </summary>
public enum DefaultShaderInclude
{
    XEngineCG,
    PBR,
    Random,
    ShaderVariables,
    Shadow,
    VertexAttributes,
    Lighting,
    LightBVH,
    StandardSurface,
    FastNoiseLite,
    SimplexNoise4D
}
