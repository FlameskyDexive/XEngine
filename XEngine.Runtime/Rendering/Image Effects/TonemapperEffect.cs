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
        // The shader uses fragment coordinates (SV_Position / gl_FragCoord) so it preserves
        // rows for both HDR (Short4) and LDR (Color4b) targets on every backend.
        _mat.SetFloat("_FlipY", 0f);
        _mat.SetFloat("_ForceOpaqueAlpha", context.AllowPostProcessAlphaOutput ? 0f : 1f);

        bool gammaColorSpace = QualitySettings.ColorSpace == ColorSpace.Gamma;
        bool presentationTarget = context.PublishTargetColorEncoding && !gammaColorSpace;
        TextureImageFormat ldrFormat = presentationTarget
            ? TextureImageFormat.Color4bSrgb
            : TextureImageFormat.Color4b;

        // Create new color-only LDR buffer to replace HDR (post-processing runs after opaques and
        // transparents, so no depth attachment or depth blit is needed).
        var ldrBuffer = RenderTexture.GetTemporaryRT(
            context.Width,
            context.Height,
            false,
            [ldrFormat]
        );

        try
        {
            using var cmd = Graphics.GetCommandBuffer("Tonemapper");
            cmd.Blit(context.SceneColor, ldrBuffer, _mat, 0);
            Graphics.Submit(cmd);

            // The shader encodes display RGB. Later copies and UI consumers must not treat it as
            // linear just because both the incoming and outgoing storage use ordinary UNORM.
            context.ReplaceSceneColor(ldrBuffer).MainTexture.Srgb = presentationTarget;
        }
        finally
        {
            // A failed shader lookup or submission can skip the ownership transfer.
            if (!ReferenceEquals(context.SceneColor, ldrBuffer))
                RenderTexture.ReleaseTemporaryRT(ldrBuffer);
        }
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
