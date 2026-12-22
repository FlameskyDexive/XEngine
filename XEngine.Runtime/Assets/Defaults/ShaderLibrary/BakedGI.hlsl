#ifndef XENGINE_BAKED_GI_HLSL
#define XENGINE_BAKED_GI_HLSL

// Baked GI helpers shared by StandardLighting and custom game shaders (Sanguo/Scene, Terrain, etc.).
// _BakedLightingFlags bit layout (populated by LightmapBinding.cs into ObjectUniforms._BakedLightingFlags):
//   bit 0 (1): Directional lightmap (_LightmapDir) is bound and valid for this renderer.
//   bit 1 (2): ShadowMask (_ShadowMask) is bound and valid for this renderer.
//   bits 2..3 ((mode & 3) << 2): MixedLightingMode
//     0 = BakedIndirect, 1 = Shadowmask, 2 = DistanceShadowmask, 3 = Subtractive.

bool XEngineHasDirectionalLightmap(int bakedLightingFlags)
{
    return (bakedLightingFlags & 1) != 0;
}

bool XEngineHasShadowMask(int bakedLightingFlags)
{
    return (bakedLightingFlags & 2) != 0;
}

int XEngineGetMixedLightingMode(int bakedLightingFlags)
{
    return (bakedLightingFlags >> 2) & 3;
}

// Unity-compatible directional lightmap modulation (matches UnityCG DecodeDirectionalLightmap).
// dirTex.xyz encodes the dominant indirect light direction in [0,1]; dirTex.w stores directionality [0,1].
float3 XEngineDecodeDirectionalLightmap(float3 bakedColor, float4 dirTex, float3 normalWorld)
{
    if (dirTex.w <= 1e-4)
        return bakedColor;
    float halfLambert = dot(normalWorld, dirTex.xyz - 0.5.xxx) + 0.5;
    return bakedColor * max(halfLambert, 0.0) / max(dirTex.w, 1e-4);
}

// Combines realtime directional shadow occlusion [0=lit, 1=shadowed] with baked ShadowMask
// attenuation [0=shadowed, 1=lit] and shadow distance fade [0=near/realtime, 1=far/faded].
// Returns the final lit attenuation factor [0=shadowed, 1=lit].
float XEngineMixRealtimeAndBakedShadow(
    float realtimeShadowOcclusion,
    float bakedShadowMask,
    float shadowFade,
    int bakedLightingFlags)
{
    float realtimeAtten = saturate(1.0 - realtimeShadowOcclusion);
    float fadedRealtime = lerp(realtimeAtten, 1.0, saturate(shadowFade));
    if (!XEngineHasShadowMask(bakedLightingFlags))
        return fadedRealtime;

    int mode = XEngineGetMixedLightingMode(bakedLightingFlags);
    if (mode == 2)
    {
        // DistanceShadowmask: crisp realtime shadows within ShadowDistance, smooth crossfade to baked ShadowMask.
        return lerp(realtimeAtten, bakedShadowMask, saturate(shadowFade));
    }
    if (mode == 1)
    {
        // Shadowmask: baked static shadows combined with realtime dynamic shadows.
        return min(fadedRealtime, bakedShadowMask);
    }
    return fadedRealtime;
}

// Subtractive mode: darkens baked lightmap GI toward subtractiveShadowColor where realtime dynamic shadows fall.
float3 XEngineApplySubtractiveShadow(
    float3 bakedGI,
    float realtimeShadowOcclusion,
    float shadowFade,
    float3 subtractiveShadowColor,
    int bakedLightingFlags)
{
    if (XEngineGetMixedLightingMode(bakedLightingFlags) != 3)
        return bakedGI;
    float realtimeAtten = lerp(saturate(1.0 - realtimeShadowOcclusion), 1.0, saturate(shadowFade));
    float3 shadowedGI = min(bakedGI, bakedGI * realtimeAtten + subtractiveShadowColor * (1.0 - realtimeAtten));
    return shadowedGI;
}

#endif
