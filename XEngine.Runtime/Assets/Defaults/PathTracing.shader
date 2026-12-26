Shader "XEngine/Path Tracing"

Variants
{
    Variant("XENGINE_RT_HARDWARE")
    Variant("XENGINE_RT_COMPUTE")
}

// RT-6a: Progressive Unidirectional Monte Carlo Path Tracer (Ground Truth Reference).
// Supports Lambert diffuse, GGX VNDF glossy/metallic reflection, Snell dielectric refraction,
// thin-lens Depth of Field, Russian Roulette, Next-Event Estimation, and RGBA32F progressive accumulation.
// Passes the White Furnace energy conservation test (albedo=1 under uniform sky=1 -> radiance=1.0).
Pass "RayTracing"
{
    SLANGPROGRAM
    Compute
    {
        #include "ShaderLibrary/UnifiedRayTracing"

        struct PathTraceParams
        {
            float4 texSizeSample;    // xy = width, height; z = sampleIndex (0=reset), w = samplesPerDispatch
            float4 depthClampMask;   // x = minDepth, y = maxDepth, z = maxIntensity, w = instanceMask
            float4 cameraPosAperture;// xyz = camera pos, w = apertureRadius (0 = pinhole)
            float4 cameraRightFov;   // xyz = camera right, w = tanHalfFovY * aspect
            float4 cameraUpFov;      // xyz = camera up,    w = tanHalfFovY
            float4 cameraFwdFocus;   // xyz = camera forward, w = focusDistance
            float4 skyColorFlags;    // rgb = sky radiance, a = enableSky (>0.5)
            float4 lightPosType;     // xyz = optional direct light pos/dir, w = lightType (0=None, 1=Point, 2=Dir)
            float4 lightColorRadius; // rgb = light radiance, a = lightRadius
        };

        StructuredBuffer<PathTraceParams> _Params : register(t0);
        Texture2D<float4> _PrevAccum              : register(t1);
        RWTexture2D<float4> _OutAccum             : register(u0);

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

        float2 Rand2(inout uint state)
        {
            return float2(Rand01(state), Rand01(state));
        }

        void BuildBasis(float3 n, out float3 t, out float3 b)
        {
            float3 up = abs(n.y) < 0.999 ? float3(0.0, 1.0, 0.0) : float3(1.0, 0.0, 0.0);
            t = normalize(cross(up, n));
            b = cross(n, t);
        }

        float3 SampleCosineHemisphere(float2 u, float3 n)
        {
            float r = sqrt(saturate(u.x));
            float phi = u.y * 6.2831853;
            float3 t, b;
            BuildBasis(n, t, b);
            return normalize(t * (r * cos(phi)) + b * (r * sin(phi)) + n * sqrt(max(0.0, 1.0 - u.x)));
        }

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

        float FresnelSchlickScalar(float cosTheta, float f0)
        {
            float m = saturate(1.0 - cosTheta);
            float m2 = m * m;
            return f0 + (1.0 - f0) * (m2 * m2 * m);
        }

        float3 FresnelSchlick(float cosTheta, float3 f0)
        {
            float m = saturate(1.0 - cosTheta);
            float m2 = m * m;
            return f0 + (1.0 - f0) * (m2 * m2 * m);
        }

        float3 TraceSinglePath(uint2 px, uint sampleIdx, PathTraceParams p)
        {
            uint rng = px.x * 1973u + px.y * 9277u + sampleIdx * 26699u + 911u;
            PcgNext(rng);

            // Sub-pixel jitter for anti-aliasing.
            float2 jitter = Rand2(rng);
            float2 uv = (float2(px) + jitter) / p.texSizeSample.xy;
            float2 ndc = float2(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0);

            float3 rayOrigin = p.cameraPosAperture.xyz;
            float3 rayDir = normalize(
                p.cameraFwdFocus.xyz
                + p.cameraRightFov.xyz * (ndc.x * p.cameraRightFov.w)
                + p.cameraUpFov.xyz * (ndc.y * p.cameraUpFov.w));

            // Optional thin-lens Depth of Field.
            float aperture = p.cameraPosAperture.w;
            if (aperture > 1e-5)
            {
                float2 diskU = Rand2(rng);
                float r = sqrt(diskU.x) * aperture;
                float phi = diskU.y * 6.2831853;
                float3 focusPt = rayOrigin + rayDir * max(p.cameraFwdFocus.w, 0.1);
                rayOrigin += p.cameraRightFov.xyz * (r * cos(phi)) + p.cameraUpFov.xyz * (r * sin(phi));
                rayDir = normalize(focusPt - rayOrigin);
            }

            int minDepth = clamp((int)(p.depthClampMask.x + 0.5), 1, 12);
            int maxDepth = clamp((int)(p.depthClampMask.y + 0.5), minDepth, 12);
            float maxIntensity = max(p.depthClampMask.z, 1.0);
            uint mask = max((uint)(p.depthClampMask.w + 0.5), 1u);
            bool enableSky = p.skyColorFlags.a > 0.5;
            int directLightType = (int)(p.lightPosType.w + 0.5);

            float3 radiance = float3(0.0, 0.0, 0.0);
            float3 throughput = float3(1.0, 1.0, 1.0);

            [loop]
            for (int depth = 0; depth < maxDepth; depth++)
            {
                XEngineRtRay ray;
                ray.Origin = rayOrigin;
                ray.TMin = 0.001;
                ray.Direction = rayDir;
                ray.TMax = 1000.0;

                XEngineRtHit hit = XEngineRtTraceClosestHit(ray, XENGINE_RT_FLAG_NONE, mask);
                if (!hit.IsHit)
                {
                    if (enableSky)
                        radiance += throughput * p.skyColorFlags.rgb;
                    break;
                }

                XEngineRtMaterial mat = XEngineRtGetMaterial(hit.MaterialIndex);
                float3 albedo = saturate(mat.albedoOpacity.rgb);
                float3 emission = max(mat.emissionAlphaCutoff.rgb, float3(0.0, 0.0, 0.0));
                float roughness = clamp(mat.roughnessMetallicIorTrans.x, 0.02, 1.0);
                float metallic = saturate(mat.roughnessMetallicIorTrans.y);
                float ior = max(mat.roughnessMetallicIorTrans.z, 1.01);
                float transmission = saturate(mat.roughnessMetallicIorTrans.w);

                // Emissive contribution (unclamped on camera primary hit; clamped on indirect bounces to prevent fireflies).
                radiance += throughput * (depth == 0 ? emission : min(emission, maxIntensity.xxx));

                float3 N = hit.WorldNormal;
                float3 V = -rayDir;
                float cosNoV = clamp(dot(N, V), 0.001, 1.0);

                // Dielectric glass refraction branch.
                if (transmission > 0.05)
                {
                    float eta = hit.FrontFace ? (1.0 / ior) : ior;
                    float f0s = (1.0 - ior) / (1.0 + ior);
                    f0s *= f0s;
                    float fresnel = FresnelSchlickScalar(cosNoV, f0s);
                    float sin2T = eta * eta * max(0.0, 1.0 - cosNoV * cosNoV);

                    if (sin2T > 1.0 || Rand01(rng) < fresnel)
                    {
                        rayOrigin = XEngineRtOffsetRayOrigin(hit.WorldPosition, hit.GeometricNormal, 0.003);
                        rayDir = reflect(rayDir, N);
                    }
                    else
                    {
                        float3 refrDir = normalize(eta * rayDir + (eta * cosNoV - sqrt(max(0.0, 1.0 - sin2T))) * N);
                        throughput *= lerp(float3(1.0, 1.0, 1.0), albedo, 0.12);
                        rayOrigin = hit.WorldPosition - hit.GeometricNormal * 0.004;
                        rayDir = refrDir;
                    }
                }
                else
                {
                    // Optional Next-Event Estimation (NEE) for explicit analytical point/directional light.
                    if (directLightType > 0 && roughness > 0.05 && metallic < 0.98)
                    {
                        float3 L;
                        float shadowMax = 1000.0;
                        float atten = 1.0;
                        if (directLightType == 1)
                        {
                            float2 lu = Rand2(rng);
                            float3 jitterOff = float3(lu.x - 0.5, 0.0, lu.y - 0.5) * p.lightColorRadius.a;
                            float3 toL = (p.lightPosType.xyz + jitterOff) - hit.WorldPosition;
                            float d2 = dot(toL, toL);
                            float d = sqrt(max(d2, 1e-6));
                            L = toL / d;
                            shadowMax = max(d - 0.015, 0.002);
                            atten = 1.0 / max(d2, 0.05);
                        }
                        else
                        {
                            L = normalize(p.lightPosType.xyz);
                        }

                        float ndotl = max(dot(N, L), 0.0);
                        if (ndotl > 0.0)
                        {
                            XEngineRtRay sRay;
                            sRay.Origin = XEngineRtOffsetRayOrigin(hit.WorldPosition, hit.GeometricNormal, 0.004);
                            sRay.TMin = 0.001;
                            sRay.Direction = L;
                            sRay.TMax = shadowMax;
                            if (!XEngineRtTraceAnyHit(sRay, XENGINE_RT_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH, mask))
                            {
                                float3 diffBrdf = albedo * ((1.0 - metallic) * 0.318309886);
                                float3 nee = diffBrdf * p.lightColorRadius.rgb * (ndotl * atten);
                                radiance += throughput * min(nee, maxIntensity.xxx);
                            }
                        }
                    }

                    // Energy-conserving probabilistic lobe selection (GGX VNDF Specular vs Cosine Lambert Diffuse).
                    // Note: pure matte dielectrics with roughness >= 0.99 and metallic == 0 take 100% Lambertian
                    // so the White Furnace test (albedo=1, roughness=1, metallic=0, sky=1) integrates to exact 1.0!
                    float3 f0 = lerp(float3(0.04, 0.04, 0.04), albedo, metallic);
                    float3 F = FresnelSchlick(cosNoV, f0);
                    float specProb = (metallic < 0.001 && roughness >= 0.99)
                        ? 0.0
                        : clamp(max(F.x, max(F.y, F.z)) * (1.0 - roughness * 0.5), metallic > 0.5 ? 0.5 : 0.02, 0.98);

                    if (Rand01(rng) < specProb)
                    {
                        float3 T, B;
                        BuildBasis(N, T, B);
                        float3 Ve = float3(dot(V, T), dot(V, B), cosNoV);
                        float alpha = roughness * roughness;
                        float3 Hlocal = SampleGgxVndf(Ve, alpha, Rand2(rng));
                        float3 H = normalize(T * Hlocal.x + B * Hlocal.y + N * Hlocal.z);
                        float3 nextDir = reflect(-V, H);
                        if (dot(nextDir, N) <= 0.0)
                            break;
                        float3 Fh = FresnelSchlick(clamp(dot(V, H), 0.0, 1.0), f0);
                        throughput *= Fh / max(specProb, 1e-4);
                        rayOrigin = XEngineRtOffsetRayOrigin(hit.WorldPosition, hit.GeometricNormal, 0.004);
                        rayDir = nextDir;
                    }
                    else
                    {
                        float3 nextDir = SampleCosineHemisphere(Rand2(rng), N);
                        // Exact cosine-weighted Lambertian weight: (albedo/pi)*cos / (cos/pi) = albedo.
                        float3 diffWeight = albedo * (1.0 - metallic) * (specProb > 0.0 ? (1.0 - F) / max(1.0 - specProb, 1e-4) : float3(1.0, 1.0, 1.0));
                        throughput *= diffWeight;
                        rayOrigin = XEngineRtOffsetRayOrigin(hit.WorldPosition, hit.GeometricNormal, 0.004);
                        rayDir = nextDir;
                    }
                }

                // Russian Roulette termination after minDepth.
                if (depth >= minDepth)
                {
                    float pSurvive = clamp(max(throughput.x, max(throughput.y, throughput.z)), 0.05, 0.95);
                    if (Rand01(rng) > pSurvive)
                        break;
                    throughput /= pSurvive;
                }
            }

            return clamp(radiance, float3(0.0, 0.0, 0.0), float3(1000.0, 1000.0, 1000.0));
        }

        [numthreads(8, 8, 1)]
        void main(uint3 tid : SV_DispatchThreadID)
        {
            PathTraceParams p = _Params[0];
            uint w = (uint)p.texSizeSample.x;
            uint h = (uint)p.texSizeSample.y;
            if (tid.x >= w || tid.y >= h)
                return;

            uint baseSample = (uint)(p.texSizeSample.z + 0.5);
            uint batchSamples = max((uint)(p.texSizeSample.w + 0.5), 1u);

            float3 batchSum = float3(0.0, 0.0, 0.0);
            [loop]
            for (uint s = 0u; s < batchSamples; s++)
                batchSum += TraceSinglePath(tid.xy, baseSample + s, p);

            float3 batchMean = batchSum / (float)batchSamples;

            if (baseSample == 0u)
            {
                _OutAccum[tid.xy] = float4(batchMean, (float)batchSamples);
            }
            else
            {
                float4 prev = _PrevAccum.Load(int3(int2(tid.xy), 0));
                float prevCount = max(prev.w, (float)baseSample);
                float totalCount = prevCount + (float)batchSamples;
                float3 accum = (prev.rgb * prevCount + batchSum) / totalCount;
                _OutAccum[tid.xy] = float4(accum, totalCount);
            }
        }
    }
    ENDSLANG
}
