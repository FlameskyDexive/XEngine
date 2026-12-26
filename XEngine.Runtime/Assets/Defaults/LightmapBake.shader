Shader "XEngine/Lightmap Bake"

Variants
{
    Variant("XENGINE_RT_HARDWARE")
    Variant("XENGINE_RT_COMPUTE")
}

// RT-6b: Unified GPU Lightmap Texel Baker (direct + multi-bounce Monte Carlo GI).
// Runs identically on Hardware RayQuery and GPU Compute SAH BVH via ShaderLibrary/UnifiedRayTracing.
Pass "BakeTexels"
{
    SLANGPROGRAM
    Compute
    {
        #include "ShaderLibrary/UnifiedRayTracing"

        struct GpuBakeTexel
        {
            float4 posValid; // xyz = world position, w = valid (>0.5)
            float4 normal;   // xyz = world normal,   w = 0
        };

        struct GpuBakeLight
        {
            float4 typePos;        // x = type (0=Dir,1=Point,2=Spot), yzw = position
            float4 dirRange;       // xyz = direction TO light (Dir) or forward (Spot), w = range
            float4 colorIntensity; // rgb = color, a = intensity
            float4 spotShadow;     // x = cosOuter, y = cosInner, z = castShadows, w = shapeRadius
        };

        struct GpuBakeParams
        {
            float4 countsSamples;  // x = texelCount, y = lightCount, z = baseSampleIndex, w = samplesPerPass
            float4 bounceFlags;    // x = maxBounces, y = ignoreAlbedo (>0.5), z = doBackfaceCull (>0.5), w = russianRoulette
            float4 skyColorInt;    // rgb = sky color, a = sky intensity
        };

        StructuredBuffer<GpuBakeTexel>  _Texels : register(t0);
        StructuredBuffer<GpuBakeLight>  _Lights : register(t1);
        StructuredBuffer<GpuBakeParams> _Params : register(t2);

        RWStructuredBuffer<float4> _OutIrradiance : register(u0);

        uint PcgNext(inout uint state)
        {
            state = state * 747796405u + 2891336453u;
            uint word = ((state >> ((state >> 28u) + 4u)) ^ state) * 277803737u;
            return (word >> 22u) ^ word;
        }

        float Rand01(inout uint state)
        {
            return float(PcgNext(state) & 0x00FFFFFFu) / 16777216.0;
        }

        float3 SampleCosineHemisphere(float u1, float u2, float3 n)
        {
            float r = sqrt(saturate(u1));
            float phi = u2 * 6.2831853;
            float3 up = abs(n.y) < 0.999 ? float3(0.0, 1.0, 0.0) : float3(1.0, 0.0, 0.0);
            float3 t = normalize(cross(up, n));
            float3 b = cross(n, t);
            return normalize(t * (r * cos(phi)) + b * (r * sin(phi)) + n * sqrt(max(0.0, 1.0 - u1)));
        }

        float3 EvaluateDirectLights(float3 pos, float3 nrm, uint lightCount, uint rayFlags, inout uint rng)
        {
            float3 sum = float3(0.0, 0.0, 0.0);
            [loop]
            for (uint i = 0u; i < lightCount; i++)
            {
                GpuBakeLight l = _Lights[i];
                int lType = (int)(l.typePos.x + 0.5);
                float3 toLight;
                float atten = 1.0;
                float maxDist = 1e5;

                if (lType == 0)
                {
                    toLight = normalize(l.dirRange.xyz);
                }
                else
                {
                    float3 delta = l.typePos.yzw - pos;
                    float dist = length(delta);
                    float rngDist = max(l.dirRange.w, 0.01);
                    if (dist <= 1e-4 || dist > rngDist)
                        continue;
                    toLight = delta / dist;
                    float distSq = dist * dist;
                    float ratio = distSq / max(rngDist * rngDist, 1e-6);
                    float smooth = saturate(1.0 - ratio * ratio);
                    atten = (smooth * smooth) / max(distSq, 0.02);
                    maxDist = max(dist - 0.01, 0.002);
                    if (lType == 2)
                    {
                        float c = dot(-toLight, normalize(l.dirRange.xyz));
                        atten *= saturate((c - l.spotShadow.x) / max(l.spotShadow.y - l.spotShadow.x, 1e-4));
                    }
                }

                float cosTheta = dot(nrm, toLight);
                if (cosTheta <= 0.0 || atten <= 0.0)
                    continue;

                if (l.spotShadow.z > 0.5)
                {
                    XEngineRtRay sRay;
                    sRay.Origin = XEngineRtOffsetRayOrigin(pos, nrm, 0.004);
                    sRay.TMin = 0.001;
                    sRay.Direction = toLight;
                    sRay.TMax = maxDist;
                    if (XEngineRtTraceAnyHit(sRay, rayFlags | XENGINE_RT_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH, 0xFFu))
                        continue;
                }

                sum += l.colorIntensity.rgb * (l.colorIntensity.a * atten * cosTheta);
            }
            return sum;
        }

        [numthreads(64, 1, 1)]
        void main(uint3 tid : SV_DispatchThreadID)
        {
            GpuBakeParams p = _Params[0];
            uint texelCount = (uint)(p.countsSamples.x + 0.5);
            uint idx = tid.x;
            if (idx >= texelCount)
                return;

            GpuBakeTexel tx = _Texels[idx];
            if (tx.posValid.w < 0.5)
            {
                _OutIrradiance[idx] = float4(0.0, 0.0, 0.0, 0.0);
                return;
            }

            uint lightCount = (uint)(p.countsSamples.y + 0.5);
            uint baseSample = (uint)(p.countsSamples.z + 0.5);
            uint samples = max((uint)(p.countsSamples.w + 0.5), 1u);
            int maxBounces = clamp((int)(p.bounceFlags.x + 0.5), 0, 8);
            bool ignoreAlbedo = p.bounceFlags.y > 0.5;
            uint rayFlags = p.bounceFlags.z > 0.5 ? XENGINE_RT_FLAG_CULL_BACK_FACING_TRIANGLES : XENGINE_RT_FLAG_NONE;
            float3 skyRad = p.skyColorInt.rgb * max(p.skyColorInt.a, 0.0);

            float3 pos = tx.posValid.xyz;
            float3 nrm = normalize(tx.normal.xyz + float3(0.0, 1e-6, 0.0));

            uint rng = idx * 747796405u + baseSample * 26699u + 1337u;
            PcgNext(rng);

            float3 direct = EvaluateDirectLights(pos, nrm, lightCount, rayFlags, rng);
            float3 indirectSum = float3(0.0, 0.0, 0.0);

            [loop]
            for (uint s = 0u; s < samples; s++)
            {
                float3 curPos = pos;
                float3 curNrm = nrm;
                float3 throughput = float3(1.0, 1.0, 1.0);

                [loop]
                for (int b = 0; b < maxBounces; b++)
                {
                    float3 dir = SampleCosineHemisphere(Rand01(rng), Rand01(rng), curNrm);
                    XEngineRtRay ray;
                    ray.Origin = XEngineRtOffsetRayOrigin(curPos, curNrm, 0.004);
                    ray.TMin = 0.001;
                    ray.Direction = dir;
                    ray.TMax = 1e5;

                    XEngineRtHit hit = XEngineRtTraceClosestHit(ray, rayFlags, 0xFFu);
                    if (!hit.IsHit)
                    {
                        indirectSum += throughput * skyRad;
                        break;
                    }

                    XEngineRtMaterial mat = XEngineRtGetMaterial(hit.MaterialIndex);
                    float3 hitAlbedo = ignoreAlbedo ? float3(1.0, 1.0, 1.0) : saturate(mat.albedoOpacity.rgb);
                    float3 hitEmission = max(mat.emissionAlphaCutoff.rgb, float3(0.0, 0.0, 0.0));
                    indirectSum += throughput * hitEmission;

                    float3 hitDirect = EvaluateDirectLights(hit.WorldPosition, hit.WorldNormal, lightCount, rayFlags, rng);
                    indirectSum += throughput * hitAlbedo * hitDirect;

                    throughput *= hitAlbedo;
                    curPos = hit.WorldPosition;
                    curNrm = hit.WorldNormal;
                }
            }

            float3 sampleIrr = direct + (maxBounces > 0 ? (indirectSum / (float)samples) : float3(0.0, 0.0, 0.0));
            sampleIrr = clamp(sampleIrr, float3(0.0, 0.0, 0.0), float3(64.0, 64.0, 64.0));

            if (baseSample == 0u)
            {
                _OutIrradiance[idx] = float4(sampleIrr, (float)samples);
            }
            else
            {
                float4 prev = _OutIrradiance[idx];
                float prevCount = max(prev.w, (float)baseSample);
                float totalCount = prevCount + (float)samples;
                float3 blended = (prev.rgb * prevCount + sampleIrr * (float)samples) / totalCount;
                _OutIrradiance[idx] = float4(blended, totalCount);
            }
        }
    }
    ENDSLANG
}

// RT-6b Pass 1: GPU L2 Spherical Harmonics Light Probe Baker (9 RGB SH coefficients per probe).
Pass "BakeProbes"
{
    SLANGPROGRAM
    Compute
    {
        #include "ShaderLibrary/UnifiedRayTracing"

        struct GpuBakeLight
        {
            float4 typePos;
            float4 dirRange;
            float4 colorIntensity;
            float4 spotShadow;
        };

        struct GpuBakeParams
        {
            float4 countsSamples;  // x = probeCount, y = lightCount, z = seed, w = probeSamples
            float4 bounceFlags;
            float4 skyColorInt;    // rgb = sky, a = intensity
        };

        StructuredBuffer<float4>        _ProbePositions : register(t0); // xyz = world pos
        StructuredBuffer<GpuBakeLight>  _Lights         : register(t1);
        StructuredBuffer<GpuBakeParams> _Params         : register(t2);

        // 9 float4 SH coefficients per probe (L0 + L1 + L2).
        RWStructuredBuffer<float4> _OutProbeSH : register(u0);

        uint PcgNext(inout uint state)
        {
            state = state * 747796405u + 2891336453u;
            uint word = ((state >> ((state >> 28u) + 4u)) ^ state) * 277803737u;
            return (word >> 22u) ^ word;
        }

        float Rand01(inout uint state)
        {
            return float(PcgNext(state) & 0x00FFFFFFu) / 16777216.0;
        }

        [numthreads(64, 1, 1)]
        void main(uint3 tid : SV_DispatchThreadID)
        {
            GpuBakeParams p = _Params[0];
            uint probeCount = (uint)(p.countsSamples.x + 0.5);
            uint idx = tid.x;
            if (idx >= probeCount)
                return;

            float3 probePos = _ProbePositions[idx].xyz;
            uint lightCount = (uint)(p.countsSamples.y + 0.5);
            uint samples = clamp((uint)(p.countsSamples.w + 0.5), 16u, 512u);
            float3 skyRad = p.skyColorInt.rgb * max(p.skyColorInt.a, 0.0);

            float3 sh[9];
            [unroll]
            for (int c = 0; c < 9; c++)
                sh[c] = float3(0.0, 0.0, 0.0);

            uint rng = idx * 1973u + (uint)(p.countsSamples.z + 0.5) * 9277u + 42u;
            PcgNext(rng);

            float weight = 12.5663706 / (float)samples; // 4*pi / N (uniform sphere PDF = 1/(4*pi))

            [loop]
            for (uint s = 0u; s < samples; s++)
            {
                float z = 1.0 - 2.0 * Rand01(rng);
                float r = sqrt(max(0.0, 1.0 - z * z));
                float phi = 6.2831853 * Rand01(rng);
                float3 d = float3(r * cos(phi), z, r * sin(phi));

                XEngineRtRay ray;
                ray.Origin = probePos;
                ray.TMin = 0.002;
                ray.Direction = d;
                ray.TMax = 1e5;

                float3 L = skyRad;
                XEngineRtHit hit = XEngineRtTraceClosestHit(ray, XENGINE_RT_FLAG_NONE, 0xFFu);
                if (hit.IsHit)
                {
                    XEngineRtMaterial mat = XEngineRtGetMaterial(hit.MaterialIndex);
                    L = max(mat.emissionAlphaCutoff.rgb, float3(0.0, 0.0, 0.0));
                    float3 albedo = saturate(mat.albedoOpacity.rgb);

                    [loop]
                    for (uint li = 0u; li < lightCount; li++)
                    {
                        GpuBakeLight lt = _Lights[li];
                        int lType = (int)(lt.typePos.x + 0.5);
                        float3 toL;
                        float atten = 1.0;
                        float maxD = 1e5;
                        if (lType == 0)
                        {
                            toL = normalize(lt.dirRange.xyz);
                        }
                        else
                        {
                            float3 dl = lt.typePos.yzw - hit.WorldPosition;
                            float dist = length(dl);
                            if (dist <= 1e-4 || dist > max(lt.dirRange.w, 0.01))
                                continue;
                            toL = dl / dist;
                            atten = 1.0 / max(dist * dist, 0.02);
                            maxD = max(dist - 0.01, 0.002);
                        }
                        float ndotl = max(dot(hit.WorldNormal, toL), 0.0);
                        if (ndotl <= 0.0) continue;
                        XEngineRtRay sRay;
                        sRay.Origin = XEngineRtOffsetRayOrigin(hit.WorldPosition, hit.GeometricNormal, 0.004);
                        sRay.TMin = 0.001;
                        sRay.Direction = toL;
                        sRay.TMax = maxD;
                        if (!XEngineRtTraceAnyHit(sRay, XENGINE_RT_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH, 0xFFu))
                            L += albedo * lt.colorIntensity.rgb * (lt.colorIntensity.a * atten * ndotl);
                    }
                }

                // Real L2 Spherical Harmonics basis evaluation.
                float y0 = 0.28209479;
                float y1 = 0.48860251 * d.y;
                float y2 = 0.48860251 * d.z;
                float y3 = 0.48860251 * d.x;
                float y4 = 1.09254843 * d.x * d.y;
                float y5 = 1.09254843 * d.y * d.z;
                float y6 = 0.31539157 * (3.0 * d.z * d.z - 1.0);
                float y7 = 1.09254843 * d.x * d.z;
                float y8 = 0.54627422 * (d.x * d.x - d.y * d.y);

                float3 Lw = L * weight;
                sh[0] += Lw * y0;
                sh[1] += Lw * y1;
                sh[2] += Lw * y2;
                sh[3] += Lw * y3;
                sh[4] += Lw * y4;
                sh[5] += Lw * y5;
                sh[6] += Lw * y6;
                sh[7] += Lw * y7;
                sh[8] += Lw * y8;
            }

            uint baseOut = idx * 9u;
            [unroll]
            for (int c = 0; c < 9; c++)
                _OutProbeSH[baseOut + (uint)c] = float4(sh[c], 0.0);
        }
    }
    ENDSLANG
}
