Shader "FairyGUI/BlurFilter"

Properties
{
    _MainTex ("Base (RGB)", Texture2D) = "white"
    _MainTex_TexelSize ("Texel Size", Vector4) = (0.001, 0.001, 1000.0, 1000.0)
    _BlurOffsets ("Blur Offsets", Vector4) = (1.0, 1.0, 0.0, 0.0)
}

Pass "FairyBlurFilter"
{
    Tags { "RenderOrder" = "Transparent" }
    Cull Off
    ZWrite Off
    ZTest Off
    Blend Off

    GLSLPROGRAM
        Vertex
        {
            #include "XEngineCG"
            #define HAS_UV 1
            #include "VertexAttributes"

            uniform vec4 _MainTex_TexelSize;
            uniform vec4 _BlurOffsets;

            out vec2 vTap0;
            out vec2 vTap1;
            out vec2 vTap2;
            out vec2 vTap3;

            void main()
            {
                gl_Position = TransformClip(vertexPosition);
                vec2 uv = vertexTexCoord0 - _BlurOffsets.xy * _MainTex_TexelSize.xy;
                vec2 delta = _MainTex_TexelSize.xy * _BlurOffsets.xy;
                vec2 deltaFlip = delta * vec2(1.0, -1.0);
                vTap0 = uv + delta;
                vTap1 = uv - delta;
                vTap2 = uv + deltaFlip;
                vTap3 = uv - deltaFlip;
            }
        }

        Fragment
        {
            #include "XEngineCG"

            layout (location = 0) out vec4 fragColor;

            in vec2 vTap0;
            in vec2 vTap1;
            in vec2 vTap2;
            in vec2 vTap3;

            uniform sampler2D _MainTex;

            void main()
            {
                vec4 color = texture(_MainTex, vTap0);
                color += texture(_MainTex, vTap1);
                color += texture(_MainTex, vTap2);
                color += texture(_MainTex, vTap3);
                fragColor = color * 0.25;
            }
        }
    ENDGLSL

    SLANGPROGRAM
        Vertex
        {
            #include "XEngineCG"

            cbuffer FairyBlurMaterial : register(b2)
            {
                float4 _MainTex_TexelSize;
                float4 _BlurOffsets;
            };

            struct VSInput
            {
                float3 vertexPosition : POSITION;
                float2 vertexTexCoord0 : TEXCOORD0;
            };

            struct VSOutput
            {
                float4 position : SV_Position;
                float2 tap0 : TEXCOORD0;
                float2 tap1 : TEXCOORD1;
                float2 tap2 : TEXCOORD2;
                float2 tap3 : TEXCOORD3;
            };

            VSOutput main(VSInput input)
            {
                VSOutput o;
                o.position = TransformClip(input.vertexPosition);
                float2 uv = input.vertexTexCoord0 - _BlurOffsets.xy * _MainTex_TexelSize.xy;
                float2 delta = _MainTex_TexelSize.xy * _BlurOffsets.xy;
                float2 deltaFlip = delta * float2(1.0, -1.0);
                o.tap0 = uv + delta;
                o.tap1 = uv - delta;
                o.tap2 = uv + deltaFlip;
                o.tap3 = uv - deltaFlip;
                return o;
            }
        }

        Fragment
        {
            #include "XEngineCG"

            cbuffer FairyBlurMaterial : register(b2)
            {
                float4 _MainTex_TexelSize;
                float4 _BlurOffsets;
            };

            Texture2D _MainTex : register(t0);
            SamplerState _MainTexSampler : register(s0);

            struct PSInput
            {
                float4 position : SV_Position;
                float2 tap0 : TEXCOORD0;
                float2 tap1 : TEXCOORD1;
                float2 tap2 : TEXCOORD2;
                float2 tap3 : TEXCOORD3;
            };

            float4 main(PSInput input) : SV_Target
            {
                float4 color = _MainTex.Sample(_MainTexSampler, input.tap0);
                color += _MainTex.Sample(_MainTexSampler, input.tap1);
                color += _MainTex.Sample(_MainTexSampler, input.tap2);
                color += _MainTex.Sample(_MainTexSampler, input.tap3);
                return color * 0.25;
            }
        }
    ENDSLANG
}
