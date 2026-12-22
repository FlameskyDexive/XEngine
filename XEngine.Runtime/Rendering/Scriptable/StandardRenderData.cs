// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

namespace XEngine.Runtime.Rendering;

/// <summary>
/// Opaque path for the Standard 3D renderer (M21 / U17-M1). Forward is the default; Deferred writes a
/// GBuffer then accumulates LightBVH lighting. ForwardPlus / DeferredPlus are the URP 17 clustered
/// names — XEngine still uses LightBVH (not Unity tile+Z-bin). Transparents stay Forward. Overlay
/// stacking is disabled on Deferred and DeferredPlus. Ignored when <see cref="RendererKind"/> is
/// <see cref="RendererKind.Renderer2D"/>.
/// </summary>
public enum RenderingPath : byte
{
    Forward = 0,
    Deferred = 1,
    ForwardPlus = 2,
    DeferredPlus = 3,
}

/// <summary>
/// Which built-in renderer a <see cref="StandardRenderData"/> selects (M22). Standard is the 3D
/// Forward/Deferred path; Renderer2D lights sprites with Light2D (not LightBVH). Serialized by
/// value, so renaming the member (Universal, then Common, now Standard) never touched existing
/// assets.
/// </summary>
public enum RendererKind : byte
{
    Standard = 0,
    Renderer2D = 1,
}

/// <summary>
/// Per-renderer settings for the Standard pipeline (M3; the asset a "..._Renderer.renderer" file
/// carries). <see cref="RendererFeatures"/> is serialized with the
/// asset and adopted by every <see cref="StandardRenderPipeline"/> using it; code can also call
/// <see cref="StandardRenderPipeline.AddRendererFeature"/>.
/// </summary>
[CreateAssetMenu("Rendering/Standard Render Data", Extension = ".renderer", Order = 41)]
public sealed class StandardRenderData : ScriptableObject
{
    /// <summary>Reserved for M4+ depth priming. Harmless while unused.</summary>
    public bool DepthPriming;

    /// <summary>
    /// Forward / Deferred / ForwardPlus / DeferredPlus. Echo-patchable on <c>.renderer</c>.
    /// Plus paths still use LightBVH clustered lighting.
    /// </summary>
    public RenderingPath RenderingPath = RenderingPath.Forward;

    /// <summary>Standard 3D (default) or 2D sprite lighting. Echo-patchable on <c>.renderer</c>.</summary>
    public RendererKind Kind = RendererKind.Standard;

    /// <summary>None (default) / Dither / Stencil LOD cross-fade (U17-M8).</summary>
    public LodCrossFadeMode LodCrossFade = LodCrossFadeMode.None;

    /// <summary>Serialized renderer features (Unity ScriptableRendererData.rendererFeatures).</summary>
    public System.Collections.Generic.List<RendererFeature> RendererFeatures = new();

    public override void OnValidate()
    {
        int path = (int)RenderingPath;
        if (path < 0 || path > 3)
            RenderingPath = RenderingPath.Forward;
        int kind = (int)Kind;
        if (kind < 0 || kind > 1)
            Kind = RendererKind.Standard;
        int fade = (int)LodCrossFade;
        if (fade < 0 || fade > 2)
            LodCrossFade = LodCrossFadeMode.None;
    }
}
