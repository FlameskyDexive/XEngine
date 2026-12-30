Shader "XEngine/Surface Cache Unified"

Variants
{
    Variant("XENGINE_RT_HARDWARE")
    Variant("XENGINE_RT_COMPUTE")
}

// Unified Ray Tracing Surface Cache GI estimator (RT-3):
// Runs identically on Hardware Inline RayQuery (D3D12 DXR 1.1 / Vulkan VK_KHR_ray_query / Metal 2.3+)
// and GPU Compute 8-bin SAH BVH fallback via ShaderLibrary/UnifiedRayTracing.
Pass "EstimateUnified"
{
    SLANGPROGRAM
    Compute
    {
        #include "ShaderLibrary/UnifiedRayTracing"

        struct SurfaceCachePatch
        {
            float4 position;
            float4 normal;
            float4 irradianceConfidence;
        };

        struct GpuLight
        {
            float4 typePos;        // x = type (0=Dir,1=Point,2=Spot), yzw = position
            float4 dirRange;       // xyz = directionToLight, w = range
            float4 colorIntensity; // rgb = color, a = intensity
            float4 spotShadow;     // x = cosOuter, y = cosInner, z = castShadows, w = 0
        };

        struct GpuEstimateParams
        {
            float4 skyAndIntensity; // rgb = skyColor, a = skyIntensity
            float4 countsAndFlags;  // x = patchCount, y = lightCount, z = reserved, w = multiBounce
            float4 sliceRange;      // x = startPatch, y = batchCount (0 = all), z = 0, w = 0
        };

        StructuredBuffer<GpuEstimateParams> _Params : register(t0);
        StructuredBuffer<GpuLight>          _Lights : register(t1);
        RWStructuredBuffer<SurfaceCachePatch> _Patches : register(u0);

        // Cosine-weighted disk strata shared with SurfaceCacheLightingIntegrator.
        static const float3 kBounceDirs[8] =
        {
            float3(0.25000000, 0.00000000, 0.96824584),
            float3(-0.31929009, 0.29249588, 0.90138782),
            float3(0.04887247, -0.55687654, 0.82915620),
            float3(0.40244448, 0.52491756, 0.75000000),
            float3(-0.73853511, -0.13063646, 0.66143783),
            float3(0.69960493, -0.44503139, 0.55901699),
            float3(-0.23400416, 0.87048380, 0.43301270),
            float3(-0.44627131, -0.85926825, 0.25000000)
        };

        float3 EvaluateDirectUnified(float3 pos, float3 nrm, float3 albedo, uint lightCount, float3 sky, float skyIntensity)
        {
            float3 result = max(sky, float3(0.0, 0.0, 0.0)) * max(skyIntensity, 0.0) * albedo;
            [loop]
            for (uint i = 0u; i < lightCount; i++)
            {
                GpuLight l = _Lights[i];
                int lType = (int)(l.typePos.x + 0.5);
                float3 toLight;
                float atten = 1.0;
                float maxDist = 1e6;
                if (lType == 0)
                {
                    toLight = l.dirRange.xyz;
                }
                else
                {
                    float3 delta = l.typePos.yzw - pos;
                    float dist = length(delta);
                    float rng = max(l.dirRange.w, 0.001);
                    if (dist <= 1e-5 || dist > rng)
                        continue;
                    toLight = delta / dist;
                    float distSq = dist * dist;
                    float ratio = distSq / max(rng * rng, 1e-6);
                    float smooth = saturate(1.0 - ratio * ratio);
                    atten = (smooth * smooth) / max(distSq, 0.01);
                    maxDist = max(dist - 0.004, 0.001);
                    if (lType == 2)
                    {
                        float c = dot(-toLight, l.dirRange.xyz);
                        atten *= saturate((c - l.spotShadow.x) / max(l.spotShadow.y - l.spotShadow.x, 1e-4));
                    }
                }

                float cosTheta = dot(nrm, toLight);
                if (cosTheta <= 0.0 || atten <= 0.0)
                    continue;

                if (l.spotShadow.z > 0.5)
                {
                    float bias = lType == 0 ? 0.005 : clamp(maxDist * 0.004, 0.005, 0.04);
                    XEngineRtRay shadowRay;
                    shadowRay.Origin = pos + nrm * bias;
                    shadowRay.TMin = 0.001;
                    shadowRay.Direction = toLight;
                    shadowRay.TMax = maxDist;
                    if (XEngineRtTraceAnyHit(shadowRay, XENGINE_RT_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH, 0xFFu))
                        continue;
                }

                result += albedo * l.colorIntensity.rgb * (l.colorIntensity.a * atten * cosTheta);
            }
            return clamp(result, float3(0.0, 0.0, 0.0), float3(64.0, 64.0, 64.0));
        }

        [numthreads(64, 1, 1)]
        void main(uint3 tid : SV_DispatchThreadID)
        {
            GpuEstimateParams p = _Params[0];
            uint patchCount = (uint)p.countsAndFlags.x;
            uint startPatch = (uint)p.sliceRange.x;
            uint batchCount = (uint)p.sliceRange.y;
            if (batchCount == 0u)
                batchCount = patchCount;

            uint idx = startPatch + tid.x;
            if (tid.x >= batchCount || idx >= patchCount)
                return;

            uint lightCount = (uint)p.countsAndFlags.y;
            bool multiBounce = p.countsAndFlags.w > 0.5;
            float3 sky = p.skyAndIntensity.rgb;
            float skyIntensity = p.skyAndIntensity.a;

            SurfaceCachePatch patch = _Patches[idx];
            float3 pos = patch.position.xyz;
            float3 nrm = normalize(patch.normal.xyz + float3(0.0, 1e-6, 0.0));

            float3 irr = float3(0.0);
            float3 axis = abs(nrm.y) < 0.95 ? float3(0,1,0) : float3(1,0,0);
            float3 tangent = normalize(cross(axis, nrm));
            float3 bitangent = cross(nrm, tangent);
            float3 ambient = max(sky, 0.0) * max(skyIntensity, 0.0);
            [loop]
            for (int r = 0; r < 8; r++)
            {
                float3 xi = kBounceDirs[r];
                float3 dir = tangent * xi.x + bitangent * xi.y + nrm * xi.z;

                XEngineRtRay bounceRay;
                bounceRay.Origin = pos + nrm * 0.003;
                bounceRay.TMin = 0.001;
                bounceRay.Direction = dir;
                bounceRay.TMax = 1e6;

                XEngineRtHit hit = XEngineRtTraceClosestHit(bounceRay, XENGINE_RT_FLAG_NONE, 0xFFu);
                if (!hit.IsHit)
                {
                    irr += ambient * (saturate(0.25 + dir.y * 1.5) / 8.0);
                    continue;
                }

                XEngineRtMaterial hitMat = XEngineRtGetMaterial(hit.MaterialIndex);
                float3 incoming = hitMat.emissionAlphaCutoff.rgb;
                if (multiBounce)
                {
                    incoming += EvaluateDirectUnified(
                        hit.WorldPosition,
                        dot(hit.WorldNormal, dir) > 0.0 ? -hit.WorldNormal : hit.WorldNormal,
                        hitMat.albedoOpacity.rgb,
                        lightCount,
                        ambient,
                        0.12);
                }
                irr += incoming * (0.5 / 8.0);
            }

            irr = clamp(irr, float3(0.0, 0.0, 0.0), float3(64.0, 64.0, 64.0));
            float prevConf = saturate(patch.irradianceConfidence.w);
            float response = prevConf <= 0.001 ? 1.0 : 0.25;
            float3 blended = lerp(max(patch.irradianceConfidence.xyz, float3(0.0, 0.0, 0.0)), irr, response);
            patch.irradianceConfidence = float4(blended, min(1.0, prevConf + 0.25));
            _Patches[idx] = patch;
        }
    }
    ENDSLANG
}
