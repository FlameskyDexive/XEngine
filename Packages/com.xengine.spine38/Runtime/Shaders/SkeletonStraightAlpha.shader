Shader "Spine/SkeletonStraightAlpha"

Variants
{
    Variant("HAS_UV")
    Variant("HAS_UV", "HAS_COLORS")
}

Properties
{
    _MainTex ("Skeleton Texture (Straight Alpha)", Texture2D) = "white"
    _MainColor ("Tint", Color) = (1.0, 1.0, 1.0, 1.0)
    _Tiling ("Tiling", Vector2) = (1.0, 1.0)
    _Offset ("Offset", Vector2) = (0.0, 0.0)
}

Pass "SkeletonStraightAlpha"
{
    Tags { "RenderOrder" = "Transparent" }
    Blend Alpha
    ZWrite Off
    Cull Off

    GLSLPROGRAM
        Vertex
        {
            #include "XEngineCG"
            #include "VertexAttributes"

            out vec2 texCoord0;
            out vec3 worldPos;
            out vec4 vColor;

            uniform vec2 _Tiling;
            uniform vec2 _Offset;

            void main()
            {
                gl_Position = TransformClip(vertexPosition);
                texCoord0 = vertexTexCoord0 * _Tiling + _Offset;
                worldPos = TransformPosition(vertexPosition);
                vColor = GetInstanceColor();
            }
        }

        Fragment
        {
            #include "XEngineCG"
            #include "Lighting"

            layout (location = 0) out vec4 fragColor;

            in vec2 texCoord0;
            in vec3 worldPos;
            in vec4 vColor;

            uniform sampler2D _MainTex;
            uniform vec4 _MainColor;
            uniform float _MainTex_SrgbDecode;

            void main()
            {
                vec4 texSample = texture(_MainTex, texCoord0);
                vec4 tint = vColor * _MainColor;
                vec3 rgb = XEngineDecodeTextureColor(texSample.rgb, _MainTex_SrgbDecode) * XEngineToWorkingSpace(tint.rgb);
                rgb = ApplyFog(rgb, worldPos);
                fragColor = vec4(rgb, clamp(texSample.a * tint.a, 0.0, 1.0));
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
                float3 worldPos : TEXCOORD1;
                float4 vColor : COLOR0;
            };

            VSOutput main(VSInput input)
            {
                VSOutput o;
                o.position = TransformClip(input.vertexPosition);
                o.texCoord0 = input.vertexTexCoord0 * _Tiling + _Offset;
                o.worldPos = TransformPosition(input.vertexPosition);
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
                float3 worldPos : TEXCOORD1;
                float4 vColor : COLOR0;
            };

            float4 main(PSInput input) : SV_Target
            {
                float4 texSample = _MainTex.Sample(_MainTexSampler, input.texCoord0);
                float4 tint = input.vColor * _MainColor;
                float3 rgb = XEngineDecodeTextureColor(texSample.rgb, _MainTex_SrgbDecode) * XEngineToWorkingSpace(tint.rgb);
                rgb = ApplyFog(rgb, input.worldPos);
                return float4(rgb, saturate(texSample.a * tint.a));
            }
        }
    ENDSLANG
}
