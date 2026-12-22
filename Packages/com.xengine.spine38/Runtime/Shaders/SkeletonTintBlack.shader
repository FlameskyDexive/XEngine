Shader "Spine/SkeletonTintBlack"

Variants
{
    Variant("HAS_UV")
    Variant("HAS_UV", "HAS_COLORS")
    Variant("HAS_UV", "HAS_UV2", "HAS_UV3")
    Variant("HAS_UV", "HAS_UV2", "HAS_UV3", "HAS_COLORS")
}

Properties
{
    _MainTex ("Skeleton Texture (PMA)", Texture2D) = "white"
    _MainColor ("Light Tint", Color) = (1.0, 1.0, 1.0, 1.0)
    _Black ("Dark Color", Color) = (0.0, 0.0, 0.0, 0.0)
    _Tiling ("Tiling", Vector2) = (1.0, 1.0)
    _Offset ("Offset", Vector2) = (0.0, 0.0)
}

Pass "SkeletonTintBlack"
{
    Tags { "RenderOrder" = "Transparent" }
    Blend One OneMinusSrcAlpha, One OneMinusSrcAlpha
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
            out vec3 vDarkColor;

            uniform vec2 _Tiling;
            uniform vec2 _Offset;

            void main()
            {
                gl_Position = TransformClip(vertexPosition);
                texCoord0 = vertexTexCoord0 * _Tiling + _Offset;
                worldPos = TransformPosition(vertexPosition);
                vColor = GetInstanceColor();
                vDarkColor = vec3(vertexTexCoord1.x, vertexTexCoord1.y, vertexTexCoord2.x);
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
            in vec3 vDarkColor;

            uniform sampler2D _MainTex;
            uniform vec4 _MainColor;
            uniform vec4 _Black;
            uniform float _MainTex_SrgbDecode;

            void main()
            {
                vec4 texSample = texture(_MainTex, texCoord0);
                vec3 texPma = _MainTex_SrgbDecode > 0.5
                    ? XEnginePmaToWorkingSpace(texSample.rgb, texSample.a)
                    : texSample.rgb;
                vec3 vtxPma = XEnginePmaToWorkingSpace(vColor.rgb, vColor.a);
                vec3 tintRgb = XEngineToWorkingSpace(_MainColor.rgb) * _MainColor.a;
                float slotA = clamp(vColor.a * _MainColor.a, 0.0, 1.0);
                vec3 darkRgb = XEngineToWorkingSpace(clamp(vDarkColor + _Black.rgb, 0.0, 1.0));
                vec3 invTexPma = max(vec3(texSample.a) - texPma, vec3(0.0));
                vec3 rgb = texPma * vtxPma * tintRgb + darkRgb * invTexPma * slotA;
                float a = clamp(texSample.a * slotA, 0.0, 1.0);
                rgb = ApplyFog(rgb, worldPos);
                fragColor = vec4(rgb, a);
            }
        }
    ENDGLSL

    SLANGPROGRAM
        Vertex
        {
            #include "XEngineCG"

            cbuffer SpineTintBlackMaterial : register(b2)
            {
                float2 _Tiling;
                float2 _Offset;
                float4 _MainColor;
                float4 _Black;
                float _MainTex_SrgbDecode;
                float _Pad0;
                float _Pad1;
                float _Pad2;
            };

            struct VSInput
            {
                float3 vertexPosition : POSITION;
                float2 vertexTexCoord0 : TEXCOORD0;
#ifdef HAS_UV2
                float2 vertexTexCoord1 : TEXCOORD1;
#endif
#ifdef HAS_UV3
                float2 vertexTexCoord2 : TEXCOORD2;
#endif
#ifdef HAS_COLORS
                float4 vertexColor : COLOR0;
#endif
            };

            struct VSOutput
            {
                float4 position : SV_Position;
                float2 texCoord0 : TEXCOORD0;
                float3 worldPos : TEXCOORD1;
                float3 vDarkColor : TEXCOORD2;
                float4 vColor : COLOR0;
            };

            VSOutput main(VSInput input)
            {
                VSOutput o;
                o.position = TransformClip(input.vertexPosition);
                o.texCoord0 = input.vertexTexCoord0 * _Tiling + _Offset;
                o.worldPos = TransformPosition(input.vertexPosition);
#ifdef HAS_UV2
                float2 rg = input.vertexTexCoord1;
#else
                float2 rg = float2(0.0, 0.0);
#endif
#ifdef HAS_UV3
                float b = input.vertexTexCoord2.x;
#else
                float b = 0.0;
#endif
                o.vDarkColor = float3(rg.x, rg.y, b);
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

            cbuffer SpineTintBlackMaterial : register(b2)
            {
                float2 _Tiling;
                float2 _Offset;
                float4 _MainColor;
                float4 _Black;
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
                float3 vDarkColor : TEXCOORD2;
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
                float slotA = saturate(input.vColor.a * _MainColor.a);
                float3 darkRgb = XEngineToWorkingSpace(saturate(input.vDarkColor + _Black.rgb));
                float3 invTexPma = max(texSample.aaa - texPma, float3(0.0, 0.0, 0.0));
                float3 rgb = texPma * vtxPma * tintRgb + darkRgb * invTexPma * slotA;
                float a = saturate(texSample.a * slotA);
                rgb = ApplyFog(rgb, input.worldPos);
                return float4(rgb, a);
            }
        }
    ENDSLANG
}
