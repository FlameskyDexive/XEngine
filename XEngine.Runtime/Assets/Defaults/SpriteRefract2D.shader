Shader "Default/SpriteRefract2D"

Variants
{
    Variant("HAS_UV")
    Variant("HAS_UV", "HAS_COLORS")
    Variant("HAS_UV", "HAS_NORMALS")
    Variant("HAS_UV", "HAS_COLORS", "HAS_NORMALS")
    Variant("GPU_INSTANCING")
    Variant("GPU_INSTANCING", "HAS_UV")
    Variant("GPU_INSTANCING", "HAS_UV", "HAS_COLORS")
    Variant("GPU_INSTANCING", "HAS_UV", "HAS_NORMALS")
    Variant("GPU_INSTANCING", "HAS_UV", "HAS_COLORS", "HAS_NORMALS")
}

Properties
{
    _MainTex ("Main Texture", Texture2D) = "white"
    _MainColor ("Tint", Color) = (1.0, 1.0, 1.0, 1.0)
    _MainTexScrollX ("Main Scroll X", Float) = 0.0
    _MainTexScrollY ("Main Scroll Y", Float) = 0.0
    _MainTexScaleX ("Main Scale X", Float) = 1.0
    _MainTexScaleY ("Main Scale Y", Float) = 1.0
    _Refraction ("Refraction Strength", Float) = 1.0
    _LitAmount ("Diffuse Lighting Amount", Float) = 0.0

    _DistortionMap ("Distortion Map 1", Texture2D) = "white"
    _DispScrollSpeedX1 ("Scroll Speed X 1", Float) = 0.0
    _DispScrollSpeedY1 ("Scroll Speed Y 1", Float) = -0.25
    _DistortionScaleX ("Scale X 1", Float) = 1.0
    _DistortionScaleY ("Scale Y 1", Float) = 1.0
    _DistortionPower ("Power 1", Float) = 0.08

    _DistortionMap2 ("Distortion Map 2", Texture2D) = "white"
    _DispScrollSpeedX2 ("Scroll Speed X 2", Float) = 0.0
    _DispScrollSpeedY2 ("Scroll Speed Y 2", Float) = -0.25
    _DistortionScaleX2 ("Scale X 2", Float) = 1.0
    _DistortionScaleY2 ("Scale Y 2", Float) = 1.0
    _DistortionPower2 ("Power 2", Float) = 0.0

    _DistortionMap3 ("Distortion Map 3", Texture2D) = "white"
    _DispScrollSpeedX3 ("Scroll Speed X 3", Float) = 0.0
    _DispScrollSpeedY3 ("Scroll Speed Y 3", Float) = -0.25
    _DistortionScaleX3 ("Scale X 3", Float) = 1.0
    _DistortionScaleY3 ("Scale Y 3", Float) = 1.0
    _DistortionPower3 ("Power 3", Float) = 0.0

    _DistortionMap4 ("Distortion Map 4", Texture2D) = "white"
    _DispScrollSpeedX4 ("Scroll Speed X 4", Float) = 0.0
    _DispScrollSpeedY4 ("Scroll Speed Y 4", Float) = -0.25
    _DistortionScaleX4 ("Scale X 4", Float) = 1.0
    _DistortionScaleY4 ("Scale Y 4", Float) = 1.0
    _DistortionPower4 ("Power 4", Float) = 0.0
}

Pass "SpriteRefract2D"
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
            out vec3 worldNormal;
            out vec4 vColor;

            void main()
            {
                gl_Position = TransformClip(vertexPosition);
                vec2 uv = vertexTexCoord0;
#ifdef GPU_INSTANCING
                vec4 uvRect = GetInstanceCustomData();
                if (uvRect.z != 0.0 || uvRect.w != 0.0)
                    uv = uv * uvRect.zw + uvRect.xy;
#endif
                texCoord0 = uv;
                worldPos = TransformPosition(vertexPosition);
#ifdef HAS_NORMALS
                vec3 localN = vertexNormal;
#else
                vec3 localN = vec3(0.0, 0.0, -1.0);
#endif
                vec3 n = TransformDirection(localN);
                float nLen = length(n);
                worldNormal = nLen > 1e-5 ? (n / nLen) : vec3(0.0, 0.0, -1.0);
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
            in vec3 worldNormal;
            in vec4 vColor;

            uniform sampler2D _MainTex;
            uniform sampler2D _DistortionMap;
            uniform sampler2D _DistortionMap2;
            uniform sampler2D _DistortionMap3;
            uniform sampler2D _DistortionMap4;

            uniform vec4 _MainColor;
            uniform float _MainTex_SrgbDecode;
            uniform float _MainTexScrollX;
            uniform float _MainTexScrollY;
            uniform float _MainTexScaleX;
            uniform float _MainTexScaleY;
            uniform float _Refraction;
            uniform float _LitAmount;

            uniform float _DispScrollSpeedX1;
            uniform float _DispScrollSpeedY1;
            uniform float _DistortionScaleX;
            uniform float _DistortionScaleY;
            uniform float _DistortionPower;

            uniform float _DispScrollSpeedX2;
            uniform float _DispScrollSpeedY2;
            uniform float _DistortionScaleX2;
            uniform float _DistortionScaleY2;
            uniform float _DistortionPower2;

            uniform float _DispScrollSpeedX3;
            uniform float _DispScrollSpeedY3;
            uniform float _DistortionScaleX3;
            uniform float _DistortionScaleY3;
            uniform float _DistortionPower3;

            uniform float _DispScrollSpeedX4;
            uniform float _DispScrollSpeedY4;
            uniform float _DistortionScaleX4;
            uniform float _DistortionScaleY4;
            uniform float _DistortionPower4;

            void main()
            {
                float t = _Time.y;
                vec2 disp = vec2(0.0);
                if (abs(_DistortionPower) > 1e-5)
                {
                    vec2 uv1 = texCoord0 * vec2(_DistortionScaleX, _DistortionScaleY) + vec2(_DispScrollSpeedX1, _DispScrollSpeedY1) * t;
                    disp += texture(_DistortionMap, uv1).xy * _DistortionPower - vec2(_DistortionPower * 0.5);
                }
                if (abs(_DistortionPower2) > 1e-5)
                {
                    vec2 uv2 = texCoord0 * vec2(_DistortionScaleX2, _DistortionScaleY2) + vec2(_DispScrollSpeedX2, _DispScrollSpeedY2) * t;
                    disp += texture(_DistortionMap2, uv2).xy * _DistortionPower2 - vec2(_DistortionPower2 * 0.5);
                }
                if (abs(_DistortionPower3) > 1e-5)
                {
                    vec2 uv3 = texCoord0 * vec2(_DistortionScaleX3, _DistortionScaleY3) + vec2(_DispScrollSpeedX3, _DispScrollSpeedY3) * t;
                    disp += texture(_DistortionMap3, uv3).xy * _DistortionPower3 - vec2(_DistortionPower3 * 0.5);
                }
                if (abs(_DistortionPower4) > 1e-5)
                {
                    vec2 uv4 = texCoord0 * vec2(_DistortionScaleX4, _DistortionScaleY4) + vec2(_DispScrollSpeedX4, _DispScrollSpeedY4) * t;
                    disp += texture(_DistortionMap4, uv4).xy * _DistortionPower4 - vec2(_DistortionPower4 * 0.5);
                }

                vec2 mainUv = texCoord0 * vec2(_MainTexScaleX, _MainTexScaleY)
                            + disp * _Refraction
                            + vec2(_MainTexScrollX, _MainTexScrollY);

                vec4 texSample = texture(_MainTex, mainUv);
                vec4 tint = vColor * _MainColor;
                vec3 albedo = XEngineDecodeTextureColor(texSample.rgb, _MainTex_SrgbDecode) * XEngineToWorkingSpace(tint.rgb);
                vec3 color = albedo;
                if (_LitAmount > 0.001)
                {
                    vec3 lit = albedo * CalculateLambertLighting(worldPos, normalize(worldNormal));
                    color = mix(albedo, lit, clamp(_LitAmount, 0.0, 1.0));
                }
                color = ApplyFog(color, worldPos);
                fragColor = vec4(color, texSample.a * tint.a);
            }
        }
    ENDGLSL

    SLANGPROGRAM
        Vertex
        {
            #define XENGINE_STANDARD_INSTANCE_VERTEX
            #include "XEngineCG"

            struct VSInput
            {
                float3 vertexPosition : POSITION;
                float2 vertexTexCoord0 : TEXCOORD0;
#ifdef HAS_NORMALS
                float3 vertexNormal : NORMAL;
#endif
#ifdef HAS_COLORS
                float4 vertexColor : COLOR0;
#endif
                XENGINE_INSTANCE_ATTRIBUTES
            };

            struct VSOutput
            {
                float4 position : SV_Position;
                float2 texCoord0 : TEXCOORD0;
                float3 worldPos : TEXCOORD1;
                float3 worldNormal : TEXCOORD2;
                float4 vColor : COLOR0;
            };

            VSOutput main(VSInput input)
            {
                XENGINE_SETUP_INSTANCE(input);
                VSOutput o;
                o.position = TransformClip(input.vertexPosition);
                float2 uv = input.vertexTexCoord0;
#ifdef GPU_INSTANCING
                float4 uvRect = GetInstanceCustomData();
                if (uvRect.z != 0.0 || uvRect.w != 0.0)
                    uv = uv * uvRect.zw + uvRect.xy;
#endif
                o.texCoord0 = uv;
                o.worldPos = TransformPosition(input.vertexPosition);
#ifdef HAS_NORMALS
                float3 localN = input.vertexNormal;
#else
                float3 localN = float3(0.0, 0.0, -1.0);
#endif
                float3 n = TransformDirection(localN);
                float nLen = length(n);
                o.worldNormal = nLen > 1e-5 ? (n / nLen) : float3(0.0, 0.0, -1.0);
#ifdef HAS_COLORS
                float4 meshColor = input.vertexColor;
#else
                float4 meshColor = float4(1.0, 1.0, 1.0, 1.0);
#endif
                o.vColor = meshColor * GetInstanceColor();
                return o;
            }
        }

        Fragment
        {
            #include "ShaderLibrary/LightCookie"
            #include "StandardLighting"

            cbuffer SpriteRefract2DParams : register(b2)
            {
                float4 _MainColor;
                float _MainTexScrollX;
                float _MainTexScrollY;
                float _MainTexScaleX;
                float _MainTexScaleY;
                float _Refraction;
                float _LitAmount;
                float _MainTex_SrgbDecode;
                float _PadRef0;

                float _DispScrollSpeedX1;
                float _DispScrollSpeedY1;
                float _DistortionScaleX;
                float _DistortionScaleY;
                float _DistortionPower;
                float _DispScrollSpeedX2;
                float _DispScrollSpeedY2;
                float _DistortionScaleX2;
                float _DistortionScaleY2;
                float _DistortionPower2;
                float _DispScrollSpeedX3;
                float _DispScrollSpeedY3;
                float _DistortionScaleX3;
                float _DistortionScaleY3;
                float _DistortionPower3;
                float _DispScrollSpeedX4;
                float _DispScrollSpeedY4;
                float _DistortionScaleX4;
                float _DistortionScaleY4;
                float _DistortionPower4;
            };

            Texture2D _MainTex : register(t0);
            SamplerState _MainTexSampler : register(s0);
            Texture2D _DistortionMap : register(t1);
            SamplerState _DistortionMapSampler : register(s1);
            Texture2D _DistortionMap2 : register(t2);
            SamplerState _DistortionMap2Sampler : register(s2);
            Texture2D _DistortionMap3 : register(t3);
            SamplerState _DistortionMap3Sampler : register(s3);
            Texture2D _DistortionMap4 : register(t9);
            SamplerState _DistortionMap4Sampler : register(s9);

            struct PSInput
            {
                float4 position : SV_Position;
                float2 texCoord0 : TEXCOORD0;
                float3 worldPos : TEXCOORD1;
                float3 worldNormal : TEXCOORD2;
                float4 vColor : COLOR0;
            };

            float4 main(PSInput input) : SV_Target
            {
                float t = _Time.y;
                float2 disp = float2(0.0, 0.0);
                if (abs(_DistortionPower) > 1e-5)
                {
                    float2 uv1 = input.texCoord0 * float2(_DistortionScaleX, _DistortionScaleY) + float2(_DispScrollSpeedX1, _DispScrollSpeedY1) * t;
                    disp += _DistortionMap.Sample(_DistortionMapSampler, uv1).xy * _DistortionPower - float2(_DistortionPower * 0.5, _DistortionPower * 0.5);
                }
                if (abs(_DistortionPower2) > 1e-5)
                {
                    float2 uv2 = input.texCoord0 * float2(_DistortionScaleX2, _DistortionScaleY2) + float2(_DispScrollSpeedX2, _DispScrollSpeedY2) * t;
                    disp += _DistortionMap2.Sample(_DistortionMap2Sampler, uv2).xy * _DistortionPower2 - float2(_DistortionPower2 * 0.5, _DistortionPower2 * 0.5);
                }
                if (abs(_DistortionPower3) > 1e-5)
                {
                    float2 uv3 = input.texCoord0 * float2(_DistortionScaleX3, _DistortionScaleY3) + float2(_DispScrollSpeedX3, _DispScrollSpeedY3) * t;
                    disp += _DistortionMap3.Sample(_DistortionMap3Sampler, uv3).xy * _DistortionPower3 - float2(_DistortionPower3 * 0.5, _DistortionPower3 * 0.5);
                }
                if (abs(_DistortionPower4) > 1e-5)
                {
                    float2 uv4 = input.texCoord0 * float2(_DistortionScaleX4, _DistortionScaleY4) + float2(_DispScrollSpeedX4, _DispScrollSpeedY4) * t;
                    disp += _DistortionMap4.Sample(_DistortionMap4Sampler, uv4).xy * _DistortionPower4 - float2(_DistortionPower4 * 0.5, _DistortionPower4 * 0.5);
                }

                float2 mainUv = input.texCoord0 * float2(_MainTexScaleX, _MainTexScaleY)
                              + disp * _Refraction
                              + float2(_MainTexScrollX, _MainTexScrollY);

                float4 texSample = _MainTex.Sample(_MainTexSampler, mainUv);
                float4 tint = input.vColor * _MainColor;
                float3 albedo = XEngineDecodeTextureColor(texSample.rgb, _MainTex_SrgbDecode) * XEngineToWorkingSpace(tint.rgb);
                float3 color = albedo;
                if (_LitAmount > 0.001)
                {
                    float3 lit = albedo * StandardCalculateLambertLighting(input.worldPos, normalize(input.worldNormal));
                    color = lerp(albedo, lit, saturate(_LitAmount));
                }
                color = StandardApplyFog(color, input.worldPos);
                return float4(color, texSample.a * tint.a);
            }
        }
    ENDSLANG
}
