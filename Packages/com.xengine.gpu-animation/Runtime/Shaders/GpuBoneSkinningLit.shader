Shader "GpuAnimation/BoneSkinningLit"

Variants
{
    Variant("GPU_INSTANCING")
    Variant("HAS_UV")
    Variant("HAS_NORMALS")
    Variant("HAS_TANGENTS")
    Variant("HAS_BONEINDICES", "HAS_BONEWEIGHTS")
    Variant("HAS_UV", "HAS_NORMALS")
    Variant("HAS_UV", "HAS_NORMALS", "HAS_BONEINDICES", "HAS_BONEWEIGHTS")
    Variant("HAS_UV", "HAS_NORMALS", "HAS_TANGENTS", "HAS_BONEINDICES", "HAS_BONEWEIGHTS")
    Variant("GPU_INSTANCING", "HAS_UV")
    Variant("GPU_INSTANCING", "HAS_NORMALS")
    Variant("GPU_INSTANCING", "HAS_UV", "HAS_NORMALS")
    Variant("GPU_INSTANCING", "HAS_BONEINDICES", "HAS_BONEWEIGHTS")
    Variant("GPU_INSTANCING", "HAS_UV", "HAS_BONEINDICES", "HAS_BONEWEIGHTS")
    Variant("GPU_INSTANCING", "HAS_NORMALS", "HAS_BONEINDICES", "HAS_BONEWEIGHTS")
    Variant("GPU_INSTANCING", "HAS_UV", "HAS_NORMALS", "HAS_BONEINDICES", "HAS_BONEWEIGHTS")
    Variant("GPU_INSTANCING", "HAS_UV", "HAS_NORMALS", "HAS_TANGENTS", "HAS_BONEINDICES", "HAS_BONEWEIGHTS")
}

Properties
{
    [HideInInspector] _Cull ("Render Face", Float) = 2.0
    [HideInInspector] _AlphaClip ("Alpha Clipping", Float) = 0.0
    _AlphaCutoff ("Alpha Cutoff", Range(0.0, 1.0)) = 0.5
    [MainTexture] _MainTex ("Albedo", Texture2D) = "white"
    [MainColor] _MainColor ("Color", Color) = (1.0, 1.0, 1.0, 1.0)
    [Normal][NoScaleOffset] _NormalTex ("Normal Map", Texture2D) = "normal"
    [NoScaleOffset] _SurfaceTex ("Surface Map (R AO, G Roughness, B Metallic)", Texture2D) = "surface"
    _Metallic ("Metallic", Range(0.0, 1.0)) = 0.0
    _Smoothness ("Smoothness", Range(0.0, 1.0)) = 0.5
    _OcclusionStrength ("Occlusion Strength", Range(0.0, 1.0)) = 1.0
    _RimColor ("Rim Color", Color) = (0.0, 0.0, 0.0, 1.0)
    _RimPower ("Rim Power", Float) = 3.0
    _EmissionColor ("Emission Color", Color) = (0.0, 0.0, 0.0, 1.0)
    _MainTex_SrgbDecode ("MainTex sRGB Decode", Float) = 1.0
}

Pass "GpuBoneSkinningLit"
{
    Tags { "RenderOrder" = "Opaque" }

    Cull [_Cull]
    ZWrite On
    ZTest LEqual
    Blend Off

    GLSLPROGRAM
        Vertex
        {
            #include "XEngineCG"
            #include "VertexAttributes"

            out vec2 texCoord0;
            out vec3 vWorldPos;
            out vec3 vWorldNormal;
            out vec3 vWorldTangent;
            out vec3 vWorldBitangent;
            out vec4 vColor;

            uniform sampler2D _BoneTex;
            uniform sampler2D _ClipTex;

            void SampleBoneRows(int boneIdx0, int row0, int row1, float blend, out vec4 r0, out vec4 r1, out vec4 r2)
            {
                int col = boneIdx0 * 3;
                vec4 a0 = texelFetch(_BoneTex, ivec2(col + 0, row0), 0);
                vec4 a1 = texelFetch(_BoneTex, ivec2(col + 1, row0), 0);
                vec4 a2 = texelFetch(_BoneTex, ivec2(col + 2, row0), 0);
                vec4 b0 = texelFetch(_BoneTex, ivec2(col + 0, row1), 0);
                vec4 b1 = texelFetch(_BoneTex, ivec2(col + 1, row1), 0);
                vec4 b2 = texelFetch(_BoneTex, ivec2(col + 2, row1), 0);
                r0 = mix(a0, b0, blend);
                r1 = mix(a1, b1, blend);
                r2 = mix(a2, b2, blend);
            }

            void EvalClipFrame(int clip, float phase, float speed, out int r0, out int r1, out float blend)
            {
                vec4 clipInfo = texelFetch(_ClipTex, ivec2(0, clip), 0);
                int start = int(clipInfo.x + 0.5);
                int count = max(int(clipInfo.y + 0.5), 1);
                float len = max(clipInfo.z, 0.0001);
                float f = fract((speed > 0.0 ? (_Time.y / len * speed) : 0.0) + phase) * float(count);
                int i0 = int(f);
                blend = f - float(i0);
                int i1 = i0 + 1; if (i1 >= count) i1 = 0;
                r0 = start + i0;
                r1 = start + i1;
            }

            void SkinOneClip(vec3 pos, vec3 nrm, vec3 tan, uvec4 boneIds, vec4 boneWgts, int row0, int row1, float blend, out vec3 outPos, out vec3 outNrm, out vec3 outTan)
            {
                float totalW = boneWgts.x + boneWgts.y + boneWgts.z + boneWgts.w;
                if (totalW < 0.01)
                {
                    outPos = pos;
                    outNrm = nrm;
                    outTan = tan;
                    return;
                }
                vec3 accP = vec3(0.0);
                vec3 accN = vec3(0.0);
                vec3 accT = vec3(0.0);
                vec4 p4 = vec4(pos, 1.0);
                for (int i = 0; i < 4; i++)
                {
                    int bOne = int(boneIds[i]);
                    float w = boneWgts[i];
                    if (bOne > 0 && w > 0.0)
                    {
                        vec4 m0, m1, m2;
                        SampleBoneRows(bOne - 1, row0, row1, blend, m0, m1, m2);
                        accP += vec3(dot(m0, p4), dot(m1, p4), dot(m2, p4)) * w;
                        accN += vec3(dot(m0.xyz, nrm), dot(m1.xyz, nrm), dot(m2.xyz, nrm)) * w;
                        accT += vec3(dot(m0.xyz, tan), dot(m1.xyz, tan), dot(m2.xyz, tan)) * w;
                    }
                }
                outPos = accP;
                outNrm = dot(accN, accN) > 1e-6 ? normalize(accN) : nrm;
                outTan = dot(accT, accT) > 1e-6 ? normalize(accT) : tan;
            }

            void main()
            {
                vec3 animPos = vertexPosition;
                vec3 animNrm = vertexNormal;
            #ifdef HAS_TANGENTS
                vec3 animTan = vertexTangent.xyz;
            #else
                vec3 animTan = vec3(1.0, 0.0, 0.0);
            #endif

            #if defined(GPU_INSTANCING) && defined(HAS_BONEINDICES) && defined(HAS_BONEWEIGHTS)
                int clip = int(instanceCustomData.x + 0.5);
                float phase = instanceCustomData.y;
                float speed = max(instanceCustomData.z, 0.0);
                int r0, r1;
                float frameBlend;
                EvalClipFrame(clip, phase, speed, r0, r1, frameBlend);
                SkinOneClip(animPos, animNrm, animTan, vertexBoneIndices, vertexBoneWeights, r0, r1, frameBlend, animPos, animNrm, animTan);

                // Optional per-instance clip crossfade encoded in instanceCustomData.w:
                // (prevClip + 1) + clamp(weight, 0.001, 0.999)
                if (instanceCustomData.w > 0.5)
                {
                    int prevClip = int(floor(instanceCustomData.w)) - 1;
                    float crossW = fract(instanceCustomData.w);
                    int pr0, pr1;
                    float pBlend;
                    EvalClipFrame(prevClip, phase, speed, pr0, pr1, pBlend);
                    vec3 prevPos, prevNrm, prevTan;
                    SkinOneClip(vertexPosition, vertexNormal, animTan, vertexBoneIndices, vertexBoneWeights, pr0, pr1, pBlend, prevPos, prevNrm, prevTan);
                    animPos = mix(animPos, prevPos, crossW);
                    vec3 nMix = mix(animNrm, prevNrm, crossW);
                    animNrm = dot(nMix, nMix) > 1e-6 ? normalize(nMix) : animNrm;
                    vec3 tMix = mix(animTan, prevTan, crossW);
                    animTan = dot(tMix, tMix) > 1e-6 ? normalize(tMix) : animTan;
                }
            #endif

                mat4 model = GetModelMatrix();
                vec4 worldPos4 = model * vec4(animPos, 1.0);
                vec3 n = normalize(mat3(model) * animNrm);
            #ifdef HAS_TANGENTS
                vec3 t = normalize(mat3(model) * animTan);
                t = normalize(t - n * dot(n, t));
                vec3 b = cross(n, t) * vertexTangent.w;
            #else
                vec3 up = abs(n.y) < 0.99 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0);
                vec3 t = normalize(cross(up, n));
                vec3 b = cross(n, t);
            #endif

                texCoord0 = vertexTexCoord0;
                vWorldPos = worldPos4.xyz;
                vWorldNormal = n;
                vWorldTangent = t;
                vWorldBitangent = b;
                vColor = GetInstanceColor();
                gl_Position = xengine_MatVP * worldPos4;
            }
        }

        Fragment
        {
            #include "XEngineCG"
            #include "StandardSurface"

            layout (location = 0) out vec4 fragColor;

            in vec2 texCoord0;
            in vec3 vWorldPos;
            in vec3 vWorldNormal;
            in vec3 vWorldTangent;
            in vec3 vWorldBitangent;
            in vec4 vColor;

            uniform sampler2D _MainTex;
            uniform sampler2D _NormalTex;
            uniform sampler2D _SurfaceTex;

            uniform vec4 _MainColor;
            uniform float _AlphaClip;
            uniform float _AlphaCutoff;
            uniform float _Metallic;
            uniform float _Smoothness;
            uniform float _OcclusionStrength;
            uniform vec4 _RimColor;
            uniform float _RimPower;
            uniform vec4 _EmissionColor;
            uniform float _MainTex_SrgbDecode;
            uniform vec4 _GlobalLightMapColor;
            uniform vec4 _ReflectionColor;

            void main()
            {
                vec4 texSample = texture(_MainTex, texCoord0);
                vec3 texLinear = _MainTex_SrgbDecode > 0.5 ? gammaToLinearSpace(texSample.rgb) : texSample.rgb;
                vec4 albedo = vec4(texLinear, texSample.a) * _MainColor * vec4(vColor.rgb, 1.0);
                if (_AlphaClip > 0.5 && albedo.a < _AlphaCutoff)
                    discard;

                vec3 surf = texture(_SurfaceTex, texCoord0).rgb;
                float ao = mix(1.0, surf.r, clamp(_OcclusionStrength, 0.0, 1.0));
                float roughness = clamp(surf.g * (1.0 - _Smoothness * 0.5), 0.04, 1.0);
                float metallic = clamp(max(surf.b, _Metallic), 0.0, 1.0);

                vec3 nTS = texture(_NormalTex, texCoord0).xyz * 2.0 - 1.0;
                vec3 N = normalize(vWorldNormal);
                if (dot(nTS.xy, nTS.xy) > 1e-4)
                    N = normalize(vWorldTangent * nTS.x + vWorldBitangent * nTS.y + N * max(nTS.z, 0.01));

                vec3 V = normalize(_WorldSpaceCameraPos - vWorldPos);
                vec3 gi = CalculateGI(vWorldPos, N, vec2(0.0), texCoord0, vec4(1.0, 1.0, 0.0, 0.0));
                vec3 lmTint = dot(_GlobalLightMapColor.rgb, vec3(1.0)) > 0.001 ? _GlobalLightMapColor.rgb : vec3(1.0);
                vec3 diffuseGI = gi * albedo.rgb * (1.0 - metallic) * lmTint * ao;
                vec3 f0 = mix(vec3(0.04), albedo.rgb, metallic);
                vec3 reflTint = dot(_ReflectionColor.rgb, vec3(1.0)) > 0.001 ? _ReflectionColor.rgb : vec3(1.0);
                vec3 specIBL = MixIndirectSpecular(gi * 0.25, vWorldPos, N, V, f0, roughness) * reflTint * ao;
                vec3 directLit = CalculateForwardLightingWithShadowMask(
                    vWorldPos, N, V,
                    albedo.rgb, metallic, roughness, ao,
                    0.0, 1.0, 0.0, 0.0, 1.0, false);
                vec3 color = diffuseGI + specIBL + directLit;

                float ndotv = clamp(dot(N, V), 0.0, 1.0);
                float rim = pow(1.0 - ndotv, max(_RimPower, 0.5));
                color += _RimColor.rgb * rim;

                // Per-instance hit-flash packed into vColor.a > 1.0 (e.g. a = 1 + flashIntensity)
                float hitFlash = max(vColor.a - 1.0, 0.0);
                color += vec3(1.0, 0.92, 0.85) * hitFlash + _EmissionColor.rgb;

                color = ApplyFog(color, vWorldPos);
                fragColor = vec4(max(color, vec3(0.0)), albedo.a);
            }
        }
    ENDGLSL

    SLANGPROGRAM
        Vertex
        {
            #define XENGINE_STANDARD_INSTANCE_VERTEX
            #include "XEngineCG"

            Texture2D _BoneTex : register(t9);
            Texture2D _ClipTex : register(t3);

            cbuffer GpuBoneSkinningLitProperties : register(b2)
            {
                float4 _MainColor;
                float4 _RimColor;
                float4 _EmissionColor;
                float4 _GlobalLightMapColor;
                float4 _ReflectionColor;
                float _Cull;
                float _AlphaClip;
                float _AlphaCutoff;
                float _Metallic;
                float _Smoothness;
                float _OcclusionStrength;
                float _RimPower;
                float _MainTex_SrgbDecode;
            };

            struct VSInput
            {
                XENGINE_INSTANCE_ATTRIBUTES
                float3 vertexPosition : POSITION;
            #ifdef HAS_NORMALS
                float3 vertexNormal : NORMAL;
            #endif
            #ifdef HAS_TANGENTS
                float4 vertexTangent : TANGENT;
            #endif
            #ifdef HAS_UV
                float2 vertexTexCoord0 : TEXCOORD0;
            #endif
            #ifdef HAS_BONEINDICES
                uint4 vertexBoneIndices : BLENDINDICES;
            #endif
            #ifdef HAS_BONEWEIGHTS
                float4 vertexBoneWeights : BLENDWEIGHT;
            #endif
            };

            struct VSOutput
            {
                float4 position : SV_Position;
                float2 texCoord0 : TEXCOORD0;
                float3 vWorldPos : TEXCOORD1;
                float3 vWorldNormal : TEXCOORD2;
                float3 vWorldTangent : TEXCOORD3;
                float3 vWorldBitangent : TEXCOORD4;
                float4 vColor : COLOR0;
            };

            void SampleBoneRows(int boneIdx0, int row0, int row1, float blend, out float4 r0, out float4 r1, out float4 r2)
            {
                int col = boneIdx0 * 3;
                float4 a0 = _BoneTex.Load(int3(col + 0, row0, 0));
                float4 a1 = _BoneTex.Load(int3(col + 1, row0, 0));
                float4 a2 = _BoneTex.Load(int3(col + 2, row0, 0));
                float4 b0 = _BoneTex.Load(int3(col + 0, row1, 0));
                float4 b1 = _BoneTex.Load(int3(col + 1, row1, 0));
                float4 b2 = _BoneTex.Load(int3(col + 2, row1, 0));
                r0 = lerp(a0, b0, blend);
                r1 = lerp(a1, b1, blend);
                r2 = lerp(a2, b2, blend);
            }

            void EvalClipFrame(int clip, float phase, float speed, out int r0, out int r1, out float blend)
            {
                float4 clipInfo = _ClipTex.Load(int3(0, clip, 0));
                int start = (int)(clipInfo.x + 0.5);
                int count = max((int)(clipInfo.y + 0.5), 1);
                float len = max(clipInfo.z, 0.0001);
                float f = frac((speed > 0.0 ? (_Time.y / len * speed) : 0.0) + phase) * (float)count;
                int i0 = (int)f;
                blend = f - (float)i0;
                int i1 = i0 + 1; if (i1 >= count) i1 = 0;
                r0 = start + i0;
                r1 = start + i1;
            }

            void SkinOneClip(float3 pos, float3 nrm, float3 tan, uint4 boneIds, float4 boneWgts, int row0, int row1, float blend, out float3 outPos, out float3 outNrm, out float3 outTan)
            {
                float totalW = boneWgts.x + boneWgts.y + boneWgts.z + boneWgts.w;
                if (totalW < 0.01)
                {
                    outPos = pos;
                    outNrm = nrm;
                    outTan = tan;
                    return;
                }
                float3 accP = float3(0.0, 0.0, 0.0);
                float3 accN = float3(0.0, 0.0, 0.0);
                float3 accT = float3(0.0, 0.0, 0.0);
                float4 p4 = float4(pos, 1.0);
                [unroll]
                for (int i = 0; i < 4; i++)
                {
                    int bOne = (int)boneIds[i];
                    float w = boneWgts[i];
                    if (bOne > 0 && w > 0.0)
                    {
                        float4 m0, m1, m2;
                        SampleBoneRows(bOne - 1, row0, row1, blend, m0, m1, m2);
                        accP += float3(dot(m0, p4), dot(m1, p4), dot(m2, p4)) * w;
                        accN += float3(dot(m0.xyz, nrm), dot(m1.xyz, nrm), dot(m2.xyz, nrm)) * w;
                        accT += float3(dot(m0.xyz, tan), dot(m1.xyz, tan), dot(m2.xyz, tan)) * w;
                    }
                }
                outPos = accP;
                outNrm = dot(accN, accN) > 1e-6 ? normalize(accN) : nrm;
                outTan = dot(accT, accT) > 1e-6 ? normalize(accT) : tan;
            }

            VSOutput main(VSInput input)
            {
                XENGINE_SETUP_INSTANCE(input);
                float3 basePos = input.vertexPosition;
            #ifdef HAS_NORMALS
                float3 baseNrm = input.vertexNormal;
            #else
                float3 baseNrm = float3(0.0, 1.0, 0.0);
            #endif
            #ifdef HAS_TANGENTS
                float3 baseTan = input.vertexTangent.xyz;
            #else
                float3 baseTan = float3(1.0, 0.0, 0.0);
            #endif

                float3 animPos = basePos;
                float3 animNrm = baseNrm;
                float3 animTan = baseTan;

            #if defined(GPU_INSTANCING) && defined(HAS_BONEINDICES) && defined(HAS_BONEWEIGHTS)
                int clip = (int)(xengine_InstanceCustomData.x + 0.5);
                float phase = xengine_InstanceCustomData.y;
                float speed = max(xengine_InstanceCustomData.z, 0.0);
                int r0, r1;
                float frameBlend;
                EvalClipFrame(clip, phase, speed, r0, r1, frameBlend);
                SkinOneClip(basePos, baseNrm, baseTan, input.vertexBoneIndices, input.vertexBoneWeights, r0, r1, frameBlend, animPos, animNrm, animTan);

                if (xengine_InstanceCustomData.w > 0.5)
                {
                    int prevClip = (int)floor(xengine_InstanceCustomData.w) - 1;
                    float crossW = frac(xengine_InstanceCustomData.w);
                    int pr0, pr1;
                    float pBlend;
                    EvalClipFrame(prevClip, phase, speed, pr0, pr1, pBlend);
                    float3 prevPos, prevNrm, prevTan;
                    SkinOneClip(basePos, baseNrm, baseTan, input.vertexBoneIndices, input.vertexBoneWeights, pr0, pr1, pBlend, prevPos, prevNrm, prevTan);
                    animPos = lerp(animPos, prevPos, crossW);
                    float3 nMix = lerp(animNrm, prevNrm, crossW);
                    animNrm = dot(nMix, nMix) > 1e-6 ? normalize(nMix) : animNrm;
                    float3 tMix = lerp(animTan, prevTan, crossW);
                    animTan = dot(tMix, tMix) > 1e-6 ? normalize(tMix) : animTan;
                }
            #endif

                float4x4 model = XENGINE_MATRIX_M;
                float4 worldPos4 = mul(model, float4(animPos, 1.0));
                float3 n = normalize(mul((float3x3)model, animNrm));
            #ifdef HAS_TANGENTS
                float3 t = normalize(mul((float3x3)model, animTan));
                t = normalize(t - n * dot(n, t));
                float3 b = cross(n, t) * input.vertexTangent.w;
            #else
                float3 up = abs(n.y) < 0.99 ? float3(0.0, 1.0, 0.0) : float3(1.0, 0.0, 0.0);
                float3 t = normalize(cross(up, n));
                float3 b = cross(n, t);
            #endif

                VSOutput o;
                o.position = mul(XENGINE_MATRIX_VP, worldPos4);
            #ifdef HAS_UV
                o.texCoord0 = input.vertexTexCoord0;
            #else
                o.texCoord0 = float2(0.0, 0.0);
            #endif
                o.vWorldPos = worldPos4.xyz;
                o.vWorldNormal = n;
                o.vWorldTangent = t;
                o.vWorldBitangent = b;
                o.vColor = GetInstanceColor();
                return o;
            }
        }

        Fragment
        {
            #include "XEngineCG"
            #include "StandardLighting"
            #include "ShaderLibrary/ImageBasedLighting"

            Texture2D _MainTex : register(t0);
            SamplerState _MainTexSampler : register(s0);
            Texture2D _NormalTex : register(t1);
            SamplerState _NormalTexSampler : register(s1);
            Texture2D _SurfaceTex : register(t2);
            SamplerState _SurfaceTexSampler : register(s2);

            cbuffer GpuBoneSkinningLitProperties : register(b2)
            {
                float4 _MainColor;
                float4 _RimColor;
                float4 _EmissionColor;
                float4 _GlobalLightMapColor;
                float4 _ReflectionColor;
                float _Cull;
                float _AlphaClip;
                float _AlphaCutoff;
                float _Metallic;
                float _Smoothness;
                float _OcclusionStrength;
                float _RimPower;
                float _MainTex_SrgbDecode;
            };

            struct PSInput
            {
                float4 position : SV_Position;
                float2 texCoord0 : TEXCOORD0;
                float3 vWorldPos : TEXCOORD1;
                float3 vWorldNormal : TEXCOORD2;
                float3 vWorldTangent : TEXCOORD3;
                float3 vWorldBitangent : TEXCOORD4;
                float4 vColor : COLOR0;
            };

            float4 main(PSInput input) : SV_Target
            {
                float4 texSample = _MainTex.Sample(_MainTexSampler, input.texCoord0);
                float3 texLinear = _MainTex_SrgbDecode > 0.5 ? gammaToLinearSpace(texSample.rgb) : texSample.rgb;
                float4 albedo = float4(texLinear, texSample.a) * _MainColor * float4(input.vColor.rgb, 1.0);
                if (_AlphaClip > 0.5 && albedo.a < _AlphaCutoff)
                    discard;

                float3 surf = _SurfaceTex.Sample(_SurfaceTexSampler, input.texCoord0).rgb;
                float ao = lerp(1.0, surf.r, saturate(_OcclusionStrength));
                float roughness = clamp(surf.g * (1.0 - _Smoothness * 0.5), 0.04, 1.0);
                float metallic = saturate(max(surf.b, _Metallic));

                float3 nTS = _NormalTex.Sample(_NormalTexSampler, input.texCoord0).xyz * 2.0 - 1.0;
                float3 N = normalize(input.vWorldNormal);
                if (dot(nTS.xy, nTS.xy) > 1e-4)
                    N = normalize(input.vWorldTangent * nTS.x + input.vWorldBitangent * nTS.y + N * max(nTS.z, 0.01));

                float3 V = normalize(_WorldSpaceCameraPos - input.vWorldPos);
                float3 gi = StandardCalculateGI(input.vWorldPos, N, float2(0.0, 0.0), input.texCoord0, float4(1.0, 1.0, 0.0, 0.0), input.position.xy);
                float3 lmTint = dot(_GlobalLightMapColor.rgb, float3(1.0, 1.0, 1.0)) > 0.001 ? _GlobalLightMapColor.rgb : float3(1.0, 1.0, 1.0);
                float3 diffuseGI = gi * albedo.rgb * (1.0 - metallic) * lmTint * ao;
                float3 f0 = lerp(float3(0.04, 0.04, 0.04), albedo.rgb, metallic);
                float3 reflTint = dot(_ReflectionColor.rgb, float3(1.0, 1.0, 1.0)) > 0.001 ? _ReflectionColor.rgb : float3(1.0, 1.0, 1.0);
                float3 specIBL = MixIndirectSpecular(gi * 0.25, input.vWorldPos, N, V, f0, roughness) * reflTint * ao;
                float3 directLit = StandardCalculateLightingWithShadowMask(
                    input.vWorldPos, N, V, input.position.xy,
                    albedo.rgb, metallic, roughness, ao,
                    0.0, 1.0, 0.0, 0.0, 1.0);
                float3 color = diffuseGI + specIBL + directLit;

                float ndotv = saturate(dot(N, V));
                float rim = pow(1.0 - ndotv, max(_RimPower, 0.5));
                color += _RimColor.rgb * rim;

                float hitFlash = max(input.vColor.a - 1.0, 0.0);
                color += float3(1.0, 0.92, 0.85) * hitFlash + _EmissionColor.rgb;

                color = StandardApplyFog(color, input.vWorldPos);
                return float4(max(color, float3(0.0, 0.0, 0.0)), albedo.a);
            }
        }
    ENDSLANG
}

Pass "GpuBoneSkinningShadow"
{
    Tags { "LightMode" = "ShadowCaster" }

    Cull [_Cull]
    ZWrite On
    ZTest LEqual
    Blend Off

    GLSLPROGRAM
        Vertex
        {
            #include "XEngineCG"
            #include "VertexAttributes"

            uniform sampler2D _BoneTex;
            uniform sampler2D _ClipTex;

            void EvalClipFrame(int clip, float phase, float speed, out int r0, out int r1, out float blend)
            {
                vec4 clipInfo = texelFetch(_ClipTex, ivec2(0, clip), 0);
                int start = int(clipInfo.x + 0.5);
                int count = max(int(clipInfo.y + 0.5), 1);
                float len = max(clipInfo.z, 0.0001);
                float f = fract((speed > 0.0 ? (_Time.y / len * speed) : 0.0) + phase) * float(count);
                int i0 = int(f);
                blend = f - float(i0);
                int i1 = i0 + 1; if (i1 >= count) i1 = 0;
                r0 = start + i0;
                r1 = start + i1;
            }

            vec3 SkinPos(vec3 pos, uvec4 boneIds, vec4 boneWgts, int row0, int row1, float blend)
            {
                if (boneWgts.x + boneWgts.y + boneWgts.z + boneWgts.w < 0.01) return pos;
                vec3 acc = vec3(0.0);
                vec4 p4 = vec4(pos, 1.0);
                for (int i = 0; i < 4; i++)
                {
                    int bOne = int(boneIds[i]);
                    float w = boneWgts[i];
                    if (bOne > 0 && w > 0.0)
                    {
                        int col = (bOne - 1) * 3;
                        vec4 m0 = mix(texelFetch(_BoneTex, ivec2(col + 0, row0), 0), texelFetch(_BoneTex, ivec2(col + 0, row1), 0), blend);
                        vec4 m1 = mix(texelFetch(_BoneTex, ivec2(col + 1, row0), 0), texelFetch(_BoneTex, ivec2(col + 1, row1), 0), blend);
                        vec4 m2 = mix(texelFetch(_BoneTex, ivec2(col + 2, row0), 0), texelFetch(_BoneTex, ivec2(col + 2, row1), 0), blend);
                        acc += vec3(dot(m0, p4), dot(m1, p4), dot(m2, p4)) * w;
                    }
                }
                return acc;
            }

            void main()
            {
                vec3 animPos = vertexPosition;
            #if defined(GPU_INSTANCING) && defined(HAS_BONEINDICES) && defined(HAS_BONEWEIGHTS)
                int clip = int(instanceCustomData.x + 0.5);
                float phase = instanceCustomData.y;
                float speed = max(instanceCustomData.z, 0.0);
                int r0, r1;
                float blend;
                EvalClipFrame(clip, phase, speed, r0, r1, blend);
                animPos = SkinPos(vertexPosition, vertexBoneIndices, vertexBoneWeights, r0, r1, blend);
                if (instanceCustomData.w > 0.5)
                {
                    int prevClip = int(floor(instanceCustomData.w)) - 1;
                    float crossW = fract(instanceCustomData.w);
                    int pr0, pr1;
                    float pBlend;
                    EvalClipFrame(prevClip, phase, speed, pr0, pr1, pBlend);
                    vec3 prevPos = SkinPos(vertexPosition, vertexBoneIndices, vertexBoneWeights, pr0, pr1, pBlend);
                    animPos = mix(animPos, prevPos, crossW);
                }
            #endif
                gl_Position = ApplyShadowPancakeClamp(GetMVPMatrix() * vec4(animPos, 1.0));
            }
        }

        Fragment
        {
            #include "XEngineCG"

            void main()
            {
                gl_FragDepth = gl_FragCoord.z;
            }
        }
    ENDGLSL

    SLANGPROGRAM
        Vertex
        {
            #define XENGINE_STANDARD_INSTANCE_VERTEX
            #include "XEngineCG"

            Texture2D _BoneTex : register(t9);
            Texture2D _ClipTex : register(t3);

            struct VSInput
            {
                XENGINE_INSTANCE_ATTRIBUTES
                float3 vertexPosition : POSITION;
            #ifdef HAS_BONEINDICES
                uint4 vertexBoneIndices : BLENDINDICES;
            #endif
            #ifdef HAS_BONEWEIGHTS
                float4 vertexBoneWeights : BLENDWEIGHT;
            #endif
            };

            struct VSOutput
            {
                float4 position : SV_Position;
            };

            void EvalClipFrame(int clip, float phase, float speed, out int r0, out int r1, out float blend)
            {
                float4 clipInfo = _ClipTex.Load(int3(0, clip, 0));
                int start = (int)(clipInfo.x + 0.5);
                int count = max((int)(clipInfo.y + 0.5), 1);
                float len = max(clipInfo.z, 0.0001);
                float f = frac((speed > 0.0 ? (_Time.y / len * speed) : 0.0) + phase) * (float)count;
                int i0 = (int)f;
                blend = f - (float)i0;
                int i1 = i0 + 1; if (i1 >= count) i1 = 0;
                r0 = start + i0;
                r1 = start + i1;
            }

            float3 SkinPos(float3 pos, uint4 boneIds, float4 boneWgts, int row0, int row1, float blend)
            {
                if (boneWgts.x + boneWgts.y + boneWgts.z + boneWgts.w < 0.01) return pos;
                float3 acc = float3(0.0, 0.0, 0.0);
                float4 p4 = float4(pos, 1.0);
                [unroll]
                for (int i = 0; i < 4; i++)
                {
                    int bOne = (int)boneIds[i];
                    float w = boneWgts[i];
                    if (bOne > 0 && w > 0.0)
                    {
                        int col = (bOne - 1) * 3;
                        float4 m0 = lerp(_BoneTex.Load(int3(col + 0, row0, 0)), _BoneTex.Load(int3(col + 0, row1, 0)), blend);
                        float4 m1 = lerp(_BoneTex.Load(int3(col + 1, row0, 0)), _BoneTex.Load(int3(col + 1, row1, 0)), blend);
                        float4 m2 = lerp(_BoneTex.Load(int3(col + 2, row0, 0)), _BoneTex.Load(int3(col + 2, row1, 0)), blend);
                        acc += float3(dot(m0, p4), dot(m1, p4), dot(m2, p4)) * w;
                    }
                }
                return acc;
            }

            VSOutput main(VSInput input)
            {
                XENGINE_SETUP_INSTANCE(input);
                float3 animPos = input.vertexPosition;
            #if defined(GPU_INSTANCING) && defined(HAS_BONEINDICES) && defined(HAS_BONEWEIGHTS)
                int clip = (int)(xengine_InstanceCustomData.x + 0.5);
                float phase = xengine_InstanceCustomData.y;
                float speed = max(xengine_InstanceCustomData.z, 0.0);
                int r0, r1;
                float blend;
                EvalClipFrame(clip, phase, speed, r0, r1, blend);
                animPos = SkinPos(input.vertexPosition, input.vertexBoneIndices, input.vertexBoneWeights, r0, r1, blend);
                if (xengine_InstanceCustomData.w > 0.5)
                {
                    int prevClip = (int)floor(xengine_InstanceCustomData.w) - 1;
                    float crossW = frac(xengine_InstanceCustomData.w);
                    int pr0, pr1;
                    float pBlend;
                    EvalClipFrame(prevClip, phase, speed, pr0, pr1, pBlend);
                    float3 prevPos = SkinPos(input.vertexPosition, input.vertexBoneIndices, input.vertexBoneWeights, pr0, pr1, pBlend);
                    animPos = lerp(animPos, prevPos, crossW);
                }
            #endif
                VSOutput o;
                o.position = ApplyShadowPancakeClamp(mul(XENGINE_MATRIX_VP, mul(XENGINE_MATRIX_M, float4(animPos, 1.0))));
                return o;
            }
        }

        Fragment
        {
            #include "XEngineCG"

            struct PSInput
            {
                float4 position : SV_Position;
            };

            void main(PSInput input)
            {
            }
        }
    ENDSLANG
}
