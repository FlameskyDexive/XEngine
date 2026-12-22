Shader "UI/PMA"

Variants
{
    Variant("HAS_UV")
    Variant("HAS_COLORS")
    Variant("HAS_UV", "HAS_COLORS")
    Variant("HAS_UV", "HAS_UV2", "HAS_COLORS")
}

Properties
{
    _MainTex ("Texture (PMA)", Texture2D) = "white"
    _MainColor ("Tint", Color) = (1.0, 1.0, 1.0, 1.0)
    _Tiling ("Tiling", Vector2) = (1.0, 1.0)
    _Offset ("Offset", Vector2) = (0.0, 0.0)
    _Grayscale ("Grayscale Amount", Float) = 0.0
    _AlphaClip ("Alpha Clip Threshold", Float) = 0.0
}

Pass "UIPMA"
{
    Tags { "RenderOrder" = "UI" }

    Blend {
        Src One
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
			uniform float _Grayscale;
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

			void main()
			{
				vec4 texSample = texture(_MainTex, texCoord0);
				vec3 pmaRgb = _MainTex_SrgbDecode > 0.5
					? XEnginePmaToWorkingSpace(texSample.rgb, texSample.a)
					: texSample.rgb;
				vec4 tint = vColor * _MainColor;
				vec3 rgb = pmaRgb * XEngineToWorkingSpace(tint.rgb) * tint.a;
				float a = texSample.a * tint.a;
				if (_AlphaClip > 0.0001 && a < _AlphaClip)
					discard;
				if (_Grayscale > 0.0001)
				{
					float luma = dot(rgb, vec3(0.2126, 0.7152, 0.0722));
					rgb = mix(rgb, vec3(luma), clamp(_Grayscale, 0.0, 1.0));
				}
				float clipCov = uiClipCoverage(worldPos);
				fragColor = vec4(rgb * clipCov, a * clipCov);
			}
		}
	ENDGLSL

	SLANGPROGRAM
		Vertex
		{
			#include "XEngineCG"

			cbuffer DefaultUIMaterial : register(b2)
			{
				float2 _Tiling;
				float2 _Offset;
				float4 _MainColor;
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
				float _Grayscale;
				float _AlphaClip;
				float3 _UiExtraPadding;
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

			cbuffer DefaultUIMaterial : register(b2)
			{
				float2 _Tiling;
				float2 _Offset;
				float4 _MainColor;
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
				float _Grayscale;
				float _AlphaClip;
				float3 _UiExtraPadding;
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

			float4 main(PSInput input) : SV_Target
			{
				float4 texSample = _MainTex.Sample(_MainTexSampler, input.texCoord0);
				float3 pmaRgb = _MainTex_SrgbDecode > 0.5
					? XEnginePmaToWorkingSpace(texSample.rgb, texSample.a)
					: texSample.rgb;
				float4 tint = input.vColor * _MainColor;
				float3 rgb = pmaRgb * XEngineToWorkingSpace(tint.rgb) * tint.a;
				float a = texSample.a * tint.a;
				if (_AlphaClip > 0.0001 && a < _AlphaClip)
					discard;
				if (_Grayscale > 0.0001)
				{
					float luma = dot(rgb, float3(0.2126, 0.7152, 0.0722));
					rgb = lerp(rgb, float3(luma, luma, luma), saturate(_Grayscale));
				}
				float clipCov = uiClipCoverage(input.worldPos);
				return float4(rgb * clipCov, a * clipCov);
			}
		}
	ENDSLANG
}
