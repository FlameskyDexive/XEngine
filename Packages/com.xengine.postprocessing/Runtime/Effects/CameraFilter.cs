// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Vector;

namespace XEngine.PostProcessing.Effects;

[PostProcess(typeof(CameraFilterRenderer), "XEngine/Camera Filter")]
public sealed class CameraFilter : PostProcessEffectSettings
{
    public FloatParameter brightness = new(1f);
    public FloatParameter contrast = new(1f);
    public FloatParameter gamma = new(1f);
    public BoolParameter applyToneInGammaSpace = new(true);

    public ColorParameter photoFilterColor = new(Color.White);
    public FloatParameter photoFilterDensity = new(0f);

    public FloatParameter glitchIntensity = new(0f);
    public Vector4Parameter glitchDisplace = new(new Float4(0.02f, -0.02f, 0.01f, 0f));
    public FloatParameter glitchTime = new(0f);
    public FloatParameter glitchScanlineDensity = new(24f);

    public Vector2Parameter twirlCenter = new(new Float2(0.5f, 0.5f));
    public Vector2Parameter twirlRadius = new(new Float2(0.35f, 0.35f));
    public FloatParameter twirlAngle = new(0f);

    public FloatParameter radialBlurStrength = new(0f);
    public Vector2Parameter radialBlurCenter = new(new Float2(0.5f, 0.5f));
    public FloatParameter radialBlurSampleDistance = new(1f);

    public ColorParameter flashColor = new(Color.White);
    public FloatParameter flashAmount = new(0f);
    public FloatParameter darkness = new(0f);
    public FloatParameter grayscale = new(0f);
    public FloatParameter letterbox = new(0f);

    public override bool IsEnabledAndSupported()
        => base.IsEnabledAndSupported() && (
            MathF.Abs(brightness.value - 1f) > 1e-4f
            || MathF.Abs(contrast.value - 1f) > 1e-4f
            || MathF.Abs(gamma.value - 1f) > 1e-4f
            || photoFilterDensity.value > 0f
            || glitchIntensity.value > 0f
            || MathF.Abs(twirlAngle.value) > 1e-4f
            || radialBlurStrength.value > 0f
            || flashAmount.value > 0f
            || darkness.value > 0f
            || grayscale.value > 0f
            || letterbox.value > 0f);
}

public sealed class CameraFilterRenderer : PostProcessEffectRenderer<CameraFilter> { }
