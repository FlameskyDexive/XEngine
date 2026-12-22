Shader "Editor/MeshPreviewWireframe"

Variants { }
Properties { }

Pass "Wireframe"
{
    Tags { "RenderOrder" = "Transparent" }
    Cull None
    Blend Alpha
    ZTest LEqual
    ZWrite Off

    GLSLPROGRAM
        Vertex
        {
            #include "XEngineCG"
            #include "VertexAttributes"
            void main()
            {
                gl_Position = TransformClip(vertexPosition);
                gl_Position.z -= gl_Position.w * 0.00001;
            }
        }
        Fragment
        {
            layout(location = 0) out vec4 color;
            void main() { color = vec4(0.0, 0.0, 0.0, 0.3); }
        }
    ENDGLSL

    SLANGPROGRAM
        Vertex
        {
            #include "XEngineCG"
            struct VSInput { float3 position : POSITION; };
            struct VSOutput { float4 position : SV_Position; };
            VSOutput main(VSInput input)
            {
                VSOutput output;
                output.position = TransformClip(input.position);
                output.position.z -= output.position.w * 0.00001;
                return output;
            }
        }
        Fragment
        {
            float4 main() : SV_Target { return float4(0.0, 0.0, 0.0, 0.3); }
        }
    ENDSLANG
}
