Shader "GpuAnimation/Lit"

Variants
{
    Variant("GPU_INSTANCING")
    Variant("HAS_UV")
    Variant("HAS_UV2")
    Variant("HAS_NORMALS")
    Variant("HAS_TANGENTS")
    Variant("GPU_INSTANCING", "HAS_UV")
    Variant("GPU_INSTANCING", "HAS_UV2")
    Variant("GPU_INSTANCING", "HAS_NORMALS")
    Variant("GPU_INSTANCING", "HAS_TANGENTS")
    Variant("GPU_INSTANCING", "HAS_UV", "HAS_UV2")
    Variant("GPU_INSTANCING", "HAS_UV", "HAS_NORMALS")
    Variant("GPU_INSTANCING", "HAS_UV2", "HAS_NORMALS")
    Variant("GPU_INSTANCING", "HAS_UV", "HAS_UV2", "HAS_NORMALS")
    Variant("GPU_INSTANCING", "HAS_UV", "HAS_UV2", "HAS_NORMALS", "HAS_TANGENTS")
    Variant("HAS_UV", "HAS_UV2")
    Variant("HAS_UV", "HAS_NORMALS")
    Variant("HAS_UV2", "HAS_NORMALS")
    Variant("HAS_UV", "HAS_UV2", "HAS_NORMALS")
    Variant("HAS_UV", "HAS_UV2", "HAS_NORMALS", "HAS_TANGENTS")
}

Properties
{
    [HideInInspector] _Cull ("Render Face", Float) = 0.0
    [HideInInspector] _AlphaClip ("Alpha Clipping", Float) = 0.0
    _AlphaCutoff ("Alpha Cutoff", Range(0.0, 1.0)) = 0.5
    [MainTexture] _MainTex ("Albedo", Texture2D) = "white"
    [MainColor] _MainColor ("Color", Color) = (1.0, 1.0, 1.0, 1.0)
    [Normal][NoScaleOffset] _NormalTex ("Normal Map", Texture2D) = "normal"
    [NoScaleOffset] _SurfaceTex ("Surface Map (R AO, G Roughness, B Metallic)", Texture2D) = "surface"
    _Metallic ("Metallic", Range(0.0, 1.0)) = 0.0
    _Smoothness ("Smoothness", Range(0.0, 1.0)) = 0.5
    _OcclusionStrength ("Occlusion Strength", Range(0.0, 1.0)) = 1.0
    _EmissionColor ("Emission Color", Color) = (0.0, 0.0, 0.0, 1.0)
    _MainTex_SrgbDecode ("MainTex sRGB Decode", Float) = 1.0
}

Pass "GpuAnimLit"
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

            uniform sampler2D _PosTex;
            uniform sampler2D _NrmTex;
            uniform sampler2D _ClipTex;

            void main()
            {
                vec3 animPos = vertexPosition;
                vec3 animNrm = vertexNormal;
            #if defined(GPU_INSTANCING) && defined(HAS_UV2)
                int vertexIndex = int(vertexTexCoord1.y + 0.5);
                int clip = int(instanceCustomData.x + 0.5);
                float phase = instanceCustomData.y;
                float speed = max(instanceCustomData.z, 0.0);
                vec4 clipInfo = texelFetch(_ClipTex, ivec2(0, clip), 0);
                int start = int(clipInfo.x + 0.5);
                int count = max(int(clipInfo.y + 0.5), 1);
                float len = max(clipInfo.z, 0.0001);
                float f = fract((speed > 0.0 ? (_Time.y / len * speed) : 0.0) + phase) * float(count);
                int i0 = int(f);
                float blend = f - float(i0);
                int i1 = i0 + 1; if (i1 >= count) i1 = 0;
                vec3 p0 = texelFetch(_PosTex, ivec2(vertexIndex, start + i0), 0).xyz;
                vec3 p1 = texelFetch(_PosTex, ivec2(vertexIndex, start + i1), 0).xyz;
                animPos = mix(p0, p1, blend);
                vec3 n0 = texelFetch(_NrmTex, ivec2(vertexIndex, start + i0), 0).xyz;
                vec3 n1 = texelFetch(_NrmTex, ivec2(vertexIndex, start + i1), 0).xyz;
                vec3 nMix = mix(n0, n1, blend);
                animNrm = dot(nMix, nMix) > 1e-6 ? normalize(nMix) : vertexNormal;
            #endif

                mat4 model = GetModelMatrix();
                vec4 worldPos4 = model * vec4(animPos, 1.0);
                vec3 n = normalize(mat3(model) * animNrm);
            #ifdef HAS_TANGENTS
                vec3 t = normalize(mat3(model) * vertexTangent.xyz);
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
            uniform vec4 _EmissionColor;
            uniform float _MainTex_SrgbDecode;
            uniform vec4 _GlobalLightMapColor;
            uniform vec4 _ReflectionColor;

            void main()
            {
                vec4 texSample = texture(_MainTex, texCoord0);
                vec3 texLinear = _MainTex_SrgbDecode > 0.5 ? gammaToLinearSpace(texSample.rgb) : texSample.rgb;
                vec4 albedo = vec4(texLinear, texSample.a) * _MainColor * vColor;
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
                vec3 color = diffuseGI + specIBL + directLit + _EmissionColor.rgb;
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

            Texture2D _PosTex : register(t9);
            Texture2D _NrmTex : register(t10);
            Texture2D _ClipTex : register(t3);

            cbuffer GpuAnimLitProperties : register(b2)
            {
                float4 _MainColor;
                float4 _EmissionColor;
                float4 _GlobalLightMapColor;
                float4 _ReflectionColor;
                float _Cull;
                float _AlphaClip;
                float _AlphaCutoff;
                float _Metallic;
                float _Smoothness;
                float _OcclusionStrength;
                float _MainTex_SrgbDecode;
                float _Pad0;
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
            #ifdef HAS_UV2
                float2 vertexTexCoord1 : TEXCOORD1;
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

            VSOutput main(VSInput input)
            {
                XENGINE_SETUP_INSTANCE(input);
                float3 animPos = input.vertexPosition;
            #ifdef HAS_NORMALS
                float3 animNrm = input.vertexNormal;
            #else
                float3 animNrm = float3(0.0, 1.0, 0.0);
            #endif

            #if defined(GPU_INSTANCING) && defined(HAS_UV2)
                int vertexIndex = (int)(input.vertexTexCoord1.y + 0.5);
                int clip = (int)(xengine_InstanceCustomData.x + 0.5);
                float phase = xengine_InstanceCustomData.y;
                float speed = max(xengine_InstanceCustomData.z, 0.0);
                float4 clipInfo = _ClipTex.Load(int3(0, clip, 0));
                int start = (int)(clipInfo.x + 0.5);
                int count = max((int)(clipInfo.y + 0.5), 1);
                float len = max(clipInfo.z, 0.0001);
                float f = frac((speed > 0.0 ? (_Time.y / len * speed) : 0.0) + phase) * (float)count;
                int i0 = (int)f;
                float blend = f - (float)i0;
                int i1 = i0 + 1; if (i1 >= count) i1 = 0;
                float3 p0 = _PosTex.Load(int3(vertexIndex, start + i0, 0)).xyz;
                float3 p1 = _PosTex.Load(int3(vertexIndex, start + i1, 0)).xyz;
                animPos = lerp(p0, p1, blend);
                float3 n0 = _NrmTex.Load(int3(vertexIndex, start + i0, 0)).xyz;
                float3 n1 = _NrmTex.Load(int3(vertexIndex, start + i1, 0)).xyz;
                float3 nMix = lerp(n0, n1, blend);
                animNrm = dot(nMix, nMix) > 1e-6 ? normalize(nMix) : animNrm;
            #endif

                float4x4 model = XENGINE_MATRIX_M;
                float4 worldPos4 = mul(model, float4(animPos, 1.0));
                float3 n = normalize(mul((float3x3)model, animNrm));
            #ifdef HAS_TANGENTS
                float3 t = normalize(mul((float3x3)model, input.vertexTangent.xyz));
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

            cbuffer GpuAnimLitProperties : register(b2)
            {
                float4 _MainColor;
                float4 _EmissionColor;
                float4 _GlobalLightMapColor;
                float4 _ReflectionColor;
                float _Cull;
                float _AlphaClip;
                float _AlphaCutoff;
                float _Metallic;
                float _Smoothness;
                float _OcclusionStrength;
                float _MainTex_SrgbDecode;
                float _Pad0;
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
                float4 albedo = float4(texLinear, texSample.a) * _MainColor * input.vColor;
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
                float3 color = diffuseGI + specIBL + directLit + _EmissionColor.rgb;
                color = StandardApplyFog(color, input.vWorldPos);
                return float4(max(color, float3(0.0, 0.0, 0.0)), albedo.a);
            }
        }
    ENDSLANG
}

Pass "GpuAnimShadow"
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

            uniform sampler2D _PosTex;
            uniform sampler2D _ClipTex;

            void main()
            {
                vec4 animPos = vec4(vertexPosition, 1.0);
            #if defined(GPU_INSTANCING) && defined(HAS_UV2)
                int vertexIndex = int(vertexTexCoord1.y + 0.5);
                int clip = int(instanceCustomData.x + 0.5);
                float phase = instanceCustomData.y;
                float speed = max(instanceCustomData.z, 0.0);
                vec4 clipInfo = texelFetch(_ClipTex, ivec2(0, clip), 0);
                int start = int(clipInfo.x + 0.5);
                int count = max(int(clipInfo.y + 0.5), 1);
                float len = max(clipInfo.z, 0.0001);
                float f = fract((speed > 0.0 ? (_Time.y / len * speed) : 0.0) + phase) * float(count);
                int i0 = int(f);
                float blend = f - float(i0);
                int i1 = i0 + 1; if (i1 >= count) i1 = 0;
                vec3 p0 = texelFetch(_PosTex, ivec2(vertexIndex, start + i0), 0).xyz;
                vec3 p1 = texelFetch(_PosTex, ivec2(vertexIndex, start + i1), 0).xyz;
                animPos = vec4(mix(p0, p1, blend), 1.0);
            #endif
                gl_Position = ApplyShadowPancakeClamp(GetMVPMatrix() * animPos);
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

            Texture2D _PosTex : register(t9);
            Texture2D _ClipTex : register(t3);

            struct VSInput
            {
                XENGINE_INSTANCE_ATTRIBUTES
                float3 vertexPosition : POSITION;
            #ifdef HAS_UV2
                float2 vertexTexCoord1 : TEXCOORD1;
            #endif
            };

            struct VSOutput
            {
                float4 position : SV_Position;
            };

            VSOutput main(VSInput input)
            {
                XENGINE_SETUP_INSTANCE(input);
                float3 animPos = input.vertexPosition;
            #if defined(GPU_INSTANCING) && defined(HAS_UV2)
                int vertexIndex = (int)(input.vertexTexCoord1.y + 0.5);
                int clip = (int)(xengine_InstanceCustomData.x + 0.5);
                float phase = xengine_InstanceCustomData.y;
                float speed = max(xengine_InstanceCustomData.z, 0.0);
                float4 clipInfo = _ClipTex.Load(int3(0, clip, 0));
                int start = (int)(clipInfo.x + 0.5);
                int count = max((int)(clipInfo.y + 0.5), 1);
                float len = max(clipInfo.z, 0.0001);
                float f = frac((speed > 0.0 ? (_Time.y / len * speed) : 0.0) + phase) * (float)count;
                int i0 = (int)f;
                float blend = f - (float)i0;
                int i1 = i0 + 1; if (i1 >= count) i1 = 0;
                float3 p0 = _PosTex.Load(int3(vertexIndex, start + i0, 0)).xyz;
                float3 p1 = _PosTex.Load(int3(vertexIndex, start + i1, 0)).xyz;
                animPos = lerp(p0, p1, blend);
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
