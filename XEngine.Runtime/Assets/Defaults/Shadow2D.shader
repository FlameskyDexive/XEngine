Shader "Default/Shadow2D"

Variants
{
    Variant("GPU_INSTANCING", "HAS_UV", "HAS_COLORS", "HAS_NORMALS")
    Variant("GPU_INSTANCING", "HAS_UV", "HAS_COLORS")
}

Pass "Shadow2D"
{
    Tags { "RenderOrder" = "Opaque" }
    Blend Off
    ZTest Off
    ZWrite Off
    Cull Off

    GLSLPROGRAM
        Vertex
        {
            #include "XEngineCG"
            #include "VertexAttributes"
            void main()
            {
                vec4 pair = mix(GetInstanceCustomData(), GetInstanceColor(), vertexTexCoord0.y);
                vec2 p = mix(pair.xy, pair.zw, vertexTexCoord0.x);
                gl_Position = XENGINE_MATRIX_VP * vec4(p, 0.0, 1.0);
            }
        }
        Fragment
        {
            layout (location = 0) out vec4 fragColor;
            void main() { fragColor = vec4(0.0, 0.0, 0.0, 1.0); }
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
                float2 uv : TEXCOORD0;
                XENGINE_INSTANCE_ATTRIBUTES
            };
            float4 main(VSInput input) : SV_Position
            {
                XENGINE_SETUP_INSTANCE(input);
                float4 pair = lerp(GetInstanceCustomData(), GetInstanceColor(), input.uv.y);
                float2 p = lerp(pair.xy, pair.zw, input.uv.x);
                return mul(XENGINE_MATRIX_VP, float4(p, 0.0, 1.0));
            }
        }
        Fragment
        {
            float4 main() : SV_Target { return float4(0.0, 0.0, 0.0, 1.0); }
        }
    ENDSLANG
}
