Shader "Editor/MeshPreviewUv"

Variants
{
    Variant("HAS_UV")
    Variant("HAS_UV2")
    Variant("HAS_UV", "HAS_UV2")
}
Properties
{
    _UVChannel ("UV Channel", Float) = 0.0
    _CheckerDensity ("Checker Density", Float) = 10.0
}

Pass "UV Checker"
{
    Tags { "RenderOrder" = "Opaque" }
    Cull Back
    Blend Off
    ZTest LEqual
    ZWrite On

    GLSLPROGRAM
        Vertex
        {
            #include "XEngineCG"
            #include "VertexAttributes"
            uniform float _UVChannel;
            out vec2 previewUv;
            void main()
            {
                gl_Position = TransformClip(vertexPosition);
                previewUv = _UVChannel < 0.5 ? vertexTexCoord0 : vertexTexCoord1;
            }
        }
        Fragment
        {
            uniform float _CheckerDensity;
            in vec2 previewUv;
            layout(location = 0) out vec4 color;
            void main()
            {
                vec2 p = previewUv * (_CheckerDensity * 2.0);
                vec2 w = max(fwidth(p), vec2(0.0001));
                vec2 a = abs(fract((p + 0.5 * w) * 0.5) - 0.5) * 2.0;
                vec2 b = abs(fract((p - 0.5 * w) * 0.5) - 0.5) * 2.0;
                vec2 cell = (a - b) / w;
                float checker = clamp(0.5 - 0.5 * cell.x * cell.y, 0.0, 1.0);
                color = vec4(vec3(mix(0.25, 0.6, checker)), 1.0);
            }
        }
    ENDGLSL

    SLANGPROGRAM
        Vertex
        {
            #include "XEngineCG"
            cbuffer MaterialProperties : register(b2, space0) { float _UVChannel; float _CheckerDensity; };
            struct VSInput
            {
                float3 position : POSITION;
#ifdef HAS_UV
                float2 uv0 : TEXCOORD0;
#endif
#ifdef HAS_UV2
                float2 uv1 : TEXCOORD1;
#endif
            };
            struct VSOutput { float4 position : SV_Position; float2 uv : TEXCOORD0; };
            VSOutput main(VSInput input)
            {
                VSOutput output;
                output.position = TransformClip(input.position);
                output.uv = float2(0.0, 0.0);
#ifdef HAS_UV
                if (_UVChannel < 0.5) output.uv = input.uv0;
#endif
#ifdef HAS_UV2
                if (_UVChannel > 0.5) output.uv = input.uv1;
#endif
                return output;
            }
        }
        Fragment
        {
            cbuffer MaterialProperties : register(b2, space0) { float _UVChannel; float _CheckerDensity; };
            float4 main(float2 uv : TEXCOORD0) : SV_Target
            {
                float2 p = uv * (_CheckerDensity * 2.0);
                float2 w = max(fwidth(p), float2(0.0001, 0.0001));
                float2 a = abs(frac((p + 0.5 * w) * 0.5) - 0.5) * 2.0;
                float2 b = abs(frac((p - 0.5 * w) * 0.5) - 0.5) * 2.0;
                float2 cell = (a - b) / w;
                float checker = saturate(0.5 - 0.5 * cell.x * cell.y);
                return float4(lerp(0.25, 0.6, checker).xxx, 1.0);
            }
        }
    ENDSLANG
}
