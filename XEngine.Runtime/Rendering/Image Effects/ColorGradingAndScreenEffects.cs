// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;
using XEngine.Vector;

using Material = XEngine.Runtime.Resources.Material;
using Shader = XEngine.Runtime.Resources.Shader;

namespace XEngine.Runtime.Rendering;

/// <summary>
/// Strip-format color-grading LUT with an A→B crossfade (jws2 <c>Lut0..5</c> / <c>_LutEndTime</c>).
/// Run after tonemapping. A null LUT acts as identity, so "fade in", "fade out" and "swap" all
/// use the same pass. Volume-driven through <see cref="ColorGradingLutVolumeComponent"/>.
/// </summary>
public sealed class ColorGradingLutEffect : ImageEffect
{
    /// <summary>Outgoing / base LUT (strip format: width = size², height = size).</summary>
    public AssetRef<Texture2D> LutA;
    /// <summary>Incoming LUT.</summary>
    public AssetRef<Texture2D> LutB;
    /// <summary>0 = LUT A, 1 = LUT B.</summary>
    public float Blend;
    /// <summary>0 = ungraded, 1 = fully graded.</summary>
    public float Contribution = 1f;

    private Material? _mat;
    private TextureImageFormat[] _formatArray = [];

    public override void OnRenderEffect(RenderContext context)
    {
        ResolveSettings(out Texture2D? lutA, out Texture2D? lutB, out float blend, out float contribution);
        if ((lutA == null && lutB == null) || contribution <= 0f)
            return;

        _mat ??= new Material(Shader.LoadDefault(DefaultShader.ColorGradingLut));
        Texture2D? fallback = lutA ?? lutB;
        GraphicsBackend backend = Graphics.BackendDevice?.Backend ?? GraphicsBackend.Null;
        float flipY = CommandBuffer.ResolveDefaultBlitFlipY(backend);
        _mat.SetTexture("_LutTexA", lutA ?? fallback!);
        _mat.SetTexture("_LutTexB", lutB ?? fallback!);
        _mat.SetVector("_LutParamsA", LutParams(lutA));
        _mat.SetVector("_LutParamsB", LutParams(lutB));
        _mat.SetVector("_LutBlend", new Float4(blend, contribution, flipY, 0f));

        RenderTexture source = context.SceneColor;
        TextureImageFormat format = source.MainTexture.ImageFormat;
        if (_formatArray.Length == 0 || _formatArray[0] != format)
            _formatArray = [format];
        bool hasDepth = source.InternalDepth != null;
        TextureImageFormat depthFormat = source.InternalDepth?.ImageFormat ?? TextureImageFormat.Depth24f;
        RenderTexture graded = RenderTexture.GetTemporaryRT(context.Width, context.Height, hasDepth, _formatArray, depthFormat);

        using var cmd = Graphics.GetCommandBuffer("ColorGradingLut");
        if (hasDepth)
        {
            cmd.SetRenderTargets(graded.frameBuffer, source.frameBuffer);
            cmd.BlitFramebuffer(0, 0, context.Width, context.Height, 0, 0, context.Width, context.Height,
                ClearFlags.Depth, BlitFilter.Nearest);
        }
        cmd.Blit(source, graded, _mat, 0);
        Graphics.Submit(cmd);

        bool srgb = source.MainTexture.Srgb;
        context.ReplaceSceneColor(graded).MainTexture.Srgb = srgb;
    }

    /// <summary>jws2 _InternalLutParams: (1/width, 1/height, height-1, enabled).</summary>
    internal static Float4 LutParams(Texture2D? lut)
    {
        if (lut == null || lut.Width == 0 || lut.Height == 0)
            return Float4.Zero;
        return new Float4(1f / lut.Width, 1f / lut.Height, lut.Height - 1f, 1f);
    }

    internal void ResolveSettings(out Texture2D? lutA, out Texture2D? lutB, out float blend, out float contribution)
    {
        lutA = LutA.Res;
        lutB = LutB.Res;
        blend = Blend;
        contribution = Contribution;
        if (!UseVolumeOverrides)
            return;
        ColorGradingLutVolumeComponent vol = VolumeManager.Instance.Get<ColorGradingLutVolumeComponent>();
        if (vol.OverrideLut)
        {
            lutA = vol.LutA.Res;
            lutB = vol.LutB.Res;
        }
        if (vol.OverrideBlend) blend = vol.Blend;
        if (vol.OverrideContribution) contribution = vol.Contribution;
        blend = Math.Clamp(blend, 0f, 1f);
        contribution = Math.Clamp(contribution, 0f, 1f);
    }

    public override void OnDisable()
    {
        _mat?.Dispose();
        _mat = null;
    }
}

/// <summary>
/// Single-pass combat &amp; 2D camera screen effects: radial blur (jws2 RadialBlur), hit flash,
/// dark screen, grayscale, cinematic letterbox, Brightness/Contrast/Gamma and PhotoFilter
/// (Colorful FX formulas), RGB Glitch (mask or scanlines), and Radial Twirl distortion.
/// Volume-driven through <see cref="RadialBlurVolumeComponent"/>, <see cref="ScreenFadeVolumeComponent"/>,
/// and <see cref="CameraFilterVolumeComponent"/>.
/// </summary>
public sealed class ScreenEffectsEffect : ImageEffect
{
    public float RadialBlurStrength;
    public Float2 RadialBlurCenter = new(0.5f, 0.5f);
    public float RadialBlurSampleDistance = 1f;
    public Color FlashColor = Color.White;
    public float FlashAmount;
    public float Darkness;
    public float Grayscale;
    public float Letterbox;

    // Colorful FX Brightness / Contrast / Gamma (1.0 = neutral identity)
    public float Brightness = 1f;
    public float Contrast = 1f;
    public float Gamma = 1f;
    public Float3 ContrastCoeff = new(0.5f, 0.5f, 0.5f);
    /// <summary>When true and the project uses <see cref="ColorSpace.Linear"/>, wraps BCG &amp; PhotoFilter
    /// in gamma-space encode/decode so Colorful FX presets look identical across Gamma and Linear projects.</summary>
    public bool ApplyToneInGammaSpace = true;

    // Colorful FX PhotoFilter (Density 0 = off)
    public Color PhotoFilterColor = Color.White;
    public float PhotoFilterDensity;

    // RGB Glitch (Intensity 0 = off; optional GlitchMask texture overrides procedural scanlines)
    public float GlitchIntensity;
    public Float3 GlitchDisplace = new(0.02f, -0.02f, 0.01f);
    public float GlitchTime;
    public float GlitchScanlineDensity = 24f;
    public AssetRef<Texture2D> GlitchMask;

    // Radial Twirl screen distortion (TwirlAngle in radians; 0 = off)
    public Float2 TwirlCenter = new(0.5f, 0.5f);
    public Float2 TwirlRadius = new(0.35f, 0.35f);
    public float TwirlAngle;

    private Material? _mat;
    private Texture2D? _fallbackWhite;
    private TextureImageFormat[] _formatArray = [];

    public override void OnRenderEffect(RenderContext context)
    {
        ResolveSettings(
            out Float4 radial, out Float4 flash, out Float4 fade,
            out Float4 bcgParams, out Float4 bcgCoeffs, out Float4 photoFilter,
            out Float4 glitchParams, out Float4 glitchDisplace, out Texture2D? glitchMask,
            out Float4 twirlParams, out Float4 twirlRadius);

        bool anyActive = radial.W > 0f || flash.W > 0f || fade.X > 0f || fade.Y > 0f || fade.Z > 0f
            || bcgCoeffs.W > 0.5f || photoFilter.W > 0f || glitchParams.X > 0f || twirlParams.W > 0.5f;
        if (!anyActive)
            return;

        _mat ??= new Material(Shader.LoadDefault(DefaultShader.ScreenEffects));
        if (_fallbackWhite == null || _fallbackWhite.IsDisposed)
            _fallbackWhite = Texture2D.LoadDefault(DefaultTexture.White);

        GraphicsBackend backend = Graphics.BackendDevice?.Backend ?? GraphicsBackend.Null;
        float flipY = CommandBuffer.ResolveDefaultBlitFlipY(backend);
        fade = new Float4(fade.X, fade.Y, fade.Z, flipY);

        _mat.SetTexture("_GlitchMask", glitchMask ?? _fallbackWhite!);
        _mat.SetVector("_RadialBlurParams", radial);
        _mat.SetVector("_ScreenFlashColor", flash);
        _mat.SetVector("_ScreenFadeParams", fade);
        _mat.SetVector("_BcgParams", bcgParams);
        _mat.SetVector("_BcgCoeffs", bcgCoeffs);
        _mat.SetVector("_PhotoFilterParams", photoFilter);
        _mat.SetVector("_GlitchParams", glitchParams);
        _mat.SetVector("_GlitchDisplace", glitchDisplace);
        _mat.SetVector("_TwirlParams", twirlParams);
        _mat.SetVector("_TwirlRadius", twirlRadius);

        RenderTexture source = context.SceneColor;
        TextureImageFormat format = source.MainTexture.ImageFormat;
        if (_formatArray.Length == 0 || _formatArray[0] != format)
            _formatArray = [format];
        bool hasDepth = source.InternalDepth != null;
        TextureImageFormat depthFormat = source.InternalDepth?.ImageFormat ?? TextureImageFormat.Depth24f;
        RenderTexture output = RenderTexture.GetTemporaryRT(context.Width, context.Height, hasDepth, _formatArray, depthFormat);

        using var cmd = Graphics.GetCommandBuffer("ScreenEffects");
        if (hasDepth)
        {
            cmd.SetRenderTargets(output.frameBuffer, source.frameBuffer);
            cmd.BlitFramebuffer(0, 0, context.Width, context.Height, 0, 0, context.Width, context.Height,
                ClearFlags.Depth, BlitFilter.Nearest);
        }
        cmd.Blit(source, output, _mat, 0);
        Graphics.Submit(cmd);

        bool srgb = source.MainTexture.Srgb;
        context.ReplaceSceneColor(output).MainTexture.Srgb = srgb;
    }

    internal void ResolveSettings(out Float4 radial, out Float4 flash, out Float4 fade)
        => ResolveSettings(out radial, out flash, out fade,
            out _, out _, out _, out _, out _, out _, out _, out _);

    internal void ResolveSettings(
        out Float4 radial, out Float4 flash, out Float4 fade,
        out Float4 bcgParams, out Float4 bcgCoeffs, out Float4 photoFilter,
        out Float4 glitchParams, out Float4 glitchDisplace, out Texture2D? glitchMask,
        out Float4 twirlParams, out Float4 twirlRadius)
    {
        float strength = RadialBlurStrength;
        Float2 center = RadialBlurCenter;
        float distance = RadialBlurSampleDistance;
        Color flashColor = FlashColor;
        float flashAmount = FlashAmount;
        float darkness = Darkness;
        float grayscale = Grayscale;
        float letterbox = Letterbox;

        float brightness = Brightness;
        float contrast = Contrast;
        float gamma = Gamma;
        Float3 contrastCoeff = ContrastCoeff;
        Color pfColor = PhotoFilterColor;
        float pfDensity = PhotoFilterDensity;
        float glitchIntensity = GlitchIntensity;
        Float3 gDisplace = GlitchDisplace;
        float glitchTime = GlitchTime;
        float glitchScanlines = GlitchScanlineDensity;
        glitchMask = GlitchMask.Res;
        Float2 twirlCenter = TwirlCenter;
        Float2 twirlRad = TwirlRadius;
        float twirlAngle = TwirlAngle;

        if (UseVolumeOverrides)
        {
            RadialBlurVolumeComponent blur = VolumeManager.Instance.Get<RadialBlurVolumeComponent>();
            if (blur.OverrideStrength) strength = blur.Strength;
            if (blur.OverrideCenter) center = blur.Center;
            if (blur.OverrideSampleDistance) distance = blur.SampleDistance;
            ScreenFadeVolumeComponent screen = VolumeManager.Instance.Get<ScreenFadeVolumeComponent>();
            if (screen.OverrideFlash) { flashColor = screen.FlashColor; flashAmount = screen.FlashAmount; }
            if (screen.OverrideDarkness) darkness = screen.Darkness;
            if (screen.OverrideGrayscale) grayscale = screen.Grayscale;
            if (screen.OverrideLetterbox) letterbox = screen.Letterbox;
            CameraFilterVolumeComponent filter = VolumeManager.Instance.Get<CameraFilterVolumeComponent>();
            if (filter.OverrideBrightness) brightness = filter.Brightness;
            if (filter.OverrideContrast) contrast = filter.Contrast;
            if (filter.OverrideGamma) gamma = filter.Gamma;
            if (filter.OverrideContrastCoeff) contrastCoeff = filter.ContrastCoeff;
            if (filter.OverridePhotoFilter) { pfColor = filter.PhotoFilterColor; pfDensity = filter.PhotoFilterDensity; }
            if (filter.OverrideGlitch)
            {
                glitchIntensity = filter.GlitchIntensity;
                gDisplace = filter.GlitchDisplace;
                glitchTime = filter.GlitchTime;
                glitchScanlines = filter.GlitchScanlineDensity;
                glitchMask = filter.GlitchMask.Res;
            }
            if (filter.OverrideTwirl)
            {
                twirlCenter = filter.TwirlCenter;
                twirlRad = filter.TwirlRadius;
                twirlAngle = filter.TwirlAngle;
            }
        }

        radial = new Float4(center.X, center.Y, distance, MathF.Max(0f, strength));
        flash = new Float4(flashColor.R, flashColor.G, flashColor.B, Math.Clamp(flashAmount, 0f, 1f));
        fade = new Float4(Math.Clamp(darkness, 0f, 1f), Math.Clamp(grayscale, 0f, 1f), Math.Clamp(letterbox, 0f, 0.5f), 0f);

        bool bcgActive = MathF.Abs(brightness - 1f) > 1e-4f
            || MathF.Abs(contrast - 1f) > 1e-4f
            || MathF.Abs(gamma - 1f) > 1e-4f;
        bool wrapGamma = ApplyToneInGammaSpace && QualitySettings.ColorSpace == ColorSpace.Linear;
        bcgParams = new Float4(MathF.Max(0f, brightness), contrast, MathF.Max(1e-4f, gamma), wrapGamma ? 1f : 0f);
        bcgCoeffs = new Float4(contrastCoeff.X, contrastCoeff.Y, contrastCoeff.Z, bcgActive ? 1f : 0f);
        photoFilter = new Float4(pfColor.R, pfColor.G, pfColor.B, Math.Clamp(pfDensity, 0f, 1f));

        bool hasMask = glitchMask != null && !glitchMask.IsDisposed;
        glitchParams = new Float4(MathF.Max(0f, glitchIntensity), glitchTime, MathF.Max(1f, glitchScanlines), hasMask ? 1f : 0f);
        glitchDisplace = new Float4(gDisplace.X, gDisplace.Y, gDisplace.Z, 0f);

        bool twirlActive = MathF.Abs(twirlAngle) > 1e-4f;
        twirlParams = new Float4(twirlCenter.X, twirlCenter.Y, twirlAngle, twirlActive ? 1f : 0f);
        twirlRadius = new Float4(MathF.Max(1e-4f, twirlRad.X), MathF.Max(1e-4f, twirlRad.Y), 0f, 0f);
    }

    public override void OnDisable()
    {
        _mat?.Dispose();
        _mat = null;
        _fallbackWhite = null;
    }
}
