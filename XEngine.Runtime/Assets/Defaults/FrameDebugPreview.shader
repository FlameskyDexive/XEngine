Shader "Default/FrameDebugPreview"

Variants
{
}

Properties
{
	_FlipY ("Flip Render Target Y", Float) = 0
	_ChannelMode ("Channel Mode (0=All 1=R 2=G 3=B 4=A)", Float) = 0
	_LevelsMin ("Levels Min", Float) = 0
	_LevelsMax ("Levels Max", Float) = 1
	_Exposure ("Exposure EV", Float) = 0
	_OverlayMode ("Overlay Mode (0=Std 1=Depth 2=Diff 3=AlphaBlend)", Float) = 0
	_DiffGain ("Diff Amplification", Float) = 8
}

Pass "FrameDebugPreview"
{
    Tags { "RenderOrder" = "Opaque" }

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
		uniform sampler2D _PrevTex;
		uniform float _FlipY;
		uniform float _ChannelMode;
		uniform float _LevelsMin;
		uniform float _LevelsMax;
		uniform float _Exposure;
		uniform float _OverlayMode;
		uniform float _DiffGain;

		float Remap(float v)
		{
			float lo = _LevelsMin;
			float hi = max(_LevelsMax, lo + 1e-5);
			return clamp((v - lo) / (hi - lo), 0.0, 1.0);
		}

		void main()
		{
			vec4 c = texture(_MainTex, TexCoords);
			int overlay = int(_OverlayMode + 0.5);
			if (overlay == 1)
			{
				// Depth visualization: highlight near-vs-far depth precision cleanly.
				float d = Remap(c.r);
				finalColor = vec4(vec3(pow(d, 0.45)), 1.0);
				return;
			}
			if (overlay == 2)
			{
				vec4 prev = texture(_PrevTex, TexCoords);
				vec3 delta = abs(c.rgb - prev.rgb) * max(_DiffGain, 1.0);
				float mag = max(delta.r, max(delta.g, delta.b));
				vec3 heat = mix(c.rgb * 0.25, vec3(1.0, 0.35, 0.15) + delta, clamp(mag, 0.0, 1.0));
				finalColor = vec4(clamp(heat, 0.0, 1.0), 1.0);
				return;
			}

			float evScale = exp2(_Exposure);
			vec3 exposed = c.rgb * evScale;
			int mode = int(_ChannelMode + 0.5);
			vec3 rgb;
			if (mode == 1)      rgb = vec3(Remap(exposed.r));
			else if (mode == 2) rgb = vec3(Remap(exposed.g));
			else if (mode == 3) rgb = vec3(Remap(exposed.b));
			else if (mode == 4) rgb = vec3(Remap(c.a));
			else                rgb = vec3(Remap(exposed.r), Remap(exposed.g), Remap(exposed.b));

			if (overlay == 3)
			{
				vec2 cell = floor(gl_FragCoord.xy / 8.0);
				float chk = mod(cell.x + cell.y, 2.0);
				vec3 bg = mix(vec3(0.22), vec3(0.32), chk);
				rgb = mix(bg, rgb, clamp(c.a, 0.0, 1.0));
			}
			finalColor = vec4(rgb, 1.0);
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
		cbuffer FrameDebugPreviewPS : register(b2)
		{
			float _ChannelMode;
			float _LevelsMin;
			float _LevelsMax;
			float _FlipY;
			float _Exposure;
			float _OverlayMode;
			float _DiffGain;
		};

		Texture2D _MainTex : register(t0);
		SamplerState _MainTexSampler : register(s0);
		Texture2D _PrevTex : register(t1);
		SamplerState _PrevTexSampler : register(s1);

		struct PSInput
		{
			float4 position : SV_Position;
			float2 TexCoords : TEXCOORD0;
		};

		float Remap(float v)
		{
			float lo = _LevelsMin;
			float hi = max(_LevelsMax, lo + 1e-5);
			return saturate((v - lo) / (hi - lo));
		}

		float4 main(PSInput input) : SV_Target
		{
			float2 sampleCoords = float2(input.TexCoords.x, lerp(input.TexCoords.y, 1.0 - input.TexCoords.y, _FlipY));
			float4 c = _MainTex.Sample(_MainTexSampler, sampleCoords);
			int overlay = (int)(_OverlayMode + 0.5);
			if (overlay == 1)
			{
				float d = Remap(c.r);
				return float4(pow(d, 0.45).xxx, 1.0);
			}
			if (overlay == 2)
			{
				float4 prev = _PrevTex.Sample(_PrevTexSampler, sampleCoords);
				float3 delta = abs(c.rgb - prev.rgb) * max(_DiffGain, 1.0);
				float mag = max(delta.r, max(delta.g, delta.b));
				float3 heat = lerp(c.rgb * 0.25, float3(1.0, 0.35, 0.15) + delta, saturate(mag));
				return float4(saturate(heat), 1.0);
			}

			float evScale = exp2(_Exposure);
			float3 exposed = c.rgb * evScale;
			int mode = (int)(_ChannelMode + 0.5);
			float3 rgb;
			if (mode == 1)      rgb = Remap(exposed.r).xxx;
			else if (mode == 2) rgb = Remap(exposed.g).xxx;
			else if (mode == 3) rgb = Remap(exposed.b).xxx;
			else if (mode == 4) rgb = Remap(c.a).xxx;
			else                rgb = float3(Remap(exposed.r), Remap(exposed.g), Remap(exposed.b));

			if (overlay == 3)
			{
				float2 cell = floor(input.position.xy / 8.0);
				float chk = fmod(cell.x + cell.y, 2.0);
				float3 bg = lerp(float3(0.22, 0.22, 0.22), float3(0.32, 0.32, 0.32), chk);
				rgb = lerp(bg, rgb, saturate(c.a));
			}
			return float4(rgb, 1.0);
		}
	}

	ENDSLANG
}
