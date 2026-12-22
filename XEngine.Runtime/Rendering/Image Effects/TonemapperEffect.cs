// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;

using Material = XEngine.Runtime.Resources.Material;
using Shader = XEngine.Runtime.Resources.Shader;

namespace XEngine.Runtime.Rendering;

public enum TonemapperType
{
    Melon,
    ACES,
    ACESSimple,
    AgX,
    ReinhardSimple,
    ReinhardLuma,
    ReinhardWhitePreserving,
    RomBinDaHouse,
    Uncharted2,
    /// <summary>Clamp linear scene color and encode it for display without a tone curve.</summary>
    None,
}

public sealed class TonemapperEffect : ImageEffect
{
    public override bool TransformsToLDR => true;

    public TonemapperType Type = TonemapperType.AgX;
    public float Contrast = 1.1f;
    public float Saturation = 1.1f;

    Material _mat;

    public override void OnRenderEffect(RenderContext context)
    {
            _mat ??= new Material(Shader.LoadDefault(DefaultShader.Tonemapper));

        TonemapperType type = ResolvedType();
        _mat.SetKeyword("TONEMAP_NONE", type == TonemapperType.None);
        _mat.SetKeyword("TONEMAP_MELON", type == TonemapperType.Melon);
        _mat.SetKeyword("TONEMAP_ACES", type == TonemapperType.ACES);
        _mat.SetKeyword("TONEMAP_ACES_SIMPLE", type == TonemapperType.ACESSimple);
        _mat.SetKeyword("TONEMAP_AGX", type == TonemapperType.AgX);
        _mat.SetKeyword("TONEMAP_REINHARD_SIMPLE", type == TonemapperType.ReinhardSimple);
        _mat.SetKeyword("TONEMAP_REINHARD_LUMA", type == TonemapperType.ReinhardLuma);
        _mat.SetKeyword("TONEMAP_REINHARD_WHITE", type == TonemapperType.ReinhardWhitePreserving);
        _mat.SetKeyword("TONEMAP_ROMBINDAHOUSE", type == TonemapperType.RomBinDaHouse);
        _mat.SetKeyword("TONEMAP_UNCHARTED2", type == TonemapperType.Uncharted2);

        _mat.SetFloat("Contrast", ResolvedContrast());
        _mat.SetFloat("Saturation", ResolvedSaturation());
        // This pass copies between scene render targets, whose storage coordinates match.
        // The shader uses fragment coordinates so it preserves rows on every viewport convention.
        // D3D12's HDR camera attachment is sampled with the opposite row origin by the
        // hardware-sRGB LDR target. Ordinary LDR inputs already carry the post-process row order.
        bool flipHdrRows = Graphics.BackendDevice?.Backend == GraphicsBackend.Direct3D12 &&
            context.SceneColor.MainTexture.ImageFormat == TextureImageFormat.Short4;
        _mat.SetFloat("_FlipY", flipHdrRows ? 1f : 0f);
        _mat.SetFloat("_ForceOpaqueAlpha", context.AllowPostProcessAlphaOutput ? 0f : 1f);

        bool gammaColorSpace = QualitySettings.ColorSpace == ColorSpace.Gamma;
        bool presentationTarget = context.PublishTargetColorEncoding && !gammaColorSpace;
        TextureImageFormat ldrFormat = presentationTarget
            ? TextureImageFormat.Color4bSrgb
            : TextureImageFormat.Color4b;

        // Create new LDR buffer to replace HDR. Offscreen diagnostic captures stay linear and
        // apply their own PNG encoding after readback, while presentation targets use hardware
        // sRGB storage so GameView/Paper can consume display-referred bytes directly.
        TextureImageFormat depthFormat = context.SceneColor.InternalDepth?.ImageFormat ?? TextureImageFormat.Depth24f;
        var ldrBuffer = RenderTexture.GetTemporaryRT(
            context.Width,
            context.Height,
            true, // Keep depth for transparents
            [ldrFormat],
            depthFormat
        );

        using var cmd = Graphics.GetCommandBuffer("Tonemapper");

        // Preserve depth so transparents drawn into the LDR buffer still occlude correctly.
        if (context.SceneColor.InternalDepth != null)
        {
            cmd.SetRenderTargets(ldrBuffer.frameBuffer, context.SceneColor.frameBuffer);
            cmd.BlitFramebuffer(
                0, 0, context.Width, context.Height,
                0, 0, context.Width, context.Height,
                ClearFlags.Depth, BlitFilter.Nearest);
        }

        cmd.Blit(context.SceneColor, ldrBuffer, _mat, 0);
        Graphics.Submit(cmd);

        // The shader encodes display RGB. Later copies and UI consumers must not treat it as
        // linear just because both the incoming and outgoing storage use ordinary UNORM.
        context.ReplaceSceneColor(ldrBuffer).MainTexture.Srgb = presentationTarget;
    }

    internal TonemapperType ResolvedType()
    {
        if (UseVolumeOverrides)
        {
            TonemapVolumeComponent vol = VolumeManager.Instance.Get<TonemapVolumeComponent>();
            if (vol.OverrideType)
                return (TonemapperType)vol.Type;
        }

        return Type;
    }

    internal float ResolvedContrast()
    {
        if (UseVolumeOverrides)
        {
            TonemapVolumeComponent vol = VolumeManager.Instance.Get<TonemapVolumeComponent>();
            if (vol.OverrideContrast)
                return vol.Contrast;
        }

        return Contrast;
    }

    internal float ResolvedSaturation()
    {
        if (UseVolumeOverrides)
        {
            TonemapVolumeComponent vol = VolumeManager.Instance.Get<TonemapVolumeComponent>();
            if (vol.OverrideSaturation)
                return vol.Saturation;
        }

        return Saturation;
    }

    public override void OnDisable()
    {
        _mat?.Dispose();
        _mat = null;
    }
}
