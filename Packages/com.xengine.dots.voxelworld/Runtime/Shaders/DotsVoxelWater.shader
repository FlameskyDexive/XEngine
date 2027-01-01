Shader "DotsVoxel/Water"

Variants
{
    Variant("HAS_NORMALS", "HAS_UV", "HAS_UV2", "HAS_COLORS")
}

Properties
{
    _VoxelAtlas ("Voxel Atlas", Texture2DArray) = "white"
    _SunDirection ("Sun Direction (xyz) DayFactor (w)", Vector4) = (0.48, 0.78, -0.34, 1.0)
    _WaterTint ("Water Tint", Color) = (0.18, 0.66, 0.84, 0.78)
    _SkyReflect ("Sky Reflect Color", Color) = (0.58, 0.82, 0.98, 1.0)
    _VoxelFogColor ("Horizon Fog Color", Color) = (0.64, 0.84, 0.98, 1.0)
    _VoxelFogParams ("Fog Start/End/Density/Enabled", Vector4) = (140.0, 520.0, 1.0, 1.0)
    _SunGlowColor ("Sun Glint / Inscatter Color", Color) = (1.50, 1.24, 0.84, 1.0)
}

Pass "DotsVoxelWater"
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

            out vec2 vTexCoord;
            out vec2 vSliceLava;
            out vec3 vNormal;
            out vec3 vWorldPos;
            out vec4 vPackedLight;

            void main()
            {
                vec3 wp = TransformPosition(vertexPosition);
                float waveAmp = vertexTexCoord1.y > 0.5 ? 0.016 : 0.036;
                float wave = sin(wp.x * 0.85 + _Time.y * 2.3) * cos(wp.z * 0.85 + _Time.y * 1.9) * waveAmp;
                vec3 displaced = vertexPosition + vec3(0.0, wave * max(vertexNormal.y, 0.0), 0.0);
                gl_Position = TransformClip(displaced);
                vTexCoord = vertexTexCoord0;
                vSliceLava = vertexTexCoord1;
                vNormal = vertexNormal;
                vWorldPos = TransformPosition(displaced);
                vPackedLight = vertexColor;
            }
        }

        Fragment
        {
            #include "XEngineCG"
            #include "Lighting"

            layout (location = 0) out vec4 fragColor;

            in vec2 vTexCoord;
            in vec2 vSliceLava;
            in vec3 vNormal;
            in vec3 vWorldPos;
            in vec4 vPackedLight;

            uniform sampler2DArray _VoxelAtlas;
            uniform vec4 _SunDirection;
            uniform vec4 _WaterTint;
            uniform vec4 _SkyReflect;
            uniform vec4 _VoxelFogColor;
            uniform vec4 _VoxelFogParams;
            uniform vec4 _SunGlowColor;

            vec3 DecodeBiomeWaterTint(float codeByte)
            {
                int code = int(codeByte * 255.0 + 0.5);
                if (code == 11) return vec3(0.24, 0.42, 0.30); // SwampMarsh moody bog water
                if (code == 13) return vec3(0.14, 0.78, 0.76); // DesertOasis tropical turquoise!
                if (code == 14) return vec3(0.42, 0.86, 0.88); // SaltFlats crystal brine mirror
                if (code == 6 || code == 4 || code == 17) return vec3(0.20, 0.50, 0.84); // Glacial sapphire
                if (code == 10) return vec3(0.16, 0.70, 0.68); // BambooJungle emerald lagoon
                if (code == 8)  return vec3(0.24, 0.68, 0.86); // CherryGrove clear spring
                return _WaterTint.rgb;
            }

            void main()
            {
                bool isLava = vSliceLava.y > 0.5;
                float dayFactor = clamp(_SunDirection.w, 0.04, 1.0);
                float sunMask = smoothstep(0.16, 0.48, dayFactor);
                float nightFactor = 1.0 - smoothstep(0.24, 0.58, dayFactor);

                if (isLava)
                {
                    vec2 lavaUv = vTexCoord + vec2(sin(_Time.y * 0.35) * 0.06, _Time.y * 0.04);
                    vec4 lTex = texture(_VoxelAtlas, vec3(lavaUv, vSliceLava.x));
                    float pulse = 0.90 + 0.14 * sin(_Time.y * 3.1 + vWorldPos.x * 0.8 + vWorldPos.z * 0.8);
                    vec3 lavaCol = gammaToLinearSpace(lTex.rgb) * mix(1.9, 2.5, nightFactor) * pulse;
                    fragColor = vec4(lavaCol, 0.99);
                    return;
                }

                vec3 viewVec = _WorldSpaceCameraPos.xyz - vWorldPos;
                float camDist = length(viewVec);
                vec3 viewDir = viewVec / max(camDist, 1e-4);

                // Dual-layer pixel-art caustic texture near camera; single sample past 64m!
                bool isWaterfall = abs(vNormal.y) < 0.5;
                float downFlow = isWaterfall ? -_Time.y * 0.55 : _Time.y * 0.05;
                vec2 uvA = vTexCoord + vec2(_Time.y * 0.045, downFlow);
                vec3 texA = texture(_VoxelAtlas, vec3(uvA, vSliceLava.x)).rgb;
                vec3 caustic = texA;
                if (camDist < 64.0)
                {
                    vec2 uvB = vTexCoord * 0.85 + vec2(-_Time.y * 0.035, downFlow * 0.65 + 0.41);
                    vec3 texB = texture(_VoxelAtlas, vec3(uvB, vSliceLava.x)).rgb;
                    caustic = mix(texA, texB, 0.42);
                }

                float wX = sin(vWorldPos.x * 2.4 + vWorldPos.z * 1.3 + _Time.y * 2.6) * 0.055
                         + cos(vWorldPos.x * 4.8 - vWorldPos.z * 3.1 + _Time.y * 3.5) * 0.025;
                float wZ = cos(vWorldPos.z * 2.5 - vWorldPos.x * 1.5 + _Time.y * 2.2) * 0.055
                         + sin(vWorldPos.z * 4.4 + vWorldPos.x * 3.4 - _Time.y * 3.1) * 0.025;
                vec3 n = normalize(vNormal + vec3(wX, 0.0, wZ));

                vec3 sunDir = normalize(_SunDirection.xyz);
                vec3 moonDir = normalize(vec3(-sunDir.x * 0.60, max(0.38, 0.72 - sunDir.y * 0.30), max(0.38, sunDir.z * 0.85)));

                // Real-time directional shadows cast across the water surface (early-out past shadow distance)!
                float shadowAtten = 1.0;
                if (_DirectionalLightShadowEnabled != 0 && (_ShadowFadeParams.x <= 0.0 || camDist < _ShadowFadeParams.x))
                {
                    float rawShadow = SampleDirectionalShadow(vWorldPos, vNormal);
                    float shadowFade = ComputeShadowFade(vWorldPos);
                    shadowAtten = 1.0 - rawShadow * (1.0 - shadowFade) * 0.75;
                }

                // Depth-based Beer-Lambert absorption: shallow 1-2 blk water = crystal clear aqua; deep = rich sapphire!
                float depth01 = clamp(vPackedLight.r, 0.12, 1.0);
                vec3 shallowTint = DecodeBiomeWaterTint(vPackedLight.a) * vec3(1.22, 1.28, 1.15);
                vec3 deepTint = DecodeBiomeWaterTint(vPackedLight.a) * vec3(0.42, 0.62, 0.92);
                vec3 waterBodyRgb = mix(shallowTint, deepTint, smoothstep(0.15, 0.85, depth01));

                float fresnel = 0.04 + 0.96 * pow(1.0 - max(dot(n, viewDir), 0.0), 4.0);
                float sunSpec = pow(max(dot(n, normalize(sunDir + viewDir)), 0.0), 120.0) * 2.6 * sunMask * shadowAtten;
                float moonSpec = pow(max(dot(n, normalize(moonDir + viewDir)), 0.0), 72.0) * 0.75 * nightFactor;

                float dayWater = (0.36 + 0.64 * vPackedLight.g * mix(0.65, 1.0, shadowAtten)) * sunMask;
                float nightWater = (0.14 + 0.24 * vPackedLight.g) * nightFactor;
                float torchWater = vPackedLight.b * 1.15 * nightFactor;
                float lightFactor = max(dayWater + nightWater, torchWater);

                // Crisp shoreline & waterfall cascade foam!
                float foam = isWaterfall ? clamp((caustic.r - 0.65) * 1.8 + 0.22, 0.0, 0.55)
                                         : (1.0 - smoothstep(0.12, 0.26, depth01)) * clamp((caustic.r - 0.72) * 1.9, 0.0, 0.45);

                vec3 baseCol = gammaToLinearSpace(waterBodyRgb * mix(vec3(0.84), caustic, 0.55)) * lightFactor;
                vec3 reflCol = gammaToLinearSpace(_SkyReflect.rgb) * (sunMask * 1.05 + nightFactor * 0.18);
                vec3 color = mix(baseCol, reflCol, clamp(fresnel * 0.72, 0.0, 0.78));
                color = mix(color, gammaToLinearSpace(vec3(0.92, 0.97, 1.0)) * lightFactor, foam);
                color += _SunGlowColor.rgb * sunSpec * 0.85 + vec3(0.64, 0.80, 1.0) * moonSpec;

                float alpha = clamp(mix(0.46, 0.88, smoothstep(0.12, 0.85, depth01)) + fresnel * 0.26 + foam * 0.25, 0.42, 0.94);

                if (_VoxelFogParams.w > 0.5)
                {
                    float fogT = clamp((camDist - _VoxelFogParams.x) / max(_VoxelFogParams.y - _VoxelFogParams.x, 1.0), 0.0, 1.0);
                    fogT = fogT * fogT * _VoxelFogParams.z;
                    vec3 fogLin = gammaToLinearSpace(_VoxelFogColor.rgb);
                    float sunScatter = pow(max(dot(-viewDir, sunDir), 0.0), 6.0) * 0.34 * sunMask;
                    fogLin += _SunGlowColor.rgb * sunScatter;
                    color = mix(color, fogLin, clamp(fogT, 0.0, 0.96));
                }

                fragColor = vec4(color, alpha);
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
                float2 vSliceLava : TEXCOORD1;
                float3 vNormal : TEXCOORD2;
                float3 vWorldPos : TEXCOORD3;
                float4 vPackedLight : COLOR0;
            };

            VSOutput main(VSInput input)
            {
                float3 wp = TransformPosition(input.vertexPosition);
                float waveAmp = input.vertexTexCoord1.y > 0.5 ? 0.016 : 0.036;
                float wave = sin(wp.x * 0.85 + _Time.y * 2.3) * cos(wp.z * 0.85 + _Time.y * 1.9) * waveAmp;
                float3 displaced = input.vertexPosition + float3(0.0, wave * max(input.vertexNormal.y, 0.0), 0.0);

                VSOutput o;
                o.position = TransformClip(displaced);
                o.vTexCoord = input.vertexTexCoord0;
                o.vSliceLava = input.vertexTexCoord1;
                o.vNormal = input.vertexNormal;
                o.vWorldPos = TransformPosition(displaced);
                o.vPackedLight = input.vertexColor;
                return o;
            }
        }

        Fragment
        {
            #include "StandardLighting"

            Texture2DArray _VoxelAtlas : register(t0);
            SamplerState _VoxelAtlasSampler : register(s0);

            cbuffer DotsVoxelWaterMaterial : register(b2)
            {
                float4 _SunDirection;
                float4 _WaterTint;
                float4 _SkyReflect;
                float4 _VoxelFogColor;
                float4 _VoxelFogParams;
                float4 _SunGlowColor;
            };

            struct PSInput
            {
                float4 position : SV_Position;
                float2 vTexCoord : TEXCOORD0;
                float2 vSliceLava : TEXCOORD1;
                float3 vNormal : TEXCOORD2;
                float3 vWorldPos : TEXCOORD3;
                float4 vPackedLight : COLOR0;
            };

            float3 DecodeBiomeWaterTint(float codeByte)
            {
                int code = (int)(codeByte * 255.0 + 0.5);
                if (code == 11) return float3(0.24, 0.42, 0.30);
                if (code == 13) return float3(0.14, 0.78, 0.76);
                if (code == 14) return float3(0.42, 0.86, 0.88);
                if (code == 6 || code == 4 || code == 17) return float3(0.20, 0.50, 0.84);
                if (code == 10) return float3(0.16, 0.70, 0.68);
                if (code == 8)  return float3(0.24, 0.68, 0.86);
                return _WaterTint.rgb;
            }

            float4 main(PSInput input) : SV_Target
            {
                bool isLava = input.vSliceLava.y > 0.5;
                float dayFactor = clamp(_SunDirection.w, 0.04, 1.0);
                float sunMask = smoothstep(0.16, 0.48, dayFactor);
                float nightFactor = 1.0 - smoothstep(0.24, 0.58, dayFactor);

                if (isLava)
                {
                    float2 lavaUv = input.vTexCoord + float2(sin(_Time.y * 0.35) * 0.06, _Time.y * 0.04);
                    float4 lTex = _VoxelAtlas.Sample(_VoxelAtlasSampler, float3(lavaUv, input.vSliceLava.x));
                    float pulse = 0.90 + 0.14 * sin(_Time.y * 3.1 + input.vWorldPos.x * 0.8 + input.vWorldPos.z * 0.8);
                    float3 lavaCol = gammaToLinearSpace(lTex.rgb) * lerp(1.9, 2.5, nightFactor) * pulse;
                    return float4(lavaCol, 0.99);
                }

                float3 viewVec = _WorldSpaceCameraPos.xyz - input.vWorldPos;
                float camDist = length(viewVec);
                float3 viewDir = viewVec / max(camDist, 1e-4);

                bool isWaterfall = abs(input.vNormal.y) < 0.5;
                float downFlow = isWaterfall ? -_Time.y * 0.55 : _Time.y * 0.05;
                float2 uvA = input.vTexCoord + float2(_Time.y * 0.045, downFlow);
                float3 texA = _VoxelAtlas.Sample(_VoxelAtlasSampler, float3(uvA, input.vSliceLava.x)).rgb;
                float3 caustic = texA;
                if (camDist < 64.0)
                {
                    float2 uvB = input.vTexCoord * 0.85 + float2(-_Time.y * 0.035, downFlow * 0.65 + 0.41);
                    float3 texB = _VoxelAtlas.Sample(_VoxelAtlasSampler, float3(uvB, input.vSliceLava.x)).rgb;
                    caustic = lerp(texA, texB, 0.42);
                }

                float wX = sin(input.vWorldPos.x * 2.4 + input.vWorldPos.z * 1.3 + _Time.y * 2.6) * 0.055
                         + cos(input.vWorldPos.x * 4.8 - input.vWorldPos.z * 3.1 + _Time.y * 3.5) * 0.025;
                float wZ = cos(input.vWorldPos.z * 2.5 - input.vWorldPos.x * 1.5 + _Time.y * 2.2) * 0.055
                         + sin(input.vWorldPos.z * 4.4 + input.vWorldPos.x * 3.4 - _Time.y * 3.1) * 0.025;
                float3 n = normalize(input.vNormal + float3(wX, 0.0, wZ));

                float3 sunDir = normalize(_SunDirection.xyz);
                float3 moonDir = normalize(float3(-sunDir.x * 0.60, max(0.38, 0.72 - sunDir.y * 0.30), max(0.38, sunDir.z * 0.85)));

                float shadowAtten = 1.0;
                if (_ShadowParams0.x != 0.0 && (_ShadowFadeParams.x <= 0.0 || camDist < _ShadowFadeParams.x))
                {
                    float rawShadow = StandardSampleDirectionalShadow(input.vWorldPos, input.vNormal, input.position.xy);
                    float shadowFade = StandardComputeShadowFade(input.vWorldPos);
                    shadowAtten = 1.0 - rawShadow * (1.0 - shadowFade) * 0.75;
                }

                float depth01 = clamp(input.vPackedLight.r, 0.12, 1.0);
                float3 biomeTint = DecodeBiomeWaterTint(input.vPackedLight.a);
                float3 shallowTint = biomeTint * float3(1.22, 1.28, 1.15);
                float3 deepTint = biomeTint * float3(0.42, 0.62, 0.92);
                float3 waterBodyRgb = lerp(shallowTint, deepTint, smoothstep(0.15, 0.85, depth01));

                float fresnel = 0.04 + 0.96 * pow(1.0 - max(dot(n, viewDir), 0.0), 4.0);
                float sunSpec = pow(max(dot(n, normalize(sunDir + viewDir)), 0.0), 120.0) * 2.6 * sunMask * shadowAtten;
                float moonSpec = pow(max(dot(n, normalize(moonDir + viewDir)), 0.0), 72.0) * 0.75 * nightFactor;

                float dayWater = (0.36 + 0.64 * input.vPackedLight.g * lerp(0.65, 1.0, shadowAtten)) * sunMask;
                float nightWater = (0.14 + 0.24 * input.vPackedLight.g) * nightFactor;
                float torchWater = input.vPackedLight.b * 1.15 * nightFactor;
                float lightFactor = max(dayWater + nightWater, torchWater);

                float foam = isWaterfall ? clamp((caustic.r - 0.65) * 1.8 + 0.22, 0.0, 0.55)
                                         : (1.0 - smoothstep(0.12, 0.26, depth01)) * clamp((caustic.r - 0.72) * 1.9, 0.0, 0.45);

                float3 baseCol = gammaToLinearSpace(waterBodyRgb * lerp(float3(0.84, 0.84, 0.84), caustic, 0.55)) * lightFactor;
                float3 reflCol = gammaToLinearSpace(_SkyReflect.rgb) * (sunMask * 1.05 + nightFactor * 0.18);
                float3 color = lerp(baseCol, reflCol, clamp(fresnel * 0.72, 0.0, 0.78));
                color = lerp(color, gammaToLinearSpace(float3(0.92, 0.97, 1.0)) * lightFactor, foam);
                color += _SunGlowColor.rgb * sunSpec * 0.85 + float3(0.64, 0.80, 1.0) * moonSpec;

                float alpha = clamp(lerp(0.46, 0.88, smoothstep(0.12, 0.85, depth01)) + fresnel * 0.26 + foam * 0.25, 0.42, 0.94);

                if (_VoxelFogParams.w > 0.5)
                {
                    float fogT = saturate((camDist - _VoxelFogParams.x) / max(_VoxelFogParams.y - _VoxelFogParams.x, 1.0));
                    fogT = fogT * fogT * _VoxelFogParams.z;
                    float3 fogLin = gammaToLinearSpace(_VoxelFogColor.rgb);
                    float sunScatter = pow(max(dot(-viewDir, sunDir), 0.0), 6.0) * 0.34 * sunMask;
                    fogLin += _SunGlowColor.rgb * sunScatter;
                    color = lerp(color, fogLin, clamp(fogT, 0.0, 0.96));
                }

                return float4(color, alpha);
            }
        }
    ENDSLANG
}
