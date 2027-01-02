Shader "Default/CameraMotion"

Variants
{
}

Properties
{
}

Pass "CameraMotion"
{
    Tags { "RenderOrder" = "Opaque" }
    Blend Off
    Cull None
    ZTest Off
    ZWrite Off

    // The prepass stored depth with jitter. Reconstruct one homogeneous
    // position, then project it with both unjittered camera transforms.
    // This gives the same velocity as the MRT prepass on static geometry.
    GLSLPROGRAM
    Vertex
    {
        layout (location = 0) in vec3 vertexPosition;
        out vec2 clipXY;
        void main()
        {
            clipXY = vertexPosition.xy;
            gl_Position = vec4(vertexPosition, 1.0);
        }
    }
    Fragment
    {
        #include "XEngineCG"
        layout (location = 0) out vec4 motion;
        in vec2 clipXY;
        uniform sampler2D _CameraDepthTexture;
        void main()
        {
            float d = texelFetch(_CameraDepthTexture, ivec2(gl_FragCoord.xy), 0).r;
            vec4 p = XENGINE_MATRIX_I_VP * vec4(clipXY, d * 2.0 - 1.0, 1.0);
            vec4 a = XENGINE_MATRIX_VP_NONJITTERED * p;
            vec4 b = XENGINE_MATRIX_VP_PREVIOUS * p;
            vec2 v = d < 1.0 && min(a.w, b.w) > 0.00001
                ? 0.5 * (a.xy / a.w - b.xy / b.w) : vec2(0.0);
            motion = vec4(v, 1.0, 0.0);
        }
    }
    ENDGLSL

    SLANGPROGRAM
    Vertex
    {
        struct Input
        {
            float3 vertexPosition : POSITION;
            float2 vertexTexCoord : TEXCOORD0;
        };
        struct Output
        {
            float4 position : SV_Position;
            float2 clipXY : TEXCOORD0;
        };
        Output main(Input input)
        {
            Output o;
            o.position = float4(input.vertexPosition, 1.0);
            o.clipXY = input.vertexPosition.xy;
            return o;
        }
    }
    Fragment
    {
        #include "XEngineCG"
        struct Input
        {
            float4 position : SV_Position;
            float2 clipXY : TEXCOORD0;
        };
        Texture2D _CameraDepthTexture : register(t0);
        SamplerState _CameraDepthSampler : register(s0);

        float4 main(Input input) : SV_Target
        {
            // Viewport orientation can differ from the clip-space Y axis.
            float2 uv = input.clipXY * 0.5 + 0.5;
            if (ddy(uv.y) < 0.0) uv.y = 1.0 - uv.y;
            float d = _CameraDepthTexture.SampleLevel(_CameraDepthSampler, uv, 0).r;
            // The Slang device projection already maps depth into [0,1].
            float4 p = mul(XENGINE_MATRIX_I_VP, float4(input.clipXY, d, 1.0));
            float4 a = mul(XENGINE_MATRIX_VP_NONJITTERED, p);
            float4 b = mul(XENGINE_MATRIX_VP_PREVIOUS, p);
            float2 v = d < 1.0 && min(a.w, b.w) > 0.00001
                ? 0.5 * (a.xy / a.w - b.xy / b.w) : float2(0.0, 0.0);
            return float4(v, 1.0, 0.0);
        }
    }
    ENDSLANG
}