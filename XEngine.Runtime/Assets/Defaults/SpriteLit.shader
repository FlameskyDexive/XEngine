Shader "Default/SpriteLit"

Variants
{
    Variant("HAS_UV")
    Variant("HAS_UV", "HAS_COLORS")
    Variant("GPU_INSTANCING")
    Variant("GPU_INSTANCING", "HAS_UV")
    Variant("GPU_INSTANCING", "HAS_UV", "HAS_COLORS")
}

Properties
{
    _MainTex ("Sprite Texture", Texture2D) = "white"
    _MainColor ("Tint", Color) = (1.0, 1.0, 1.0, 1.0)
    _Tiling ("Tiling", Vector2) = (1.0, 1.0)
    _Offset ("Offset", Vector2) = (0.0, 0.0)
}

Pass "SpriteLit"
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
			out vec4 vColor;

			uniform vec2 _Tiling;
			uniform vec2 _Offset;

			void main()
			{
				gl_Position = TransformClip(vertexPosition);
				vec2 uv = vertexTexCoord0;
#ifdef GPU_INSTANCING
				vec4 uvRect = GetInstanceCustomData();
				if (uvRect.z != 0.0 || uvRect.w != 0.0)
					uv = uv * uvRect.zw + uvRect.xy;
#endif
				texCoord0 = uv * _Tiling + _Offset;
				vColor = GetInstanceColor();
			}
		}

		Fragment
		{
            #include "XEngineCG"

			layout (location = 0) out vec4 fragColor;

			in vec2 texCoord0;
			in vec4 vColor;

			uniform sampler2D _MainTex;
			uniform sampler2D _LightTexture2D;
			uniform vec4 _MainColor;
			uniform float _MainTex_SrgbDecode;

			void main()
			{
				vec4 texSample = texture(_MainTex, texCoord0);
				vec4 tint = vColor * _MainColor;
				vec3 baseColor = XEngineDecodeTextureColor(texSample.rgb, _MainTex_SrgbDecode) * XEngineToWorkingSpace(tint.rgb);
				vec2 screenUv = gl_FragCoord.xy / _ScreenParams.xy;
				vec3 light = texture(_LightTexture2D, screenUv).rgb;
				fragColor = vec4(baseColor * light, texSample.a * tint.a);
			}
		}
	ENDGLSL

	SLANGPROGRAM
		Vertex
		{
			#define XENGINE_STANDARD_INSTANCE_VERTEX
			#include "XEngineCG"

			cbuffer SpriteMaterial : register(b2)
			{
				float2 _Tiling;
				float2 _Offset;
				float4 _MainColor;
				float _MainTex_SrgbDecode;
				float3 _SpritePadding;
			};

			struct VSInput
			{
				float3 vertexPosition : POSITION;
				float2 vertexTexCoord0 : TEXCOORD0;
#ifdef HAS_COLORS
				float4 vertexColor : COLOR0;
#endif
				XENGINE_INSTANCE_ATTRIBUTES
			};

			struct VSOutput
			{
				float4 position : SV_Position;
				float2 texCoord0 : TEXCOORD0;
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
				o.texCoord0 = uv * _Tiling + _Offset;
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
			#include "XEngineCG"

			cbuffer SpriteMaterial : register(b2)
			{
				float2 _Tiling;
				float2 _Offset;
				float4 _MainColor;
				float _MainTex_SrgbDecode;
				float3 _SpritePadding;
			};

			Texture2D _MainTex : register(t0);
			SamplerState _MainTexSampler : register(s0);
			Texture2D _LightTexture2D : register(t1);
			SamplerState _LightTexture2DSampler : register(s1);

			struct PSInput
			{
				float4 position : SV_Position;
				float2 texCoord0 : TEXCOORD0;
				float4 vColor : COLOR0;
			};

			float4 main(PSInput input) : SV_Target
			{
				float4 texSample = _MainTex.Sample(_MainTexSampler, input.texCoord0);
				float4 tint = input.vColor * _MainColor;
				float3 baseColor = XEngineDecodeTextureColor(texSample.rgb, _MainTex_SrgbDecode) * XEngineToWorkingSpace(tint.rgb);
				float2 screenUv = input.position.xy / _ScreenParams.xy;
				float3 light = _LightTexture2D.Sample(_LightTexture2DSampler, screenUv).rgb;
				return float4(baseColor * light, texSample.a * tint.a);
			}
		}
	ENDSLANG
}
