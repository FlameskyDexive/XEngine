Shader "UI/Effect"

Variants
{
    Variant("HAS_UV")
    Variant("HAS_COLORS")
    Variant("HAS_UV", "HAS_COLORS")
    Variant("HAS_UV", "HAS_UV2", "HAS_COLORS")
}

Properties
{
    _MainTex ("Texture", Texture2D) = "white"
    _MainColor ("Tint", Color) = (1.0, 1.0, 1.0, 1.0)
    _Tiling ("Tiling", Vector2) = (1.0, 1.0)
    _Offset ("Offset", Vector2) = (0.0, 0.0)
    _EffectColor ("Effect Color", Color) = (1.0, 1.0, 1.0, 1.0)
    _TexelSize ("Texel Size", Vector4) = (0.001953125, 0.001953125, 512.0, 512.0)
    _ToneMode ("Tone Mode", Float) = 0.0
    _ToneIntensity ("Tone Intensity", Float) = 0.0
    _ColorMode ("Color Mode", Float) = 0.0
    _ColorIntensity ("Color Intensity", Float) = 0.0
    _BlurIntensity ("Blur Intensity", Float) = 0.0
    _TransitionMode ("Transition Mode", Float) = 0.0
    _TransitionProgress ("Transition Progress", Float) = 0.0
    _TransitionSoftness ("Transition Softness", Float) = 0.1
    _AlphaClip ("Alpha Clip Threshold", Float) = 0.0
}

Pass "UIEffect"
{
    Tags { "RenderOrder" = "UI" }

    Blend {
        Src SrcAlpha
        Dst OneMinusSrcAlpha
        SrcAlpha One
        DstAlpha OneMinusSrcAlpha
        Mode Add
    }
    ZTest Off
    ZWrite Off
    Cull Off

    GLSLPROGRAM
		Vertex
		{
            #include "XEngineCG"
            #include "VertexAttributes"

			out vec2 texCoord0;
			out vec3 worldPos;
			out vec4 vColor;

			uniform vec2 _Tiling;
			uniform vec2 _Offset;

			void main()
			{
				gl_Position = TransformClip(vertexPosition);
				texCoord0 = vertexTexCoord0 * _Tiling + _Offset;
				worldPos = TransformPosition(vertexPosition);
				vColor = GetInstanceColor();
			}
		}

		Fragment
		{
            #include "XEngineCG"
            #include "Lighting"

			layout (location = 0) out vec4 fragColor;

			in vec2 texCoord0;
			in vec3 worldPos;
			in vec4 vColor;

			uniform sampler2D _MainTex;
			uniform float _MainTex_SrgbDecode;
			uniform vec4 _MainColor;
			uniform vec4 _EffectColor;
			uniform vec4 _TexelSize;
			uniform float _ToneMode;
			uniform float _ToneIntensity;
			uniform float _ColorMode;
			uniform float _ColorIntensity;
			uniform float _BlurIntensity;
			uniform float _TransitionMode;
			uniform float _TransitionProgress;
			uniform float _TransitionSoftness;
			uniform float _AlphaClip;

			uniform mat4 _ClipToLocal;
			uniform vec4 _ClipRect;
			uniform float _ClipRadius;
			uniform float _ClipSoftness;
			uniform float _ClipEnable;

			uniform mat4 _ClipToLocal2;
			uniform vec4 _ClipRect2;
			uniform float _ClipRadius2;
			uniform float _ClipSoftness2;
			uniform float _ClipEnable2;

			float evalClip(vec3 worldPosition, mat4 clipToLocal, vec4 clipRect, float clipRadius, float clipSoftness)
			{
				vec2 p = (clipToLocal * vec4(worldPosition, 1.0)).xy;
				vec2 c = (clipRect.xy + clipRect.zw) * 0.5;
				vec2 e = (clipRect.zw - clipRect.xy) * 0.5 - vec2(clipRadius);
				vec2 d = abs(p - c) - e;
				float dist = length(max(d, vec2(0.0))) + min(max(d.x, d.y), 0.0) - clipRadius;
				float soft = max(clipSoftness, max(fwidth(dist), 1e-4));
				return clamp(0.5 - dist / soft, 0.0, 1.0);
			}

			float uiClipCoverage(vec3 worldPosition)
			{
				float cov = 1.0;
				if (_ClipEnable >= 0.5)
					cov *= evalClip(worldPosition, _ClipToLocal, _ClipRect, _ClipRadius, _ClipSoftness);
				if (_ClipEnable2 >= 0.5)
					cov *= evalClip(worldPosition, _ClipToLocal2, _ClipRect2, _ClipRadius2, _ClipSoftness2);
				return cov;
			}

			float hash21(vec2 p)
			{
				p = fract(p * vec2(123.34, 456.21));
				p += dot(p, p + 45.32);
				return fract(p.x * p.y);
			}

			vec4 sampleWithBlur(vec2 uv)
			{
				if (_BlurIntensity <= 0.001)
					return texture(_MainTex, uv);
				vec2 stepUv = _TexelSize.xy * _BlurIntensity * 2.5;
				vec4 c = texture(_MainTex, uv) * 0.40;
				c += texture(_MainTex, uv + vec2( stepUv.x,  0.0)) * 0.15;
				c += texture(_MainTex, uv + vec2(-stepUv.x,  0.0)) * 0.15;
				c += texture(_MainTex, uv + vec2( 0.0,  stepUv.y)) * 0.15;
				c += texture(_MainTex, uv + vec2( 0.0, -stepUv.y)) * 0.15;
				return c;
			}

			vec3 applyTone(vec3 rgb, float mode, float intensity)
			{
				float t = clamp(intensity, 0.0, 1.0);
				if (mode < 0.5 || t <= 0.0001)
					return rgb;
				float luma = dot(rgb, vec3(0.2126, 0.7152, 0.0722));
				if (mode < 1.5)
					return mix(rgb, vec3(luma), t);
				if (mode < 2.5)
				{
					vec3 sepia = vec3(luma * 1.07, luma * 0.74, luma * 0.43);
					return mix(rgb, sepia, t);
				}
				if (mode < 3.5)
					return mix(rgb, vec3(1.0) - rgb, t);
				float retro = floor(luma * 4.0) * 0.25;
				return mix(rgb, vec3(retro * 0.85, retro, retro * 0.65), t);
			}

			vec3 applyColorFilter(vec3 rgb, vec3 fxColor, float mode, float intensity)
			{
				float t = clamp(intensity, 0.0, 1.0);
				if (mode < 0.5 || t <= 0.0001)
					return rgb;
				if (mode < 1.5)
					return mix(rgb, rgb * fxColor, t);
				if (mode < 2.5)
					return mix(rgb, fxColor, t);
				if (mode < 3.5)
					return rgb + fxColor * t;
				return max(rgb - fxColor * t, vec3(0.0));
			}

			void main()
			{
				vec4 texSample = sampleWithBlur(texCoord0);
				vec4 tint = vColor * _MainColor;
				vec3 rgb = XEngineDecodeTextureColor(texSample.rgb, _MainTex_SrgbDecode) * XEngineToWorkingSpace(tint.rgb);
				float a = texSample.a * tint.a;

				rgb = applyTone(rgb, _ToneMode, _ToneIntensity);
				rgb = applyColorFilter(rgb, XEngineToWorkingSpace(_EffectColor.rgb), _ColorMode, _ColorIntensity);

				if (_TransitionMode >= 0.5)
				{
					float prog = clamp(_TransitionProgress, 0.0, 1.0);
					if (_TransitionMode < 1.5)
					{
						a *= (1.0 - prog);
					}
					else
					{
						float n = hash21(floor(texCoord0 * 64.0));
						float soft = max(_TransitionSoftness, 0.001);
						float edge = smoothstep(prog - soft, prog + soft, n);
						a *= edge;
					}
				}

				if (_AlphaClip > 0.0001 && a < _AlphaClip)
					discard;
				float clipCov = uiClipCoverage(worldPos);
				fragColor = vec4(rgb, a * clipCov);
			}
		}
	ENDGLSL

	SLANGPROGRAM
		Vertex
		{
			#include "XEngineCG"

			cbuffer UIEffectMaterial : register(b2)
			{
				float2 _Tiling;
				float2 _Offset;
				float4 _MainColor;
				float4 _EffectColor;
				float4 _TexelSize;
				float4x4 _ClipToLocal;
				float4 _ClipRect;
				float _ClipRadius;
				float _ClipSoftness;
				float _ClipEnable;
				float _MainTex_SrgbDecode;
				float4x4 _ClipToLocal2;
				float4 _ClipRect2;
				float _ClipRadius2;
				float _ClipSoftness2;
				float _ClipEnable2;
				float _ToneMode;
				float _ToneIntensity;
				float _ColorMode;
				float _ColorIntensity;
				float _BlurIntensity;
				float _TransitionMode;
				float _TransitionProgress;
				float _TransitionSoftness;
				float _AlphaClip;
				float3 _UiEffectPadding;
			};

			struct VSInput
			{
				float3 vertexPosition : POSITION;
				float2 vertexTexCoord0 : TEXCOORD0;
				float4 vertexColor : COLOR0;
			};

			struct VSOutput
			{
				float4 position : SV_Position;
				float2 texCoord0 : TEXCOORD0;
				float3 worldPos : TEXCOORD1;
				float4 vColor : COLOR0;
			};

			VSOutput main(VSInput input)
			{
				VSOutput o;
				o.position = TransformClip(input.vertexPosition);
				o.texCoord0 = input.vertexTexCoord0 * _Tiling + _Offset;
				o.worldPos = TransformPosition(input.vertexPosition);
				o.vColor = input.vertexColor;
				return o;
			}
		}

		Fragment
		{
			#include "XEngineCG"

			cbuffer UIEffectMaterial : register(b2)
			{
				float2 _Tiling;
				float2 _Offset;
				float4 _MainColor;
				float4 _EffectColor;
				float4 _TexelSize;
				float4x4 _ClipToLocal;
				float4 _ClipRect;
				float _ClipRadius;
				float _ClipSoftness;
				float _ClipEnable;
				float _MainTex_SrgbDecode;
				float4x4 _ClipToLocal2;
				float4 _ClipRect2;
				float _ClipRadius2;
				float _ClipSoftness2;
				float _ClipEnable2;
				float _ToneMode;
				float _ToneIntensity;
				float _ColorMode;
				float _ColorIntensity;
				float _BlurIntensity;
				float _TransitionMode;
				float _TransitionProgress;
				float _TransitionSoftness;
				float _AlphaClip;
				float3 _UiEffectPadding;
			};

			Texture2D _MainTex : register(t0);
			SamplerState _MainTexSampler : register(s0);

			struct PSInput
			{
				float4 position : SV_Position;
				float2 texCoord0 : TEXCOORD0;
				float3 worldPos : TEXCOORD1;
				float4 vColor : COLOR0;
			};

			float evalClip(float3 worldPosition, float4x4 clipToLocal, float4 clipRect, float clipRadius, float clipSoftness)
			{
				float2 p = mul(clipToLocal, float4(worldPosition, 1.0)).xy;
				float2 c = (clipRect.xy + clipRect.zw) * 0.5;
				float2 e = (clipRect.zw - clipRect.xy) * 0.5 - clipRadius.xx;
				float2 d = abs(p - c) - e;
				float dist = length(max(d, 0.0.xx)) + min(max(d.x, d.y), 0.0) - clipRadius;
				float distWidth = abs(ddx(dist)) + abs(ddy(dist));
				float soft = max(clipSoftness, max(distWidth, 1e-4));
				return saturate(0.5 - dist / soft);
			}

			float uiClipCoverage(float3 worldPosition)
			{
				float cov = 1.0;
				if (_ClipEnable >= 0.5)
					cov *= evalClip(worldPosition, _ClipToLocal, _ClipRect, _ClipRadius, _ClipSoftness);
				if (_ClipEnable2 >= 0.5)
					cov *= evalClip(worldPosition, _ClipToLocal2, _ClipRect2, _ClipRadius2, _ClipSoftness2);
				return cov;
			}

			float hash21(float2 p)
			{
				p = frac(p * float2(123.34, 456.21));
				p += dot(p, p + 45.32);
				return frac(p.x * p.y);
			}

			float4 sampleWithBlur(float2 uv)
			{
				if (_BlurIntensity <= 0.001)
					return _MainTex.Sample(_MainTexSampler, uv);
				float2 stepUv = _TexelSize.xy * _BlurIntensity * 2.5;
				float4 c = _MainTex.Sample(_MainTexSampler, uv) * 0.40;
				c += _MainTex.Sample(_MainTexSampler, uv + float2( stepUv.x,  0.0)) * 0.15;
				c += _MainTex.Sample(_MainTexSampler, uv + float2(-stepUv.x,  0.0)) * 0.15;
				c += _MainTex.Sample(_MainTexSampler, uv + float2( 0.0,  stepUv.y)) * 0.15;
				c += _MainTex.Sample(_MainTexSampler, uv + float2( 0.0, -stepUv.y)) * 0.15;
				return c;
			}

			float3 applyTone(float3 rgb, float mode, float intensity)
			{
				float t = saturate(intensity);
				if (mode < 0.5 || t <= 0.0001)
					return rgb;
				float luma = dot(rgb, float3(0.2126, 0.7152, 0.0722));
				if (mode < 1.5)
					return lerp(rgb, float3(luma, luma, luma), t);
				if (mode < 2.5)
				{
					float3 sepia = float3(luma * 1.07, luma * 0.74, luma * 0.43);
					return lerp(rgb, sepia, t);
				}
				if (mode < 3.5)
					return lerp(rgb, float3(1.0, 1.0, 1.0) - rgb, t);
				float retro = floor(luma * 4.0) * 0.25;
				return lerp(rgb, float3(retro * 0.85, retro, retro * 0.65), t);
			}

			float3 applyColorFilter(float3 rgb, float3 fxColor, float mode, float intensity)
			{
				float t = saturate(intensity);
				if (mode < 0.5 || t <= 0.0001)
					return rgb;
				if (mode < 1.5)
					return lerp(rgb, rgb * fxColor, t);
				if (mode < 2.5)
					return lerp(rgb, fxColor, t);
				if (mode < 3.5)
					return rgb + fxColor * t;
				return max(rgb - fxColor * t, float3(0.0, 0.0, 0.0));
			}

			float4 main(PSInput input) : SV_Target
			{
				float4 texSample = sampleWithBlur(input.texCoord0);
				float4 tint = input.vColor * _MainColor;
				float3 rgb = XEngineDecodeTextureColor(texSample.rgb, _MainTex_SrgbDecode) * XEngineToWorkingSpace(tint.rgb);
				float a = texSample.a * tint.a;

				rgb = applyTone(rgb, _ToneMode, _ToneIntensity);
				rgb = applyColorFilter(rgb, XEngineToWorkingSpace(_EffectColor.rgb), _ColorMode, _ColorIntensity);

				if (_TransitionMode >= 0.5)
				{
					float prog = saturate(_TransitionProgress);
					if (_TransitionMode < 1.5)
					{
						a *= (1.0 - prog);
					}
					else
					{
						float n = hash21(floor(input.texCoord0 * 64.0));
						float soft = max(_TransitionSoftness, 0.001);
						float edge = smoothstep(prog - soft, prog + soft, n);
						a *= edge;
					}
				}

				if (_AlphaClip > 0.0001 && a < _AlphaClip)
					discard;
				float clipCov = uiClipCoverage(input.worldPos);
				return float4(rgb, a * clipCov);
			}
		}
	ENDSLANG
}
