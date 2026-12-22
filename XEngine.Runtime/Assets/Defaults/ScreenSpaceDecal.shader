Shader "Default/ScreenSpaceDecal"

Variants
{
}

Properties
{
    _MainTex ("Texture", Texture2D) = "white"
    _MainColor ("Tint", Color) = (1.0, 1.0, 1.0, 1.0)
    _Opacity ("Opacity", Float) = 1.0
    _NormalFade ("Normal Angle Fade", Range(0.0, 1.0)) = 0.2
    _UvScaleOffset ("UV Scale & Offset", Vector4) = (1.0, 1.0, 0.0, 0.0)
    _DecalRenderingLayers ("Rendering Layers", Int) = 255
}

Pass "ScreenSpaceDecal"
{
    Tags { "RenderOrder" = "Transparent" }
    Blend Alpha
    Cull Front
    ZWrite Off
    ZTest Greater

    GLSLPROGRAM

    Vertex
    {
        #include "XEngineCG"
        #include "VertexAttributes"

        void main()
        {
            gl_Position = TransformClip(vertexPosition);
        }
    }

    Fragment
    {
        #include "XEngineCG"

        uniform sampler2D _MainTex;
        uniform sampler2D _CameraDepthTexture;
        uniform sampler2D _CameraNormalsTexture;
        uniform vec4 _MainColor;
        uniform float _Opacity;
        uniform float _NormalFade;
        uniform vec4 _UvScaleOffset;
        uniform int _DecalRenderingLayers;

        layout(location = 0) out vec4 fragColor;

        void main()
        {
            vec2 uv = gl_FragCoord.xy / _ScreenParams.xy;
            float rawDepth = texture(_CameraDepthTexture, uv).r;
            if (rawDepth >= 1.0)
                discard;

            vec4 clip = vec4(uv * 2.0 - 1.0, rawDepth * 2.0 - 1.0, 1.0);
            vec4 world = XENGINE_MATRIX_I_VP * clip;
            world.xyz /= world.w;

            vec3 local = (xengine_WorldToObject * vec4(world.xyz, 1.0)).xyz;
            if (any(greaterThan(abs(local), vec3(0.5))))
                discard;

            vec4 normalSample = texture(_CameraNormalsTexture, uv);
            int objectLayers = int(normalSample.a * 255.0 + 0.5);
            if ((_DecalRenderingLayers & objectLayers) == 0)
                discard;

            float normalAtten = 1.0;
            if (_NormalFade > 0.001)
            {
                vec3 surfaceNormal = normalize(normalSample.rgb * 2.0 - 1.0);
                vec3 projectorAxis = normalize(xengine_ObjectToWorld[1].xyz);
                float align = abs(dot(surfaceNormal, projectorAxis));
                normalAtten = smoothstep(0.0, _NormalFade, align);
            }

            vec2 scale = (abs(_UvScaleOffset.x) > 1e-4 || abs(_UvScaleOffset.y) > 1e-4) ? _UvScaleOffset.xy : vec2(1.0);
            vec2 decalUv = (local.xz + 0.5) * scale + _UvScaleOffset.zw;
            vec4 albedo = texture(_MainTex, decalUv) * _MainColor;
            albedo.a *= _Opacity * normalAtten;
            if (albedo.a < 0.001)
                discard;
            fragColor = albedo;
        }
    }

    ENDGLSL

    SLANGPROGRAM
    Vertex
    {
        #include "XEngineCG"

        cbuffer ScreenSpaceDecalPS : register(b2)
        {
            int _DecalRenderingLayers;
            float _Opacity;
            float _NormalFade;
            float _DecalPadding;
            float4 _MainColor;
            float4 _UvScaleOffset;
        };

        struct VSInput
        {
            float3 vertexPosition : POSITION;
        };

        struct VSOutput
        {
            float4 position : SV_Position;
        };

        VSOutput main(VSInput input)
        {
            VSOutput o;
            o.position = TransformClip(input.vertexPosition);
            return o;
        }
    }

    Fragment
    {
        #include "XEngineCG"

        cbuffer ScreenSpaceDecalPS : register(b2)
        {
            int _DecalRenderingLayers;
            float _Opacity;
            float _NormalFade;
            float _DecalPadding;
            float4 _MainColor;
            float4 _UvScaleOffset;
        };

        Texture2D _MainTex : register(t0);
        SamplerState _MainTexSampler : register(s0);
        Texture2D _CameraDepthTexture : register(t1);
        SamplerState _CameraDepthSampler : register(s1);
        Texture2D _CameraNormalsTexture : register(t2);
        SamplerState _CameraNormalsSampler : register(s2);

        struct PSInput
        {
            float4 position : SV_Position;
        };

        float4 main(PSInput input) : SV_Target
        {
            float2 uv = input.position.xy / _ScreenParams.xy;
            float rawDepth = _CameraDepthTexture.Sample(_CameraDepthSampler, uv).r;
            if (rawDepth >= 1.0)
                discard;

            float4 clip = float4(uv * 2.0 - 1.0, rawDepth * 2.0 - 1.0, 1.0);
            float4 world = mul(XENGINE_MATRIX_I_VP, clip);
            world.xyz /= world.w;

            float3 local = mul(xengine_WorldToObject, float4(world.xyz, 1.0)).xyz;
            if (any(abs(local) > 0.5))
                discard;

            float4 normalSample = _CameraNormalsTexture.Sample(_CameraNormalsSampler, uv);
            int objectLayers = (int)(normalSample.a * 255.0 + 0.5);
            if ((_DecalRenderingLayers & objectLayers) == 0)
                discard;

            float normalAtten = 1.0;
            if (_NormalFade > 0.001)
            {
                float3 surfaceNormal = normalize(normalSample.rgb * 2.0 - 1.0);
                float3 projectorAxis = normalize(mul((float3x3)xengine_ObjectToWorld, float3(0.0, 1.0, 0.0)));
                float align = abs(dot(surfaceNormal, projectorAxis));
                normalAtten = smoothstep(0.0, _NormalFade, align);
            }

            float2 scale = (abs(_UvScaleOffset.x) > 1e-4 || abs(_UvScaleOffset.y) > 1e-4) ? _UvScaleOffset.xy : float2(1.0, 1.0);
            float2 decalUv = (local.xz + 0.5) * scale + _UvScaleOffset.zw;
            float4 albedo = _MainTex.Sample(_MainTexSampler, decalUv) * _MainColor;
            albedo.a *= _Opacity * normalAtten;
            if (albedo.a < 0.001)
                discard;
            return albedo;
        }
    }
    ENDSLANG
}
