Shader "DotsVoxel/SkyDome"

Variants
{
}

Properties
{
    _ZenithColor ("Zenith Color", Color) = (0.16, 0.44, 0.88, 1.0)
    _HorizonColor ("Horizon Color", Color) = (0.64, 0.84, 0.98, 1.0)
    _GroundColor ("Lower Sky Color", Color) = (0.36, 0.52, 0.68, 1.0)
    _SunDirection ("Sun Direction (xyz) DayFactor (w)", Vector4) = (0.48, 0.64, -0.34, 1.0)
    _SunGlowColor ("Sun Halo / Sunset Color", Color) = (1.60, 1.15, 0.72, 1.0)
    _MoonDirection ("Moon Direction (xyz) NightFactor (w)", Vector4) = (-0.36, 0.52, 0.64, 0.0)
}

Pass "DotsVoxelSkyDome"
{
    Tags { "RenderOrder" = "Opaque" }
    Cull None
    ZWrite Off
    ZTest Lequal

    GLSLPROGRAM
        Vertex
        {
            #include "XEngineCG"
            #include "VertexAttributes"

            out vec3 vDir;

            void main()
            {
                gl_Position = TransformSkyboxClip(vertexPosition);
                vDir = normalize(vertexPosition);
            }
        }

        Fragment
        {
            #include "XEngineCG"

            layout (location = 0) out vec4 fragColor;
            in vec3 vDir;

            uniform vec4 _ZenithColor;
            uniform vec4 _HorizonColor;
            uniform vec4 _GroundColor;
            uniform vec4 _SunDirection;
            uniform vec4 _SunGlowColor;
            uniform vec4 _MoonDirection;

            float SkyHash31(vec3 p)
            {
                p = fract(p * 0.1031);
                p += dot(p, p.yzx + 33.33);
                return fract((p.x + p.y) * p.z);
            }

            void main()
            {
                vec3 d = normalize(vDir);
                float h = d.y;
                float dayFactor = clamp(_SunDirection.w, 0.0, 1.0);
                float nightFactor = clamp(_MoonDirection.w, 0.0, 1.0);

                vec3 zenith = gammaToLinearSpace(_ZenithColor.rgb);
                vec3 horizon = gammaToLinearSpace(_HorizonColor.rgb);
                vec3 ground = gammaToLinearSpace(_GroundColor.rgb);

                float upT = pow(clamp(h, 0.0, 1.0), 0.52);
                vec3 sky = mix(horizon, zenith, upT);
                if (h < 0.0)
                    sky = mix(horizon, ground, clamp(-h * 3.5, 0.0, 1.0));

                // Mie forward sun scattering + golden sunset horizon band (strictly masked off at night!)
                vec3 sunDir = normalize(_SunDirection.xyz);
                float sunMask = smoothstep(0.14, 0.46, dayFactor);
                float sunCos = max(dot(d, sunDir), 0.0);
                float horizonBand = exp(-abs(h) * 5.5);
                float sunsetPeak = smoothstep(0.14, 0.45, dayFactor) * (1.0 - smoothstep(0.55, 0.86, dayFactor));
                vec3 sunGlowLin = _SunGlowColor.rgb;

                float mieWide = pow(sunCos, 6.0) * (0.20 + 0.58 * sunsetPeak) * (0.30 + 0.70 * horizonBand) * sunMask;
                float mieCorona = pow(sunCos, 96.0) * 1.15 * sunMask;
                sky += sunGlowLin * (mieWide + mieCorona);

                // Subtle cool silver-blue lunar aura + crisp procedural twinkling night starfield
                if (nightFactor > 0.02 && h > -0.02)
                {
                    vec3 moonDir = normalize(_MoonDirection.xyz);
                    float moonCos = max(dot(d, moonDir), 0.0);
                    sky += vec3(0.14, 0.22, 0.40) * pow(moonCos, 16.0) * nightFactor * 0.55;

                    vec3 starCell = floor(d * 175.0);
                    float rnd = SkyHash31(starCell);
                    if (rnd > 0.992)
                    {
                        float twinkle = 0.65 + 0.35 * sin(_Time.y * (2.5 + fract(rnd * 97.0) * 4.5) + rnd * 62.8);
                        float starFade = smoothstep(0.03, 0.25, h) * nightFactor;
                        float brightness = (rnd - 0.992) / 0.008;
                        vec3 starTint = mix(vec3(0.82, 0.90, 1.0), vec3(1.0, 0.92, 0.80), fract(rnd * 43.0));
                        sky += starTint * (brightness * brightness * 2.2 * twinkle * starFade);
                    }
                }

                fragColor = vec4(sky, 1.0);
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
                float3 vDir : TEXCOORD0;
            };

            VSOutput main(VSInput input)
            {
                VSOutput o;
                o.position = TransformSkyboxClip(input.vertexPosition);
                o.vDir = normalize(input.vertexPosition);
                return o;
            }
        }

        Fragment
        {
            #include "XEngineCG"

            cbuffer DotsVoxelSkyDomeMaterial : register(b2)
            {
                float4 _ZenithColor;
                float4 _HorizonColor;
                float4 _GroundColor;
                float4 _SunDirection;
                float4 _SunGlowColor;
                float4 _MoonDirection;
            };

            struct PSInput
            {
                float4 position : SV_Position;
                float3 vDir : TEXCOORD0;
            };

            float SkyHash31(float3 p)
            {
                p = frac(p * 0.1031);
                p += dot(p, p.yzx + 33.33);
                return frac((p.x + p.y) * p.z);
            }

            float4 main(PSInput input) : SV_Target
            {
                float3 d = normalize(input.vDir);
                float h = d.y;
                float dayFactor = saturate(_SunDirection.w);
                float nightFactor = saturate(_MoonDirection.w);

                float3 zenith = gammaToLinearSpace(_ZenithColor.rgb);
                float3 horizon = gammaToLinearSpace(_HorizonColor.rgb);
                float3 ground = gammaToLinearSpace(_GroundColor.rgb);

                float upT = pow(saturate(h), 0.52);
                float3 sky = lerp(horizon, zenith, upT);
                if (h < 0.0)
                    sky = lerp(horizon, ground, saturate(-h * 3.5));

                float3 sunDir = normalize(_SunDirection.xyz);
                float sunMask = smoothstep(0.14, 0.46, dayFactor);
                float sunCos = max(dot(d, sunDir), 0.0);
                float horizonBand = exp(-abs(h) * 5.5);
                float sunsetPeak = smoothstep(0.14, 0.45, dayFactor) * (1.0 - smoothstep(0.55, 0.86, dayFactor));
                float3 sunGlowLin = _SunGlowColor.rgb;

                float mieWide = pow(sunCos, 6.0) * (0.20 + 0.58 * sunsetPeak) * (0.30 + 0.70 * horizonBand) * sunMask;
                float mieCorona = pow(sunCos, 96.0) * 1.15 * sunMask;
                sky += sunGlowLin * (mieWide + mieCorona);

                if (nightFactor > 0.02 && h > -0.02)
                {
                    float3 moonDir = normalize(_MoonDirection.xyz);
                    float moonCos = max(dot(d, moonDir), 0.0);
                    sky += float3(0.14, 0.22, 0.40) * pow(moonCos, 16.0) * nightFactor * 0.55;

                    float3 starCell = floor(d * 175.0);
                    float rnd = SkyHash31(starCell);
                    if (rnd > 0.992)
                    {
                        float twinkle = 0.65 + 0.35 * sin(_Time.y * (2.5 + frac(rnd * 97.0) * 4.5) + rnd * 62.8);
                        float starFade = smoothstep(0.03, 0.25, h) * nightFactor;
                        float brightness = (rnd - 0.992) / 0.008;
                        float3 starTint = lerp(float3(0.82, 0.90, 1.0), float3(1.0, 0.92, 0.80), frac(rnd * 43.0));
                        sky += starTint * (brightness * brightness * 2.2 * twinkle * starFade);
                    }
                }

                return float4(sky, 1.0);
            }
        }
    ENDSLANG
}
