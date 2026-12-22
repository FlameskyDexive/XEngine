Shader "Spine/SkeletonUI"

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
    _Grayscale ("Grayscale Amount", Float) = 0.0
    _AlphaClip ("Alpha Clip Threshold", Float) = 0.0
}

Pass "SkeletonUI"
{
    Tags { "RenderOrder" = "UI" }
    Blend One OneMinusSrcAlpha, One OneMinusSrcAlpha
    ZTest Off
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

            layout (location = 0) out vec4 fragColor;

            in vec2 texCoord0;
            in vec3 worldPos;
            in vec4 vColor;

            uniform sampler2D _MainTex;
            uniform vec4 _MainColor;
            uniform float _Grayscale;
            uniform float _AlphaClip;
            uniform float _MainTex_SrgbDecode;

            uniform mat4 _ClipToLocal;
            uniform vec4 _ClipRect;
            uniform float _ClipRadius;
            uniform float _ClipSoftness;
            uniform float _ClipEnable;

            float uiClipCoverage(vec3 worldPosition)
            {
                if (_ClipEnable < 0.5) return 1.0;
                vec2 p = (_ClipToLocal * vec4(worldPosition, 1.0)).xy;
                vec2 c = (_ClipRect.xy + _ClipRect.zw) * 0.5;
                vec2 e = (_ClipRect.zw - _ClipRect.xy) * 0.5 - vec2(_ClipRadius);
                vec2 d = abs(p - c) - e;
                float dist = length(max(d, vec2(0.0))) + min(max(d.x, d.y), 0.0) - _ClipRadius;
                float soft = max(_ClipSoftness, max(fwidth(dist), 1e-4));
                return clamp(0.5 - dist / soft, 0.0, 1.0);
            }

            void main()
            {
                vec4 texSample = texture(_MainTex, texCoord0);
                float a = clamp(texSample.a * vColor.a * _MainColor.a, 0.0, 1.0);
                if (_AlphaClip > 0.0001 && a < _AlphaClip)
                    discard;

                vec3 texPma = _MainTex_SrgbDecode > 0.5
                    ? XEnginePmaToWorkingSpace(texSample.rgb, texSample.a)
                    : texSample.rgb;
                vec3 vtxPma = XEnginePmaToWorkingSpace(vColor.rgb, vColor.a);
                vec3 tintRgb = XEngineToWorkingSpace(_MainColor.rgb) * _MainColor.a;
                vec3 rgb = texPma * vtxPma * tintRgb;

                if (_Grayscale > 0.0001)
                {
                    float luma = dot(rgb, vec3(0.2126, 0.7152, 0.0722));
                    rgb = mix(rgb, vec3(luma), clamp(_Grayscale, 0.0, 1.0));
                }

                float clip = uiClipCoverage(worldPos);
                fragColor = vec4(rgb * clip, a * clip);
            }
        }
    ENDGLSL

    SLANGPROGRAM
        Vertex
        {
            #include "XEngineCG"

            cbuffer SpineUIMaterial : register(b2)
            {
                float2 _Tiling;
                float2 _Offset;
                float4 _MainColor;
                float4x4 _ClipToLocal;
                float4 _ClipRect;
                float _ClipRadius;
                float _ClipSoftness;
                float _ClipEnable;
                float _MainTex_SrgbDecode;
                float _Grayscale;
                float _AlphaClip;
                float _Pad0;
                float _Pad1;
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

            cbuffer SpineUIMaterial : register(b2)
            {
                float2 _Tiling;
                float2 _Offset;
                float4 _MainColor;
                float4x4 _ClipToLocal;
                float4 _ClipRect;
                float _ClipRadius;
                float _ClipSoftness;
                float _ClipEnable;
                float _MainTex_SrgbDecode;
                float _Grayscale;
                float _AlphaClip;
                float _Pad0;
                float _Pad1;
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

            float uiClipCoverage(float3 worldPosition)
            {
                if (_ClipEnable < 0.5) return 1.0;
                float2 p = mul(_ClipToLocal, float4(worldPosition, 1.0)).xy;
                float2 c = (_ClipRect.xy + _ClipRect.zw) * 0.5;
                float2 e = (_ClipRect.zw - _ClipRect.xy) * 0.5 - _ClipRadius.xx;
                float2 d = abs(p - c) - e;
                float dist = length(max(d, 0.0.xx)) + min(max(d.x, d.y), 0.0) - _ClipRadius;
                float distWidth = abs(ddx(dist)) + abs(ddy(dist));
                float soft = max(_ClipSoftness, max(distWidth, 1e-4));
                return saturate(0.5 - dist / soft);
            }

            float4 main(PSInput input) : SV_Target
            {
                float4 texSample = _MainTex.Sample(_MainTexSampler, input.texCoord0);
                float a = saturate(texSample.a * input.vColor.a * _MainColor.a);
                if (_AlphaClip > 0.0001 && a < _AlphaClip)
                    discard;

                float3 texPma = _MainTex_SrgbDecode > 0.5
                    ? XEnginePmaToWorkingSpace(texSample.rgb, texSample.a)
                    : texSample.rgb;
                float3 vtxPma = XEnginePmaToWorkingSpace(input.vColor.rgb, input.vColor.a);
                float3 tintRgb = XEngineToWorkingSpace(_MainColor.rgb) * _MainColor.a;
                float3 rgb = texPma * vtxPma * tintRgb;

                if (_Grayscale > 0.0001)
                {
                    float luma = dot(rgb, float3(0.2126, 0.7152, 0.0722));
                    rgb = lerp(rgb, float3(luma, luma, luma), saturate(_Grayscale));
                }

                float clip = uiClipCoverage(input.worldPos);
                return float4(rgb * clip, a * clip);
            }
        }
    ENDSLANG
}
