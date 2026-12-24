Shader "Hudmesh/SpriteTop"

Variants
{
    Variant("HAS_UV")
    Variant("HAS_COLORS")
    Variant("HAS_UV", "HAS_COLORS")
}

Properties
{
    _MainTex ("Sprite Texture", Texture2D) = "white"
    _MainColor ("Tint", Color) = (1.0, 1.0, 1.0, 1.0)
    _Tiling ("Tiling", Vector2) = (1.0, 1.0)
    _Offset ("Offset", Vector2) = (0.0, 0.0)
}

// World-space HUD sprite, always drawn on top (ZTest Off) — the port of UnityHUD's
// Unlit/HUDSprite. Straight alpha sampling without scene gamma/fog so the HUD art
// reads exactly as authored. The occluded variant (Hudmesh/SpriteOccluded) tests
// against scene depth instead.
Pass "HudSpriteTop"
{
    Tags { "RenderOrder" = "Transparent" }

    Blend Alpha
    ZTest Off
    ZWrite Off
    Cull Off

    GLSLPROGRAM
		Vertex
		{
            #include "XEngineCG"
            #include "VertexAttributes"

			out vec2 texCoord0;
			out vec4 vColor;

			uniform vec2 _Tiling;
			uniform vec2 _Offset;

			void main()
			{
				gl_Position = TransformClip(vertexPosition);
				texCoord0 = vertexTexCoord0 * _Tiling + _Offset;
				vColor = GetInstanceColor();
			}
		}

		Fragment
		{
            #include "XEngineCG"
            #include "Lighting"

			layout (location = 0) out vec4 fragColor;

			in vec2 texCoord0;
			in vec4 vColor;

			uniform sampler2D _MainTex;
			uniform vec4 _MainColor;

			void main()
			{
				vec4 tex = texture(_MainTex, texCoord0);
				vec4 tint = vColor * _MainColor;
				fragColor = vec4(XEngineToWorkingSpace(tex.rgb) * XEngineToWorkingSpace(tint.rgb), tex.a * tint.a);
			}
		}
	ENDGLSL

	SLANGPROGRAM
		Vertex
		{
			#include "XEngineCG"

			cbuffer UnlitMaterial : register(b2)
			{
				float2 _Tiling;
				float2 _Offset;
				float4 _MainColor;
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
				float4 vColor : COLOR0;
			};

			VSOutput main(VSInput input)
			{
				VSOutput o;
				o.position = TransformClip(input.vertexPosition);
				o.texCoord0 = input.vertexTexCoord0 * _Tiling + _Offset;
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

			cbuffer UnlitMaterial : register(b2)
			{
				float2 _Tiling;
				float2 _Offset;
				float4 _MainColor;
			};

			Texture2D _MainTex : register(t0);
			SamplerState _MainTexSampler : register(s0);

			struct PSInput
			{
				float4 position : SV_Position;
				float2 texCoord0 : TEXCOORD0;
				float4 vColor : COLOR0;
			};

			float4 main(PSInput input) : SV_Target
			{
				float4 tex = _MainTex.Sample(_MainTexSampler, input.texCoord0);
				float4 tint = input.vColor * _MainColor;
				return float4(XEngineToWorkingSpace(tex.rgb) * XEngineToWorkingSpace(tint.rgb), tex.a * tint.a);
			}
		}
	ENDSLANG
}
