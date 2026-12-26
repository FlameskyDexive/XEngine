Shader "XEngine/Ray Traced AO"

Variants
{
    Variant("XENGINE_RT_HARDWARE")
    Variant("XENGINE_RT_COMPUTE")
}

// RT-5b: Unified Ray-Traced Ambient Occlusion (cosine-weighted hemisphere sampling).
// Outputs float4(ao, ao, ao, 1) for RT-4 bilateral AoFilter.
Pass "RayTracing"
{
    SLANGPROGRAM
    Compute
    {
        #include "ShaderLibrary/UnifiedRayTracing"

        struct RtAoParams
        {
            float4 texSizeFrame;   // xy = width, height; z = frameIndex, w = sampleCount
            float4 aoSettings;     // x = radius, y = intensity, z = occluderBias, w = instanceMask
        };

        Texture2D<float4> _WorldPosDepth    : register(t0);
        Texture2D<float4> _WorldNormalRough : register(t1);
        StructuredBuffer<RtAoParams> _Params : register(t2);

        RWTexture2D<float4> _OutAo          : register(u0);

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
            RtAoParams p = _Params[0];
            uint w = (uint)p.texSizeFrame.x;
            uint h = (uint)p.texSizeFrame.y;
            if (tid.x >= w || tid.y >= h)
                return;

            int2 ip = int2(tid.xy);
            float4 posDepth = _WorldPosDepth.Load(int3(ip, 0));
            if (posDepth.w <= 0.0)
            {
                _OutAo[tid.xy] = float4(1.0, 1.0, 1.0, 1.0);
                return;
            }

            float3 worldPos = posDepth.xyz;
            float3 nrm = _WorldNormalRough.Load(int3(ip, 0)).xyz;
            float nLen = length(nrm);
            nrm = nLen > 1e-4 ? nrm / nLen : float3(0.0, 1.0, 0.0);

            uint frameIdx = (uint)p.texSizeFrame.z;
            int samples = clamp((int)(p.texSizeFrame.w + 0.5), 1, 16);
            float radius = max(p.aoSettings.x, 0.05);
            float intensity = max(p.aoSettings.y, 0.0);
            float bias = max(p.aoSettings.z, 0.001);
            uint mask = max((uint)(p.aoSettings.w + 0.5), 1u);

            float3 origin = XEngineRtOffsetRayOrigin(worldPos, nrm, bias);
            float occSum = 0.0;

            [loop]
            for (int s = 0; s < samples; s++)
            {
                float2 u = Rand2(tid.xy, frameIdx, (uint)s);
                float3 dir = SampleCosineHemisphere(u, nrm);

                XEngineRtRay ray;
                ray.Origin = origin;
                ray.TMin = 0.001;
                ray.Direction = dir;
                ray.TMax = radius;

                XEngineRtHit hit = XEngineRtTraceClosestHit(ray, XENGINE_RT_FLAG_NONE, mask);
                if (hit.IsHit)
                {
                    float atten = 1.0 - saturate(hit.Distance / radius);
                    occSum += atten * atten;
                }
            }

            float ao = saturate(1.0 - (occSum / (float)samples) * intensity);
            _OutAo[tid.xy] = float4(ao, ao, ao, 1.0);
        }
    }
    ENDSLANG
}
