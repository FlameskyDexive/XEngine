// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

// Shared by the inline irradiance resolve and post-opaque debug pass. Native
// backends store projected depth in [0,1]. Only GL uses the viewport remap.
float3 GetViewPos(float2 uv, float depth)
{
#if defined(XENGINE_WEBGL2)
    depth = depth * 2.0 - 1.0;
#endif
    float4 view = mul(xengine_MatIP, float4(uv * 2.0 - 1.0, depth, 1.0));
    return view.xyz / view.w;
}

void AccumulatePatch(int idx, float3 position, float3 normal, float invRadiusSq,
    float coefficient, inout float3 sum, inout float total)
{
    if (idx < 0 || idx >= _SurfaceCachePatchCount) return;
    float3 center, axis, light;
    float confidence;
    if (_SurfaceCacheUseGpuBuffer != 0)
    {
        SurfaceCachePatchGpu patch = _SurfaceCachePatchBuf[idx];
        center = patch.position.xyz;
        axis = patch.normal.xyz;
        confidence = patch.irradianceConfidence.w;
        light = patch.irradianceConfidence.xyz;
    }
    else
    {
        center = _SurfaceCachePatchTex.Load(int3(idx * 3, 0, 0)).xyz;
        float4 n = _SurfaceCachePatchTex.Load(int3(idx * 3 + 1, 0, 0));
        axis = n.xyz;
        confidence = n.w;
        light = _SurfaceCachePatchTex.Load(int3(idx * 3 + 2, 0, 0)).rgb;
    }
    float3 v = position - center;
    float distanceSq = dot(v, v);
    float alignment = saturate(dot(normal, axis));
    float height = dot(v, axis);
    // Reduce leakage through a nearby wall without isolating curved surfaces.
    float spatial = exp2(-(distanceSq + 2.0 * height * height) * invRadiusSq);
    float weight = coefficient * spatial * (0.08 + 0.92 * alignment * alignment) * saturate(confidence * 4.0);
    sum += weight * light;
    total += weight;
}

float3 GatherSurfaceCache(float3 position, float3 normal, out float coverage)
{
    float invRadiusSq = 1.0 / max(_SurfaceCacheRadius * _SurfaceCacheRadius, 0.25);
    float3 sum = 0.0.xxx;
    float total = 0.0;
    if (_SurfaceCacheGridEnabled != 0)
    {
        int dim = max((int)(_SurfaceCacheGridInvCellSize.w + 0.5), 1);
        float3 g = clamp((position - _SurfaceCacheGridMin.xyz) * _SurfaceCacheGridInvCellSize.xyz - 0.5, 0.0, (float)(dim - 1));
        int3 cell = int3(floor(g));
        float3 f = frac(g);
        // Interpolate the four vertices of the enclosing tetrahedron. Nearest-
        // cell sampling causes step changes across perfectly flat receivers.
        int3 first = (f.x >= f.y && f.x >= f.z) ? int3(1,0,0)
                   : (f.y >= f.z) ? int3(0,1,0) : int3(0,0,1);
        int3 last = (f.z <= f.y && f.z <= f.x) ? int3(0,0,1)
                  : (f.y <= f.x) ? int3(0,1,0) : int3(1,0,0);
        float hi = max(f.x, max(f.y, f.z));
        float lo = min(f.x, min(f.y, f.z));
        float mid = f.x + f.y + f.z - hi - lo;
        float4 weights = max(float4(1.0 - hi, hi - mid, mid - lo, lo), 0.0);
        [loop]
        for (int i = 0; i < 4; ++i)
        {
            int3 step = i == 0 ? int3(0) : i == 1 ? first : i == 2 ? int3(1) - last : int3(1);
            int3 v = min(cell + step, int3(dim - 1));
            int4 indices = int4(_SurfaceCacheGridTex.Load(int3(v.x + v.z * dim, v.y, 0)) + 0.5);
            [unroll]
            for (int j = 0; j < 4; ++j)
                AccumulatePatch(indices[j], position, normal, invRadiusSq, weights[i], sum, total);
        }
    }
    else
    {
        [loop]
        for (int p = 0; p < min(_SurfaceCachePatchCount, 16); ++p)
            AccumulatePatch(p, position, normal, invRadiusSq, 1.0, sum, total);
    }
    coverage = saturate(total);
    return (sum + 0.045 * _SurfaceCacheFallbackIrr.rgb) / (total + 0.045);
}
