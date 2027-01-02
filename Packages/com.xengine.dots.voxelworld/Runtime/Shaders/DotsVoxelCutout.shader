Shader "DotsVoxel/Cutout"

Variants
{
    Variant("HAS_NORMALS", "HAS_UV", "HAS_UV2", "HAS_COLORS")
}

Properties
{
    _VoxelAtlas ("Voxel Atlas", Texture2DArray) = "white"
    _MaterialLut ("PBR Material LUT", Texture2D) = "white"
    _SunDirection ("Sun Direction (xyz) DayFactor (w)", Vector4) = (0.48, 0.78, -0.34, 1.0)
    _SunColor ("Sun Color", Color) = (1.38, 1.32, 1.18, 1.0)
    _SkyAmbient ("Sky Ambient", Color) = (0.38, 0.52, 0.74, 1.0)
    _GroundAmbient ("Ground Ambient", Color) = (0.28, 0.29, 0.27, 1.0)
    _TorchColor ("Torch Glow Color", Color) = (1.38, 0.88, 0.42, 1.0)
    _HandLightPos ("Handheld Dynamic Light (xyz pos, w radius)", Vector4) = (0.0, -999.0, 0.0, 0.0)
    _HandLightColor ("Handheld Dynamic Light Color (rgb, w intensity)", Vector4) = (1.30, 0.84, 0.40, 0.0)
    _VoxelFogColor ("Horizon Fog Color", Color) = (0.64, 0.84, 0.98, 1.0)
    _VoxelFogParams ("Fog Start/End/Density/Enabled", Vector4) = (140.0, 520.0, 1.0, 1.0)
    _SunGlowColor ("Aerial Sun Inscatter Color", Color) = (1.10, 0.82, 0.52, 1.0)
}

Pass "DotsVoxelCutout"
{
    Tags { "RenderOrder" = "Opaque" }
    Cull Off
    ZWrite On

    GLSLPROGRAM
        Vertex
        {
            #include "XEngineCG"
            #include "VertexAttributes"

            out vec2 vTexCoord;
            out vec2 vTexSliceEmit;
            out vec3 vNormal;
            out vec3 vWorldPos;
            out vec4 vPackedLight;

            void main()
            {
                vec3 wp = TransformPosition(vertexPosition);
                float slice = vertexTexCoord1.x;
                // Gentle zero-CPU wind sway on foliage & wildflowers (keep Glass slice 41 completely rigid!)
                float isGlass = abs(slice - 41.0) < 0.5 ? 1.0 : 0.0;
                float isFlora = (slice >= 45.5 && slice <= 51.5) ? 1.0 : 0.0;
                float windWeight = (1.0 - isGlass) * mix(0.032, 0.085 * clamp(vertexTexCoord0.y, 0.0, 1.0), isFlora);
                float gust = sin(_Time.y * 2.1 + wp.x * 0.42 + wp.z * 0.36 + wp.y * 0.25);
                float gust2 = cos(_Time.y * 1.4 + wp.z * 0.51 - wp.x * 0.28);
                vec3 pos = vertexPosition + vec3(gust * windWeight, 0.0, gust2 * windWeight * 0.7);

                gl_Position = TransformClip(pos);
                vTexCoord = vertexTexCoord0;
                vTexSliceEmit = vertexTexCoord1;
                vNormal = vertexNormal;
                vWorldPos = TransformPosition(pos);
                vPackedLight = vertexColor;
            }
        }

        Fragment
        {
            #include "XEngineCG"
            #include "Lighting"

            layout (location = 0) out vec4 fragColor;

            in vec2 vTexCoord;
            in vec2 vTexSliceEmit;
            in vec3 vNormal;
            in vec3 vWorldPos;
            in vec4 vPackedLight;

            uniform sampler2DArray _VoxelAtlas;
            uniform sampler2D _MaterialLut;
            uniform vec4 _SunDirection;
            uniform vec4 _SunColor;
            uniform vec4 _SkyAmbient;
            uniform vec4 _GroundAmbient;
            uniform vec4 _TorchColor;
            uniform vec4 _HandLightPos;
            uniform vec4 _HandLightColor;
            uniform vec4 _VoxelFogColor;
            uniform vec4 _VoxelFogParams;
            uniform vec4 _SunGlowColor;

            vec3 DecodeBiomeTint(float codeByte)
            {
                int code = int(codeByte * 255.0 + 0.5);
                if (code == 1)  return vec3(0.72, 0.96, 0.48);
                if (code == 2)  return vec3(0.60, 0.88, 0.46);
                if (code == 3)  return vec3(0.86, 0.80, 0.46);
                if (code == 4)  return vec3(0.62, 0.82, 0.70);
                if (code == 5)  return vec3(0.84, 0.70, 0.46);
                if (code == 6)  return vec3(0.62, 0.78, 0.82);
                if (code == 7)  return vec3(0.52, 0.56, 0.58);
                if (code == 8)  return vec3(0.72, 0.95, 0.54);
                if (code == 9)  return vec3(0.86, 0.72, 0.42);
                if (code == 10) return vec3(0.52, 0.94, 0.48);
                if (code == 11) return vec3(0.56, 0.72, 0.46);
                if (code == 12) return vec3(0.86, 0.80, 0.44);
                if (code == 13) return vec3(0.54, 0.94, 0.58);
                if (code == 14) return vec3(0.94, 0.96, 0.98);
                if (code == 15) return vec3(0.68, 0.62, 0.74);
                if (code == 16) return vec3(0.56, 0.62, 0.78);
                if (code == 17) return vec3(0.54, 0.70, 0.80);
                if (code == 18) return vec3(0.54, 0.48, 0.46);
                if (code == 19) return vec3(0.58, 0.58, 0.62);
                if (code == 20) return vec3(0.46, 0.68, 0.40);
                return vec3(1.0, 1.0, 1.0);
            }

            void main()
            {
                float slice = vTexSliceEmit.x;
                vec4 tex = texture(_VoxelAtlas, vec3(vTexCoord, slice));
                if (tex.a < 0.45)
                    discard;

                // Lift grayscale biome-tinted leaf masks (Oak/Birch leaves) so canopies read as vibrant sunlit emerald!
                float isTintedLeaf = (vPackedLight.a > 0.001 && (abs(slice - 16.0) < 0.5 || abs(slice - 18.0) < 0.5)) ? 1.42 : 1.0;
                vec3 albedo = gammaToLinearSpace(clamp(tex.rgb * isTintedLeaf, 0.0, 1.0) * DecodeBiomeTint(vPackedLight.a));
                float ao = pow(clamp(vPackedLight.r, 0.0, 1.0), 1.02);
                float skyLight = vPackedLight.g;
                float blockLight = vPackedLight.b;
                float emissive = vTexSliceEmit.y;

                vec4 pbr = texture(_MaterialLut, vec2((slice + 0.5) / 128.0, 0.5));
                float sss = pbr.a;

                vec3 n = normalize(vNormal);
                vec3 viewVec = _WorldSpaceCameraPos.xyz - vWorldPos;
                float camDist = length(viewVec);
                vec3 viewDir = viewVec / max(camDist, 1e-4);

                vec3 sunDir = normalize(_SunDirection.xyz);
                float dayFactor = clamp(_SunDirection.w, 0.04, 1.0);
                float sunMask = smoothstep(0.16, 0.48, dayFactor);
                float nightFactor = 1.0 - smoothstep(0.24, 0.58, dayFactor);

                float shadowAtten = 1.0;
                if (_DirectionalLightShadowEnabled != 0 && (_ShadowFadeParams.x <= 0.0 || camDist < _ShadowFadeParams.x))
                {
                    float rawShadow = SampleDirectionalShadow(vWorldPos, n);
                    float shadowFade = ComputeShadowFade(vWorldPos);
                    shadowAtten = 1.0 - rawShadow * (1.0 - shadowFade) * 0.72;
                }

                // Sunlit foliage diffuse + warm backlit subsurface translucency (linear HDR)!
                float ndl = max(dot(n, sunDir), 0.38);
                float sunShadow = mix(1.0, shadowAtten, sunMask);
                float backScatter = pow(max(dot(-viewDir, sunDir), 0.0), 2.5) * sss * 0.48 * sunShadow;
                vec3 hemi = mix(_GroundAmbient.rgb, _SkyAmbient.rgb, 0.74);
                vec3 sunLit = (_SunColor.rgb * ((1.22 * ndl * sunShadow) + backScatter) + hemi * 1.15) * (0.34 + 0.66 * skyLight) * sunMask;

                vec3 moonDir = normalize(vec3(-sunDir.x * 0.60, max(0.38, 0.72 - sunDir.y * 0.30), max(0.38, sunDir.z * 0.85)));
                float moonNdl = max(abs(dot(n, moonDir)), 0.35);
                vec3 moonHemi = vec3(0.11, 0.16, 0.29);
                vec3 moonLit = (vec3(0.32, 0.44, 0.72) * moonNdl + moonHemi) * (0.24 + 0.76 * skyLight) * nightFactor;

                float caveMask = clamp((0.68 - skyLight) * 1.9, 0.0, 1.0);
                float localLightMask = clamp(max(nightFactor, caveMask), 0.0, 1.0);

                float flicker = 0.96 + 0.04 * sin(_Time.y * 7.2 + vWorldPos.x * 1.1 + vWorldPos.z * 1.5);
                vec3 torchLit = _TorchColor.rgb * (blockLight * blockLight * 1.00 + blockLight * 0.28) * flicker * localLightMask;

                vec3 handLit = vec3(0.0);
                if (_HandLightColor.w > 0.01 && _HandLightPos.w > 0.5 && localLightMask > 0.01)
                {
                    float hDist = length(vWorldPos - _HandLightPos.xyz);
                    float hAtten = clamp(1.0 - hDist / _HandLightPos.w, 0.0, 1.0);
                    handLit = _HandLightColor.rgb * (hAtten * hAtten * 0.74 * _HandLightColor.w) * flicker * localLightMask;
                }

                float emitBoost = mix(1.45, 2.35, localLightMask);
                vec3 color = albedo * (sunLit + moonLit + torchLit + handLit + vec3(0.020, 0.024, 0.034)) * ao + albedo * emissive * emitBoost;

                if (_VoxelFogParams.w > 0.5)
                {
                    float fogT = clamp((camDist - _VoxelFogParams.x) / max(_VoxelFogParams.y - _VoxelFogParams.x, 1.0), 0.0, 1.0);
                    fogT = fogT * fogT * _VoxelFogParams.z;
                    vec3 fogLin = gammaToLinearSpace(_VoxelFogColor.rgb);
                    float sunScatter = pow(max(dot(-viewDir, sunDir), 0.0), 6.0) * 0.34 * sunMask;
                    fogLin += _SunGlowColor.rgb * sunScatter;
                    color = mix(color, fogLin, clamp(fogT, 0.0, 0.96));
                }

                fragColor = vec4(color, 1.0);
            }
        }
    ENDGLSL

    SLANGPROGRAM
        Vertex
        {
            #include "XEngineCG"

            struct VSInput
            {
                float3 vertexPosition : POSITION;
                float2 vertexTexCoord0 : TEXCOORD0;
                float2 vertexTexCoord1 : TEXCOORD1;
                float3 vertexNormal : NORMAL;
                float4 vertexColor : COLOR;
            };

            struct VSOutput
            {
                float4 position : SV_Position;
                float2 vTexCoord : TEXCOORD0;
                float2 vTexSliceEmit : TEXCOORD1;
                float3 vNormal : TEXCOORD2;
                float3 vWorldPos : TEXCOORD3;
                float4 vPackedLight : COLOR0;
            };

            VSOutput main(VSInput input)
            {
                float3 wp = TransformPosition(input.vertexPosition);
                float slice = input.vertexTexCoord1.x;
                float isGlass = abs(slice - 41.0) < 0.5 ? 1.0 : 0.0;
                float isFlora = (slice >= 45.5 && slice <= 51.5) ? 1.0 : 0.0;
                float windWeight = (1.0 - isGlass) * lerp(0.032, 0.085 * saturate(input.vertexTexCoord0.y), isFlora);
                float gust = sin(_Time.y * 2.1 + wp.x * 0.42 + wp.z * 0.36 + wp.y * 0.25);
                float gust2 = cos(_Time.y * 1.4 + wp.z * 0.51 - wp.x * 0.28);
                float3 pos = input.vertexPosition + float3(gust * windWeight, 0.0, gust2 * windWeight * 0.7);

                VSOutput o;
                o.position = TransformClip(pos);
                o.vTexCoord = input.vertexTexCoord0;
                o.vTexSliceEmit = input.vertexTexCoord1;
                o.vNormal = input.vertexNormal;
                o.vWorldPos = TransformPosition(pos);
                o.vPackedLight = input.vertexColor;
                return o;
            }
        }

        Fragment
        {
            #include "StandardLighting"

            Texture2DArray _VoxelAtlas : register(t0);
            SamplerState _VoxelAtlasSampler : register(s0);
            Texture2D _MaterialLut : register(t1);
            SamplerState _MaterialLutSampler : register(s1);

            cbuffer DotsVoxelCutoutMaterial : register(b2)
            {
                float4 _SunDirection;
                float4 _SunColor;
                float4 _SkyAmbient;
                float4 _GroundAmbient;
                float4 _TorchColor;
                float4 _HandLightPos;
                float4 _HandLightColor;
                float4 _VoxelFogColor;
                float4 _VoxelFogParams;
                float4 _SunGlowColor;
            };

            struct PSInput
            {
                float4 position : SV_Position;
                float2 vTexCoord : TEXCOORD0;
                float2 vTexSliceEmit : TEXCOORD1;
                float3 vNormal : TEXCOORD2;
                float3 vWorldPos : TEXCOORD3;
                float4 vPackedLight : COLOR0;
            };

            float3 DecodeBiomeTint(float codeByte)
            {
                int code = (int)(codeByte * 255.0 + 0.5);
                if (code == 1)  return float3(0.72, 0.96, 0.48);
                if (code == 2)  return float3(0.60, 0.88, 0.46);
                if (code == 3)  return float3(0.86, 0.80, 0.46);
                if (code == 4)  return float3(0.62, 0.82, 0.70);
                if (code == 5)  return float3(0.84, 0.70, 0.46);
                if (code == 6)  return float3(0.62, 0.78, 0.82);
                if (code == 7)  return float3(0.52, 0.56, 0.58);
                if (code == 8)  return float3(0.72, 0.95, 0.54);
                if (code == 9)  return float3(0.86, 0.72, 0.42);
                if (code == 10) return float3(0.52, 0.94, 0.48);
                if (code == 11) return float3(0.56, 0.72, 0.46);
                if (code == 12) return float3(0.86, 0.80, 0.44);
                if (code == 13) return float3(0.54, 0.94, 0.58);
                if (code == 14) return float3(0.94, 0.96, 0.98);
                if (code == 15) return float3(0.68, 0.62, 0.74);
                if (code == 16) return float3(0.56, 0.62, 0.78);
                if (code == 17) return float3(0.54, 0.70, 0.80);
                if (code == 18) return float3(0.54, 0.48, 0.46);
                if (code == 19) return float3(0.58, 0.58, 0.62);
                if (code == 20) return float3(0.46, 0.68, 0.40);
                return float3(1.0, 1.0, 1.0);
            }

            float4 main(PSInput input) : SV_Target
            {
                float slice = input.vTexSliceEmit.x;
                float4 tex = _VoxelAtlas.Sample(_VoxelAtlasSampler, float3(input.vTexCoord, slice));
                if (tex.a < 0.45)
                    discard;

                float isTintedLeaf = (input.vPackedLight.a > 0.001 && (abs(slice - 16.0) < 0.5 || abs(slice - 18.0) < 0.5)) ? 1.42 : 1.0;
                float3 albedo = gammaToLinearSpace(saturate(tex.rgb * isTintedLeaf) * DecodeBiomeTint(input.vPackedLight.a));
                float ao = pow(saturate(input.vPackedLight.r), 1.02);
                float skyLight = input.vPackedLight.g;
                float blockLight = input.vPackedLight.b;
                float emissive = input.vTexSliceEmit.y;

                float4 pbr = _MaterialLut.SampleLevel(_MaterialLutSampler, float2((slice + 0.5) / 128.0, 0.5), 0);
                float sss = pbr.a;

                float3 n = normalize(input.vNormal);
                float3 viewVec = _WorldSpaceCameraPos.xyz - input.vWorldPos;
                float camDist = length(viewVec);
                float3 viewDir = viewVec / max(camDist, 1e-4);

                float3 sunDir = normalize(_SunDirection.xyz);
                float dayFactor = clamp(_SunDirection.w, 0.04, 1.0);
                float sunMask = smoothstep(0.16, 0.48, dayFactor);
                float nightFactor = 1.0 - smoothstep(0.24, 0.58, dayFactor);

                float shadowAtten = 1.0;
                if (_ShadowParams0.x != 0.0 && (_ShadowFadeParams.x <= 0.0 || camDist < _ShadowFadeParams.x))
                {
                    float rawShadow = StandardSampleDirectionalShadow(input.vWorldPos, n, input.position.xy);
                    float shadowFade = StandardComputeShadowFade(input.vWorldPos);
                    shadowAtten = 1.0 - rawShadow * (1.0 - shadowFade) * 0.72;
                }

                float ndl = max(dot(n, sunDir), 0.38);
                float sunShadow = lerp(1.0, shadowAtten, sunMask);
                float backScatter = pow(max(dot(-viewDir, sunDir), 0.0), 2.5) * sss * 0.48 * sunShadow;
                float3 hemi = lerp(_GroundAmbient.rgb, _SkyAmbient.rgb, 0.74);
                float3 sunLit = (_SunColor.rgb * ((1.22 * ndl * sunShadow) + backScatter) + hemi * 1.15) * (0.34 + 0.66 * skyLight) * sunMask;

                float3 moonDir = normalize(float3(-sunDir.x * 0.60, max(0.38, 0.72 - sunDir.y * 0.30), max(0.38, sunDir.z * 0.85)));
                float moonNdl = max(abs(dot(n, moonDir)), 0.35);
                float3 moonHemi = float3(0.11, 0.16, 0.29);
                float3 moonLit = (float3(0.32, 0.44, 0.72) * moonNdl + moonHemi) * (0.24 + 0.76 * skyLight) * nightFactor;

                float caveMask = saturate((0.68 - skyLight) * 1.9);
                float localLightMask = saturate(max(nightFactor, caveMask));

                float flicker = 0.96 + 0.04 * sin(_Time.y * 7.2 + input.vWorldPos.x * 1.1 + input.vWorldPos.z * 1.5);
                float3 torchLit = _TorchColor.rgb * (blockLight * blockLight * 1.00 + blockLight * 0.28) * flicker * localLightMask;

                float3 handLit = float3(0.0, 0.0, 0.0);
                if (_HandLightColor.w > 0.01 && _HandLightPos.w > 0.5 && localLightMask > 0.01)
                {
                    float hDist = length(input.vWorldPos - _HandLightPos.xyz);
                    float hAtten = saturate(1.0 - hDist / _HandLightPos.w);
                    handLit = _HandLightColor.rgb * (hAtten * hAtten * 0.74 * _HandLightColor.w) * flicker * localLightMask;
                }

                float emitBoost = lerp(1.45, 2.35, localLightMask);
                float3 color = albedo * (sunLit + moonLit + torchLit + handLit + float3(0.020, 0.024, 0.034)) * ao + albedo * emissive * emitBoost;

                if (_VoxelFogParams.w > 0.5)
                {
                    float fogT = saturate((camDist - _VoxelFogParams.x) / max(_VoxelFogParams.y - _VoxelFogParams.x, 1.0));
                    fogT = fogT * fogT * _VoxelFogParams.z;
                    float3 fogLin = gammaToLinearSpace(_VoxelFogColor.rgb);
                    float sunScatter = pow(max(dot(-viewDir, sunDir), 0.0), 6.0) * 0.34 * sunMask;
                    fogLin += _SunGlowColor.rgb * sunScatter;
                    color = lerp(color, fogLin, clamp(fogT, 0.0, 0.96));
                }

                return float4(color, 1.0);
            }
        }
    ENDSLANG
}

Pass "VoxelCutoutShadowCaster"
{
    Tags { "LightMode" = "ShadowCaster" }
    Cull Off

    GLSLPROGRAM
        Vertex
        {
            #include "XEngineCG"
            #include "VertexAttributes"

            out vec2 vTexCoord;
            out float vSlice;

            void main()
            {
                vec3 wp = TransformPosition(vertexPosition);
                float slice = vertexTexCoord1.x;
                float isGlass = abs(slice - 41.0) < 0.5 ? 1.0 : 0.0;
                float isFlora = (slice >= 45.5 && slice <= 51.5) ? 1.0 : 0.0;
                float windWeight = (1.0 - isGlass) * mix(0.032, 0.085 * clamp(vertexTexCoord0.y, 0.0, 1.0), isFlora);
                float gust = sin(_Time.y * 2.1 + wp.x * 0.42 + wp.z * 0.36 + wp.y * 0.25);
                vec3 pos = vertexPosition + vec3(gust * windWeight, 0.0, 0.0);

                gl_Position = ApplyShadowPancakeClamp(TransformClip(pos));
                vTexCoord = vertexTexCoord0;
                vSlice = slice;
            }
        }

        Fragment
        {
            #include "XEngineCG"

            in vec2 vTexCoord;
            in float vSlice;
            uniform sampler2DArray _VoxelAtlas;

            void main()
            {
                // Glass doesn't cast solid black shadows; perforated leaves cast dappled sunlight!
                if (abs(vSlice - 41.0) < 0.5) discard;
                float alpha = texture(_VoxelAtlas, vec3(vTexCoord, vSlice)).a;
                if (alpha < 0.45) discard;
                gl_FragDepth = gl_FragCoord.z;
            }
        }
    ENDGLSL

    SLANGPROGRAM
        Vertex
        {
            #include "XEngineCG"

            struct VSInput
            {
                float3 vertexPosition : POSITION;
                float2 vertexTexCoord0 : TEXCOORD0;
                float2 vertexTexCoord1 : TEXCOORD1;
            };

            struct VSOutput
            {
                float4 position : SV_Position;
                float2 vTexCoord : TEXCOORD0;
                float vSlice : TEXCOORD1;
            };

            VSOutput main(VSInput input)
            {
                float3 wp = TransformPosition(input.vertexPosition);
                float slice = input.vertexTexCoord1.x;
                float isGlass = abs(slice - 41.0) < 0.5 ? 1.0 : 0.0;
                float isFlora = (slice >= 45.5 && slice <= 51.5) ? 1.0 : 0.0;
                float windWeight = (1.0 - isGlass) * lerp(0.032, 0.085 * saturate(input.vertexTexCoord0.y), isFlora);
                float gust = sin(_Time.y * 2.1 + wp.x * 0.42 + wp.z * 0.36 + wp.y * 0.25);
                float3 pos = input.vertexPosition + float3(gust * windWeight, 0.0, 0.0);

                VSOutput o;
                o.position = ApplyShadowPancakeClamp(TransformClip(pos));
                o.vTexCoord = input.vertexTexCoord0;
                o.vSlice = slice;
                return o;
            }
        }

        Fragment
        {
            Texture2DArray _VoxelAtlas : register(t0);
            SamplerState _VoxelAtlasSampler : register(s0);

            struct PSInput
            {
                float4 position : SV_Position;
                float2 vTexCoord : TEXCOORD0;
                float vSlice : TEXCOORD1;
            };

            void main(PSInput input)
            {
                if (abs(input.vSlice - 41.0) < 0.5) discard;
                float alpha = _VoxelAtlas.Sample(_VoxelAtlasSampler, float3(input.vTexCoord, input.vSlice)).a;
                if (alpha < 0.45) discard;
            }
        }
    ENDSLANG
}
