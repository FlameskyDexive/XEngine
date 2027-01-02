Shader "Default/Light2D"

Variants
{
    Variant("HAS_UV")
    Variant("LIGHT_NORMALS_2D")
    Variant("HAS_UV", "LIGHT_NORMALS_2D")
}

Properties
{
    _MainTex ("Cookie", Texture2D) = "white"
    _MainColor ("Color", Color) = (1.0, 1.0, 1.0, 1.0)
    _Tiling ("Inner Outer", Vector2) = (0.25, 3.0)
    _Offset ("Type Shadow", Vector2) = (1.0, 0.0)
    _LightAxis ("Light Axis", Vector2) = (0.0, 0.0)
    _Spot ("Spot direction and cone cosines", Vector4) = (1.0, 0.0, 1.0, 0.0)
    _CookieUvRect ("Cookie UV Rect", Vector4) = (0.0, 0.0, 1.0, 1.0)
}

Pass "Light2D"
{
    Tags { "RenderOrder" = "Transparent" }
    Blend Additive
    ZTest Off
    ZWrite Off
    Cull Off

    GLSLPROGRAM
        Vertex
        {
            #include "XEngineCG"

            layout (location = 0) in vec3 vertexPosition;
            layout (location = 1) in vec2 vertexTexCoord;

            uniform vec2 _Offset;
            uniform vec4 _CookieUvRect;

            out vec2 texCoord0;
            out vec3 worldPos;

            void main()
            {
                vec2 uv = vertexTexCoord;
                if (_CookieUvRect.z != 0.0 || _CookieUvRect.w != 0.0)
                    uv = uv * _CookieUvRect.zw + _CookieUvRect.xy;
                texCoord0 = uv;
                vec4 wp = XENGINE_MATRIX_M * vec4(vertexPosition, 1.0);
                worldPos = wp.xyz;
                if (_Offset.x < 0.5)
                    gl_Position = vec4(vertexPosition.xy, 0.0, 1.0);
                else
                    gl_Position = XENGINE_MATRIX_VP * wp;
            }
        }

        Fragment
        {
            #include "XEngineCG"

            layout (location = 0) out vec4 fragColor;
            uniform vec2 _LightAxis;

            in vec2 texCoord0;
            in vec3 worldPos;

            uniform sampler2D _MainTex;
            uniform sampler2D _ShadowMask2D;
            uniform vec4 _MainColor;
            uniform vec4 _Spot;
            uniform vec2 _Tiling;
            uniform vec2 _Offset;

            void main()
            {
                float lightType = _Offset.x;
                vec3 color = _MainColor.rgb;
                if (lightType >= 0.5)
                {
                    vec2 origin = (XENGINE_MATRIX_M * vec4(0.0, 0.0, 0.0, 1.0)).xy;
                    float dist = length(worldPos.xy - origin);
                    float inner = _Tiling.x;
                    float outer = max(_Tiling.y, inner + 1e-4);
                    float t = 1.0;
                    if (dist >= outer)
                        t = 0.0;
                    else if (dist > inner)
                    {
                        float u = (dist - inner) / (outer - inner);
                        t = 1.0 - u;
                        t = t * t * (3.0 - 2.0 * t);
                        t = pow(t, max(_MainColor.a, 1.0));
                    }
                    color *= t;
                    if (lightType >= 2.5)
                    {
                        float c = dist > 1e-5 ? dot(worldPos.xy - origin, _Spot.xy) / dist : 1.0;
                        float cone = c >= _Spot.z ? 1.0 : clamp((c - _Spot.w) / max(_Spot.z - _Spot.w, 1e-6), 0.0, 1.0);
                        color *= cone * cone * (3.0 - 2.0 * cone);
                    }
                    else if (lightType >= 1.5)
                        color *= texture(_MainTex, texCoord0).rgb;
                }

                vec2 screenUv = gl_FragCoord.xy / _ScreenParams.xy;
                float shadow = 1.0 - _Offset.y * (1.0 - texture(_ShadowMask2D, screenUv).r);
                fragColor = vec4(color * shadow, 1.0);
#ifdef LIGHT_NORMALS_2D
                vec2 toLight = (XENGINE_MATRIX_M * vec4(0.0, 0.0, 0.0, 1.0)).xy - worldPos.xy;
                vec2 slope = lightType < 0.5 ? vec2(0.0) : toLight / max(length(toLight), 0.0001);
                fragColor.rgb *= dot(slope, _LightAxis);
#endif
            }
        }
    ENDGLSL

    SLANGPROGRAM
        Vertex
        {
            #include "XEngineCG"

            cbuffer Light2DParams : register(b2)
            {
                float2 _Tiling;
                float2 _Offset;
                float4 _MainColor;
                float4 _CookieUvRect;
                float4 _Spot;
                float2 _LightAxis;
            };

            struct VSInput
            {
                float3 vertexPosition : POSITION;
                float2 vertexTexCoord : TEXCOORD0;
            };

            struct VSOutput
            {
                float4 position : SV_Position;
                float2 texCoord0 : TEXCOORD0;
                float3 worldPos : TEXCOORD1;
            };

            VSOutput main(VSInput input)
            {
                VSOutput o;
                float2 uv = input.vertexTexCoord;
                if (_CookieUvRect.z != 0.0 || _CookieUvRect.w != 0.0)
                    uv = uv * _CookieUvRect.zw + _CookieUvRect.xy;
                o.texCoord0 = uv;
                o.worldPos = TransformPosition(input.vertexPosition);
                if (_Offset.x < 0.5)
                    o.position = float4(input.vertexPosition.xy, 0.0, 1.0);
                else
                    o.position = TransformClip(input.vertexPosition);
                return o;
            }
        }

        Fragment
        {
            #include "XEngineCG"

            cbuffer Light2DParams : register(b2)
            {
                float2 _Tiling;
                float2 _Offset;
                float4 _MainColor;
                float4 _CookieUvRect;
                float4 _Spot;
                float2 _LightAxis;
            };

            Texture2D _MainTex : register(t0);
            SamplerState _MainTexSampler : register(s0);
            Texture2D _ShadowMask2D : register(t1);
            SamplerState _ShadowMask2DSampler : register(s1);

            struct PSInput
            {
                float4 position : SV_Position;
                float2 texCoord0 : TEXCOORD0;
                float3 worldPos : TEXCOORD1;
            };

            float4 main(PSInput input) : SV_Target
            {
                float lightType = _Offset.x;
                float3 color = _MainColor.rgb;
                if (lightType >= 0.5)
                {
                    float2 origin = mul(XENGINE_MATRIX_M, float4(0.0, 0.0, 0.0, 1.0)).xy;
                    float dist = length(input.worldPos.xy - origin);
                    float inner = _Tiling.x;
                    float outer = max(_Tiling.y, inner + 1e-4);
                    float t = 1.0;
                    if (dist >= outer)
                        t = 0.0;
                    else if (dist > inner)
                    {
                        float u = (dist - inner) / (outer - inner);
                        t = 1.0 - u;
                        t = t * t * (3.0 - 2.0 * t);
                        t = pow(t, max(_MainColor.a, 1.0));
                    }
                    color *= t;
                    if (lightType >= 2.5)
                    {
                        float c = dist > 1e-5 ? dot(input.worldPos.xy - origin, _Spot.xy) / dist : 1.0;
                        float cone = c >= _Spot.z ? 1.0 : saturate((c - _Spot.w) / max(_Spot.z - _Spot.w, 1e-6));
                        color *= cone * cone * (3.0 - 2.0 * cone);
                    }
                    else if (lightType >= 1.5)
                        color *= _MainTex.Sample(_MainTexSampler, input.texCoord0).rgb;
                }

                float2 screenUv = input.position.xy / _ScreenParams.xy;
                float shadow = 1.0 - _Offset.y * (1.0 - _ShadowMask2D.Sample(_ShadowMask2DSampler, screenUv).r);
#ifdef LIGHT_NORMALS_2D
                float2 toLight = mul(XENGINE_MATRIX_M, float4(0.0, 0.0, 0.0, 1.0)).xy - input.worldPos.xy;
                float2 slope = lightType < 0.5 ? float2(0.0, 0.0) : toLight / max(length(toLight), 0.0001);
                color *= dot(slope, _LightAxis);
#endif
                return float4(color * shadow, 1.0);
            }
        }
    ENDSLANG
}
