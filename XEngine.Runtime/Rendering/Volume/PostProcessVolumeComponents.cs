// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Vector;

namespace XEngine.Runtime.Rendering;

/// <summary>Blended Bloom settings (M10 + E1.7 Kino Bloom parity). Drives <see cref="BloomEffect"/>
/// when overrides are set.</summary>
public sealed class BloomVolumeComponent : VolumeComponent
{
    public bool OverrideIntensity;
    public float Intensity = 1f;
    public bool OverrideThreshold;
    public float Threshold = 0.6f;
    public bool OverrideIterations;
    public int Iterations = 4;
    /// <summary>Kino soft knee (0 = hard threshold on luminance, &gt;0 = quadratic knee on max channel).</summary>
    public bool OverrideSoftKnee;
    public float SoftKnee = 0.5f;
    /// <summary>Kino radius/diffusion (1..10). Overrides <see cref="Iterations"/> from the target height.</summary>
    public bool OverrideDiffusion;
    public float Diffusion = 7f;
    public bool OverrideTint;
    public Color Tint = Color.White;
    /// <summary>Prefilter clamp (jws2 clamps HDR input at 10). 0 disables.</summary>
    public bool OverrideClamp;
    public float Clamp = 10f;
    /// <summary>Composite response curve (jws2 PostEffectFinalPass uses pow(bloom, 0.8)).</summary>
    public bool OverrideCompositePower;
    public float CompositePower = 1f;

    public bool WantsEffect => Active && (OverrideIntensity || OverrideThreshold || OverrideIterations
        || OverrideSoftKnee || OverrideDiffusion || OverrideTint || OverrideClamp || OverrideCompositePower);

    public override void Interp(VolumeComponent state, float interpFactor)
    {
        if (state is not BloomVolumeComponent other)
            return;
        InterpFloat(ref Intensity, ref OverrideIntensity, other.Intensity, other.OverrideIntensity, interpFactor);
        InterpFloat(ref Threshold, ref OverrideThreshold, other.Threshold, other.OverrideThreshold, interpFactor);
        InterpInt(ref Iterations, ref OverrideIterations, other.Iterations, other.OverrideIterations, interpFactor);
        InterpFloat(ref SoftKnee, ref OverrideSoftKnee, other.SoftKnee, other.OverrideSoftKnee, interpFactor);
        InterpFloat(ref Diffusion, ref OverrideDiffusion, other.Diffusion, other.OverrideDiffusion, interpFactor);
        InterpColor(ref Tint, ref OverrideTint, other.Tint, other.OverrideTint, interpFactor);
        InterpFloat(ref Clamp, ref OverrideClamp, other.Clamp, other.OverrideClamp, interpFactor);
        InterpFloat(ref CompositePower, ref OverrideCompositePower, other.CompositePower, other.OverrideCompositePower, interpFactor);
    }

    public override void ResetToDefault()
    {
        OverrideIntensity = false;
        Intensity = 1f;
        OverrideThreshold = false;
        Threshold = 0.6f;
        OverrideIterations = false;
        Iterations = 4;
        OverrideSoftKnee = false;
        SoftKnee = 0.5f;
        OverrideDiffusion = false;
        Diffusion = 7f;
        OverrideTint = false;
        Tint = Color.White;
        OverrideClamp = false;
        Clamp = 10f;
        OverrideCompositePower = false;
        CompositePower = 1f;
    }
}

/// <summary>
/// Region/blend-driven strip color-grading LUTs (jws2 <c>Lut0..5</c> + <c>_LutEndTime</c> crossfade).
/// <see cref="LutA"/> is the outgoing LUT, <see cref="LutB"/> the incoming one, <see cref="Blend"/>
/// lerps A→B (a missing LUT means identity). Drives <see cref="ColorGradingLutEffect"/>.
/// </summary>
public sealed class ColorGradingLutVolumeComponent : VolumeComponent
{
    public bool OverrideLut;
    public AssetRef<Resources.Texture2D> LutA;
    public AssetRef<Resources.Texture2D> LutB;
    public bool OverrideBlend;
    public float Blend;
    public bool OverrideContribution;
    public float Contribution = 1f;

    public bool WantsEffect => Active && OverrideLut;

    public override void Interp(VolumeComponent state, float interpFactor)
    {
        if (state is not ColorGradingLutVolumeComponent other)
            return;
        if (other.OverrideLut && (!OverrideLut || interpFactor >= 0.5f))
        {
            LutA = other.LutA;
            LutB = other.LutB;
            OverrideLut = true;
        }
        InterpFloat(ref Blend, ref OverrideBlend, other.Blend, other.OverrideBlend, interpFactor);
        InterpFloat(ref Contribution, ref OverrideContribution, other.Contribution, other.OverrideContribution, interpFactor);
    }

    public override void ResetToDefault()
    {
        OverrideLut = false;
        LutA = default;
        LutB = default;
        OverrideBlend = false;
        Blend = 0f;
        OverrideContribution = false;
        Contribution = 1f;
    }
}

/// <summary>Screen radial blur (jws2 RadialBlur.hlsl: 10 taps along the center ray).</summary>
public sealed class RadialBlurVolumeComponent : VolumeComponent
{
    public bool OverrideStrength;
    public float Strength;
    public bool OverrideCenter;
    public Float2 Center = new(0.5f, 0.5f);
    public bool OverrideSampleDistance;
    public float SampleDistance = 1f;

    public bool WantsEffect => Active && OverrideStrength && Strength > 0f;

    public override void Interp(VolumeComponent state, float interpFactor)
    {
        if (state is not RadialBlurVolumeComponent other)
            return;
        InterpFloat(ref Strength, ref OverrideStrength, other.Strength, other.OverrideStrength, interpFactor);
        if (other.OverrideCenter)
        {
            Center = OverrideCenter
                ? new Float2(Maths.Lerp(Center.X, other.Center.X, interpFactor), Maths.Lerp(Center.Y, other.Center.Y, interpFactor))
                : other.Center;
            OverrideCenter = true;
        }
        InterpFloat(ref SampleDistance, ref OverrideSampleDistance, other.SampleDistance, other.OverrideSampleDistance, interpFactor);
    }

    public override void ResetToDefault()
    {
        OverrideStrength = false;
        Strength = 0f;
        OverrideCenter = false;
        Center = new Float2(0.5f, 0.5f);
        OverrideSampleDistance = false;
        SampleDistance = 1f;
    }
}

/// <summary>Combat screen fades: hit flash, dark screen (jws2 _DarkScreen), grayscale (ENABLEGRAY)
/// and cinematic letterbox (ENABLESCREENCLIPAREA).</summary>
public sealed class ScreenFadeVolumeComponent : VolumeComponent
{
    public bool OverrideFlash;
    public Color FlashColor = Color.White;
    public float FlashAmount;
    public bool OverrideDarkness;
    public float Darkness;
    public bool OverrideGrayscale;
    public float Grayscale;
    /// <summary>Letterbox bar height as a fraction of the screen per side (jws2 uses 0.15).</summary>
    public bool OverrideLetterbox;
    public float Letterbox;

    public bool WantsEffect => Active && ((OverrideFlash && FlashAmount > 0f) || (OverrideDarkness && Darkness > 0f)
        || (OverrideGrayscale && Grayscale > 0f) || (OverrideLetterbox && Letterbox > 0f));

    public override void Interp(VolumeComponent state, float interpFactor)
    {
        if (state is not ScreenFadeVolumeComponent other)
            return;
        InterpColor(ref FlashColor, ref OverrideFlash, other.FlashColor, other.OverrideFlash, interpFactor);
        bool flashOverride = OverrideFlash;
        InterpFloat(ref FlashAmount, ref flashOverride, other.FlashAmount, other.OverrideFlash, interpFactor);
        InterpFloat(ref Darkness, ref OverrideDarkness, other.Darkness, other.OverrideDarkness, interpFactor);
        InterpFloat(ref Grayscale, ref OverrideGrayscale, other.Grayscale, other.OverrideGrayscale, interpFactor);
        InterpFloat(ref Letterbox, ref OverrideLetterbox, other.Letterbox, other.OverrideLetterbox, interpFactor);
    }

    public override void ResetToDefault()
    {
        OverrideFlash = false;
        FlashColor = Color.White;
        FlashAmount = 0f;
        OverrideDarkness = false;
        Darkness = 0f;
        OverrideGrayscale = false;
        Grayscale = 0f;
        OverrideLetterbox = false;
        Letterbox = 0f;
    }
}

/// <summary>Blended tonemapper settings (M10).</summary>
public sealed class TonemapVolumeComponent : VolumeComponent
{
    public bool OverrideType;
    public int Type = (int)TonemapperType.AgX;
    public bool OverrideContrast;
    public float Contrast = 1.1f;
    public bool OverrideSaturation;
    public float Saturation = 1.1f;

    public bool WantsEffect => Active && (OverrideType || OverrideContrast || OverrideSaturation);

    public override void Interp(VolumeComponent state, float interpFactor)
    {
        if (state is not TonemapVolumeComponent other)
            return;
        InterpInt(ref Type, ref OverrideType, other.Type, other.OverrideType, interpFactor);
        InterpFloat(ref Contrast, ref OverrideContrast, other.Contrast, other.OverrideContrast, interpFactor);
        InterpFloat(ref Saturation, ref OverrideSaturation, other.Saturation, other.OverrideSaturation, interpFactor);
    }

    public override void ResetToDefault()
    {
        OverrideType = false;
        Type = (int)TonemapperType.AgX;
        OverrideContrast = false;
        Contrast = 1.1f;
        OverrideSaturation = false;
        Saturation = 1.1f;
    }
}

/// <summary>Blended bokeh DoF settings (M10).</summary>
public sealed class DepthOfFieldVolumeComponent : VolumeComponent
{
    public bool OverrideFocus;
    public bool UseAutoFocus = true;
    public float ManualFocusPoint = 0.5f;
    public float FocusStrength = 200f;
    public bool OverrideMaxBlur;
    public float MaxBlurRadius = 4f;

    public bool WantsEffect => Active && (OverrideFocus || OverrideMaxBlur);

    public override void Interp(VolumeComponent state, float interpFactor)
    {
        if (state is not DepthOfFieldVolumeComponent other)
            return;
        InterpBool(ref UseAutoFocus, ref OverrideFocus, other.UseAutoFocus, other.OverrideFocus, interpFactor);
        InterpFloat(ref ManualFocusPoint, ref OverrideFocus, other.ManualFocusPoint, other.OverrideFocus, interpFactor);
        InterpFloat(ref FocusStrength, ref OverrideFocus, other.FocusStrength, other.OverrideFocus, interpFactor);
        InterpFloat(ref MaxBlurRadius, ref OverrideMaxBlur, other.MaxBlurRadius, other.OverrideMaxBlur, interpFactor);
    }

    public override void ResetToDefault()
    {
        OverrideFocus = false;
        UseAutoFocus = true;
        ManualFocusPoint = 0.5f;
        FocusStrength = 200f;
        OverrideMaxBlur = false;
        MaxBlurRadius = 4f;
    }
}

/// <summary>Blended motion-blur settings (M10).</summary>
public sealed class MotionBlurVolumeComponent : VolumeComponent
{
    public bool OverrideIntensity;
    public float Intensity = 1f;
    public bool OverrideSamples;
    public int Samples = 8;
    public bool OverrideMaxBlur;
    public float MaxBlurRadius = 40f;

    public bool WantsEffect => Active && (OverrideIntensity || OverrideSamples || OverrideMaxBlur);

    public override void Interp(VolumeComponent state, float interpFactor)
    {
        if (state is not MotionBlurVolumeComponent other)
            return;
        InterpFloat(ref Intensity, ref OverrideIntensity, other.Intensity, other.OverrideIntensity, interpFactor);
        InterpInt(ref Samples, ref OverrideSamples, other.Samples, other.OverrideSamples, interpFactor);
        InterpFloat(ref MaxBlurRadius, ref OverrideMaxBlur, other.MaxBlurRadius, other.OverrideMaxBlur, interpFactor);
    }

    public override void ResetToDefault()
    {
        OverrideIntensity = false;
        Intensity = 1f;
        OverrideSamples = false;
        Samples = 8;
        OverrideMaxBlur = false;
        MaxBlurRadius = 40f;
    }
}

/// <summary>Blended color grading (M10). Drives <see cref="CinematicEffects"/> color-grading uniforms.</summary>
public sealed class ColorAdjustmentsVolumeComponent : VolumeComponent
{
    public bool OverrideExposure;
    public float PostExposure;
    public bool OverrideContrast;
    public float Contrast;
    public bool OverrideSaturation;
    public float Saturation;
    public bool OverrideTemperature;
    public float Temperature;

    public bool WantsEffect => Active && (OverrideExposure || OverrideContrast || OverrideSaturation || OverrideTemperature);

    public override void Interp(VolumeComponent state, float interpFactor)
    {
        if (state is not ColorAdjustmentsVolumeComponent other)
            return;
        InterpFloat(ref PostExposure, ref OverrideExposure, other.PostExposure, other.OverrideExposure, interpFactor);
        InterpFloat(ref Contrast, ref OverrideContrast, other.Contrast, other.OverrideContrast, interpFactor);
        InterpFloat(ref Saturation, ref OverrideSaturation, other.Saturation, other.OverrideSaturation, interpFactor);
        InterpFloat(ref Temperature, ref OverrideTemperature, other.Temperature, other.OverrideTemperature, interpFactor);
    }

    public override void ResetToDefault()
    {
        OverrideExposure = false;
        PostExposure = 0f;
        OverrideContrast = false;
        Contrast = 0f;
        OverrideSaturation = false;
        Saturation = 0f;
        OverrideTemperature = false;
        Temperature = 0f;
    }
}

/// <summary>Blended vignette (M10). Drives <see cref="CinematicEffects"/> vignette uniforms.</summary>
public sealed class VignetteVolumeComponent : VolumeComponent
{
    public bool OverrideIntensity;
    public float Intensity = 0.4f;
    public bool OverrideSmoothness;
    public float Smoothness = 0.2f;
    public bool OverrideRoundness;
    public float Roundness = 1f;

    public bool WantsEffect => Active && (OverrideIntensity || OverrideSmoothness || OverrideRoundness);

    public override void Interp(VolumeComponent state, float interpFactor)
    {
        if (state is not VignetteVolumeComponent other)
            return;
        InterpFloat(ref Intensity, ref OverrideIntensity, other.Intensity, other.OverrideIntensity, interpFactor);
        InterpFloat(ref Smoothness, ref OverrideSmoothness, other.Smoothness, other.OverrideSmoothness, interpFactor);
        InterpFloat(ref Roundness, ref OverrideRoundness, other.Roundness, other.OverrideRoundness, interpFactor);
    }

    public override void ResetToDefault()
    {
        OverrideIntensity = false;
        Intensity = 0.4f;
        OverrideSmoothness = false;
        Smoothness = 0.2f;
        OverrideRoundness = false;
        Roundness = 1f;
    }
}

/// <summary>Screen-space lens flare (U17-M6). Settings only until a dedicated flare shader lands.</summary>
public sealed class ScreenSpaceLensFlareVolumeComponent : VolumeComponent
{
    public bool OverrideIntensity;
    public float Intensity = 1f;
    public bool OverrideTint;
    public Color Tint = Color.White;
    public bool OverrideGhostCount;
    public int GhostCount = 3;

    public bool WantsEffect => Active && (OverrideIntensity || OverrideTint || OverrideGhostCount);

    public override void Interp(VolumeComponent state, float interpFactor)
    {
        if (state is not ScreenSpaceLensFlareVolumeComponent other)
            return;
        InterpFloat(ref Intensity, ref OverrideIntensity, other.Intensity, other.OverrideIntensity, interpFactor);
        InterpColor(ref Tint, ref OverrideTint, other.Tint, other.OverrideTint, interpFactor);
        InterpInt(ref GhostCount, ref OverrideGhostCount, other.GhostCount, other.OverrideGhostCount, interpFactor);
    }

    public override void ResetToDefault()
    {
        OverrideIntensity = false;
        Intensity = 1f;
        OverrideTint = false;
        Tint = Color.White;
        OverrideGhostCount = false;
        GhostCount = 3;
    }
}

/// <summary>
/// Blended 2D/cinematic camera filter settings: Brightness/Contrast/Gamma and PhotoFilter
/// (Colorful FX formulas), RGB Glitch (mask or scanline bands), and Radial Twirl distortion.
/// Drives <see cref="ScreenEffectsEffect"/> alongside <see cref="RadialBlurVolumeComponent"/>
/// and <see cref="ScreenFadeVolumeComponent"/>.
/// </summary>
public sealed class CameraFilterVolumeComponent : VolumeComponent
{
    public bool OverrideBrightness;
    public float Brightness = 1f;
    public bool OverrideContrast;
    public float Contrast = 1f;
    public bool OverrideGamma;
    public float Gamma = 1f;
    public bool OverrideContrastCoeff;
    public Float3 ContrastCoeff = new(0.5f, 0.5f, 0.5f);

    public bool OverridePhotoFilter;
    public Color PhotoFilterColor = Color.White;
    public float PhotoFilterDensity;

    public bool OverrideGlitch;
    public float GlitchIntensity;
    public Float3 GlitchDisplace = new(0.02f, -0.02f, 0.01f);
    public float GlitchTime;
    public float GlitchScanlineDensity = 24f;
    public AssetRef<Resources.Texture2D> GlitchMask;

    public bool OverrideTwirl;
    public Float2 TwirlCenter = new(0.5f, 0.5f);
    public Float2 TwirlRadius = new(0.35f, 0.35f);
    public float TwirlAngle;

    public bool WantsEffect => Active && (
        (OverrideBrightness && MathF.Abs(Brightness - 1f) > 1e-4f)
        || (OverrideContrast && MathF.Abs(Contrast - 1f) > 1e-4f)
        || (OverrideGamma && MathF.Abs(Gamma - 1f) > 1e-4f)
        || (OverridePhotoFilter && PhotoFilterDensity > 0f)
        || (OverrideGlitch && GlitchIntensity > 0f)
        || (OverrideTwirl && MathF.Abs(TwirlAngle) > 1e-4f));

    public override void Interp(VolumeComponent state, float interpFactor)
    {
        if (state is not CameraFilterVolumeComponent other)
            return;

        InterpFloat(ref Brightness, ref OverrideBrightness, other.Brightness, other.OverrideBrightness, interpFactor);
        InterpFloat(ref Contrast, ref OverrideContrast, other.Contrast, other.OverrideContrast, interpFactor);
        InterpFloat(ref Gamma, ref OverrideGamma, other.Gamma, other.OverrideGamma, interpFactor);
        if (other.OverrideContrastCoeff)
        {
            ContrastCoeff = OverrideContrastCoeff
                ? new Float3(
                    Maths.Lerp(ContrastCoeff.X, other.ContrastCoeff.X, interpFactor),
                    Maths.Lerp(ContrastCoeff.Y, other.ContrastCoeff.Y, interpFactor),
                    Maths.Lerp(ContrastCoeff.Z, other.ContrastCoeff.Z, interpFactor))
                : other.ContrastCoeff;
            OverrideContrastCoeff = true;
        }

        if (other.OverridePhotoFilter)
        {
            PhotoFilterColor = OverridePhotoFilter
                ? Color.Lerp(PhotoFilterColor, other.PhotoFilterColor, interpFactor)
                : other.PhotoFilterColor;
            PhotoFilterDensity = OverridePhotoFilter
                ? Maths.Lerp(PhotoFilterDensity, other.PhotoFilterDensity, interpFactor)
                : other.PhotoFilterDensity;
            OverridePhotoFilter = true;
        }

        if (other.OverrideGlitch)
        {
            GlitchIntensity = OverrideGlitch
                ? Maths.Lerp(GlitchIntensity, other.GlitchIntensity, interpFactor)
                : other.GlitchIntensity;
            GlitchDisplace = OverrideGlitch
                ? new Float3(
                    Maths.Lerp(GlitchDisplace.X, other.GlitchDisplace.X, interpFactor),
                    Maths.Lerp(GlitchDisplace.Y, other.GlitchDisplace.Y, interpFactor),
                    Maths.Lerp(GlitchDisplace.Z, other.GlitchDisplace.Z, interpFactor))
                : other.GlitchDisplace;
            GlitchTime = OverrideGlitch
                ? Maths.Lerp(GlitchTime, other.GlitchTime, interpFactor)
                : other.GlitchTime;
            GlitchScanlineDensity = OverrideGlitch
                ? Maths.Lerp(GlitchScanlineDensity, other.GlitchScanlineDensity, interpFactor)
                : other.GlitchScanlineDensity;
            if (!OverrideGlitch || interpFactor >= 0.5f)
                GlitchMask = other.GlitchMask;
            OverrideGlitch = true;
        }

        if (other.OverrideTwirl)
        {
            TwirlCenter = OverrideTwirl
                ? new Float2(Maths.Lerp(TwirlCenter.X, other.TwirlCenter.X, interpFactor), Maths.Lerp(TwirlCenter.Y, other.TwirlCenter.Y, interpFactor))
                : other.TwirlCenter;
            TwirlRadius = OverrideTwirl
                ? new Float2(Maths.Lerp(TwirlRadius.X, other.TwirlRadius.X, interpFactor), Maths.Lerp(TwirlRadius.Y, other.TwirlRadius.Y, interpFactor))
                : other.TwirlRadius;
            TwirlAngle = OverrideTwirl
                ? Maths.Lerp(TwirlAngle, other.TwirlAngle, interpFactor)
                : other.TwirlAngle;
            OverrideTwirl = true;
        }
    }

    public override void ResetToDefault()
    {
        OverrideBrightness = false;
        Brightness = 1f;
        OverrideContrast = false;
        Contrast = 1f;
        OverrideGamma = false;
        Gamma = 1f;
        OverrideContrastCoeff = false;
        ContrastCoeff = new Float3(0.5f, 0.5f, 0.5f);
        OverridePhotoFilter = false;
        PhotoFilterColor = Color.White;
        PhotoFilterDensity = 0f;
        OverrideGlitch = false;
        GlitchIntensity = 0f;
        GlitchDisplace = new Float3(0.02f, -0.02f, 0.01f);
        GlitchTime = 0f;
        GlitchScanlineDensity = 24f;
        GlitchMask = default;
        OverrideTwirl = false;
        TwirlCenter = new Float2(0.5f, 0.5f);
        TwirlRadius = new Float2(0.35f, 0.35f);
        TwirlAngle = 0f;
    }
}
