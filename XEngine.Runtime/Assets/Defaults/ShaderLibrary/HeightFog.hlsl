#ifndef XENGINE_HEIGHT_FOG_HLSL
#define XENGINE_HEIGHT_FOG_HLSL

// Unreal-style two-layer exponential height fog (jws2 RayHeightFog / UEHeightFog parity).
// Packed by HeightFogPacking.Pack (C#) into six float4 globals:
//   first    = (originTerms(camera), density, falloff, height)
//   second   = (originTerms(camera), density2, falloff2, height + offset2)
//   commonData   = (1 - maxOpacity, cutoffDistance, startDistance, 0)
//   inscatter= (exponent, startDistance, luminance, enabled)
//   color    = (rgb linear fog color, w = enabled)
//   inColor  = (rgb linear directional inscattering color, 0)
// Custom shaders can declare the six globals in their own cbuffer under the same
// names (_HeightFogFirstData ... _HeightFogInscatteringColor) and call
// XEngineEvaluateHeightFog; the generic packer resolves them from the globals.

struct XEngineHeightFogParams
{
    float4 first;
    float4 second;
    float4 commonData;
    float4 inscatter;
    float4 color;
    float4 inscatterColor;
};

float XEngineHeightFogLineIntegral(float falloffCoeff, float rayDirectionZ, float rayOriginTerms)
{
    float falloff = max(-127.0, falloffCoeff * rayDirectionZ);
    float lineIntegral = (1.0 - exp2(-falloff)) / falloff;
    float lineIntegralTaylor = log(2.0) - (0.5 * log(2.0) * log(2.0)) * falloff;
    return rayOriginTerms * (abs(falloff) > 0.01 ? lineIntegral : lineIntegralTaylor);
}

// Returns rgb = additive fog color, a = transmittance (scene color multiplier).
float4 XEngineEvaluateHeightFog(XEngineHeightFogParams p, float3 worldPos, float3 cameraPos, float3 sunDirection)
{
    if (p.color.w < 0.5)
        return float4(0.0, 0.0, 0.0, 1.0);

    float3 cameraToReceiver = worldPos - cameraPos;
    float lengthSqr = max(dot(cameraToReceiver, cameraToReceiver), 1e-8);
    float lengthInv = rsqrt(lengthSqr);
    float receiverLength = lengthSqr * lengthInv;
    float3 viewDir = cameraToReceiver * lengthInv;

    float rayOriginTerms = p.first.x;
    float rayOriginTermsSecond = p.second.x;
    float rayLength = receiverLength;
    float rayDirectionZ = cameraToReceiver.y;

    float excludeDistance = max(p.commonData.z, 0.0);
    if (excludeDistance > 0.0)
    {
        // Match Unity/UE RayHeightFog.cginc: do NOT clamp excludeTime to 1.0.
        // Leaving rayLength negative inside StartDistance prevents negative
        // DirectionalInscatteringStartDistance (e.g. -24m) from blasting foreground
        // pixels within StartDistance with full directional inscattering.
        float excludeTime = excludeDistance * lengthInv;
        float cameraToExclusionZ = excludeTime * cameraToReceiver.y;
        float exclusionZ = cameraPos.y + cameraToExclusionZ;
        rayLength = (1.0 - excludeTime) * receiverLength;
        rayDirectionZ = cameraToReceiver.y - cameraToExclusionZ;
        float exponent = max(-80.0, p.first.z * (exclusionZ - p.first.w));
        rayOriginTerms = p.first.y * exp2(-exponent);
        float exponentSecond = max(-80.0, p.second.z * (exclusionZ - p.second.w));
        rayOriginTermsSecond = p.second.y * exp2(-exponentSecond);
    }

    float lineIntegralShared = min(
        XEngineHeightFogLineIntegral(p.first.z, rayDirectionZ, rayOriginTerms)
        + XEngineHeightFogLineIntegral(p.second.z, rayDirectionZ, rayOriginTermsSecond),
        1e6);
    float lineIntegral = lineIntegralShared * rayLength;

    float3 directionalInscattering = 0.0.xxx;
    if (p.inscatter.w > 0.0)
    {
        float3 lobe = p.inscatterColor.rgb * p.inscatter.z
            * pow(saturate(dot(viewDir, normalize(sunDirection))), max(p.inscatter.x, 0.001));
        float dirIntegral = lineIntegralShared * max(rayLength - p.inscatter.y, 0.0);
        directionalInscattering = lobe * (1.0 - saturate(exp2(-dirIntegral)));
    }

    float transmittance = max(saturate(exp2(-lineIntegral)), p.commonData.x);
    if (p.commonData.y > 0.0 && receiverLength < p.commonData.y)
    {
        // jws2 cutoff: receivers closer than the cutoff distance stay fog-free.
        transmittance = 1.0;
        directionalInscattering = 0.0.xxx;
    }

    float3 fogColor = p.color.rgb * (1.0 - transmittance) + directionalInscattering;
    return float4(fogColor, transmittance);
}

float3 XEngineApplyHeightFog(float3 color, float4 fog)
{
    return color * fog.a + fog.rgb;
}

#endif
