#ifndef XENGINE_HEIGHT_FOG_GLSL
#define XENGINE_HEIGHT_FOG_GLSL

// GLSL twin of ShaderLibrary/HeightFog.hlsl (Unreal-style two-layer exponential height fog).
// See the HLSL header for the packing contract.

float XEngineHeightFogLineIntegral(float falloffCoeff, float rayDirectionZ, float rayOriginTerms)
{
    float falloff = max(-127.0, falloffCoeff * rayDirectionZ);
    float lineIntegral = (1.0 - exp2(-falloff)) / falloff;
    float ln2 = 0.69314718;
    float lineIntegralTaylor = ln2 - (0.5 * ln2 * ln2) * falloff;
    return rayOriginTerms * (abs(falloff) > 0.01 ? lineIntegral : lineIntegralTaylor);
}

// Returns rgb = additive fog color, a = transmittance (scene color multiplier).
vec4 XEngineEvaluateHeightFog(vec4 firstData, vec4 secondData, vec4 commonData, vec4 inscatter,
    vec4 fogColorEnabled, vec4 inscatterColor, vec3 worldPos, vec3 cameraPos, vec3 sunDirection)
{
    if (fogColorEnabled.w < 0.5)
        return vec4(0.0, 0.0, 0.0, 1.0);

    vec3 cameraToReceiver = worldPos - cameraPos;
    float lengthSqr = max(dot(cameraToReceiver, cameraToReceiver), 1e-8);
    float lengthInv = inversesqrt(lengthSqr);
    float receiverLength = lengthSqr * lengthInv;
    vec3 viewDir = cameraToReceiver * lengthInv;

    float rayOriginTerms = firstData.x;
    float rayOriginTermsSecond = secondData.x;
    float rayLength = receiverLength;
    float rayDirectionZ = cameraToReceiver.y;

    float excludeDistance = max(commonData.z, 0.0);
    if (excludeDistance > 0.0)
    {
        // Match Unity/UE RayHeightFog.cginc: keep excludeTime unclamped so foreground
        // pixels inside StartDistance carry negative rayLength and reject negative
        // DirectionalInscatteringStartDistance offsets.
        float excludeTime = excludeDistance * lengthInv;
        float cameraToExclusionZ = excludeTime * cameraToReceiver.y;
        float exclusionZ = cameraPos.y + cameraToExclusionZ;
        rayLength = (1.0 - excludeTime) * receiverLength;
        rayDirectionZ = cameraToReceiver.y - cameraToExclusionZ;
        float exponent = max(-80.0, firstData.z * (exclusionZ - firstData.w));
        rayOriginTerms = firstData.y * exp2(-exponent);
        float exponentSecond = max(-80.0, secondData.z * (exclusionZ - secondData.w));
        rayOriginTermsSecond = secondData.y * exp2(-exponentSecond);
    }

    float lineIntegralShared = min(
        XEngineHeightFogLineIntegral(firstData.z, rayDirectionZ, rayOriginTerms)
        + XEngineHeightFogLineIntegral(secondData.z, rayDirectionZ, rayOriginTermsSecond),
        1e6);
    float lineIntegral = lineIntegralShared * rayLength;

    vec3 directionalInscattering = vec3(0.0);
    if (inscatter.w > 0.0)
    {
        vec3 lobe = inscatterColor.rgb * inscatter.z
            * pow(clamp(dot(viewDir, normalize(sunDirection)), 0.0, 1.0), max(inscatter.x, 0.001));
        float dirIntegral = lineIntegralShared * max(rayLength - inscatter.y, 0.0);
        directionalInscattering = lobe * (1.0 - clamp(exp2(-dirIntegral), 0.0, 1.0));
    }

    float transmittance = max(clamp(exp2(-lineIntegral), 0.0, 1.0), commonData.x);
    if (commonData.y > 0.0 && receiverLength < commonData.y)
    {
        transmittance = 1.0;
        directionalInscattering = vec3(0.0);
    }

    vec3 fogColor = fogColorEnabled.rgb * (1.0 - transmittance) + directionalInscattering;
    return vec4(fogColor, transmittance);
}

vec3 XEngineApplyHeightFog(vec3 color, vec4 fog)
{
    return color * fog.a + fog.rgb;
}

#endif
