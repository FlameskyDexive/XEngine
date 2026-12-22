Shader "Default/DefaultText"

Variants
{
    Variant("HAS_UV")
    Variant("HAS_COLORS")
    Variant("HAS_UV", "HAS_COLORS")
    Variant("HAS_UV", "HAS_UV2", "HAS_COLORS")
}

Properties
{
    _MainTex ("SDF Atlas", Texture2D) = "white"
    _MainColor ("Tint", Color) = (1.0, 1.0, 1.0, 1.0)
    _Tiling ("Tiling", Vector2) = (1.0, 1.0)
    _Offset ("Offset", Vector2) = (0.0, 0.0)
    _OutlineColor ("Outline Color", Color) = (0.0, 0.0, 0.0, 1.0)
    _OutlineWidth ("Outline Width", Float) = 0.0
    _UnderlayColor ("Underlay Color", Color) = (0.0, 0.0, 0.0, 0.65)
    _UnderlayOffset ("Underlay Offset", Vector2) = (0.0, 0.0)
    _UnderlaySoftness ("Underlay Softness", Float) = 0.0
    _GlowColor ("Glow Color", Color) = (1.0, 0.85, 0.35, 1.0)
    _GlowPower ("Glow Power", Float) = 0.0
    _AlphaClip ("Alpha Clip Threshold", Float) = 0.0
}

Pass "DefaultText"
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

			uniform sampler2D _MainTex;   // single-channel SDF replicated across RGB(A)
			uniform vec4 _MainColor;
			uniform vec4 _OutlineColor;
			uniform float _OutlineWidth;
			uniform vec4 _UnderlayColor;
			uniform vec2 _UnderlayOffset;
			uniform float _UnderlaySoftness;
			uniform vec4 _GlowColor;
			uniform float _GlowPower;
			uniform float _AlphaClip;

			// Per-item rounded-rect clip (RectMask) with 2-level nested intersection.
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

			// Reconstruct sharp, resolution-independent coverage from the distance field.
			const float sdfPxRange = 4.0;
			float sdfScreenPxRange(vec2 uv) {
				vec2 unitRange = vec2(sdfPxRange) / vec2(textureSize(_MainTex, 0));
				vec2 screenTexSize = vec2(1.0) / max(fwidth(uv), vec2(1e-6));
				return max(0.5 * dot(unitRange, screenTexSize), 1.0);
			}

			// Linear-space compositing shifts perceived glyph edges (light-on-dark bloats,
			// dark-on-light washes out). Match UI.shader's luminance-driven coverage gamma.
			float textCoverageGamma(float coverage, vec3 srgbColor)
			{
				if (_ColorSpaceParams.x > 0.5) return coverage;
				float l = dot(clamp(srgbColor, vec3(0.0), vec3(1.0)), vec3(0.2126, 0.7152, 0.0722));
				float exponent = pow(1.5, l * 2.0 - 1.0);
				return pow(clamp(coverage, 0.0, 1.0), exponent);
			}

			void main()
			{
				vec4 rawFace = vColor * _MainColor;
				vec4 faceCol = vec4(XEngineToWorkingSpace(rawFace.rgb), rawFace.a);

				// Direct pixel-grid coverage mode (Scribe encodes UV + 2.0 for <= 32px UI glyphs):
				// sample analytical area coverage 1:1 without SDF downsampling blur.
				if (texCoord0.x >= 2.0)
				{
					vec2 covUv = texCoord0 - vec2(2.0);
					float cov = texture(_MainTex, covUv).r;
					float faceAlpha = textCoverageGamma(cov, rawFace.rgb);
					float outAlpha = faceCol.a * faceAlpha * uiClipCoverage(worldPos);
					if (_AlphaClip > 0.0001 && outAlpha < _AlphaClip)
						discard;
					fragColor = vec4(faceCol.rgb, outAlpha);
					return;
				}

				float pxRange = sdfScreenPxRange(texCoord0);
				float sd = texture(_MainTex, texCoord0).r;
				float faceAlpha = textCoverageGamma(clamp(pxRange * (sd - 0.5) + 0.5, 0.0, 1.0), rawFace.rgb);
				vec4 result = vec4(faceCol.rgb, faceCol.a * faceAlpha);

				// Optional SDF Outline (0 = disabled)
				if (_OutlineWidth > 0.0001)
				{
					float outlineHalf = clamp(_OutlineWidth, 0.0, 0.45);
					float outerAlpha = clamp(pxRange * (sd - (0.5 - outlineHalf)) + 0.5, 0.0, 1.0);
					vec3 outlineRgb = XEngineToWorkingSpace(_OutlineColor.rgb);
					vec3 rgb = mix(outlineRgb, faceCol.rgb, faceAlpha);
					float alpha = max(faceCol.a * faceAlpha, _OutlineColor.a * outerAlpha);
					result = vec4(rgb, alpha);
				}

				// Optional SDF Underlay drop-shadow
				if (dot(_UnderlayOffset, _UnderlayOffset) > 1e-8 || _UnderlaySoftness > 0.0001)
				{
					float shadowSd = texture(_MainTex, texCoord0 - _UnderlayOffset).r;
					float soft = max(_UnderlaySoftness, 1.0 / max(pxRange, 1.0));
					float shadowAlpha = smoothstep(0.5 - soft, 0.5 + soft, shadowSd) * _UnderlayColor.a * faceCol.a;
					vec3 underRgb = XEngineToWorkingSpace(_UnderlayColor.rgb);
					float outA = result.a + shadowAlpha * (1.0 - result.a);
					vec3 outRgb = outA > 1e-5 ? (result.rgb * result.a + underRgb * shadowAlpha * (1.0 - result.a)) / outA : result.rgb;
					result = vec4(outRgb, outA);
				}

				// Optional SDF Glow halo
				if (_GlowPower > 0.0001)
				{
					float glow = smoothstep(0.15, 0.52, sd) * (1.0 - faceAlpha) * _GlowPower;
					result.rgb += XEngineToWorkingSpace(_GlowColor.rgb) * glow;
					result.a = max(result.a, clamp(glow * _GlowColor.a, 0.0, 1.0));
				}

				float outAlpha = result.a * uiClipCoverage(worldPos);
				if (_AlphaClip > 0.0001 && outAlpha < _AlphaClip)
					discard;
				fragColor = vec4(result.rgb, outAlpha);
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
				float _AlphaClip;
				float4x4 _ClipToLocal2;
				float4 _ClipRect2;
				float _ClipRadius2;
				float _ClipSoftness2;
				float _ClipEnable2;
				float _ClipPadding2;
				float4 _OutlineColor;
				float4 _UnderlayColor;
				float4 _GlowColor;
				float2 _UnderlayOffset;
				float _OutlineWidth;
				float _UnderlaySoftness;
				float _GlowPower;
				float3 _SdfPadding;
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
				float _AlphaClip;
				float4x4 _ClipToLocal2;
				float4 _ClipRect2;
				float _ClipRadius2;
				float _ClipSoftness2;
				float _ClipEnable2;
				float _ClipPadding2;
				float4 _OutlineColor;
				float4 _UnderlayColor;
				float4 _GlowColor;
				float2 _UnderlayOffset;
				float _OutlineWidth;
				float _UnderlaySoftness;
				float _GlowPower;
				float3 _SdfPadding;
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

			static const float sdfPxRange = 4.0;
			float sdfScreenPxRange(float2 uv)
			{
				uint width;
				uint height;
				_MainTex.GetDimensions(width, height);
				float2 unitRange = float2(sdfPxRange, sdfPxRange) / float2(width, height);
				float2 uvWidth = max(abs(ddx(uv)) + abs(ddy(uv)), float2(1e-6, 1e-6));
				float2 screenTexSize = float2(1.0, 1.0) / uvWidth;
				return max(0.5 * dot(unitRange, screenTexSize), 1.0);
			}

			float textCoverageGamma(float coverage, float3 srgbColor)
			{
				if (_ColorSpaceParams.x > 0.5) return coverage;
				float l = dot(saturate(srgbColor), float3(0.2126, 0.7152, 0.0722));
				float exponent = pow(1.5, l * 2.0 - 1.0);
				return pow(saturate(coverage), exponent);
			}

			float4 main(PSInput input) : SV_Target
			{
				float4 rawFace = input.vColor * _MainColor;
				float4 faceCol = float4(XEngineToWorkingSpace(rawFace.rgb), rawFace.a);

				if (input.texCoord0.x >= 2.0)
				{
					float2 covUv = input.texCoord0 - float2(2.0, 2.0);
					float cov = _MainTex.Sample(_MainTexSampler, covUv).r;
					float faceAlpha = textCoverageGamma(cov, rawFace.rgb);
					float outAlpha = faceCol.a * faceAlpha * uiClipCoverage(input.worldPos);
					if (_AlphaClip > 0.0001 && outAlpha < _AlphaClip)
						discard;
					return float4(faceCol.rgb, outAlpha);
				}

				float pxRange = sdfScreenPxRange(input.texCoord0);
				float sd = _MainTex.Sample(_MainTexSampler, input.texCoord0).r;
				float faceAlpha = textCoverageGamma(saturate(pxRange * (sd - 0.5) + 0.5), rawFace.rgb);
				float4 result = float4(faceCol.rgb, faceCol.a * faceAlpha);

				if (_OutlineWidth > 0.0001)
				{
					float outlineHalf = clamp(_OutlineWidth, 0.0, 0.45);
					float outerAlpha = saturate(pxRange * (sd - (0.5 - outlineHalf)) + 0.5);
					float3 outlineRgb = XEngineToWorkingSpace(_OutlineColor.rgb);
					float3 rgb = lerp(outlineRgb, faceCol.rgb, faceAlpha);
					float alpha = max(faceCol.a * faceAlpha, _OutlineColor.a * outerAlpha);
					result = float4(rgb, alpha);
				}

				if (dot(_UnderlayOffset, _UnderlayOffset) > 1e-8 || _UnderlaySoftness > 0.0001)
				{
					float shadowSd = _MainTex.Sample(_MainTexSampler, input.texCoord0 - _UnderlayOffset).r;
					float soft = max(_UnderlaySoftness, 1.0 / max(pxRange, 1.0));
					float shadowAlpha = smoothstep(0.5 - soft, 0.5 + soft, shadowSd) * _UnderlayColor.a * faceCol.a;
					float3 underRgb = XEngineToWorkingSpace(_UnderlayColor.rgb);
					float outA = result.a + shadowAlpha * (1.0 - result.a);
					float3 outRgb = outA > 1e-5 ? (result.rgb * result.a + underRgb * shadowAlpha * (1.0 - result.a)) / outA : result.rgb;
					result = float4(outRgb, outA);
				}

				if (_GlowPower > 0.0001)
				{
					float glow = smoothstep(0.15, 0.52, sd) * (1.0 - faceAlpha) * _GlowPower;
					result.rgb += XEngineToWorkingSpace(_GlowColor.rgb) * glow;
					result.a = max(result.a, saturate(glow * _GlowColor.a));
				}

				float outAlpha = result.a * uiClipCoverage(input.worldPos);
				if (_AlphaClip > 0.0001 && outAlpha < _AlphaClip)
					discard;
				return float4(result.rgb, outAlpha);
			}
		}
	ENDSLANG
}
