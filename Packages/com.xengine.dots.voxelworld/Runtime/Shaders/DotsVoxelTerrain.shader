Shader "DotsVoxel/Terrain"

Variants
{
    Variant("HAS_NORMALS", "HAS_UV", "HAS_UV2", "HAS_COLORS")
}

Properties
{
    _VoxelAtlas ("Voxel Atlas", Texture2DArray) = "white"
    _MaterialLut ("PBR Material LUT", Texture2D) = "white"
    _SunDirection ("Sun Direction (xyz) DayFactor (w)", Vector4) = (0.48, 0.78, -0.34, 1.0)
    _SunColor ("Sun Color", Color) = (1.38, 1.32, 1.18, 1.0)
    _SkyAmbient ("Sky Ambient", Color) = (0.38, 0.52, 0.74, 1.0)
    _GroundAmbient ("Ground Ambient", Color) = (0.28, 0.29, 0.27, 1.0)
    _TorchColor ("Torch Glow Color", Color) = (1.38, 0.88, 0.42, 1.0)
    _HandLightPos ("Handheld Dynamic Light (xyz pos, w radius)", Vector4) = (0.0, -999.0, 0.0, 0.0)
    _HandLightColor ("Handheld Dynamic Light Color (rgb, w intensity)", Vector4) = (1.30, 0.84, 0.40, 0.0)
    _VoxelFogColor ("Horizon Fog Color", Color) = (0.64, 0.84, 0.98, 1.0)
    _VoxelFogParams ("Fog Start/End/Density/Enabled", Vector4) = (140.0, 520.0, 1.0, 1.0)
    _SunGlowColor ("Aerial Sun Inscatter Color", Color) = (1.10, 0.82, 0.52, 1.0)
}

Pass "DotsVoxelTerrain"
{
    Tags { "RenderOrder" = "Opaque" }
    Cull Back
    ZWrite On

    GLSLPROGRAM
        Vertex
        {
            #include "XEngineCG"
            #include "VertexAttributes"

            out vec2 vTexCoord;
            out vec2 vTexSliceEmit;
            out vec3 vNormal;
            out vec3 vWorldPos;
            out vec4 vPackedLight;

            void main()
            {
                gl_Position = TransformClip(vertexPosition);
                vTexCoord = vertexTexCoord0;
                vTexSliceEmit = vertexTexCoord1;
                vNormal = vertexNormal;
                vWorldPos = TransformPosition(vertexPosition);
                vPackedLight = vertexColor;
            }
        }

        Fragment
        {
            #include "XEngineCG"
            #include "Lighting"

            layout (location = 0) out vec4 fragColor;

            in vec2 vTexCoord;
            in vec2 vTexSliceEmit;
            in vec3 vNormal;
            in vec3 vWorldPos;
            in vec4 vPackedLight;

            uniform sampler2DArray _VoxelAtlas;
            uniform sampler2D _MaterialLut;
            uniform vec4 _SunDirection;
            uniform vec4 _SunColor;
            uniform vec4 _SkyAmbient;
            uniform vec4 _GroundAmbient;
            uniform vec4 _TorchColor;
            uniform vec4 _HandLightPos;
            uniform vec4 _HandLightColor;
            uniform vec4 _VoxelFogColor;
            uniform vec4 _VoxelFogParams;
            uniform vec4 _SunGlowColor;

            vec3 DecodeBiomeTint(float codeByte)
            {
                int code = int(codeByte * 255.0 + 0.5);
                if (code == 1)  return vec3(0.68, 0.92, 0.44); // Plains lush meadow
                if (code == 2)  return vec3(0.56, 0.84, 0.42); // Forest deep green
                if (code == 3)  return vec3(0.84, 0.78, 0.44); // Desert dry olive
                if (code == 4)  return vec3(0.60, 0.78, 0.68); // Alpine spruce
                if (code == 5)  return vec3(0.82, 0.68, 0.44); // RedMesa arid
                if (code == 6)  return vec3(0.60, 0.76, 0.80); // SnowTundra frosted
                if (code == 7)  return vec3(0.50, 0.54, 0.56); // DungeonRuins muted
                if (code == 8)  return vec3(0.68, 0.92, 0.52); // CherryGrove spring emerald
                if (code == 9)  return vec3(0.84, 0.70, 0.40); // AutumnWoods golden olive
                if (code == 10) return vec3(0.48, 0.90, 0.44); // BambooJungle tropical
                if (code == 11) return vec3(0.52, 0.68, 0.42); // SwampMarsh mossy
                if (code == 12) return vec3(0.84, 0.78, 0.42); // SavannaPlateau warm savanna
                if (code == 13) return vec3(0.52, 0.92, 0.56); // DesertOasis turquoise green
                if (code == 14) return vec3(0.94, 0.96, 0.98); // SaltFlats
                if (code == 15) return vec3(0.68, 0.62, 0.74); // MushroomIsland
                if (code == 16) return vec3(0.56, 0.62, 0.78); // CrystalHighlands
                if (code == 17) return vec3(0.54, 0.70, 0.80); // IceSpikes
                if (code == 18) return vec3(0.54, 0.48, 0.46); // VolcanicCaldera
                if (code == 19) return vec3(0.58, 0.58, 0.62); // AshenWasteland
                if (code == 20) return vec3(0.46, 0.68, 0.40); // AncientMossyRuins
                return vec3(1.0, 1.0, 1.0);
            }

            void main()
            {
                float slice = vTexSliceEmit.x;
                vec4 tex = texture(_VoxelAtlas, vec3(vTexCoord, slice));
                vec3 geoN = normalize(vNormal);
                vec3 viewVec = _WorldSpaceCameraPos.xyz - vWorldPos;
                float camDist = length(viewVec);
                vec3 viewDir = viewVec / max(camDist, 1e-4);

                // Biome tinting: GrassTop / tinted blocks get full tint; GrassSide tints ONLY green lip pixels!
                vec3 biomeTint = DecodeBiomeTint(vPackedLight.a);
                vec3 tintedRgb = tex.rgb;
                if (slice > 0.5 && slice < 1.5)
                {
                    if (tex.g > tex.r * 1.15 && vPackedLight.a > 0.001)
                    {
                        float luma = dot(tex.rgb, vec3(0.299, 0.587, 0.114));
                        tintedRgb = vec3(luma * 1.18) * biomeTint;
                    }
                }
                else
                {
                    tintedRgb = tex.rgb * biomeTint;
                }

                // Subtle organic per-voxel variation (NO harsh checkerboard grid lines!)
                vec3 cellId = floor(vWorldPos - geoN * 0.015);
                float cellHash = fract(sin(dot(cellId, vec3(12.9898, 78.233, 37.719))) * 43758.5453);
                float microTone = 0.978 + cellHash * 0.044;
                vec3 albedo = gammaToLinearSpace(tintedRgb) * microTone;

                // Per-slice PBR parameters (Roughness, Metallic/F0, Micro-Bump, Subsurface)
                vec4 pbr = texture(_MaterialLut, vec2((slice + 0.5) / 128.0, 0.5));
                float roughness = clamp(pbr.r, 0.08, 0.98);
                float metallic = pbr.g;
                float bumpStr = pbr.b * (1.0 - smoothstep(14.0, 38.0, camDist));

                // Procedural 3D micro-pixel bump normal from texture luminance gradient
                vec3 n = geoN;
                if (bumpStr > 0.05)
                {
                    const float texStep = 1.0 / 32.0;
                    float h0 = dot(tex.rgb, vec3(0.299, 0.587, 0.114));
                    float hx = dot(texture(_VoxelAtlas, vec3(vTexCoord + vec2(texStep, 0.0), slice)).rgb, vec3(0.299, 0.587, 0.114));
                    float hy = dot(texture(_VoxelAtlas, vec3(vTexCoord + vec2(0.0, texStep), slice)).rgb, vec3(0.299, 0.587, 0.114));
                    vec3 tangent = abs(geoN.y) > 0.5 ? vec3(1.0, 0.0, 0.0) : normalize(cross(vec3(0.0, 1.0, 0.0), geoN));
                    vec3 bitangent = normalize(cross(geoN, tangent));
                    n = normalize(geoN + (tangent * (h0 - hx) + bitangent * (h0 - hy)) * (bumpStr * 1.45));
                }

                float ao = pow(clamp(vPackedLight.r, 0.0, 1.0), 1.12);
                float skyLight = vPackedLight.g;
                float blockLight = vPackedLight.b;
                float emissive = vTexSliceEmit.y;

                vec3 sunDir = normalize(_SunDirection.xyz);
                float dayFactor = clamp(_SunDirection.w, 0.04, 1.0);
                float sunMask = smoothstep(0.16, 0.48, dayFactor);
                float nightFactor = 1.0 - smoothstep(0.24, 0.58, dayFactor);

                // Real-time Cascaded Soft PCF Shadow from XEngine ShadowAtlas (early-out beyond shadow distance)!
                float shadowAtten = 1.0;
                if (_DirectionalLightShadowEnabled != 0 && (_ShadowFadeParams.x <= 0.0 || camDist < _ShadowFadeParams.x))
                {
                    float rawShadow = SampleDirectionalShadow(vWorldPos, geoN);
                    float shadowFade = ComputeShadowFade(vWorldPos);
                    shadowAtten = 1.0 - rawShadow * (1.0 - shadowFade);
                }

                // 1. Directional Sunlight + GGX PBR Specular + Luminous Atmospheric Sky-Bounce Shadows (Linear HDR)
                float ndl = max(dot(n, sunDir), 0.0);
                float wrapNdl = max(dot(n, sunDir) * 0.40 + 0.60, 0.0);
                float sunShadow = mix(1.0, shadowAtten, sunMask);
                vec3 hemi = mix(_GroundAmbient.rgb, _SkyAmbient.rgb, n.y * 0.5 + 0.5);
                vec3 sunDirect = _SunColor.rgb * (1.28 * ndl * sunShadow);
                vec3 sunAmbient = (hemi * (0.95 + 0.25 * wrapNdl) + vec3(0.06, 0.11, 0.19) * (1.0 - ndl * sunShadow)) * (0.30 + 0.70 * skyLight);
                vec3 sunLit = (sunDirect * (0.20 + 0.80 * skyLight) + sunAmbient) * sunMask;

                // Crisp PBR specular highlight on ice, crystals, metallic ores, obsidian & wet mud!
                vec3 specCol = vec3(0.0);
                if (ndl > 0.0 && sunMask > 0.05)
                {
                    vec3 H = normalize(sunDir + viewDir);
                    float ndh = max(dot(n, H), 0.0);
                    float shininess = mix(140.0, 10.0, roughness * roughness);
                    float specPow = pow(ndh, shininess) * (1.0 - roughness * 0.85);
                    float fresnel = pow(1.0 - max(dot(n, viewDir), 0.0), 4.0);
                    vec3 f0 = mix(vec3(0.04), albedo, metallic);
                    specCol += (f0 + (1.0 - f0) * fresnel * (1.0 - roughness)) * _SunColor.rgb * (specPow * 0.92 * sunShadow * sunMask * skyLight);
                }

                // 2. Directional Silver-Blue Moonlight at Night (also shadow-mapped!)
                vec3 moonDir = normalize(vec3(-sunDir.x * 0.60, max(0.38, 0.72 - sunDir.y * 0.30), max(0.38, sunDir.z * 0.85)));
                float moonNdl = max(dot(n, moonDir), 0.0);
                float moonShadow = mix(1.0, shadowAtten, nightFactor);
                vec3 moonHemi = mix(vec3(0.055, 0.075, 0.135), vec3(0.135, 0.195, 0.335), n.y * 0.5 + 0.5);
                vec3 moonLit = (vec3(0.34, 0.48, 0.78) * moonNdl * moonShadow + moonHemi) * (0.22 + 0.78 * skyLight) * nightFactor;

                // 3. Cozy Warm Candlelight Torches / Lanterns / Campfires (linear — preserves true wood/stone/ore hues!)
                float caveMask = clamp((0.68 - skyLight) * 1.9, 0.0, 1.0);
                float localLightMask = clamp(max(nightFactor, caveMask), 0.0, 1.0);
                float flicker = 0.96 + 0.04 * sin(_Time.y * 7.2 + vWorldPos.x * 1.1 + vWorldPos.z * 1.5);
                vec3 torchLit = _TorchColor.rgb * (blockLight * blockLight * 1.05 + blockLight * 0.30) * flicker * localLightMask;

                vec3 handLit = vec3(0.0);
                if (_HandLightColor.w > 0.01 && _HandLightPos.w > 0.5 && localLightMask > 0.01)
                {
                    float hDist = length(vWorldPos - _HandLightPos.xyz);
                    float hAtten = clamp(1.0 - hDist / _HandLightPos.w, 0.0, 1.0);
                    handLit = _HandLightColor.rgb * (hAtten * hAtten * 0.78 * _HandLightColor.w) * flicker * localLightMask;
                }

                float faceShade = 0.91 + 0.09 * (geoN.y * 0.5 + 0.5);
                vec3 totalLight = (sunLit + moonLit + torchLit + handLit + vec3(0.018, 0.022, 0.032)) * ao * faceShade;
                // Only actual light-emitter pixels (emissive > 0.5: torch flame, lantern core, campfire, crystals) push into HDR bloom!
                float emitBoost = mix(1.45, 2.35, localLightMask);
                vec3 color = albedo * totalLight + specCol * ao + albedo * emissive * emitBoost;

                // Aerial-perspective horizon fog with warm Mie sun inscatter!
                if (_VoxelFogParams.w > 0.5)
                {
                    float fogT = clamp((camDist - _VoxelFogParams.x) / max(_VoxelFogParams.y - _VoxelFogParams.x, 1.0), 0.0, 1.0);
                    fogT = fogT * fogT * _VoxelFogParams.z;
                    vec3 fogLin = gammaToLinearSpace(_VoxelFogColor.rgb);
                    float sunScatter = pow(max(dot(-viewDir, sunDir), 0.0), 6.0) * 0.34 * sunMask;
                    fogLin += _SunGlowColor.rgb * sunScatter;
                    color = mix(color, fogLin, clamp(fogT, 0.0, 0.96));
                }

                fragColor = vec4(color, 1.0);
            }
        }
    ENDGLSL

    SLANGPROGRAM
        Vertex
        {
            #include "XEngineCG"

            struct VSInput
            {
                float3 vertexPosition : POSITION;
                float2 vertexTexCoord0 : TEXCOORD0;
                float2 vertexTexCoord1 : TEXCOORD1;
                float3 vertexNormal : NORMAL;
                float4 vertexColor : COLOR;
            };

            struct VSOutput
            {
                float4 position : SV_Position;
                float2 vTexCoord : TEXCOORD0;
                float2 vTexSliceEmit : TEXCOORD1;
                float3 vNormal : TEXCOORD2;
                float3 vWorldPos : TEXCOORD3;
                float4 vPackedLight : COLOR0;
            };

            VSOutput main(VSInput input)
            {
                VSOutput o;
                o.position = TransformClip(input.vertexPosition);
                o.vTexCoord = input.vertexTexCoord0;
                o.vTexSliceEmit = input.vertexTexCoord1;
                o.vNormal = input.vertexNormal;
                o.vWorldPos = TransformPosition(input.vertexPosition);
                o.vPackedLight = input.vertexColor;
                return o;
            }
        }

        Fragment
        {
            #include "StandardLighting"

            Texture2DArray _VoxelAtlas : register(t0);
            SamplerState _VoxelAtlasSampler : register(s0);
            Texture2D _MaterialLut : register(t1);
            SamplerState _MaterialLutSampler : register(s1);

            cbuffer DotsVoxelTerrainMaterial : register(b2)
            {
                float4 _SunDirection;
                float4 _SunColor;
                float4 _SkyAmbient;
                float4 _GroundAmbient;
                float4 _TorchColor;
                float4 _HandLightPos;
                float4 _HandLightColor;
                float4 _VoxelFogColor;
                float4 _VoxelFogParams;
                float4 _SunGlowColor;
            };

            struct PSInput
            {
                float4 position : SV_Position;
                float2 vTexCoord : TEXCOORD0;
                float2 vTexSliceEmit : TEXCOORD1;
                float3 vNormal : TEXCOORD2;
                float3 vWorldPos : TEXCOORD3;
                float4 vPackedLight : COLOR0;
            };

            float3 DecodeBiomeTint(float codeByte)
            {
                int code = (int)(codeByte * 255.0 + 0.5);
                if (code == 1)  return float3(0.68, 0.92, 0.44);
                if (code == 2)  return float3(0.56, 0.84, 0.42);
                if (code == 3)  return float3(0.84, 0.78, 0.44);
                if (code == 4)  return float3(0.60, 0.78, 0.68);
                if (code == 5)  return float3(0.82, 0.68, 0.44);
                if (code == 6)  return float3(0.60, 0.76, 0.80);
                if (code == 7)  return float3(0.50, 0.54, 0.56);
                if (code == 8)  return float3(0.68, 0.92, 0.52);
                if (code == 9)  return float3(0.84, 0.70, 0.40);
                if (code == 10) return float3(0.48, 0.90, 0.44);
                if (code == 11) return float3(0.52, 0.68, 0.42);
                if (code == 12) return float3(0.84, 0.78, 0.42);
                if (code == 13) return float3(0.52, 0.92, 0.56);
                if (code == 14) return float3(0.94, 0.96, 0.98);
                if (code == 15) return float3(0.68, 0.62, 0.74);
                if (code == 16) return float3(0.56, 0.62, 0.78);
                if (code == 17) return float3(0.54, 0.70, 0.80);
                if (code == 18) return float3(0.54, 0.48, 0.46);
                if (code == 19) return float3(0.58, 0.58, 0.62);
                if (code == 20) return float3(0.46, 0.68, 0.40);
                return float3(1.0, 1.0, 1.0);
            }

            float4 main(PSInput input) : SV_Target
            {
                float slice = input.vTexSliceEmit.x;
                float4 tex = _VoxelAtlas.Sample(_VoxelAtlasSampler, float3(input.vTexCoord, slice));
                float3 geoN = normalize(input.vNormal);
                float3 viewVec = _WorldSpaceCameraPos.xyz - input.vWorldPos;
                float camDist = length(viewVec);
                float3 viewDir = viewVec / max(camDist, 1e-4);

                float3 biomeTint = DecodeBiomeTint(input.vPackedLight.a);
                float3 tintedRgb = tex.rgb;
                if (slice > 0.5 && slice < 1.5)
                {
                    if (tex.g > tex.r * 1.15 && input.vPackedLight.a > 0.001)
                    {
                        float luma = dot(tex.rgb, float3(0.299, 0.587, 0.114));
                        tintedRgb = float3(luma * 1.18, luma * 1.18, luma * 1.18) * biomeTint;
                    }
                }
                else
                {
                    tintedRgb = tex.rgb * biomeTint;
                }

                float3 cellId = floor(input.vWorldPos - geoN * 0.015);
                float cellHash = frac(sin(dot(cellId, float3(12.9898, 78.233, 37.719))) * 43758.5453);
                float microTone = 0.978 + cellHash * 0.044;
                float3 albedo = gammaToLinearSpace(tintedRgb) * microTone;

                float4 pbr = _MaterialLut.SampleLevel(_MaterialLutSampler, float2((slice + 0.5) / 128.0, 0.5), 0);
                float roughness = clamp(pbr.r, 0.08, 0.98);
                float metallic = pbr.g;
                float bumpStr = pbr.b * (1.0 - smoothstep(14.0, 38.0, camDist));

                float3 n = geoN;
                if (bumpStr > 0.05)
                {
                    const float texStep = 1.0 / 32.0;
                    float h0 = dot(tex.rgb, float3(0.299, 0.587, 0.114));
                    float hx = dot(_VoxelAtlas.Sample(_VoxelAtlasSampler, float3(input.vTexCoord + float2(texStep, 0.0), slice)).rgb, float3(0.299, 0.587, 0.114));
                    float hy = dot(_VoxelAtlas.Sample(_VoxelAtlasSampler, float3(input.vTexCoord + float2(0.0, texStep), slice)).rgb, float3(0.299, 0.587, 0.114));
                    float3 tangent = abs(geoN.y) > 0.5 ? float3(1.0, 0.0, 0.0) : normalize(cross(float3(0.0, 1.0, 0.0), geoN));
                    float3 bitangent = normalize(cross(geoN, tangent));
                    n = normalize(geoN + (tangent * (h0 - hx) + bitangent * (h0 - hy)) * (bumpStr * 1.45));
                }

                float ao = pow(saturate(input.vPackedLight.r), 1.12);
                float skyLight = input.vPackedLight.g;
                float blockLight = input.vPackedLight.b;
                float emissive = input.vTexSliceEmit.y;

                float3 sunDir = normalize(_SunDirection.xyz);
                float dayFactor = clamp(_SunDirection.w, 0.04, 1.0);
                float sunMask = smoothstep(0.16, 0.48, dayFactor);
                float nightFactor = 1.0 - smoothstep(0.24, 0.58, dayFactor);

                // Real-time Cascaded Soft PCF Shadow from XEngine ShadowAtlas (early-out beyond shadow distance)!
                float shadowAtten = 1.0;
                if (_ShadowParams0.x != 0.0 && (_ShadowFadeParams.x <= 0.0 || camDist < _ShadowFadeParams.x))
                {
                    float rawShadow = StandardSampleDirectionalShadow(input.vWorldPos, geoN, input.position.xy);
                    float shadowFade = StandardComputeShadowFade(input.vWorldPos);
                    shadowAtten = 1.0 - rawShadow * (1.0 - shadowFade);
                }

                float ndl = max(dot(n, sunDir), 0.0);
                float wrapNdl = max(dot(n, sunDir) * 0.40 + 0.60, 0.0);
                float sunShadow = lerp(1.0, shadowAtten, sunMask);
                float3 hemi = lerp(_GroundAmbient.rgb, _SkyAmbient.rgb, n.y * 0.5 + 0.5);
                float3 sunDirect = _SunColor.rgb * (1.28 * ndl * sunShadow);
                float3 sunAmbient = (hemi * (0.95 + 0.25 * wrapNdl) + float3(0.06, 0.11, 0.19) * (1.0 - ndl * sunShadow)) * (0.30 + 0.70 * skyLight);
                float3 sunLit = (sunDirect * (0.20 + 0.80 * skyLight) + sunAmbient) * sunMask;

                float3 specCol = float3(0.0, 0.0, 0.0);
                if (ndl > 0.0 && sunMask > 0.05)
                {
                    float3 H = normalize(sunDir + viewDir);
                    float ndh = max(dot(n, H), 0.0);
                    float shininess = lerp(140.0, 10.0, roughness * roughness);
                    float specPow = pow(ndh, shininess) * (1.0 - roughness * 0.85);
                    float fresnel = pow(1.0 - max(dot(n, viewDir), 0.0), 4.0);
                    float3 f0 = lerp(float3(0.04, 0.04, 0.04), albedo, metallic);
                    specCol += (f0 + (1.0 - f0) * fresnel * (1.0 - roughness)) * _SunColor.rgb * (specPow * 0.92 * sunShadow * sunMask * skyLight);
                }

                float3 moonDir = normalize(float3(-sunDir.x * 0.60, max(0.38, 0.72 - sunDir.y * 0.30), max(0.38, sunDir.z * 0.85)));
                float moonNdl = max(dot(n, moonDir), 0.0);
                float moonShadow = lerp(1.0, shadowAtten, nightFactor);
                float3 moonHemi = lerp(float3(0.055, 0.075, 0.135), float3(0.135, 0.195, 0.335), n.y * 0.5 + 0.5);
                float3 moonLit = (float3(0.34, 0.48, 0.78) * moonNdl * moonShadow + moonHemi) * (0.22 + 0.78 * skyLight) * nightFactor;

                float caveMask = saturate((0.68 - skyLight) * 1.9);
                float localLightMask = saturate(max(nightFactor, caveMask));
                float flicker = 0.96 + 0.04 * sin(_Time.y * 7.2 + input.vWorldPos.x * 1.1 + input.vWorldPos.z * 1.5);
                float3 torchLit = _TorchColor.rgb * (blockLight * blockLight * 1.05 + blockLight * 0.30) * flicker * localLightMask;

                float3 handLit = float3(0.0, 0.0, 0.0);
                if (_HandLightColor.w > 0.01 && _HandLightPos.w > 0.5 && localLightMask > 0.01)
                {
                    float hDist = length(input.vWorldPos - _HandLightPos.xyz);
                    float hAtten = saturate(1.0 - hDist / _HandLightPos.w);
                    handLit = _HandLightColor.rgb * (hAtten * hAtten * 0.78 * _HandLightColor.w) * flicker * localLightMask;
                }

                float faceShade = 0.91 + 0.09 * (geoN.y * 0.5 + 0.5);
                float3 totalLight = (sunLit + moonLit + torchLit + handLit + float3(0.018, 0.022, 0.032)) * ao * faceShade;
                float emitBoost = lerp(1.45, 2.35, localLightMask);
                float3 color = albedo * totalLight + specCol * ao + albedo * emissive * emitBoost;

                if (_VoxelFogParams.w > 0.5)
                {
                    float fogT = saturate((camDist - _VoxelFogParams.x) / max(_VoxelFogParams.y - _VoxelFogParams.x, 1.0));
                    fogT = fogT * fogT * _VoxelFogParams.z;
                    float3 fogLin = gammaToLinearSpace(_VoxelFogColor.rgb);
                    float sunScatter = pow(max(dot(-viewDir, sunDir), 0.0), 6.0) * 0.34 * sunMask;
                    fogLin += _SunGlowColor.rgb * sunScatter;
                    color = lerp(color, fogLin, clamp(fogT, 0.0, 0.96));
                }

                return float4(color, 1.0);
            }
        }
    ENDSLANG
}

Pass "VoxelTerrainShadowCaster"
{
    Tags { "LightMode" = "ShadowCaster" }
    Cull Back

    GLSLPROGRAM
        Vertex
        {
            #include "XEngineCG"
            #include "VertexAttributes"

            void main()
            {
                gl_Position = ApplyShadowPancakeClamp(TransformClip(vertexPosition));
            }
        }

        Fragment
        {
            #include "XEngineCG"

            void main()
            {
                gl_FragDepth = gl_FragCoord.z;
            }
        }
    ENDGLSL

    SLANGPROGRAM
        Vertex
        {
            #include "XEngineCG"

            struct VSInput
            {
                float3 vertexPosition : POSITION;
            };

            struct VSOutput
            {
                float4 position : SV_Position;
            };

            VSOutput main(VSInput input)
            {
                VSOutput o;
                o.position = ApplyShadowPancakeClamp(TransformClip(input.vertexPosition));
                return o;
            }
        }

        Fragment
        {
            struct PSInput
            {
                float4 position : SV_Position;
            };

            void main(PSInput input)
            {
            }
        }
    ENDSLANG
}
