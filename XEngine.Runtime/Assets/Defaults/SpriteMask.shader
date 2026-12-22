Shader "Default/SpriteMask"

Variants
{
    Variant("HAS_UV")
}

Properties
{
    _MainTex ("Mask Texture", Texture2D) = "white"
    _AlphaCutoff ("Alpha Cutoff", Float) = 0.2
}

Pass "SpriteMask"
{
    Tags { "RenderOrder" = "Transparent" }
    ColorMask 0
    ZWrite Off
    ZTest LEqual
    Cull Off

    GLSLPROGRAM
        Vertex
        {
            #include "XEngineCG"
            #include "VertexAttributes"

            out vec2 texCoord0;

            void main()
            {
                gl_Position = TransformClip(vertexPosition);
                texCoord0 = vertexTexCoord0;
            }
        }

        Fragment
        {
            layout (location = 0) out vec4 fragColor;

            in vec2 texCoord0;

            uniform sampler2D _MainTex;
            uniform float _AlphaCutoff;

            void main()
            {
                float alpha = texture(_MainTex, texCoord0).a;
                if (alpha < _AlphaCutoff)
                    discard;
                fragColor = vec4(0.0);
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
            };

            struct VSOutput
            {
                float4 position : SV_Position;
                float2 texCoord0 : TEXCOORD0;
            };

            VSOutput main(VSInput input)
            {
                VSOutput o;
                o.position = TransformClip(input.vertexPosition);
                o.texCoord0 = input.vertexTexCoord0;
                return o;
            }
        }

        Fragment
        {
            cbuffer SpriteMaskParams : register(b2)
            {
                float _AlphaCutoff;
                float3 _MaskPadding;
            };

            Texture2D _MainTex : register(t0);
            SamplerState _MainTexSampler : register(s0);

            struct PSInput
            {
                float4 position : SV_Position;
                float2 texCoord0 : TEXCOORD0;
            };

            float4 main(PSInput input) : SV_Target
            {
                float alpha = _MainTex.Sample(_MainTexSampler, input.texCoord0).a;
                if (alpha < _AlphaCutoff)
                    discard;
                return float4(0.0, 0.0, 0.0, 0.0);
            }
        }
    ENDSLANG
}
