Shader "FairyGUI/Image"

Variants
{
    Variant("CLIPPED", "SOFT_CLIPPED", "ALPHA_MASK", "GRAYED", "COLOR_FILTER", "COMBINED")
}

Properties
{
    _MainTex ("Base (RGB), Alpha (A)", Texture2D) = "white"
    _AlphaTex ("Alpha Texture", Texture2D) = "white"

    _StencilComp ("Stencil Comparison", Float) = 8
    _Stencil ("Stencil ID", Float) = 0
    _StencilOp ("Stencil Operation", Float) = 0
    _StencilWriteMask ("Stencil Write Mask", Float) = 255
    _StencilReadMask ("Stencil Read Mask", Float) = 255

    _ColorMask ("Color Mask", Float) = 15

    _BlendSrcFactor ("Blend SrcFactor", Float) = 5
    _BlendDstFactor ("Blend DstFactor", Float) = 10

    _ClipBox ("Clip Box", Vector4) = (-2.0, -2.0, 0.0, 0.0)
    _ClipSoftness ("Clip Softness", Vector4) = (0.0, 0.0, 0.0, 0.0)
    _ColorMatrix ("Color Matrix", Matrix)
    _ColorOffset ("Color Offset", Vector4) = (0.0, 0.0, 0.0, 0.0)
    _ColorOption ("Color Option", Float) = 0
}

Pass "FairyImage"
{
    Tags { "RenderOrder" = "Transparent" }
    Cull Off
    ZWrite Off
    ZTest Off
    Blend [_BlendSrcFactor] [_BlendDstFactor], One One
    Stencil
    {
        Ref [_Stencil]
        Comp [_StencilComp]
        Pass [_StencilOp]
        ReadMask [_StencilReadMask]
        WriteMask [_StencilWriteMask]
    }
    ColorMask [_ColorMask]

    GLSLPROGRAM
        Vertex
        {
            #include "XEngineCG"
            #define HAS_UV 1
            #define HAS_COLORS 1
            #include "VertexAttributes"

            uniform vec4 _ClipBox;

            out vec2 texCoord0;
            out vec4 vColor;
            #if defined(CLIPPED) || defined(SOFT_CLIPPED)
            out vec2 vClipPos;
            #endif

            void main()
            {
                gl_Position = TransformClip(vertexPosition);
                texCoord0 = vertexTexCoord0;
                vColor = GetInstanceColor();

                #if defined(CLIPPED) || defined(SOFT_CLIPPED)
                vec4 worldPos = xengine_ObjectToWorld * vec4(vertexPosition, 1.0);
                vClipPos = worldPos.xy * _ClipBox.zw + _ClipBox.xy;
                #endif
            }
        }

        Fragment
        {
            #include "XEngineCG"

            layout (location = 0) out vec4 fragColor;

            in vec2 texCoord0;
            in vec4 vColor;
            #if defined(CLIPPED) || defined(SOFT_CLIPPED)
            in vec2 vClipPos;
            #endif

            uniform sampler2D _MainTex;
            #ifdef COMBINED
            uniform sampler2D _AlphaTex;
            #endif

            #ifdef SOFT_CLIPPED
            uniform vec4 _ClipSoftness;
            #endif

            #ifdef COLOR_FILTER
            uniform mat4 _ColorMatrix;
            uniform vec4 _ColorOffset;
            uniform float _ColorOption;
            #endif

            void main()
            {
                vec4 col = texture(_MainTex, texCoord0) * vColor;

                #ifdef COMBINED
                col.a *= texture(_AlphaTex, texCoord0).g;
                #endif

                #ifdef GRAYED
                float grey = dot(col.rgb, vec3(0.299, 0.587, 0.114));
                col.rgb = vec3(grey, grey, grey);
                #endif

                #ifdef SOFT_CLIPPED
                vec2 condition = step(vClipPos.xy, vec2(0.0));
                vec4 clipSoft = _ClipSoftness * vec4(condition, 1.0 - condition);
                vec2 softFactor = (1.0 - abs(vClipPos.xy)) * (clipSoft.xw + clipSoft.zy);
                col.a *= clamp(min(softFactor.x, softFactor.y), 0.0, 1.0);
                #endif

                #ifdef CLIPPED
                vec2 clipFactor = abs(vClipPos);
                col.a *= step(max(clipFactor.x, clipFactor.y), 1.0);
                #endif

                #ifdef COLOR_FILTER
                if (_ColorOption < 0.5)
                {
                    col = _ColorMatrix * col + _ColorOffset;
                }
                else
                {
                    col.rgb *= col.a;
                }
                #endif

                #ifdef ALPHA_MASK
                if (col.a < 0.001)
                    discard;
                #endif

                fragColor = col;
            }
        }
    ENDGLSL

    SLANGPROGRAM
        Vertex
        {
            #include "XEngineCG"

            cbuffer FairyImageMaterial : register(b2)
            {
                float4 _ClipBox;
                float4 _ClipSoftness;
                float4x4 _ColorMatrix;
                float4 _ColorOffset;
                float _ColorOption;
            };

            struct VSInput
            {
                float3 vertexPosition : POSITION;
                float2 vertexTexCoord0 : TEXCOORD0;
                float4 vertexColor : COLOR0;
            };

            struct VSOutput
            {
                float4 position : SV_Position;
                float2 texCoord0 : TEXCOORD0;
                float4 vColor : COLOR0;
                #if defined(CLIPPED) || defined(SOFT_CLIPPED)
                float2 clipPos : TEXCOORD1;
                #endif
            };

            VSOutput main(VSInput input)
            {
                VSOutput o;
                o.position = TransformClip(input.vertexPosition);
                o.texCoord0 = input.vertexTexCoord0;
                o.vColor = input.vertexColor;

                #if defined(CLIPPED) || defined(SOFT_CLIPPED)
                float4 worldPos = mul(xengine_ObjectToWorld, float4(input.vertexPosition, 1.0));
                o.clipPos = worldPos.xy * _ClipBox.zw + _ClipBox.xy;
                #endif

                return o;
            }
        }

        Fragment
        {
            #include "XEngineCG"

            cbuffer FairyImageMaterial : register(b2)
            {
                float4 _ClipBox;
                float4 _ClipSoftness;
                float4x4 _ColorMatrix;
                float4 _ColorOffset;
                float _ColorOption;
            };

            Texture2D _MainTex : register(t0);
            SamplerState _MainTexSampler : register(s0);

            #ifdef COMBINED
            Texture2D _AlphaTex : register(t1);
            SamplerState _AlphaTexSampler : register(s1);
            #endif

            struct PSInput
            {
                float4 position : SV_Position;
                float2 texCoord0 : TEXCOORD0;
                float4 vColor : COLOR0;
                #if defined(CLIPPED) || defined(SOFT_CLIPPED)
                float2 clipPos : TEXCOORD1;
                #endif
            };

            float4 main(PSInput input) : SV_Target
            {
                float4 col = _MainTex.Sample(_MainTexSampler, input.texCoord0) * input.vColor;

                #ifdef COMBINED
                col.a *= _AlphaTex.Sample(_AlphaTexSampler, input.texCoord0).g;
                #endif

                #ifdef GRAYED
                float grey = dot(col.rgb, float3(0.299, 0.587, 0.114));
                col.rgb = float3(grey, grey, grey);
                #endif

                #ifdef SOFT_CLIPPED
                float2 condition = step(input.clipPos.xy, float2(0.0, 0.0));
                float4 clipSoft = _ClipSoftness * float4(condition, 1.0 - condition);
                float2 softFactor = (1.0 - abs(input.clipPos.xy)) * (clipSoft.xw + clipSoft.zy);
                col.a *= clamp(min(softFactor.x, softFactor.y), 0.0, 1.0);
                #endif

                #ifdef CLIPPED
                float2 clipFactor = abs(input.clipPos);
                col.a *= step(max(clipFactor.x, clipFactor.y), 1.0);
                #endif

                #ifdef COLOR_FILTER
                if (_ColorOption < 0.5)
                {
                    col = mul(_ColorMatrix, col) + _ColorOffset;
                }
                else
                {
                    col.rgb *= col.a;
                }
                #endif

                #ifdef ALPHA_MASK
                clip(col.a - 0.001);
                #endif

                return col;
            }
        }
    ENDSLANG
}
