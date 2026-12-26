Shader "XEngine/Ray Traced Reflections"

Variants
{
    Variant("XENGINE_RT_HARDWARE")
    Variant("XENGINE_RT_COMPUTE")
}

// RT-5c: Unified Ray-Traced Specular Reflections using GGX VNDF importance sampling (Heitz 2018).
// Outputs float4(radiance.rgb, hitDistance) for RT-4 SVGF spatio-temporal denoising.
Pass "RayTracing"
{
    SLANGPROGRAM
    Compute
    {
        #include "ShaderLibrary/UnifiedRayTracing"

        struct RtReflectionParams
        {
            float4 texSizeFrame;    // xy = width, height; z = frameIndex, w = sampleCount
            float4 cameraPosMaxLen; // xyz = camera world pos, w = maxRayLength
            float4 reflSettings;    // x = maxRoughness, y = clampValue, z = maxBounces, w = instanceMask
            float4 lightDirInt;     // xyz = light dir TO light (directional) or light world pos (point), w = light intensity
            float4 lightColorSky;   // rgb = light color, a = sky intensity
            float4 skyColorPad;     // rgb = sky color, a = lightType (0=Dir, 1=Point)
        };

        Texture2D<float4> _WorldPosDepth    : register(t0);
        Texture2D<float4> _WorldNormalRough : register(t1); // xyz = worldNormal, w = roughness
        StructuredBuffer<RtReflectionParams> _Params : register(t2);

        RWTexture2D<float4> _OutReflections : register(u0);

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

        // GGX Visible Normal Distribution Function (VNDF) sampling in tangent space.
        float3 SampleGgxVndf(float3 Ve, float alpha, float2 u)
        {
            float3 Vh = normalize(float3(alpha * Ve.x, alpha * Ve.y, max(Ve.z, 1e-4)));
            float lensq = Vh.x * Vh.x + Vh.y * Vh.y;
            float3 T1 = lensq > 1e-8 ? float3(-Vh.y, Vh.x, 0.0) * rsqrt(lensq) : float3(1.0, 0.0, 0.0);
            float3 T2 = cross(Vh, T1);

            float r = sqrt(saturate(u.x));
            float phi = 6.2831853 * u.y;
            float t1 = r * cos(phi);
            float t2 = r * sin(phi);
            float s = 0.5 * (1.0 + Vh.z);
            t2 = (1.0 - s) * sqrt(max(0.0, 1.0 - t1 * t1)) + s * t2;

            float3 Nh = t1 * T1 + t2 * T2 + sqrt(max(0.0, 1.0 - t1 * t1 - t2 * t2)) * Vh;
            return normalize(float3(alpha * Nh.x, alpha * Nh.y, max(0.0, Nh.z)));
        }

        float3 ShadeHitSurface(XEngineRtHit hit, RtReflectionParams p, uint mask)
        {
            XEngineRtMaterial mat = XEngineRtGetMaterial(hit.MaterialIndex);
            float3 col = mat.emissionAlphaCutoff.rgb;
            bool isPoint = p.skyColorPad.a > 0.5;
            float3 L;
            float maxShadowDist = p.cameraPosMaxLen.w;
            float atten = 1.0;
            if (isPoint)
            {
                float3 toL = p.lightDirInt.xyz - hit.WorldPosition;
                float distSq = dot(toL, toL);
                float dist = sqrt(max(distSq, 1e-6));
                L = toL / dist;
                maxShadowDist = max(dist - 0.015, 0.002);
                atten = 1.0 / (1.0 + 0.45 * distSq);
            }
            else
            {
                L = normalize(p.lightDirInt.xyz);
            }
            float ndotl = max(dot(hit.WorldNormal, L), 0.0);
            float vis = 0.0;
            if (ndotl > 0.0 && p.lightDirInt.w > 0.0)
            {
                XEngineRtRay sRay;
                sRay.Origin = XEngineRtOffsetRayOrigin(hit.WorldPosition, hit.GeometricNormal, 0.004);
                sRay.TMin = 0.001;
                sRay.Direction = L;
                sRay.TMax = maxShadowDist;
                vis = XEngineRtTraceAnyHit(sRay, XENGINE_RT_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH, mask) ? 0.0 : 1.0;
            }
            float3 ambient = mat.albedoOpacity.rgb * p.skyColorPad.rgb * (p.lightColorSky.a * 0.25);
            float3 direct = mat.albedoOpacity.rgb * p.lightColorSky.rgb * (p.lightDirInt.w * atten * ndotl * vis);
            return col + ambient + direct;
        }

        [numthreads(8, 8, 1)]
        void main(uint3 tid : SV_DispatchThreadID)
        {
            RtReflectionParams p = _Params[0];
            uint w = (uint)p.texSizeFrame.x;
            uint h = (uint)p.texSizeFrame.y;
            if (tid.x >= w || tid.y >= h)
                return;

            int2 ip = int2(tid.xy);
            float4 posDepth = _WorldPosDepth.Load(int3(ip, 0));
            if (posDepth.w <= 0.0)
            {
                _OutReflections[tid.xy] = float4(0.0, 0.0, 0.0, 0.0);
                return;
            }

            float4 nr = _WorldNormalRough.Load(int3(ip, 0));
            float roughness = saturate(nr.w);
            if (roughness > p.reflSettings.x)
            {
                _OutReflections[tid.xy] = float4(0.0, 0.0, 0.0, 0.0);
                return;
            }

            float3 worldPos = posDepth.xyz;
            float3 nrm = normalize(nr.xyz + float3(0.0, 1e-6, 0.0));
            float3 V = normalize(p.cameraPosMaxLen.xyz - worldPos);
            if (dot(V, nrm) <= 0.0)
                nrm = -nrm;

            float3 up = abs(nrm.y) < 0.999 ? float3(0.0, 1.0, 0.0) : float3(1.0, 0.0, 0.0);
            float3 T = normalize(cross(up, nrm));
            float3 B = cross(nrm, T);
            float3 Ve = float3(dot(V, T), dot(V, B), max(dot(V, nrm), 1e-4));

            uint frameIdx = (uint)p.texSizeFrame.z;
            int samples = clamp((int)(p.texSizeFrame.w + 0.5), 1, 8);
            float alpha = max(roughness * roughness, 0.002);
            float maxRayLen = max(p.cameraPosMaxLen.w, 1.0);
            float clampVal = max(p.reflSettings.y, 1.0);
            uint mask = max((uint)(p.reflSettings.w + 0.5), 1u);

            float3 radSum = float3(0.0, 0.0, 0.0);
            float hitDistSum = 0.0;

            [loop]
            for (int s = 0; s < samples; s++)
            {
                float2 u = Rand2(tid.xy, frameIdx, (uint)s);
                float3 reflDir;
                if (roughness < 0.03)
                {
                    reflDir = reflect(-V, nrm);
                }
                else
                {
                    float3 Hlocal = SampleGgxVndf(Ve, alpha, u);
                    float3 H = normalize(T * Hlocal.x + B * Hlocal.y + nrm * Hlocal.z);
                    reflDir = reflect(-V, H);
                }

                if (dot(reflDir, nrm) <= 0.0)
                    reflDir = reflect(-V, nrm);

                XEngineRtRay ray;
                ray.Origin = XEngineRtOffsetRayOrigin(worldPos, nrm, 0.004);
                ray.TMin = 0.001;
                ray.Direction = reflDir;
                ray.TMax = maxRayLen;

                XEngineRtHit hit = XEngineRtTraceClosestHit(ray, XENGINE_RT_FLAG_NONE, mask);
                if (hit.IsHit)
                {
                    float3 hitRad = ShadeHitSurface(hit, p, mask);
                    radSum += min(hitRad, clampVal.xxx);
                    hitDistSum += hit.Distance;
                }
                else
                {
                    radSum += p.skyColorPad.rgb * p.lightColorSky.a;
                    hitDistSum += maxRayLen;
                }
            }

            float invS = 1.0 / (float)samples;
            _OutReflections[tid.xy] = float4(radSum * invS, hitDistSum * invS);
        }
    }
    ENDSLANG
}
