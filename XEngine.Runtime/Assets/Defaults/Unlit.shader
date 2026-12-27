Shader "Default/Unlit"

// The pipeline only keeps the per-mesh keywords this block names, so the skinning keywords have to be
// declared for a skinned mesh to get a skinned variant (otherwise it is drawn in its bind pose).
Variants
{
    Variant("HAS_UV")
    Variant("GPU_INSTANCING")
    Variant("GPU_INSTANCING", "HAS_UV")
    Variant("SKINNED", "HAS_BONEINDICES", "HAS_BONEWEIGHTS")
    Variant("SKINNED", "HAS_BONEINDICES", "HAS_BONEWEIGHTS", "HAS_UV")
}

Properties
{
    // Unity 7 surface options, the fields URP's BaseShaderGUI edits. The material Inspector shows them
    // in its Surface Options block, so they stay out of the property list; the pass below binds its
    // render state to them (Cull [_Cull], Blend [_SrcBlend] [_DstBlend], ...) and its fragment shader
    // reads them packed as _SurfaceOptions. Defaults keep what this shader always did: opaque, front
    // faces, no alpha clipping.
    [HideInInspector] _Surface ("Surface Type", Float) = 0.0
    [HideInInspector] _Cull ("Render Face", Float) = 2.0
    [HideInInspector] _AlphaClip ("Alpha Clipping", Float) = 0.0
    [HideInInspector] _Cutoff ("Alpha Clip Threshold", Range(0.0, 1.0)) = 0.5
    [HideInInspector] _Blend ("Blending Mode", Float) = 0.0
    [HideInInspector] _ZWriteControl ("Depth Write Control", Float) = 0.0
    [HideInInspector] _ZWrite ("Depth Write", Float) = 1.0
    [HideInInspector] _ZTest ("Depth Test", Float) = 4.0
    [HideInInspector] _SrcBlend ("Src Blend", Float) = 1.0
    [HideInInspector] _DstBlend ("Dst Blend", Float) = 0.0

    [Foldout(Surface Inputs)]
    [MainTexture] _MainTex ("Base Map", Texture2D) = "white"
    // The base map's tiling and offset (Unity's _MainTex_ST): the Inspector edits them on the Base Map's
    // own Tiling / Offset rows.
    [HideInInspector] _Tiling ("Tiling", Vector2) = (1.0, 1.0)
    [HideInInspector] _Offset ("Offset", Vector2) = (0.0, 0.0)
    [MainColor] _MainColor ("Base Color", Color) = (1.0, 1.0, 1.0, 1.0)
}

Pass "Unlit"
{
    Tags { "RenderOrder" = "Opaque" }
    Cull [_Cull]
    Blend [_SrcBlend] [_DstBlend]
    ZWrite [_ZWrite]
    ZTest [_ZTest]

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
			uniform vec4 _MainColor;
			// Unity 7 surface options the fragment needs: alpha clipping and the blending mode.
			uniform float _AlphaClip;
			uniform float _Cutoff;
			uniform float _Blend;

			void main()
			{
				vec4 albedo = texture(_MainTex, texCoord0) * vColor * _MainColor;
				// Like Unity's unlit shaders: hard-edged holes where the alpha falls below the threshold
				// while alpha clipping is on; premultiplied blending takes a linear colour already
				// multiplied by the alpha, multiply blending one lerped towards white by it. The
				// output keeps its own alpha.
				if (_AlphaClip > 0.5 && albedo.a < _Cutoff)
					discard;
				vec3 baseColor = XEngineToWorkingSpace(albedo.rgb);
				if (_Blend > 0.5 && _Blend < 1.5)
					baseColor *= albedo.a;
				else if (_Blend > 2.5)
					baseColor = mix(vec3(1.0), baseColor, albedo.a);
				baseColor = ApplyFog(baseColor, worldPos);
				fragColor = vec4(baseColor, albedo.a);
			}
		}
	ENDGLSL

	SLANGPROGRAM
		Vertex
		{
			#define XENGINE_STANDARD_INSTANCE_VERTEX
			#include "XEngineCG"

			// _SurfaceOptions: y alpha clipping, z how the blending mode changes the colour (1
			// premultiplied, 2 lerped towards white by the alpha), w the alpha clip threshold (x, the
			// surface type, is the render state's business here). Packed CPU-side from the surface
			// option properties.
			cbuffer UnlitSurfaceMaterial : register(b2)
			{
				float2 _Tiling;
				float2 _Offset;
				float4 _MainColor;
				float4 _SurfaceOptions;
			};

			struct VSInput
			{
				float3 vertexPosition : POSITION;
				float2 vertexTexCoord0 : TEXCOORD0;
#ifdef HAS_BONEINDICES
				uint4 vertexBoneIndices : BLENDINDICES;
#endif
#ifdef HAS_BONEWEIGHTS
				float4 vertexBoneWeights : BLENDWEIGHT;
#endif
				XENGINE_INSTANCE_ATTRIBUTES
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
				XENGINE_SETUP_INSTANCE(input);
				VSOutput o;
				float3 objectPos = input.vertexPosition;
				// Skinned in object space by the bone palette, as the GLSL TransformClip does.
#if defined(SKINNED) && defined(HAS_BONEINDICES) && defined(HAS_BONEWEIGHTS)
				objectPos = XSkinPosition(objectPos, input.vertexBoneIndices, input.vertexBoneWeights).xyz;
#endif
				o.position = TransformClip(objectPos);
				o.texCoord0 = input.vertexTexCoord0 * _Tiling + _Offset;
				o.worldPos = TransformPosition(objectPos);
				o.vColor = GetInstanceColor();
				return o;
			}
		}

		Fragment
		{
			#include "XEngineCG"

			cbuffer UnlitSurfaceMaterial : register(b2)
			{
				float2 _Tiling;
				float2 _Offset;
				float4 _MainColor;
				float4 _SurfaceOptions;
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

			float4 main(PSInput input) : SV_Target
			{
				float4 albedo = _MainTex.Sample(_MainTexSampler, input.texCoord0) * input.vColor * _MainColor;
				// Like Unity's unlit shaders: hard-edged holes where the alpha falls below the threshold
				// while alpha clipping is on; premultiplied blending takes a linear colour already
				// multiplied by the alpha, multiply blending one lerped towards white by it. The
				// output keeps its own alpha.
				if (_SurfaceOptions.y > 0.5 && albedo.a < _SurfaceOptions.w)
					discard;
				float3 baseColor = XEngineToWorkingSpace(albedo.rgb);
				if (_SurfaceOptions.z > 0.5 && _SurfaceOptions.z < 1.5)
					baseColor *= albedo.a;
				else if (_SurfaceOptions.z > 1.5)
					baseColor = lerp(1.0.xxx, baseColor, albedo.a);
				baseColor = ApplyFog(baseColor, input.worldPos);
				return float4(baseColor, albedo.a);
			}
		}
	ENDSLANG
}

Pass "UnlitPrepass"
{
    Tags { "LightMode" = "Prepass" }
    Cull [_Cull]
    ZWrite On

	GLSLPROGRAM
		Vertex
		{
            #include "XEngineCG"
            #include "VertexAttributes"

			out vec3 vNormal;
			out vec4 vCurrClipNJ;
			out vec4 vPrevClip;

			void main()
			{
				gl_Position = TransformClip(vertexPosition); // jittered, for raster + depth
				vNormal = TransformDirection(vertexNormal);

				// Jitter-free current + previous clip positions for motion vectors.
				vec4 worldPos = GetModelMatrix() * vec4(vertexPosition, 1.0);
				vCurrClipNJ = XENGINE_MATRIX_VP_NONJITTERED * worldPos;
				vec4 prevWorldPos = XENGINE_MATRIX_M_PREVIOUS * vec4(vertexPosition, 1.0);
				vPrevClip = XENGINE_MATRIX_VP_PREVIOUS * prevWorldPos;
			}
		}

		Fragment
		{
            #include "XEngineCG"

			layout (location = 0) out vec4 normalOut;
			layout (location = 1) out vec4 motionRM;
			in vec3 vNormal;
			in vec4 vCurrClipNJ;
			in vec4 vPrevClip;

			void main()
			{
				normalOut = EncodeViewNormal(normalize(vNormal));

				// Motion vectors (jitter-free). Unlit has no PBR material -> roughness/metallic 0.
				vec2 currNDC = (vCurrClipNJ.xy / vCurrClipNJ.w) * 0.5 + 0.5;
				vec2 prevNDC = (vPrevClip.xy / vPrevClip.w) * 0.5 + 0.5;
				motionRM = vec4(currNDC - prevNDC, 0.0, 0.0);
			}
		}
	ENDGLSL

	SLANGPROGRAM
		Vertex
		{
			#define XENGINE_STANDARD_INSTANCE_VERTEX
			#include "XEngineCG"

			struct VSInput
			{
				float3 vertexPosition : POSITION;
				float3 vertexNormal : NORMAL;
#ifdef HAS_BONEINDICES
				uint4 vertexBoneIndices : BLENDINDICES;
#endif
#ifdef HAS_BONEWEIGHTS
				float4 vertexBoneWeights : BLENDWEIGHT;
#endif
				XENGINE_INSTANCE_ATTRIBUTES
			};

			struct VSOutput
			{
				float4 position : SV_Position;
				float3 vNormal : TEXCOORD0;
				float4 vCurrClipNJ : TEXCOORD1;
				float4 vPrevClip : TEXCOORD2;
			};

			VSOutput main(VSInput input)
			{
				XENGINE_SETUP_INSTANCE(input);
				VSOutput o;
				float3 objectPos = input.vertexPosition;
				float3 objectNormal = input.vertexNormal;
				// Skinned in object space by the bone palette (the GLSL path does the same inside its
				// TransformClip / TransformDirection); motion vectors start from the skinned position too.
#if defined(SKINNED) && defined(HAS_BONEINDICES) && defined(HAS_BONEWEIGHTS)
				objectPos = XSkinPosition(objectPos, input.vertexBoneIndices, input.vertexBoneWeights).xyz;
				objectNormal = XSkinNormal(objectNormal, input.vertexBoneIndices, input.vertexBoneWeights);
#endif
				o.position = TransformClip(objectPos);
				o.vNormal = TransformDirection(objectNormal);
				float4 worldPos = mul(GetModelMatrix(), float4(objectPos, 1.0));
				o.vCurrClipNJ = mul(XENGINE_MATRIX_VP_NONJITTERED, worldPos);
				float4 prevWorldPos = mul(XENGINE_MATRIX_M_PREVIOUS, float4(objectPos, 1.0));
				o.vPrevClip = mul(XENGINE_MATRIX_VP_PREVIOUS, prevWorldPos);
				return o;
			}
		}

		Fragment
		{
			#include "XEngineCG"

			struct PSInput
			{
				float4 position : SV_Position;
				float3 vNormal : TEXCOORD0;
				float4 vCurrClipNJ : TEXCOORD1;
				float4 vPrevClip : TEXCOORD2;
			};

			struct PSOutput
			{
				float4 normalOut : SV_Target0;
				float4 motionRM : SV_Target1;
			};

			PSOutput main(PSInput input)
			{
				PSOutput o;
				o.normalOut = EncodeViewNormal(normalize(input.vNormal));
				float2 currNDC = (input.vCurrClipNJ.xy / input.vCurrClipNJ.w) * 0.5 + 0.5;
				float2 prevNDC = (input.vPrevClip.xy / input.vPrevClip.w) * 0.5 + 0.5;
				o.motionRM = float4(currNDC - prevNDC, 0.0, 0.0);
				return o;
			}
		}
	ENDSLANG
}
