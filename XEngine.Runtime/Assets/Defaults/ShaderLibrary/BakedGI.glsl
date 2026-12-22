#ifndef XENGINE_BAKED_GI_GLSL
#define XENGINE_BAKED_GI_GLSL

// Baked GI helpers shared by StandardSurface / Lighting and custom GLSL shaders.
// _BakedLightingFlags bit layout (populated by LightmapBinding.cs):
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
vec3 XEngineDecodeDirectionalLightmap(vec3 bakedColor, vec4 dirTex, vec3 normalWorld)
{
    if (dirTex.w <= 1e-4)
        return bakedColor;
    float halfLambert = dot(normalWorld, dirTex.xyz - vec3(0.5)) + 0.5;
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
    float realtimeAtten = clamp(1.0 - realtimeShadowOcclusion, 0.0, 1.0);
    float fade = clamp(shadowFade, 0.0, 1.0);
    float fadedRealtime = mix(realtimeAtten, 1.0, fade);
    if (!XEngineHasShadowMask(bakedLightingFlags))
        return fadedRealtime;

    int mode = XEngineGetMixedLightingMode(bakedLightingFlags);
    if (mode == 2)
    {
        return mix(realtimeAtten, bakedShadowMask, fade);
    }
    if (mode == 1)
    {
        return min(fadedRealtime, bakedShadowMask);
    }
    return fadedRealtime;
}

// Subtractive mode: darkens baked lightmap GI toward subtractiveShadowColor where realtime dynamic shadows fall.
vec3 XEngineApplySubtractiveShadow(
    vec3 bakedGI,
    float realtimeShadowOcclusion,
    float shadowFade,
    vec3 subtractiveShadowColor,
    int bakedLightingFlags)
{
    if (XEngineGetMixedLightingMode(bakedLightingFlags) != 3)
        return bakedGI;
    float fade = clamp(shadowFade, 0.0, 1.0);
    float realtimeAtten = mix(clamp(1.0 - realtimeShadowOcclusion, 0.0, 1.0), 1.0, fade);
    return min(bakedGI, bakedGI * realtimeAtten + subtractiveShadowColor * (1.0 - realtimeAtten));
}

#endif
