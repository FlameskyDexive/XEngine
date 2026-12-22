Shader "Editor/MeshPreviewUvLayout"
Variants { Variant("HAS_COLORS") }
Properties { _LayoutView ("UV Center and Half Span", Vector4) = (0.5, 0.5, 1.0, 1.0) }

Pass "UV Layout"
{
    Tags { "RenderOrder" = "Transparent" }
    Cull None
    Blend Alpha
    ZTest Always
    ZWrite Off

    GLSLPROGRAM
        Vertex
        {
            #include "VertexAttributes"
            uniform vec4 _LayoutView;
            out vec4 lineColor;
            void main()
            {
                gl_Position = vec4((vertexPosition.xy - _LayoutView.xy) / _LayoutView.zw, 0.5, 1.0);
                lineColor = vertexColor;
            }
        }
        Fragment
        {
            in vec4 lineColor;
            layout(location = 0) out vec4 color;
            void main() { color = lineColor; }
        }
    ENDGLSL

    SLANGPROGRAM
        Vertex
        {
            cbuffer MaterialProperties : register(b2, space0) { float4 _LayoutView; };
            struct VSInput
            {
                float3 position : POSITION;
#ifdef HAS_COLORS
                float4 color : COLOR0;
#endif
            };
            struct VSOutput { float4 position : SV_Position; float4 color : COLOR0; };
            VSOutput main(VSInput input)
            {
                VSOutput output;
                output.position = float4((input.position.xy - _LayoutView.xy) / _LayoutView.zw, .5, 1.0);
                output.color = float4(1.0, 1.0, 1.0, 1.0);
#ifdef HAS_COLORS
                output.color = input.color;
#endif
                return output;
            }
        }
        Fragment
        {
            float4 main(float4 color : COLOR0) : SV_Target { return color; }
        }
    ENDSLANG
}
