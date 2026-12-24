// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Runtime.Rendering;

/// <summary>Packed shader-side height-fog constants (see ShaderLibrary/HeightFog.hlsl).</summary>
public struct HeightFogConstants
{
    public Float4 FirstData;
    public Float4 SecondData;
    public Float4 CommonData;
    public Float4 InscatterData;
    /// <summary>rgb = linear fog color, w = enabled (1) / disabled (0).</summary>
    public Float4 Color;
    public Float4 InscatteringColor;
}

/// <summary>
/// Packs <see cref="Scene.HeightFogParams"/> into the global uniforms read by the height-fog
/// shader library. Mirrors jws2 <c>GlobalParamSetterImpl_BRP.SetHeightFogParams</c>: the
/// per-camera origin terms (<c>density * 2^(-falloff * (cameraY - height))</c>) are folded in
/// on the CPU so the shader only integrates along the view ray.
/// </summary>
public static class HeightFogPacking
{
    public static HeightFogConstants Pack(in Scene.HeightFogParams fog, Float3 cameraPosition)
    {
        HeightFogConstants c = default;
        if (!fog.Enabled)
            return c;

        float height2 = fog.FogHeight + fog.FogHeightOffset2;
        float origin1 = fog.FogDensity * MathF.Pow(2f, -fog.FogHeightFalloff * (cameraPosition.Y - fog.FogHeight));
        float origin2 = fog.FogDensity2 * MathF.Pow(2f, -fog.FogHeightFalloff2 * (cameraPosition.Y - height2));
        if (!float.IsFinite(origin1)) origin1 = 0f;
        if (!float.IsFinite(origin2)) origin2 = 0f;

        c.FirstData = new Float4(origin1, fog.FogDensity, fog.FogHeightFalloff, fog.FogHeight);
        c.SecondData = new Float4(origin2, fog.FogDensity2, fog.FogHeightFalloff2, height2);
        c.CommonData = new Float4(1f - Math.Clamp(fog.FogMaxOpacity, 0f, 1f),
            MathF.Max(0f, fog.FogCutoffDistance), MathF.Max(0f, fog.StartDistance), 0f);
        c.InscatterData = new Float4(fog.DirectionalInscatteringExponent,
            fog.DirectionalInscatteringStartDistance,
            fog.DirectionalInscatteringLuminance,
            fog.DirectionalInscattering ? 1f : 0f);
        c.Color = new Float4(fog.FogColor.R, fog.FogColor.G, fog.FogColor.B, 1f);
        c.InscatteringColor = new Float4(fog.DirectionalInscatteringColor.R, fog.DirectionalInscatteringColor.G,
            fog.DirectionalInscatteringColor.B, 0f);
        return c;
    }

    /// <summary>CPU reference of the shader evaluation (tests, gameplay visibility queries).
    /// Returns rgb = additive fog color, w = transmittance.</summary>
    public static Float4 Evaluate(in HeightFogConstants p, Float3 worldPos, Float3 cameraPos, Float3 sunDirection)
    {
        if (p.Color.W < 0.5f)
            return new Float4(0f, 0f, 0f, 1f);

        Float3 toReceiver = worldPos - cameraPos;
        float lengthSqr = MathF.Max(Float3.Dot(toReceiver, toReceiver), 1e-8f);
        float receiverLength = MathF.Sqrt(lengthSqr);
        float lengthInv = 1f / receiverLength;
        Float3 viewDir = toReceiver * lengthInv;

        float originTerms = p.FirstData.X;
        float originTerms2 = p.SecondData.X;
        float rayLength = receiverLength;
        float rayZ = toReceiver.Y;
        float exclude = MathF.Max(p.CommonData.Z, 0f);
        if (exclude > 0f)
        {
            float t = exclude * lengthInv;
            float camToExclZ = t * toReceiver.Y;
            float exclZ = cameraPos.Y + camToExclZ;
            rayLength = (1f - t) * receiverLength;
            rayZ = toReceiver.Y - camToExclZ;
            originTerms = p.FirstData.Y * MathF.Pow(2f, -MathF.Max(-80f, p.FirstData.Z * (exclZ - p.FirstData.W)));
            originTerms2 = p.SecondData.Y * MathF.Pow(2f, -MathF.Max(-80f, p.SecondData.Z * (exclZ - p.SecondData.W)));
        }

        float shared = MathF.Min(
            LineIntegral(p.FirstData.Z, rayZ, originTerms) + LineIntegral(p.SecondData.Z, rayZ, originTerms2),
            1e6f);
        float integral = shared * rayLength;

        Float3 dirInscatter = Float3.Zero;
        if (p.InscatterData.W > 0f)
        {
            Float3 sun = Float3.Normalize(sunDirection);
            float lobe = MathF.Pow(Math.Clamp(Float3.Dot(viewDir, sun), 0f, 1f), MathF.Max(p.InscatterData.X, 0.001f));
            float dirIntegral = shared * MathF.Max(rayLength - p.InscatterData.Y, 0f);
            float k = p.InscatterData.Z * lobe * (1f - Math.Clamp(MathF.Pow(2f, -dirIntegral), 0f, 1f));
            dirInscatter = new Float3(p.InscatteringColor.X, p.InscatteringColor.Y, p.InscatteringColor.Z) * k;
        }

        float transmittance = MathF.Max(Math.Clamp(MathF.Pow(2f, -integral), 0f, 1f), p.CommonData.X);
        if (p.CommonData.Y > 0f && receiverLength < p.CommonData.Y)
        {
            transmittance = 1f;
            dirInscatter = Float3.Zero;
        }

        Float3 fogRgb = new Float3(p.Color.X, p.Color.Y, p.Color.Z) * (1f - transmittance) + dirInscatter;
        return new Float4(fogRgb.X, fogRgb.Y, fogRgb.Z, transmittance);
    }

    private static float LineIntegral(float falloffCoeff, float rayZ, float originTerms)
    {
        float falloff = MathF.Max(-127f, falloffCoeff * rayZ);
        const float ln2 = 0.69314718f;
        float value = MathF.Abs(falloff) > 0.01f
            ? (1f - MathF.Pow(2f, -falloff)) / falloff
            : ln2 - 0.5f * ln2 * ln2 * falloff;
        return originTerms * value;
    }
}
