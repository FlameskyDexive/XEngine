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
    [NoScaleOffset] _NormalMap ("Normal Map", Texture2D) = "normal"
    _NormalStrength ("Normal Strength", Range(0.0, 4.0)) = 1.0
    [NoScaleOffset] _EmissionMap ("Emission Map", Texture2D) = "black"
    _EmissionColor ("Emission Color", Color) = (1.0, 1.0, 1.0, 1.0)
    _EmissionIntensity ("Emission Intensity", Float) = 1.0
    [NoScaleOffset] _MaskMap ("Mask (Light, Emission, Normal, Opacity)", Texture2D) = "white"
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
			out vec2 worldXY;
			out vec4 vColor;

			uniform vec2 _Tiling;
			uniform vec2 _Offset;

			void main()
			{
				gl_Position = TransformClip(vertexPosition);
				worldXY = TransformPosition(vertexPosition).xy;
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
			in vec2 worldXY;
			in vec4 vColor;

			uniform sampler2D _MainTex;
			uniform sampler2D _LightTexture2D;
			uniform vec4 _MainColor;
			uniform float _MainTex_SrgbDecode;
			uniform float _EmissionMap_SrgbDecode;
			uniform float _NormalStrength;
			uniform float _EmissionIntensity;
			uniform vec4 _EmissionColor;
			uniform vec4 _SpriteMaps;
			uniform sampler2D _NormalMap;
			uniform sampler2D _EmissionMap;
			uniform sampler2D _MaskMap;
			uniform sampler2D _LightDirectionX2D;
			uniform sampler2D _LightDirectionY2D;

			void main()
			{
				vec4 texSample = texture(_MainTex, texCoord0);
				vec4 tint = vColor * _MainColor;
				vec3 baseColor = XEngineDecodeTextureColor(texSample.rgb, _MainTex_SrgbDecode) * XEngineToWorkingSpace(tint.rgb);
				vec2 screenUv = gl_FragCoord.xy / _ScreenParams.xy;
				vec3 light = texture(_LightTexture2D, screenUv).rgb;
				vec4 mask = _SpriteMaps.z > 0.5 ? texture(_MaskMap, texCoord0) : vec4(1.0);
				if (_SpriteMaps.x > 0.5)
				{
					vec2 du = dFdx(texCoord0), dv = dFdy(texCoord0);
					vec2 dx = dFdx(worldXY), dy = dFdy(worldXY);
					float handed = sign(du.x * dv.y - du.y * dv.x);
					vec2 tangent = handed * (dx * dv.y - dy * du.y);
					vec2 bitangent = handed * (dy * du.x - dx * dv.x);
					tangent /= max(length(tangent), 1e-12);
					bitangent /= max(length(bitangent), 1e-12);
					vec3 n = texture(_NormalMap, texCoord0).xyz * 2.0 - 1.0;
					n.xy *= _NormalStrength * mask.b;
					n.z = max(n.z, 0.001);
					n = normalize(n);
					vec2 tilt = tangent * n.x + bitangent * n.y;
					// Bound each light's gain in [0,2]. The accumulated slopes have
                    // unit length per lamp, so opposing lamps cannot subtract energy.
                    // Global illumination contributes to the intercept only.
                    tilt /= max(n.z, length(tilt));
                    light = max(vec3(0.0, 0.0, 0.0), light
                        + texture(_LightDirectionX2D, screenUv).rgb * tilt.x
						+ texture(_LightDirectionY2D, screenUv).rgb * tilt.y);
				}
				vec3 emission = vec3(0.0);
				if (_SpriteMaps.y > 0.5)
					emission = XEngineDecodeTextureColor(texture(_EmissionMap, texCoord0).rgb, _EmissionMap_SrgbDecode)
						* XEngineToWorkingSpace(_EmissionColor.rgb) * _EmissionIntensity;
				fragColor = vec4(baseColor * light * mask.r + emission * mask.g, texSample.a * tint.a * mask.a);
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
				float _EmissionMap_SrgbDecode;
				float _NormalStrength;
				float _EmissionIntensity;
				float4 _EmissionColor;
				float4 _SpriteMaps;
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
				float2 worldXY : TEXCOORD1;
				float4 vColor : COLOR0;
			};

			VSOutput main(VSInput input)
			{
				XENGINE_SETUP_INSTANCE(input);
				VSOutput o;
				o.position = TransformClip(input.vertexPosition);
				o.worldXY = TransformPosition(input.vertexPosition).xy;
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
				float _EmissionMap_SrgbDecode;
				float _NormalStrength;
				float _EmissionIntensity;
				float4 _EmissionColor;
				float4 _SpriteMaps;
			};

			Texture2D _MainTex : register(t0);
			SamplerState _MainTexSampler : register(s0);
			Texture2D _LightTexture2D : register(t1);
			SamplerState _LightTexture2DSampler : register(s1);
			Texture2D _NormalMap : register(t2);
			SamplerState _NormalMapSampler : register(s2);
			Texture2D _EmissionMap : register(t3);
			SamplerState _EmissionMapSampler : register(s3);
			Texture2D _MaskMap : register(t4);
			SamplerState _MaskMapSampler : register(s4);
			Texture2D _LightDirectionX2D : register(t5);
			SamplerState _LightDirectionX2DSampler : register(s5);
			Texture2D _LightDirectionY2D : register(t6);
			SamplerState _LightDirectionY2DSampler : register(s6);

			struct PSInput
			{
				float4 position : SV_Position;
				float2 texCoord0 : TEXCOORD0;
				float2 worldXY : TEXCOORD1;
				float4 vColor : COLOR0;
			};

			float4 main(PSInput input) : SV_Target
			{
				float4 texSample = _MainTex.Sample(_MainTexSampler, input.texCoord0);
				float4 tint = input.vColor * _MainColor;
				float3 baseColor = XEngineDecodeTextureColor(texSample.rgb, _MainTex_SrgbDecode) * XEngineToWorkingSpace(tint.rgb);
				float2 screenUv = input.position.xy / _ScreenParams.xy;
				float3 light = _LightTexture2D.Sample(_LightTexture2DSampler, screenUv).rgb;
				float4 mask = _SpriteMaps.z > 0.5 ? _MaskMap.Sample(_MaskMapSampler, input.texCoord0) : float4(1.0, 1.0, 1.0, 1.0);
				if (_SpriteMaps.x > 0.5)
				{
					float2 du = ddx(input.texCoord0), dv = ddy(input.texCoord0);
					float2 dx = ddx(input.worldXY), dy = ddy(input.worldXY);
					float handed = sign(du.x * dv.y - du.y * dv.x);
					float2 tangent = handed * (dx * dv.y - dy * du.y);
					float2 bitangent = handed * (dy * du.x - dx * dv.x);
					tangent /= max(length(tangent), 1e-12);
					bitangent /= max(length(bitangent), 1e-12);
					float3 n = _NormalMap.Sample(_NormalMapSampler, input.texCoord0).xyz * 2.0 - 1.0;
					n.xy *= _NormalStrength * mask.b;
					n.z = max(n.z, 0.001);
					n = normalize(n);
					float2 tilt = tangent * n.x + bitangent * n.y;
					// Bound each light's gain in [0,2]. The accumulated slopes have
                    // unit length per lamp, so opposing lamps cannot subtract energy.
                    // Global illumination contributes to the intercept only.
                    tilt /= max(n.z, length(tilt));
                    light = max(float3(0.0, 0.0, 0.0), light
                        + _LightDirectionX2D.Sample(_LightDirectionX2DSampler, screenUv).rgb * tilt.x
						+ _LightDirectionY2D.Sample(_LightDirectionY2DSampler, screenUv).rgb * tilt.y);
				}
				float3 emission = float3(0.0, 0.0, 0.0);
				if (_SpriteMaps.y > 0.5)
					emission = XEngineDecodeTextureColor(_EmissionMap.Sample(_EmissionMapSampler, input.texCoord0).rgb, _EmissionMap_SrgbDecode)
						* XEngineToWorkingSpace(_EmissionColor.rgb) * _EmissionIntensity;
				return float4(baseColor * light * mask.r + emission * mask.g, texSample.a * tint.a * mask.a);
			}
		}
	ENDSLANG
}
