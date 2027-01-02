// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Runtime.InteropServices;

using XEngine.Vector;

namespace XEngine.Runtime.Rendering;

// Per-object constant buffer (HLSL ObjectUniforms : register(b1)). Carries the matrices the engine
// always uploads plus the per-object baked-GI state the Standard shader's CalculateGI reads:
// _GIMode selects realtime-ambient / lightmap / light-probe-SH, _LightmapUV picks the UV set the
// lightmap was baked into, _LightmapScaleOffset is per-renderer, and xengine_SH* carry the sampled
// light-probe coefficients for dynamic objects. Kept in b1 so every Standard draw already pays for
// one per-object uniform snapshot and no second cbuffer is needed.
//
// Layout is fixed by LayoutKind.Explicit at the byte offsets the matching HLSL cbuffer reports, so
// the marshal is a byte-exact mirror of the ObjectUniforms the DXC reflection produces.
[StructLayout(LayoutKind.Explicit, Size = 352)]
internal struct ObjectUniformsData
{
#pragma warning disable IDE1006
    [FieldOffset(0)]   public Float4x4 xengine_ObjectToWorld;
    [FieldOffset(64)]  public Float4x4 xengine_WorldToObject;
    [FieldOffset(128)] public Float4x4 xengine_PrevObjectToWorld;
    [FieldOffset(192)] public int _ObjectID;
    // _GIMode + _LightmapUV + _RenderingLayerMask share the trailing 12 bytes of the
    // 192..208 slot so the existing ObjectUniforms layout stays backward-compatible.
    [FieldOffset(196)] public int _GIMode;
    [FieldOffset(200)] public int _LightmapUV;
    // 8-bit rendering-layer membership (default Everything). Replaces the unused padding scalar.
    [FieldOffset(204)] public int _RenderingLayerMask;
    // Per-renderer lightmap UV scale/offset, used when _GIMode == 1 (baked lightmap).
    [FieldOffset(208)] public Float4 _LightmapScaleOffset;
    // Light-probe SH L2 coefficients (the standard 7-vec4 ShadeSH9 packing), used when _GIMode == 2.
    [FieldOffset(224)] public Float4 xengine_SHAr;
    [FieldOffset(240)] public Float4 xengine_SHAg;
    [FieldOffset(256)] public Float4 xengine_SHAb;
    [FieldOffset(272)] public Float4 xengine_SHBr;
    [FieldOffset(288)] public Float4 xengine_SHBg;
    [FieldOffset(304)] public Float4 xengine_SHBb;
    [FieldOffset(320)] public Float4 xengine_SHC;
    // Skinned-draw bone count (SkinnedMeshRenderer props "boneCount"), mirrors the tail
    // int boneCount member of the HLSL ObjectUniforms cbuffer. 0 = unskinned draws.
    [FieldOffset(336)] public int BoneCount;
    // Per-renderer shadow reception toggle (1 = receive shadows, 0 = ignore real-time shadows).
    [FieldOffset(340)] public float _ReceiveShadows;
    // Per-renderer baked lighting flags: bit0=HasDirLightmap, bit1=HasShadowMask, bits2..3=MixedLightingMode.
    [FieldOffset(344)] public int _BakedLightingFlags;
    // Signed LOD dither cross-fade (0 = off). See XEngineLodDitherClip in XEngineCG.
    [FieldOffset(348)] public float _LodFade;
#pragma warning restore IDE1006

    public static ObjectUniformsData Identity => new()
    {
        xengine_ObjectToWorld = Float4x4.Identity,
        xengine_WorldToObject = Float4x4.Identity,
        xengine_PrevObjectToWorld = Float4x4.Identity,
        // Default _GIMode == 0 -> realtime ambient (the existing Standard path); _LightmapUV
        // defaults to 0 (primary UV), which matches LightmapBinding's meshHasUV2-false fallback.
        // Everything (255) so draws that omit _RenderingLayerMask keep full lighting.
        _RenderingLayerMask = unchecked((int)RenderingLayerMask.Everything.Mask),
        _ReceiveShadows = 1.0f,
    };
}

// Per translator. Depth, color and reflected batches frequently submit the same
// immutable instance for consecutive materials. Keep a value copy, independent
// of SetMatrix/SetInt commands that can change the active uniforms between draws.
// Texture handles and companion overrides depend on live resources and shaders.
// Resolve them on each draw in the backend, even on a cache hit.
internal struct ObjectUniformSnapshotCache
{
    private long _snapshotId;
    private ObjectUniformsData _baseline;
    private bool _materialOverrides;

    public void Resolve(PropertyState? properties, out ObjectUniformsData uniforms, out bool materialOverrides)
    {
        if (properties == null)
        {
            uniforms = ObjectUniformsData.Identity;
            materialOverrides = false;
            return;
        }

        long id = properties.SnapshotId;
        if (id != 0 && id == _snapshotId)
        {
            uniforms = _baseline;
            materialOverrides = _materialOverrides;
            return;
        }

        ReadValues(properties, out uniforms);
        materialOverrides = MaterialUniformPacking.HasMaterialBlockOverrides(properties);
        if (id != 0)
        {
            _baseline = uniforms;
            _materialOverrides = materialOverrides;
            _snapshotId = id;
        }
    }

    private static void ReadValues(PropertyState properties, out ObjectUniformsData uniforms)
    {
        uniforms = ObjectUniformsData.Identity;
        if (properties._matrices.TryGetValue("xengine_ObjectToWorld", out Float4x4 objectToWorld))
            uniforms.xengine_ObjectToWorld = objectToWorld;
        if (properties._matrices.TryGetValue("xengine_WorldToObject", out Float4x4 worldToObject))
            uniforms.xengine_WorldToObject = worldToObject;
        if (properties._matrices.TryGetValue("xengine_PrevObjectToWorld", out Float4x4 previousObjectToWorld))
            uniforms.xengine_PrevObjectToWorld = previousObjectToWorld;
        if (properties._ints.TryGetValue("_ObjectID", out int objectId))
            uniforms._ObjectID = objectId;
        if (properties._ints.TryGetValue("_GIMode", out int giMode))
            uniforms._GIMode = giMode;
        if (properties._ints.TryGetValue("_LightmapUV", out int lightmapUV))
            uniforms._LightmapUV = lightmapUV;
        if (properties._ints.TryGetValue("_RenderingLayerMask", out int renderingLayerMask))
            uniforms._RenderingLayerMask = renderingLayerMask;
        if (properties._floats.TryGetValue("_ReceiveShadows", out float receiveShadows))
            uniforms._ReceiveShadows = receiveShadows;
        if (properties._ints.TryGetValue("_BakedLightingFlags", out int bakedLightingFlags))
            uniforms._BakedLightingFlags = bakedLightingFlags;
        if (properties._floats.TryGetValue("_LodFade", out float lodFade))
            uniforms._LodFade = lodFade;
        if (properties._vectors4.TryGetValue("_LightmapScaleOffset", out Float4 lightmapScaleOffset))
            uniforms._LightmapScaleOffset = lightmapScaleOffset;
        if (properties._vectors4.TryGetValue("xengine_SHAr", out Float4 shAr)) uniforms.xengine_SHAr = shAr;
        if (properties._vectors4.TryGetValue("xengine_SHAg", out Float4 shAg)) uniforms.xengine_SHAg = shAg;
        if (properties._vectors4.TryGetValue("xengine_SHAb", out Float4 shAb)) uniforms.xengine_SHAb = shAb;
        if (properties._vectors4.TryGetValue("xengine_SHBr", out Float4 shBr)) uniforms.xengine_SHBr = shBr;
        if (properties._vectors4.TryGetValue("xengine_SHBg", out Float4 shBg)) uniforms.xengine_SHBg = shBg;
        if (properties._vectors4.TryGetValue("xengine_SHBb", out Float4 shBb)) uniforms.xengine_SHBb = shBb;
        if (properties._vectors4.TryGetValue("xengine_SHC", out Float4 shC)) uniforms.xengine_SHC = shC;
    }
}
