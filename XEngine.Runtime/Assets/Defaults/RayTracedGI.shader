Shader "XEngine/Ray Traced GI"

Variants
{
    Variant("XENGINE_RT_HARDWARE")
    Variant("XENGINE_RT_COMPUTE")
}

// RT-5d: Per-pixel Ray-Traced Diffuse Global Illumination (cosine-weighted Final Gather).
// Outputs float4(irradiance.rgb, avgHitDistance) for RT-4 SVGF spatio-temporal denoising.
Pass "RayTracing"
{
    SLANGPROGRAM
    Compute
    {
        #include "ShaderLibrary/UnifiedRayTracing"

        struct RtGiParams
        {
            float4 texSizeFrame;    // xy = width, height; z = frameIndex, w = sampleCount
            float4 giSettings;      // x = maxRayLength, y = intensity, z = clampValue, w = instanceMask
            float4 lightDirInt;     // xyz = light dir TO light (Dir) or light pos (Point), w = light intensity
            float4 lightColorSky;   // rgb = light color, a = sky intensity
            float4 skyColorPad;     // rgb = sky color, a = lightType (0=Dir, 1=Point)
        };

        Texture2D<float4> _WorldPosDepth    : register(t0);
        Texture2D<float4> _WorldNormalRough : register(t1);
        StructuredBuffer<RtGiParams> _Params : register(t2);

        RWTexture2D<float4> _OutGi          : register(u0);

        uint PcgHash(uint v)
        {
            uint state = v * 747796405u + 2891336453u;
            uint word = ((state >> ((state >> 28u) + 4u)) ^ state) * 277803737u;
            return (word >> 22u) ^ word;
        }

        float2 Rand2(uint2 px, uint frame, uint sampleIdx)
        {
            uint seed = px.x * 1973u + px.y * 9277u + frame * 26699u + sampleIdx * 374761393u;
            uint h0 = PcgHash(seed);
            uint h1 = PcgHash(h0 ^ 0x9E3779B9u);
            return float2(float(h0 & 0x00FFFFFFu) / 16777216.0, float(h1 & 0x00FFFFFFu) / 16777216.0);
        }

        float3 SampleCosineHemisphere(float2 u, float3 n)
        {
            float r = sqrt(saturate(u.x));
            float phi = u.y * 6.2831853;
            float x = r * cos(phi);
            float y = r * sin(phi);
            float z = sqrt(max(0.0, 1.0 - u.x));

            float3 up = abs(n.y) < 0.999 ? float3(0.0, 1.0, 0.0) : float3(1.0, 0.0, 0.0);
            float3 t = normalize(cross(up, n));
            float3 b = cross(n, t);
            return normalize(t * x + b * y + n * z);
        }

        [numthreads(8, 8, 1)]
        void main(uint3 tid : SV_DispatchThreadID)
        {
            RtGiParams p = _Params[0];
            uint w = (uint)p.texSizeFrame.x;
            uint h = (uint)p.texSizeFrame.y;
            if (tid.x >= w || tid.y >= h)
                return;

            int2 ip = int2(tid.xy);
            float4 posDepth = _WorldPosDepth.Load(int3(ip, 0));
            if (posDepth.w <= 0.0)
            {
                _OutGi[tid.xy] = float4(0.0, 0.0, 0.0, 0.0);
                return;
            }

            float3 worldPos = posDepth.xyz;
            float3 nrm = _WorldNormalRough.Load(int3(ip, 0)).xyz;
            float nLen = length(nrm);
            nrm = nLen > 1e-4 ? nrm / nLen : float3(0.0, 1.0, 0.0);

            uint frameIdx = (uint)p.texSizeFrame.z;
            int samples = clamp((int)(p.texSizeFrame.w + 0.5), 1, 16);
            float maxLen = max(p.giSettings.x, 0.5);
            float intensity = max(p.giSettings.y, 0.0);
            float clampVal = max(p.giSettings.z, 1.0);
            uint mask = max((uint)(p.giSettings.w + 0.5), 1u);

            bool isPoint = p.skyColorPad.a > 0.5;
            float3 dirLightL = isPoint ? float3(0.0, 1.0, 0.0) : normalize(p.lightDirInt.xyz);
            float3 origin = XEngineRtOffsetRayOrigin(worldPos, nrm, 0.004);
            float3 irrSum = float3(0.0, 0.0, 0.0);
            float distSum = 0.0;

            [loop]
            for (int s = 0; s < samples; s++)
            {
                float2 u = Rand2(tid.xy, frameIdx, (uint)s);
                float3 dir = SampleCosineHemisphere(u, nrm);

                XEngineRtRay ray;
                ray.Origin = origin;
                ray.TMin = 0.001;
                ray.Direction = dir;
                ray.TMax = maxLen;

                XEngineRtHit hit = XEngineRtTraceClosestHit(ray, XENGINE_RT_FLAG_NONE, mask);
                if (hit.IsHit)
                {
                    XEngineRtMaterial mat = XEngineRtGetMaterial(hit.MaterialIndex);
                    float3 incoming = mat.emissionAlphaCutoff.rgb;
                    float3 L = dirLightL;
                    float shadowMax = maxLen;
                    float atten = 1.0;
                    if (isPoint)
                    {
                        float3 toL = p.lightDirInt.xyz - hit.WorldPosition;
                        float distSq = dot(toL, toL);
                        float dist = sqrt(max(distSq, 1e-6));
                        L = toL / dist;
                        shadowMax = max(dist - 0.015, 0.002);
                        atten = 1.0 / (1.0 + 0.45 * distSq);
                    }
                    float ndotl = max(dot(hit.WorldNormal, L), 0.0);
                    if (ndotl > 0.0 && p.lightDirInt.w > 0.0)
                    {
                        XEngineRtRay sRay;
                        sRay.Origin = XEngineRtOffsetRayOrigin(hit.WorldPosition, hit.GeometricNormal, 0.004);
                        sRay.TMin = 0.001;
                        sRay.Direction = L;
                        sRay.TMax = shadowMax;
                        if (!XEngineRtTraceAnyHit(sRay, XENGINE_RT_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH, mask))
                            incoming += mat.albedoOpacity.rgb * p.lightColorSky.rgb * (p.lightDirInt.w * atten * ndotl);
                    }
                    incoming += mat.albedoOpacity.rgb * p.skyColorPad.rgb * (p.lightColorSky.a * 0.25);
                    irrSum += min(incoming, clampVal.xxx);
                    distSum += hit.Distance;
                }
                else
                {
                    irrSum += p.skyColorPad.rgb * p.lightColorSky.a;
                    distSum += maxLen;
                }
            }

            float invS = 1.0 / (float)samples;
            _OutGi[tid.xy] = float4(irrSum * (invS * intensity), distSum * invS);
        }
    }
    ENDSLANG
}
