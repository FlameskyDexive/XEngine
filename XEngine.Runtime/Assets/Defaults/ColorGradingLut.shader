Shader "Default/ColorGradingLut"

Properties
{
    [HideInInspector] _LutParamsA ("LUT A (1/w, 1/h, h-1, enabled)", Vector4) = (0.0, 0.0, 0.0, 0.0)
    [HideInInspector] _LutParamsB ("LUT B (1/w, 1/h, h-1, enabled)", Vector4) = (0.0, 0.0, 0.0, 0.0)
    [HideInInspector] _LutBlend ("Blend (x), Contribution (y)", Vector4) = (0.0, 1.0, 0.0, 0.0)
}

Variants
{
}

// Strip-format color-grading LUT with an A->B crossfade. Bit-for-bit port of jws2
// TonemappingColorGrading.cginc apply_lut / CalculateColorGrading (_LutNume 0/1/2 modes):
// a disabled LUT acts as identity, so A-only, B-only and A->B fades all share one pass.
Pass "ColorGradingLut"
{
    Tags { "RenderOrder" = "Opaque" }

    Blend Off
    ZTest Off
    ZWrite Off
    Cull Off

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
        uniform sampler2D _MainTex;
        uniform sampler2D _LutTexA;
        uniform sampler2D _LutTexB;
        uniform vec4 _LutParamsA;
        uniform vec4 _LutParamsB;
        uniform vec4 _LutBlend;

        layout(location = 0) out vec4 FragColor;

        in vec2 TexCoords;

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
            vec2 sampleUv = vec2(TexCoords.x, mix(TexCoords.y, 1.0 - TexCoords.y, _LutBlend.z));
            vec4 source = texture(_MainTex, sampleUv);
            vec3 col = clamp(source.rgb, 0.0, 1.0);
            vec3 a = _LutParamsA.w > 0.5 ? ApplyStripLut(_LutTexA, col, _LutParamsA.xyz) : col;
            vec3 b = _LutParamsB.w > 0.5 ? ApplyStripLut(_LutTexB, col, _LutParamsB.xyz) : col;
            vec3 graded = mix(a, b, clamp(_LutBlend.x, 0.0, 1.0));
            FragColor = vec4(mix(source.rgb, graded, clamp(_LutBlend.y, 0.0, 1.0)), source.a);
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
            VSOutput output;
            output.TexCoords = input.vertexTexCoord;
            output.position = float4(input.vertexPosition, 1.0);
            return output;
        }
    }

    Fragment
    {
        struct PSInput
        {
            float4 position : SV_Position;
            float2 TexCoords : TEXCOORD0;
        };

        cbuffer ColorGradingLutPS : register(b0)
        {
            float4 _LutParamsA;
            float4 _LutParamsB;
            float4 _LutBlend;
        };

        Texture2D _MainTex : register(t0);
        SamplerState _MainTexSampler : register(s0);
        Texture2D _LutTexA : register(t1);
        SamplerState _LutTexASampler : register(s1);
        Texture2D _LutTexB : register(t2);
        SamplerState _LutTexBSampler : register(s2);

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
            float2 sampleUv = float2(input.TexCoords.x, lerp(input.TexCoords.y, 1.0 - input.TexCoords.y, _LutBlend.z));
            float4 source = _MainTex.Sample(_MainTexSampler, sampleUv);
            float3 col = saturate(source.rgb);
            float3 a = _LutParamsA.w > 0.5 ? ApplyStripLutA(col, _LutParamsA.xyz) : col;
            float3 b = _LutParamsB.w > 0.5 ? ApplyStripLutB(col, _LutParamsB.xyz) : col;
            float3 graded = lerp(a, b, saturate(_LutBlend.x));
            return float4(lerp(source.rgb, graded, saturate(_LutBlend.y)), source.a);
        }
    }

    ENDSLANG
}
