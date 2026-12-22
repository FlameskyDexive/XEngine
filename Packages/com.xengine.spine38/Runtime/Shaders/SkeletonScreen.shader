Shader "Spine/SkeletonScreen"

Variants
{
    Variant("HAS_UV")
    Variant("HAS_UV", "HAS_COLORS")
}

Properties
{
    _MainTex ("Skeleton Texture (PMA)", Texture2D) = "white"
    _MainColor ("Tint", Color) = (1.0, 1.0, 1.0, 1.0)
    _Tiling ("Tiling", Vector2) = (1.0, 1.0)
    _Offset ("Offset", Vector2) = (0.0, 0.0)
}

Pass "SkeletonScreen"
{
    Tags { "RenderOrder" = "Transparent" }
    Blend One OneMinusSrcColor, One OneMinusSrcAlpha
    ZWrite Off
    Cull Off

    GLSLPROGRAM
        Vertex
        {
            #include "XEngineCG"
            #include "VertexAttributes"

            out vec2 texCoord0;
            out vec4 vColor;

            uniform vec2 _Tiling;
            uniform vec2 _Offset;

            void main()
            {
                gl_Position = TransformClip(vertexPosition);
                texCoord0 = vertexTexCoord0 * _Tiling + _Offset;
                vColor = GetInstanceColor();
            }
        }

        Fragment
        {
            #include "XEngineCG"

            layout (location = 0) out vec4 fragColor;

            in vec2 texCoord0;
            in vec4 vColor;

            uniform sampler2D _MainTex;
            uniform vec4 _MainColor;
            uniform float _MainTex_SrgbDecode;

            void main()
            {
                vec4 texSample = texture(_MainTex, texCoord0);
                vec3 texPma = _MainTex_SrgbDecode > 0.5
                    ? XEnginePmaToWorkingSpace(texSample.rgb, texSample.a)
                    : texSample.rgb;
                vec3 vtxPma = XEnginePmaToWorkingSpace(vColor.rgb, vColor.a);
                vec3 tintRgb = XEngineToWorkingSpace(_MainColor.rgb) * _MainColor.a;
                fragColor = vec4(texPma * vtxPma * tintRgb, clamp(texSample.a * vColor.a * _MainColor.a, 0.0, 1.0));
            }
        }
    ENDGLSL

    SLANGPROGRAM
        Vertex
        {
            #include "XEngineCG"

            cbuffer SpineMaterial : register(b2)
            {
                float2 _Tiling;
                float2 _Offset;
                float4 _MainColor;
                float _MainTex_SrgbDecode;
                float _Pad0;
                float _Pad1;
                float _Pad2;
            };

            struct VSInput
            {
                float3 vertexPosition : POSITION;
                float2 vertexTexCoord0 : TEXCOORD0;
#ifdef HAS_COLORS
                float4 vertexColor : COLOR0;
#endif
            };

            struct VSOutput
            {
                float4 position : SV_Position;
                float2 texCoord0 : TEXCOORD0;
                float4 vColor : COLOR0;
            };

            VSOutput main(VSInput input)
            {
                VSOutput o;
                o.position = TransformClip(input.vertexPosition);
                o.texCoord0 = input.vertexTexCoord0 * _Tiling + _Offset;
#ifdef HAS_COLORS
                o.vColor = input.vertexColor;
#else
                o.vColor = float4(1.0, 1.0, 1.0, 1.0);
#endif
                return o;
            }
        }

        Fragment
        {
            #include "XEngineCG"

            cbuffer SpineMaterial : register(b2)
            {
                float2 _Tiling;
                float2 _Offset;
                float4 _MainColor;
                float _MainTex_SrgbDecode;
                float _Pad0;
                float _Pad1;
                float _Pad2;
            };

            Texture2D _MainTex : register(t0);
            SamplerState _MainTexSampler : register(s0);

            struct PSInput
            {
                float4 position : SV_Position;
                float2 texCoord0 : TEXCOORD0;
                float4 vColor : COLOR0;
            };

            float4 main(PSInput input) : SV_Target
            {
                float4 texSample = _MainTex.Sample(_MainTexSampler, input.texCoord0);
                float3 texPma = _MainTex_SrgbDecode > 0.5
                    ? XEnginePmaToWorkingSpace(texSample.rgb, texSample.a)
                    : texSample.rgb;
                float3 vtxPma = XEnginePmaToWorkingSpace(input.vColor.rgb, input.vColor.a);
                float3 tintRgb = XEngineToWorkingSpace(_MainColor.rgb) * _MainColor.a;
                return float4(texPma * vtxPma * tintRgb, saturate(texSample.a * input.vColor.a * _MainColor.a));
            }
        }
    ENDSLANG
}
