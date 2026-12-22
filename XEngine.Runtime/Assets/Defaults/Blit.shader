Shader "Default/Blit"

Variants
{
}

Properties
{
	_FlipY ("Flip Render Target Y", Float) = 0
	_EncodeSrgb ("Encode RGB as sRGB", Float) = 0
	_ForceOpaqueAlpha ("Force Opaque Alpha", Float) = 0
	_DecodeSrgb ("Decode RGB from sRGB to Linear", Float) = 0
}

Pass "Blit"
{
    Tags { "RenderOrder" = "Opaque" }

    // Rasterizer culling mode
    // A copy must preserve RGB even when post-processing or VFX leave zero alpha.
    Blend Off
    Cull None
    ZTest Off
    ZWrite Off

	GLSLPROGRAM

	Vertex
	{
		layout (location = 0) in vec3 vertexPosition;
		layout (location = 1) in vec2 vertexTexCoord;
		
		out vec2 TexCoords;
		uniform float _FlipY;
		
		void main()
		{
			TexCoords = vec2(vertexTexCoord.x, mix(vertexTexCoord.y, 1.0 - vertexTexCoord.y, _FlipY));
		    gl_Position = vec4(vertexPosition, 1.0);
		}
	}

	Fragment
	{
		layout (location = 0) out vec4 finalColor;
		
		in vec2 TexCoords;

		uniform sampler2D _MainTex;
		uniform float _EncodeSrgb;
		uniform float _ForceOpaqueAlpha;
		uniform float _DecodeSrgb;

		vec3 linearToSrgb(vec3 c)
		{
			vec3 low = 12.92 * c;
			vec3 high = 1.055 * pow(max(c, vec3(0.0)), vec3(1.0 / 2.4)) - vec3(0.055);
			return mix(high, low, lessThanEqual(c, vec3(0.0031308)));
		}

		vec3 srgbToLinear(vec3 c)
		{
			vec3 low = c / 12.92;
			vec3 high = pow(max((c + vec3(0.055)) / 1.055, vec3(0.0)), vec3(2.4));
			return mix(high, low, lessThanEqual(c, vec3(0.04045)));
		}

		void main()
		{
			vec4 color = texture(_MainTex, TexCoords).rgba;
			color.rgb = mix(color.rgb, srgbToLinear(color.rgb), _DecodeSrgb);
			color.rgb = mix(color.rgb, linearToSrgb(color.rgb), _EncodeSrgb);
			color.a = mix(color.a, 1.0, _ForceOpaqueAlpha);
			finalColor = color;
		}
	}

	ENDGLSL

	SLANGPROGRAM

	Vertex
	{
		struct VSInput
		{
			float3 vertexPosition : POSITION;
			float2 vertexTexCoord : TEXCOORD0;
		};

		struct VSOutput
		{
			float4 position : SV_Position;
			float2 TexCoords : TEXCOORD0;
		};

		VSOutput main(VSInput input)
		{
			VSOutput o;
			o.TexCoords = input.vertexTexCoord;
			o.position = float4(input.vertexPosition, 1.0);
			return o;
		}
	}

	Fragment
	{
		cbuffer BlitMaterial : register(b2)
		{
			float _FlipY;
			float _EncodeSrgb;
			float _ForceOpaqueAlpha;
			float _DecodeSrgb;
		};

		struct PSInput
		{
			float4 position : SV_Position;
			float2 TexCoords : TEXCOORD0;
		};

		Texture2D _MainTex : register(t0);
		SamplerState _MainTexSampler : register(s0);

		float3 linearToSrgb(float3 c)
		{
			float3 low = 12.92 * c;
			float3 high = 1.055 * pow(max(c, 0.0), 1.0 / 2.4) - 0.055;
			return lerp(high, low, c <= 0.0031308);
		}

		float3 srgbToLinear(float3 c)
		{
			float3 low = c / 12.92;
			float3 high = pow(max((c + 0.055) / 1.055, 0.0), 2.4);
			return lerp(high, low, c <= 0.04045);
		}

		float4 main(PSInput input) : SV_Target
		{
			float2 uv = float2(input.TexCoords.x, lerp(input.TexCoords.y, 1.0 - input.TexCoords.y, _FlipY));
			float4 color = _MainTex.Sample(_MainTexSampler, uv);
			color.rgb = lerp(color.rgb, srgbToLinear(color.rgb), _DecodeSrgb);
			color.rgb = lerp(color.rgb, linearToSrgb(color.rgb), _EncodeSrgb);
			color.a = lerp(color.a, 1.0, _ForceOpaqueAlpha);
			return color;
		}
	}

	ENDSLANG
}
