// Standard PBR Surface - shared between opaque and transparent Standard shaders.
//
// Texture channels:
//   _MainTex:          RGB = Albedo, A = Alpha
//   _NormalTex:        RGB = Tangent-space normal
//   _SurfaceTex:       R = AO, G = Roughness, B = Metallic
//   _EmissionTex:      RGB = Emission color
//   _ParallaxMap:      G = Height (for POM)
//   _TranslucencyMap:  G = Occlusion, B = Thickness/Translucency

#ifndef STANDARD_SURFACE
#define STANDARD_SURFACE

// Fragment-stage budget at link time, including the tangent variant. Keep all six
// material maps, four BVH textures, both shadows, baked GI and three IBL textures.
// On small GL devices the BVH replaces clustering and ambient replaces probe GI.
#ifndef XENGINE_FRAGMENT_TEXTURE_UNITS
#define XENGINE_FRAGMENT_TEXTURE_UNITS 22
#endif
#if XENGINE_FRAGMENT_TEXTURE_UNITS < 22
#undef XENGINE_CLUSTERED_LIGHTS
#endif
#if XENGINE_FRAGMENT_TEXTURE_UNITS < 18
#define XENGINE_NO_LIGHT_COOKIES
#endif

#include "XEngineCG"
#include "Lighting"
#include "ShaderLibrary/ImageBasedLighting"
#if XENGINE_FRAGMENT_TEXTURE_UNITS >= 21
#include "ShaderLibrary/GiProbes"
#else
vec3 SampleScreenSpaceIrradiance(vec2 screenPosition) { return vec3(0.0); }
#endif

// Opaque Standard opts in; unmigrated shared consumers retain their existing path.
#ifdef XENGINE_STANDARD_COLOR_SAMPLING
uniform float _MainTex_SrgbDecode;
uniform float _EmissionTex_SrgbDecode;
#endif

// --- Baked GI, selected per-object by _GIMode ---
//   0 = realtime ambient (CalculateAmbient), 1 = baked lightmap (RGBM), 2 = light-probe SH,
//   3 = realtime GI probe volume (SampleGiProbes, Surface Cache GI).
// _GIMode is set per-draw by the render pipeline; _Lightmap/_LightmapScaleOffset are per-object
// (lightmapped statics); the xengine_SH* uniforms (in Lighting) are per-object (probe-lit dynamics).
uniform int _GIMode;
uniform sampler2D _Lightmap;
#if XENGINE_FRAGMENT_TEXTURE_UNITS >= 24
uniform sampler2D _LightmapDir;
uniform sampler2D _ShadowMask;
#endif
uniform vec4 _LightmapScaleOffset;
// Which UV set and encoding the lightmap uses (matching LightmapBinding.EncodeUvMode):
//   0 = UV0 + RGBM, 1 = UV2 + RGBM, -1 = UV0 + linear HDR, -2 = UV2 + linear HDR.
uniform int _LightmapUV;

vec3 DecodeRGBM(vec4 rgbm) { return rgbm.rgb * (rgbm.a * 8.0); }

vec2 ResolveLightmapUV(vec2 lightmapUV2, vec2 uv0, vec4 instanceLightmapScaleOffset)
{
    int uvMode = (_LightmapUV < 0) ? (-_LightmapUV - 1) : _LightmapUV;
    vec2 base = (uvMode == 1) ? lightmapUV2 : uv0;
    vec4 scaleOffset = _LightmapScaleOffset;
#ifdef GPU_INSTANCING
    scaleOffset = instanceLightmapScaleOffset;
#endif
    return base * scaleOffset.xy + scaleOffset.zw;
}

float SampleBakedShadowMask(vec2 lightmapUV2, vec2 uv0, vec4 instanceLightmapScaleOffset)
{
#if XENGINE_FRAGMENT_TEXTURE_UNITS >= 24
    if (_GIMode != 1 || !XEngineHasShadowMask(_BakedLightingFlags))
        return 1.0;
    vec2 lmUV = ResolveLightmapUV(lightmapUV2, uv0, instanceLightmapScaleOffset);
    return texture(_ShadowMask, lmUV).r;
#else
    return 1.0;
#endif
}

vec3 CalculateGI(vec3 worldPos, vec3 worldNormal, vec2 lightmapUV2, vec2 uv0,
                 vec4 instanceLightmapScaleOffset)
{
    if (_GIMode == 1)
    {
        vec2 lmUV = ResolveLightmapUV(lightmapUV2, uv0, instanceLightmapScaleOffset);
        vec4 lightmapSample = texture(_Lightmap, lmUV);
        vec3 bakedGI = (_LightmapUV < 0) ? lightmapSample.rgb : DecodeRGBM(lightmapSample);
#if XENGINE_FRAGMENT_TEXTURE_UNITS >= 24
        if (XEngineHasDirectionalLightmap(_BakedLightingFlags))
        {
            vec4 dirTex = texture(_LightmapDir, lmUV);
            bakedGI = XEngineDecodeDirectionalLightmap(bakedGI, dirTex, worldNormal);
        }
#endif
        if (XEngineGetMixedLightingMode(_BakedLightingFlags) == 3 && _DirectionalLightShadowEnabled != 0)
        {
            float rtShadow = SampleDirectionalShadow(worldPos, worldNormal);
            float shadowFade = ComputeShadowFade(worldPos);
            bakedGI = XEngineApplySubtractiveShadow(bakedGI, rtShadow, shadowFade, _SubtractiveShadowColor.rgb, _BakedLightingFlags);
        }
        return bakedGI;
    }
    if (_GIMode == 2)
        return ShadeSH9(worldNormal);               // light-probe SH
#if XENGINE_FRAGMENT_TEXTURE_UNITS >= 21
    if (_GIMode == 3)
    {
        // Dynamic probe volume. A small ambient floor keeps un-converged probes and points
        // outside the volume from going black; converged probes carry the full bounce.
        return max(SampleGiProbes(worldPos, worldNormal),
                   CalculateAmbient(worldNormal) * _AmbientStrength * 0.25);
    }
#endif

    return CalculateAmbient(worldNormal) * _AmbientStrength;
}

vec3 CalculateGI(vec3 worldPos, vec3 worldNormal, vec2 lightmapUV2, vec2 uv0)
{
    return CalculateGI(worldPos, worldNormal, lightmapUV2, uv0, _LightmapScaleOffset);
}

// Full Standard PBR surface with POM and translucency support.
vec4 StandardSurface(
    vec2 uv,
    vec3 worldPos,
    vec4 vertColor,
    vec3 normal,
    vec3 tangent,
    vec3 bitangent,
    sampler2D albedoTex,
    sampler2D normalTex,
    sampler2D surfaceTex,
    sampler2D emissionTex,
    float emissionIntensity,
    vec4 mainColor,
    sampler2D parallaxMap,
    float parallaxHeight,
    int parallaxSteps,
    sampler2D translucencyMap,
    float translucencyStrength,
    float scatteringPower,
    float scatteringDistortion,
    float scatteringScale,
    vec2 lightmapUV2,
    vec4 instanceLightmapScaleOffset)
{
    vec2 finalUV = uv;

    // --- Parallax Occlusion Mapping ---
#ifdef HAS_TANGENTS
    if (parallaxHeight > 0.0 && parallaxSteps > 0)
    {
        vec3 N = normalize(normal);
        vec3 T = normalize(tangent);
        vec3 B = normalize(bitangent);
        mat3 TBN = mat3(T, B, N);

        vec3 viewDirWorld = _WorldSpaceCameraPos.xyz - worldPos;
        // Transform to tangent space, then normalize preserves direction accuracy
        vec3 viewDirTS = normalize(transpose(TBN) * viewDirWorld);

        finalUV = ParallaxOcclusionMapping(parallaxMap, uv, viewDirTS, parallaxHeight, parallaxSteps);
    }
#endif

    // --- Albedo ---
    vec4 albedo = texture(albedoTex, finalUV);
#ifdef XENGINE_STANDARD_COLOR_SAMPLING
    albedo.rgb = DecodeColorTexture(albedo.rgb, _MainTex_SrgbDecode);
    albedo *= vertColor * mainColor;
    vec3 baseColor = albedo.rgb;
#else
    albedo *= vertColor * mainColor;
    vec3 baseColor = gammaToLinearSpace(albedo.rgb);
#endif

    // --- Normal mapping ---
    vec3 worldNormal = ApplyNormalMap(normalTex, finalUV, normal, tangent, bitangent);

    // --- Surface: R = AO, G = Roughness, B = Metallic ---
    vec4 surface = texture(surfaceTex, finalUV);
    float ao = 1.0 - surface.r;
    float roughness = surface.g;
    float metallic = surface.b;

    // --- Translucency map: G = extra occlusion, B = thickness ---
    vec4 transOcc = texture(translucencyMap, finalUV);
    ao *= transOcc.g; // Combine surface AO with translucency occlusion
    float translucency = transOcc.b * translucencyStrength;

    // --- Emission ---
    vec3 emission = vec3(0.0);
    if (emissionIntensity > 0.0)
    {
        emission = texture(emissionTex, finalUV).rgb;
#ifdef XENGINE_STANDARD_COLOR_SAMPLING
        emission = DecodeColorTexture(emission, _EmissionTex_SrgbDecode);
#endif
        emission *= emissionIntensity;
    }

    // --- Forward PBR lighting + translucency (single pass, shared attenuation/shadow) ---
    vec3 viewDir = normalize(_WorldSpaceCameraPos.xyz - worldPos);
    float bakedShadowMask = SampleBakedShadowMask(lightmapUV2, uv, instanceLightmapScaleOffset);
    bool suppressDirectional = (_GIMode == 1 && XEngineGetMixedLightingMode(_BakedLightingFlags) == 3);
    vec3 lighting = CalculateForwardLightingWithShadowMask(worldPos, worldNormal, viewDir,
                                                           baseColor, metallic, roughness, ao,
                                                           translucency, scatteringPower,
                                                           scatteringDistortion, scatteringScale,
                                                           bakedShadowMask, suppressDirectional);

    // --- Ambient / baked GI + Fog ---
    vec3 ambientLight = CalculateGI(worldPos, worldNormal, lightmapUV2, uv,
        instanceLightmapScaleOffset) * ao;

    // Diffuse ambient (non-metals only, metals have no diffuse)
    vec3 diffuseColor = baseColor * (1.0 - metallic);
    vec3 ambientDiffuse = ambientLight * diffuseColor;

    // Specular ambient approximation (critical for metals which have no diffuse)
    // Without IBL/environment maps we approximate indirect specular using the ambient
    // light, Fresnel at the view angle, and a roughness-dependent falloff.
    vec3 F0 = mix(vec3(0.04), baseColor, metallic);
    float NdotV = max(dot(worldNormal, viewDir), 0.0);
    vec3 F = FresnelSchlickRoughness(NdotV, F0, roughness);
    // Rough surfaces scatter indirect specular broadly, reducing intensity
    float specOcclusion = 1.0 - roughness * roughness;
    vec3 ambientSpecular = MixIndirectSpecular(
        ambientLight * F * mix(specOcclusion, 1.0, 0.25),
        worldPos, worldNormal, viewDir, F0, roughness);

    vec3 ambient = ambientDiffuse + ambientSpecular;
    vec3 color = ambient + lighting + emission;
    color += SampleScreenSpaceIrradiance(gl_FragCoord.xy) * baseColor * ao;
    #ifdef XENGINE_SURFACE_ALPHA
    // A shader with Unity's blending modes adjusts the lit colour by the alpha before the fog.
    color = XEngineSurfaceAlpha(color, albedo.a);
    #endif
    color = ApplyFog(color, worldPos);

    return vec4(color, albedo.a);
}

// Simplified overload without POM/translucency (for basic shaders)
vec4 StandardSurfaceSimple(
    vec2 uv,
    vec3 worldPos,
    vec4 vertColor,
    vec3 normal,
    vec3 tangent,
    vec3 bitangent,
    sampler2D albedoTex,
    sampler2D normalTex,
    sampler2D surfaceTex,
    sampler2D emissionTex,
    float emissionIntensity,
    vec4 mainColor)
{
    // --- Albedo ---
    vec4 albedo = texture(albedoTex, uv) * vertColor * mainColor;
    vec3 baseColor = gammaToLinearSpace(albedo.rgb);

    // --- Normal mapping ---
    vec3 worldNormal = ApplyNormalMap(normalTex, uv, normal, tangent, bitangent);

    // --- Surface ---
    vec4 surface = texture(surfaceTex, uv);
    float ao = 1.0 - surface.r;
    float roughness = surface.g;
    float metallic = surface.b;

    // --- Emission ---
    vec3 emission = texture(emissionTex, uv).rgb * emissionIntensity;

    // --- Forward PBR lighting ---
    vec3 viewDir = normalize(_WorldSpaceCameraPos.xyz - worldPos);
    vec3 lighting = CalculateForwardLighting(worldPos, worldNormal, viewDir,
                                             baseColor, metallic, roughness, ao);
    vec3 ambientLight = CalculateAmbient(worldNormal) * ao * _AmbientStrength;

    vec3 diffuseColor = baseColor * (1.0 - metallic);
    vec3 ambientDiffuse = ambientLight * diffuseColor;

    vec3 F0 = mix(vec3(0.04), baseColor, metallic);
    float NdotV = max(dot(worldNormal, viewDir), 0.0);
    vec3 F = FresnelSchlickRoughness(NdotV, F0, roughness);
    float specOcclusion = 1.0 - roughness * roughness;
    vec3 ambientSpecular = MixIndirectSpecular(
        ambientLight * F * mix(specOcclusion, 1.0, 0.25),
        worldPos, worldNormal, viewDir, F0, roughness);

    vec3 ambient = ambientDiffuse + ambientSpecular;
    vec3 color = ApplyFog(ambient + lighting + emission, worldPos);

    return vec4(color, albedo.a);
}

#endif
