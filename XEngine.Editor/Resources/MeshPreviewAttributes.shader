Shader "Editor/MeshPreviewAttributes"

Variants
{
    Variant("HAS_NORMALS")
    Variant("HAS_TANGENTS")
    Variant("HAS_COLORS")
    Variant("HAS_NORMALS", "HAS_TANGENTS")
    Variant("HAS_NORMALS", "HAS_COLORS")
    Variant("HAS_TANGENTS", "HAS_COLORS")
    Variant("HAS_NORMALS", "HAS_TANGENTS", "HAS_COLORS")
}
Properties { _PreviewMode ("Preview Mode", Float) = 1.0 }

Pass "Attributes"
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
            uniform float _PreviewMode;
            out vec3 attributeColor;
            vec3 PreviewDirectionColor(vec3 direction)
            {
                float lengthSquared = dot(direction, direction);
                vec3 unitDirection = lengthSquared > 0.0 ? direction * inversesqrt(lengthSquared) : vec3(0.0);
                return unitDirection * 0.5 + 0.5;
            }
            void main()
            {
                gl_Position = TransformClip(vertexPosition);
                attributeColor = vertexColor.rgb;
                // Object-space diagnostic values, independent of camera and preview lights.
                if (_PreviewMode > 1.5 && _PreviewMode < 2.5)
                    attributeColor = PreviewDirectionColor(vertexNormal);
                else if (_PreviewMode > 2.5)
                    attributeColor = PreviewDirectionColor(vertexTangent.xyz);
            }
        }
        Fragment
        {
            in vec3 attributeColor;
            layout(location = 0) out vec4 color;
            void main() { color = vec4(attributeColor, 1.0); }
        }
    ENDGLSL

    SLANGPROGRAM
        Vertex
        {
            #include "XEngineCG"
            cbuffer MaterialProperties { float _PreviewMode; };
            float3 PreviewDirectionColor(float3 direction)
            {
                float lengthSquared = dot(direction, direction);
                float3 unitDirection = lengthSquared > 0.0 ? direction * rsqrt(lengthSquared) : float3(0.0, 0.0, 0.0);
                return unitDirection * 0.5 + 0.5;
            }
            struct VSInput
            {
                float3 position : POSITION;
#ifdef HAS_NORMALS
                float3 normal : NORMAL;
#endif
#ifdef HAS_TANGENTS
                float4 tangent : TANGENT;
#endif
#ifdef HAS_COLORS
                float4 color : COLOR0;
#endif
            };
            struct VSOutput
            {
                float4 position : SV_Position;
                float3 attributeColor : COLOR0;
            };
            VSOutput main(VSInput input)
            {
                VSOutput output;
                output.position = TransformClip(input.position);
                output.attributeColor = float3(1.0, 1.0, 1.0);
#ifdef HAS_COLORS
                output.attributeColor = input.color.rgb;
#endif
#ifdef HAS_NORMALS
                if (_PreviewMode > 1.5 && _PreviewMode < 2.5)
                    output.attributeColor = PreviewDirectionColor(input.normal);
#endif
#ifdef HAS_TANGENTS
                if (_PreviewMode > 2.5)
                    output.attributeColor = PreviewDirectionColor(input.tangent.xyz);
#endif
                return output;
            }
        }
        Fragment
        {
            // Match the vertex stage's complete varying layout for DXIL linkage.
            struct VSOutput
            {
                float4 position : SV_Position;
                float3 attributeColor : COLOR0;
            };
            float4 main(VSOutput input) : SV_Target
            { return float4(input.attributeColor, 1.0); }
        }
    ENDSLANG
}
