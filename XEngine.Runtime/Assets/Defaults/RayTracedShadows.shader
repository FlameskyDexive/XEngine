Shader "XEngine/Ray Traced Shadows"

Variants
{
    Variant("XENGINE_RT_HARDWARE")
    Variant("XENGINE_RT_COMPUTE")
}

// RT-5a: Unified Ray-Traced Area Shadows (directional cone, point sphere, spot sphere).
// Outputs float4(visibility, avgHitDistance, 0, 1) for RT-4 penumbra-aware ShadowFilter.
Pass "RayTracing"
{
    SLANGPROGRAM
    Compute
    {
        #include "ShaderLibrary/UnifiedRayTracing"

        struct RtShadowParams
        {
            float4 texSizeFrame;    // xy = width, height; z = frameIndex, w = sampleCount
            float4 lightTypePos;    // x = type (0=Dir,1=Point,2=Spot), yzw = light world position
            float4 lightDirRadius;  // xyz = direction TO light (Dir) or light forward (Spot), w = tanHalfAngular (Dir) or shapeRadius (Point/Spot)
            float4 rangeBiasFlags;  // x = maxRange, y = normalBias, z = cosOuterSpot, w = instanceMask
        };

        Texture2D<float4> _WorldPosDepth      : register(t0); // xyz = worldPos, w = linearDepth (<=0 = sky)
        Texture2D<float4> _WorldNormalRough   : register(t1); // xyz = worldNormal, w = roughness
        StructuredBuffer<RtShadowParams> _Params : register(t2);

        RWTexture2D<float4> _OutShadowMask    : register(u0);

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

        void BuildBasis(float3 n, out float3 t, out float3 b)
        {
            float3 up = abs(n.y) < 0.999 ? float3(0.0, 1.0, 0.0) : float3(1.0, 0.0, 0.0);
            t = normalize(cross(up, n));
            b = cross(n, t);
        }

        // FXC cannot flatten a nested branch with a UAV write and early return.
        // Keep the same visibility decisions but write exactly once per valid pixel.
        float4 EvaluateShadow(uint2 pixel, RtShadowParams p)
        {
            int2 ip = int2(pixel);
            float4 posDepth = _WorldPosDepth.Load(int3(ip, 0));
            if (posDepth.w <= 0.0)
                return float4(1.0, 0.0, 0.0, 1.0);

            float3 worldPos = posDepth.xyz;
            float3 nrm = _WorldNormalRough.Load(int3(ip, 0)).xyz;
            float nLen = length(nrm);
            nrm = nLen > 1e-4 ? nrm / nLen : float3(0.0, 1.0, 0.0);

            int lightType = (int)(p.lightTypePos.x + 0.5);
            uint frameIdx = (uint)p.texSizeFrame.z;
            int samples = clamp((int)(p.texSizeFrame.w + 0.5), 1, 16);
            float maxRange = max(p.rangeBiasFlags.x, 0.01);
            float bias = max(p.rangeBiasFlags.y, 0.001);
            uint mask = max((uint)(p.rangeBiasFlags.w + 0.5), 1u);

            float3 baseDir;
            float baseDist = maxRange;
            float coneTan = max(p.lightDirRadius.w, 0.0);

            if (lightType == 0)
            {
                baseDir = normalize(p.lightDirRadius.xyz);
            }
            else
            {
                float3 toLight = p.lightTypePos.yzw - worldPos;
                float dist = length(toLight);
                if (dist <= 1e-4 || dist > maxRange)
                    return float4(0.0, 0.0, 0.0, 1.0);
                baseDir = toLight / dist;
                baseDist = max(dist - 0.01, 0.002);
                coneTan = max(p.lightDirRadius.w / dist, 0.0);
            }

            if (dot(nrm, baseDir) <= 0.0)
                return float4(0.0, 0.0, 0.0, 1.0);

            float3 tangent, bitangent;
            BuildBasis(baseDir, tangent, bitangent);
            float3 rayOrigin = XEngineRtOffsetRayOrigin(worldPos, nrm, bias);

            float visibleSum = 0.0;
            float hitDistSum = 0.0;
            float hitCount = 0.0;

            [loop]
            for (int s = 0; s < samples; s++)
            {
                float2 u = Rand2(pixel, frameIdx, (uint)s);
                float r = sqrt(u.x) * coneTan;
                float phi = u.y * 6.2831853;
                float3 dir = normalize(baseDir + (tangent * cos(phi) + bitangent * sin(phi)) * r);

                XEngineRtRay ray;
                ray.Origin = rayOrigin;
                ray.TMin = 0.001;
                ray.Direction = dir;
                ray.TMax = baseDist;

                XEngineRtHit hit = XEngineRtTraceClosestHit(ray, XENGINE_RT_FLAG_NONE, mask);
                if (hit.IsHit)
                {
                    hitDistSum += hit.Distance;
                    hitCount += 1.0;
                }
                else
                {
                    visibleSum += 1.0;
                }
            }

            float vis = visibleSum / (float)samples;
            float avgHitDist = hitCount > 0.0 ? (hitDistSum / hitCount) : 0.0;
            return float4(vis, avgHitDist, 0.0, 1.0);
        }

        [numthreads(8, 8, 1)]
        void main(uint3 tid : SV_DispatchThreadID)
        {
            RtShadowParams p = _Params[0];
            uint w = (uint)p.texSizeFrame.x;
            uint h = (uint)p.texSizeFrame.y;
            if (tid.x >= w || tid.y >= h)
                return;

            _OutShadowMask[tid.xy] = EvaluateShadow(tid.xy, p);
        }
    }
    ENDSLANG
}
