Shader "Default/UberPost"

Variants
{
    Variant("TONEMAP_NONE")
    Variant("TONEMAP_MELON")
    Variant("TONEMAP_ACES")
    Variant("TONEMAP_ACES_SIMPLE")
    Variant("TONEMAP_AGX")
    Variant("TONEMAP_REINHARD_SIMPLE")
    Variant("TONEMAP_REINHARD_LUMA")
    Variant("TONEMAP_REINHARD_WHITE")
    Variant("TONEMAP_ROMBINDAHOUSE")
    Variant("TONEMAP_UNCHARTED2")
}

Properties
{
    [HideInInspector] _BloomTint ("Bloom Tint (rgb), Composite Power (a)", Vector4) = (1.0, 1.0, 1.0, 1.0)
    [HideInInspector] _BloomParams ("Intensity (x), Enabled (y), FlipY (z), ForceOpaqueAlpha (w)", Vector4) = (0.0, 0.0, 0.0, 1.0)
    [HideInInspector] _ToneParams ("Contrast (x), Saturation (y), Unused (zw)", Vector4) = (1.0, 1.0, 0.0, 0.0)
    [HideInInspector] _LutParamsA ("LUT A (1/w, 1/h, h-1, enabled)", Vector4) = (0.0, 0.0, 0.0, 0.0)
    [HideInInspector] _LutParamsB ("LUT B (1/w, 1/h, h-1, enabled)", Vector4) = (0.0, 0.0, 0.0, 0.0)
    [HideInInspector] _LutBlend ("Blend (x), Contribution (y), Unused (zw)", Vector4) = (0.0, 1.0, 0.0, 0.0)
}

// Single-pass UberPost combining Bloom composite, Tonemap + Contrast/Saturation, and strip LUT A->B grading.
Pass "UberPost"
{
    Tags { "RenderOrder" = "Opaque" }

    Blend Off
    Cull None
    ZTest Off
    ZWrite Off

    GLSLPROGRAM

    Vertex
    {
        layout (location = 0) in vec3 vertexPosition;
        layout (location = 1) in vec2 vertexTexCoord;

        out vec2 TexCoords;

        void main()
        {
            TexCoords = vertexTexCoord;
            gl_Position = vec4(vertexPosition, 1.0);
        }
    }

    Fragment
    {
        #include "XEngineCG"

        uniform sampler2D _MainTex;
        uniform sampler2D _BloomTex;
        uniform sampler2D _LutTexA;
        uniform sampler2D _LutTexB;
        uniform vec4 _BloomTint;
        uniform vec4 _BloomParams;
        uniform vec4 _ToneParams;
        uniform vec4 _LutParamsA;
        uniform vec4 _LutParamsB;
        uniform vec4 _LutBlend;

        layout(location = 0) out vec4 OutputColor;

        in vec2 TexCoords;

#ifdef TONEMAP_MELON
        vec3 HueShift(vec3 In)
        {
            float A = max(In.x, In.y);
            return vec3(A, max(A, In.z), In.z);
        }

        vec3 MelonTonemap(vec3 color)
        {
            color = pow(max(color, vec3(0.0)), vec3(1.56));
            color = color / (color + 0.84);
            float factor = max(max(color.r, color.g), color.b) * 0.15;
            factor = factor / (factor + 1.0);
            factor *= factor;
            color = mix(color, HueShift(color), factor);
            return mix(color, vec3(1.0), factor);
        }
#endif

#ifdef TONEMAP_ACES
        const mat3 ACESInputMat = mat3
        (
            0.59719, 0.35458, 0.04823,
            0.07600, 0.90834, 0.01566,
            0.02840, 0.13383, 0.83777
        );

        const mat3 ACESOutputMat = mat3
        (
             1.60475, -0.53108, -0.07367,
            -0.10208,  1.10813, -0.00605,
            -0.00327, -0.07276,  1.07602
        );

        vec3 RRTAndODTFit(vec3 v)
        {
            vec3 a = v * (v + 0.0245786) - 0.000090537;
            vec3 b = v * (0.983729 * v + 0.4329510) + 0.238081;
            return a / b;
        }

        vec3 ACESFitted(vec3 color)
        {
            color = ACESInputMat * color;
            color = RRTAndODTFit(color);
            return ACESOutputMat * color;
        }
#endif

#ifdef TONEMAP_ACES_SIMPLE
        vec3 ACESSimple(vec3 c)
        {
            float a = 2.51;
            float b = 0.03;
            float y = 2.43;
            float d = 0.59;
            float e = 0.14;
            return (c * (a * c + b)) / (c * (y * c + d) + e);
        }
#endif

#ifdef TONEMAP_AGX
        const mat3 AgXTransform = mat3(
            0.842479062253094, 0.0423282422610123, 0.0423756549057051,
            0.0784335999999992, 0.878468636469772, 0.0784336,
            0.0792237451477643, 0.0791661274605434, 0.879142973793104);

        const mat3 AgXTransformInverse = mat3(
            1.19687900512017, -0.0528968517574562, -0.0529716355144438,
            -0.0980208811401368, 1.15190312990417, -0.0980434501171241,
            -0.0990297440797205, -0.0989611768448433, 1.15107367264116);

        vec3 AgXContrastApproximation(vec3 value)
        {
            vec3 v2 = value * value;
            vec3 v4 = v2 * v2;
            return 15.5 * v4 * v2 - 40.14 * v4 * value + 31.96 * v4 - 6.868 * v2 * value + 0.4298 * v2 + 0.1191 * value - 0.00232;
        }

        vec3 AgX(vec3 color)
        {
            const float minEv = -12.47393;
            const float maxEv = 4.026069;
            color = AgXTransform * color;
            color = clamp(log2(max(color, vec3(1e-10))), minEv, maxEv);
            color = (color - minEv) / (maxEv - minEv);
            color = AgXContrastApproximation(color);
            float lum = dot(color, vec3(0.2126729, 0.7151522, 0.0721750));
            color = pow(max(color * 1.1, vec3(0.0)), vec3(1.2));
            color = max(lum + 1.3 * (color - lum), vec3(0.0));
            color = AgXTransformInverse * color;
            return pow(max(vec3(0.0), color), vec3(2.2));
        }
#endif

#ifdef TONEMAP_REINHARD_SIMPLE
        vec3 ReinhardSimple(vec3 color)
        {
            float exposure = 1.5;
            return color * (exposure / (1.0 + color / exposure));
        }
#endif

#ifdef TONEMAP_REINHARD_LUMA
        vec3 ReinhardLuma(vec3 color)
        {
            float luma = dot(color, vec3(0.2126, 0.7152, 0.0722));
            float toneMappedLuma = luma / (1.0 + luma);
            return color * (toneMappedLuma / max(luma, 1e-5));
        }
#endif

#ifdef TONEMAP_REINHARD_WHITE
        vec3 ReinhardWhitePreserving(vec3 color)
        {
            float white = 2.0;
            float luma = dot(color, vec3(0.2126, 0.7152, 0.0722));
            float toneMappedLuma = luma * (1.0 + luma / (white * white)) / (1.0 + luma);
            return color * (toneMappedLuma / max(luma, 1e-5));
        }
#endif

#ifdef TONEMAP_ROMBINDAHOUSE
        vec3 RomBinDaHouse(vec3 color)
        {
            return exp(-1.0 / (2.72 * color + 0.15));
        }
#endif

#ifdef TONEMAP_UNCHARTED2
        vec3 Uncharted2(vec3 color)
        {
            float A = 0.15, B = 0.50, C = 0.10, D = 0.20, E = 0.02, F = 0.30, W = 11.2, exposure = 2.0;
            color *= exposure;
            color = ((color * (A * color + C * B) + D * E) / (color * (A * color + B) + D * F)) - E / F;
            float white = ((W * (A * W + C * B) + D * E) / (W * (A * W + B) + D * F)) - E / F;
            return color / white;
        }
#endif

        vec3 Tonemap(vec3 color)
        {
#ifdef TONEMAP_MELON
            color = MelonTonemap(color);
#endif
#ifdef TONEMAP_ACES
            color = ACESFitted(color);
#endif
#ifdef TONEMAP_ACES_SIMPLE
            color = ACESSimple(color);
#endif
#ifdef TONEMAP_AGX
            color = AgX(color);
#endif
#ifdef TONEMAP_REINHARD_SIMPLE
            color = ReinhardSimple(color);
#endif
#ifdef TONEMAP_REINHARD_LUMA
            color = ReinhardLuma(color);
#endif
#ifdef TONEMAP_REINHARD_WHITE
            color = ReinhardWhitePreserving(color);
#endif
#ifdef TONEMAP_ROMBINDAHOUSE
            color = RomBinDaHouse(color);
#endif
#ifdef TONEMAP_UNCHARTED2
            color = Uncharted2(color);
#endif
            return clamp(color, 0.0, 1.0);
        }

        vec3 ApplyStripLut(sampler2D tex, vec3 uvw, vec3 scaleOffset)
        {
            uvw.z *= scaleOffset.z;
            float shift = floor(uvw.z);
            uvw.xy = uvw.xy * scaleOffset.z * scaleOffset.xy + scaleOffset.xy * 0.5;
            uvw.x += shift * scaleOffset.y;
            return mix(texture(tex, uvw.xy).rgb, texture(tex, uvw.xy + vec2(scaleOffset.y, 0.0)).rgb, uvw.z - shift);
        }

        void main()
        {
            vec2 pixelUV = gl_FragCoord.xy / vec2(textureSize(_MainTex, 0));
            vec2 sampleCoords = vec2(pixelUV.x, mix(pixelUV.y, 1.0 - pixelUV.y, _BloomParams.z));
            vec4 base = texture(_MainTex, sampleCoords);
            vec3 color = base.rgb;

            if (_BloomParams.y > 0.5)
            {
                vec3 bloomColor = texture(_BloomTex, sampleCoords).rgb * _BloomParams.x;
                if (abs(_BloomTint.a - 1.0) > 1e-4)
                    bloomColor = pow(max(bloomColor, vec3(0.0)), vec3(_BloomTint.a));
                color += bloomColor * _BloomTint.rgb;
            }

            color = Tonemap(color);

            float sat = _ToneParams.y;
            float con = _ToneParams.x;
            if (abs(sat - 1.0) > 1e-4 || abs(con - 1.0) > 1e-4)
            {
                float lum = dot(color, vec3(0.3086, 0.6094, 0.0820));
                color = mix(vec3(lum), color, sat);
                color = (color - 0.5) * con + 0.5;
            }

            if ((_LutParamsA.w > 0.5 || _LutParamsB.w > 0.5) && _LutBlend.y > 0.0)
            {
                vec3 col = clamp(color, 0.0, 1.0);
                vec3 a = _LutParamsA.w > 0.5 ? ApplyStripLut(_LutTexA, col, _LutParamsA.xyz) : col;
                vec3 b = _LutParamsB.w > 0.5 ? ApplyStripLut(_LutTexB, col, _LutParamsB.xyz) : col;
                vec3 graded = mix(a, b, clamp(_LutBlend.x, 0.0, 1.0));
                color = mix(color, graded, clamp(_LutBlend.y, 0.0, 1.0));
            }

            OutputColor = vec4(color, mix(base.a, 1.0, _BloomParams.w));
        }
    }

    ENDGLSL

    SLANGPROGRAM

    Vertex
    {
        struct VSInput
        {
            float3 vertexPosition : POSITION;
            float2 vertexTexCoord : TEXCOORD0;
        };

        struct VSOutput
        {
            float4 position : SV_Position;
            float2 TexCoords : TEXCOORD0;
        };

        VSOutput main(VSInput input)
        {
            VSOutput o;
            o.TexCoords = input.vertexTexCoord;
            o.position = float4(input.vertexPosition, 1.0);
            return o;
        }
    }

    Fragment
    {
        struct PSInput
        {
            float4 position : SV_Position;
            float2 TexCoords : TEXCOORD0;
        };

        cbuffer UberPostPS : register(b0)
        {
            float4 _BloomTint;
            float4 _BloomParams;
            float4 _ToneParams;
            float4 _LutParamsA;
            float4 _LutParamsB;
            float4 _LutBlend;
        };

        Texture2D _MainTex : register(t0);
        SamplerState _MainTexSampler : register(s0);
        Texture2D _BloomTex : register(t1);
        SamplerState _BloomTexSampler : register(s1);
        Texture2D _LutTexA : register(t2);
        SamplerState _LutTexASampler : register(s2);
        Texture2D _LutTexB : register(t3);
        SamplerState _LutTexBSampler : register(s3);

        float3 ACESSimple(float3 c)
        {
            float a = 2.51, b = 0.03, y = 2.43, d = 0.59, e = 0.14;
            return (c * (a * c + b)) / (c * (y * c + d) + e);
        }

        float3 HueShift(float3 color)
        {
            float maximum = max(color.x, color.y);
            return float3(maximum, max(maximum, color.z), color.z);
        }

        float3 MelonTonemap(float3 color)
        {
            color = pow(max(color, 0.0.xxx), 1.56.xxx);
            color = color / (color + 0.84);
            float factor = max(color.x, max(color.y, color.z)) * 0.15;
            factor = factor / (factor + 1.0);
            factor *= factor;
            color = lerp(color, HueShift(color), factor);
            return lerp(color, 1.0.xxx, factor);
        }

        static const float3x3 ACESInputMat = float3x3(
            0.59719, 0.35458, 0.04823,
            0.07600, 0.90834, 0.01566,
            0.02840, 0.13383, 0.83777);

        static const float3x3 ACESOutputMat = float3x3(
            1.60475, -0.53108, -0.07367,
            -0.10208, 1.10813, -0.00605,
            -0.00327, -0.07276, 1.07602);

        float3 RRTAndODTFit(float3 value)
        {
            float3 numerator = value * (value + 0.0245786) - 0.000090537;
            float3 denominator = value * (0.983729 * value + 0.4329510) + 0.238081;
            return numerator / denominator;
        }

        float3 ACESFitted(float3 color)
        {
            color = mul(ACESInputMat, color);
            color = RRTAndODTFit(color);
            return mul(ACESOutputMat, color);
        }

        static const float3x3 AgXTransform = float3x3(
            0.842479062253094, 0.0784335999999992, 0.0792237451477643,
            0.0423282422610123, 0.878468636469772, 0.0791661274605434,
            0.0423756549057051, 0.0784336, 0.879142973793104);

        static const float3x3 AgXTransformInverse = float3x3(
            1.19687900512017, -0.0980208811401368, -0.0990297440797205,
            -0.0528968517574562, 1.15190312990417, -0.0989611768448433,
            -0.0529716355144438, -0.0980434501171241, 1.15107367264116);

        float3 AgXContrastApproximation(float3 value)
        {
            float3 v2 = value * value;
            float3 v4 = v2 * v2;
            return 15.5 * v4 * v2 - 40.14 * v4 * value + 31.96 * v4 - 6.868 * v2 * value + 0.4298 * v2 + 0.1191 * value - 0.00232;
        }

        float3 AgX(float3 color)
        {
            const float minEv = -12.47393;
            const float maxEv = 4.026069;
            color = mul(AgXTransform, color);
            color = clamp(log2(max(color, 1e-10.xxx)), minEv, maxEv);
            color = (color - minEv) / (maxEv - minEv);
            color = AgXContrastApproximation(color);
            float lum = dot(color, float3(0.2126729, 0.7151522, 0.0721750));
            color = pow(max(color * 1.1, 0.0.xxx), 1.2.xxx);
            color = max(lum + 1.3 * (color - lum), 0.0.xxx);
            color = mul(AgXTransformInverse, color);
            return pow(max(0.0.xxx, color), 2.2.xxx);
        }

        float3 ReinhardLuma(float3 color)
        {
            float lum = dot(color, float3(0.2126, 0.7152, 0.0722));
            float mapped = lum / (1.0 + lum);
            return color * (mapped / max(lum, 1e-5));
        }

        float3 ReinhardWhitePreserving(float3 color)
        {
            const float white = 2.0;
            float lum = dot(color, float3(0.2126, 0.7152, 0.0722));
            float mapped = lum * (1.0 + lum / (white * white)) / (1.0 + lum);
            return color * (mapped / max(lum, 1e-5));
        }

        float3 Uncharted2(float3 color)
        {
            const float A = 0.15, B = 0.50, C = 0.10, D = 0.20, E = 0.02, F = 0.30, W = 11.2, exposure = 2.0;
            color *= exposure;
            color = ((color * (A * color + C * B) + D * E) / (color * (A * color + B) + D * F)) - E / F;
            float white = ((W * (A * W + C * B) + D * E) / (W * (A * W + B) + D * F)) - E / F;
            return color / white;
        }

        float3 Tonemap(float3 color)
        {
#ifdef TONEMAP_MELON
            color = MelonTonemap(color);
#endif
#ifdef TONEMAP_ACES
            color = ACESFitted(color);
#endif
#ifdef TONEMAP_ACES_SIMPLE
            color = ACESSimple(color);
#endif
#ifdef TONEMAP_AGX
            color = AgX(color);
#endif
#ifdef TONEMAP_REINHARD_SIMPLE
            float exposure = 1.5;
            color = color * (exposure / (1.0 + color / exposure));
#endif
#ifdef TONEMAP_REINHARD_LUMA
            color = ReinhardLuma(color);
#endif
#ifdef TONEMAP_REINHARD_WHITE
            color = ReinhardWhitePreserving(color);
#endif
#ifdef TONEMAP_ROMBINDAHOUSE
            color = exp(-1.0 / (2.72 * color + 0.15));
#endif
#ifdef TONEMAP_UNCHARTED2
            color = Uncharted2(color);
#endif
            return saturate(color);
        }

        float3 ApplyStripLutA(float3 uvw, float3 scaleOffset)
        {
            uvw.z *= scaleOffset.z;
            float shift = floor(uvw.z);
            uvw.xy = uvw.xy * scaleOffset.z * scaleOffset.xy + scaleOffset.xy * 0.5;
            uvw.x += shift * scaleOffset.y;
            return lerp(_LutTexA.Sample(_LutTexASampler, uvw.xy).rgb,
                _LutTexA.Sample(_LutTexASampler, uvw.xy + float2(scaleOffset.y, 0.0)).rgb, uvw.z - shift);
        }

        float3 ApplyStripLutB(float3 uvw, float3 scaleOffset)
        {
            uvw.z *= scaleOffset.z;
            float shift = floor(uvw.z);
            uvw.xy = uvw.xy * scaleOffset.z * scaleOffset.xy + scaleOffset.xy * 0.5;
            uvw.x += shift * scaleOffset.y;
            return lerp(_LutTexB.Sample(_LutTexBSampler, uvw.xy).rgb,
                _LutTexB.Sample(_LutTexBSampler, uvw.xy + float2(scaleOffset.y, 0.0)).rgb, uvw.z - shift);
        }

        float4 main(PSInput input) : SV_Target
        {
            uint width, height;
            _MainTex.GetDimensions(width, height);
            float2 pixelUV = input.position.xy / float2(width, height);
            float2 sampleCoords = float2(pixelUV.x, lerp(pixelUV.y, 1.0 - pixelUV.y, _BloomParams.z));
            float4 base = _MainTex.Sample(_MainTexSampler, sampleCoords);
            float3 color = base.rgb;

            if (_BloomParams.y > 0.5)
            {
                float3 bloomColor = _BloomTex.Sample(_BloomTexSampler, sampleCoords).rgb * _BloomParams.x;
                if (abs(_BloomTint.a - 1.0) > 1e-4)
                    bloomColor = pow(max(bloomColor, 0.0.xxx), _BloomTint.aaa);
                color += bloomColor * _BloomTint.rgb;
            }

            color = Tonemap(color);

            float sat = _ToneParams.y;
            float con = _ToneParams.x;
            if (abs(sat - 1.0) > 1e-4 || abs(con - 1.0) > 1e-4)
            {
                float lum = dot(color, float3(0.3086, 0.6094, 0.0820));
                color = lerp(lum.xxx, color, sat);
                color = (color - 0.5) * con + 0.5;
            }

            if ((_LutParamsA.w > 0.5 || _LutParamsB.w > 0.5) && _LutBlend.y > 0.0)
            {
                float3 col = saturate(color);
                float3 a = _LutParamsA.w > 0.5 ? ApplyStripLutA(col, _LutParamsA.xyz) : col;
                float3 b = _LutParamsB.w > 0.5 ? ApplyStripLutB(col, _LutParamsB.xyz) : col;
                float3 graded = lerp(a, b, saturate(_LutBlend.x));
                color = lerp(color, graded, saturate(_LutBlend.y));
            }

            return float4(color, lerp(base.a, 1.0, _BloomParams.w));
        }
    }

    ENDSLANG
}
