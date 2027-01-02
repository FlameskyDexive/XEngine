Shader "XEngine/Surface Cache Compute"

Variants
{
}

Pass "PatchUpdate"
{
    SLANGPROGRAM
    Compute
    {
        struct SurfaceCachePatch
        {
            float4 position;
            float4 normal;
            float4 irradianceConfidence;
        };

        cbuffer SurfaceCacheParams : register(b0)
        {
            int _PatchCount;
        };

        // Metal shares buffer slots between constant and storage buffers. Keep b0
        // for SurfaceCacheParams and use the same patch slot as EstimateCompute.
        #if defined(XENGINE_METAL)
        RWStructuredBuffer<SurfaceCachePatch> _Patches : register(u8);
        #else
        [[vk::binding(0, 1)]] RWStructuredBuffer<SurfaceCachePatch> _Patches : register(u0);
        #endif

        // A bounded subset contributes to every patch. Snapshot it once, then have
        // one group stride over the outputs. In-place filtering by multiple groups
        // would race a neighbor's write against the next patch's read.
        groupshared SurfaceCachePatch neighbors[64];

        [numthreads(64, 1, 1)]
        void main(uint lane : SV_GroupIndex)
        {
            uint count = (uint)_PatchCount;
            // For count = 32*k + r and k >= 1 this needs 32 + ceil(r/k)
            // entries at most. Smaller sets are copied in full.
            uint stride = max(count / 32u, 1u);
            if (lane * stride < count)
                neighbors[lane] = _Patches[lane * stride];
            GroupMemoryBarrierWithGroupSync();

            [loop]
            for (uint idx = lane; idx < count; idx += 64u)
            {
                // Spatial-angular multi-bounce patch radiance exchange & energy-conserving filter.
                SurfaceCachePatch self = _Patches[idx];
                float3 pos = self.position.xyz;
                float3 nrm = normalize(self.normal.xyz + float3(0.0, 1e-6, 0.0));
                float3 baseIrr = max(self.irradianceConfidence.xyz, 0.0.xxx);
                float conf = saturate(self.irradianceConfidence.w);

                float3 coplanarSum = baseIrr;
                float coplanarWeight = 1.0;
                float3 bounceSum = 0.0.xxx;
                float bounceWeight = 0.0;

                [loop]
                for (uint j = 0u; j < count; j += stride)
                {
                    if (j == idx) continue;
                    SurfaceCachePatch other = neighbors[j / stride];
                    float3 delta = other.position.xyz - pos;
                    float distSq = dot(delta, delta);
                    if (distSq > 64.0 || distSq < 1e-5) continue;

                    float3 otherN = normalize(other.normal.xyz + float3(0.0, 1e-6, 0.0));
                    float3 otherIrr = max(other.irradianceConfidence.xyz, 0.0.xxx);
                    float nAlign = dot(nrm, otherN);
                    if (nAlign > 0.7 && distSq < 9.0)
                    {
                        float w = (nAlign - 0.7) * exp(-distSq * 0.5) * 0.25;
                        coplanarSum += otherIrr * w;
                        coplanarWeight += w;
                    }
                    else
                    {
                        float invD = rsqrt(distSq);
                        float3 dir = delta * invD;
                        float cosSelf = max(dot(nrm, dir), 0.0);
                        float cosOther = max(dot(otherN, -dir), 0.0);
                        float formFactor = (cosSelf * cosOther) / (1.0 + distSq);
                        if (formFactor > 1e-4)
                        {
                            bounceSum += otherIrr * formFactor;
                            bounceWeight += formFactor;
                        }
                    }
                }

                float3 filtered = coplanarSum / max(coplanarWeight, 1.0);
                float3 bounce = bounceWeight > 1e-4 ? (bounceSum / (bounceWeight + 1.0)) * 0.35 : 0.0.xxx;
                float3 resolved = clamp(filtered + bounce, 0.0.xxx, float3(64.0, 64.0, 64.0));
                self.irradianceConfidence = float4(resolved, conf);
                _Patches[idx] = self;
            }
        }
    }
    ENDSLANG
}

// GPU Compute BVH raytracing pass (Unity 7000.0.0b1 SurfaceCache RayTracingBackend.Compute parity):
// Traverses world-space TLAS + shared local-space BLAS trees in parallel across GPU threads,
// evaluating direct shadowed lighting + 8-ray hemisphere bounce + multi-bounce irradiance
// directly into _Patches with zero CPU raytracing overhead.
Pass "EstimateCompute"
{
    SLANGPROGRAM
    Compute
    {
        struct SurfaceCachePatch
        {
            float4 position;
            float4 normal;
            float4 irradianceConfidence;
        };

        struct GpuBvhNode
        {
            float4 minLeft;   // xyz = min, w = asfloat(isLeaf ? -(first+1) : left)
            float4 maxRight;  // xyz = max, w = asfloat(isLeaf ? count : right)
        };

        struct GpuInstance
        {
            float4x4 worldToLocal;
            float4x4 localToWorld;
            float4 worldMinBlasOffset; // xyz = worldMin, w = asfloat(blasNodeOffset)
            float4 worldMaxTriOffset;  // xyz = worldMax, w = asfloat(triOffset)
            float4 albedoAlpha;        // rgb = albedo, a = alphaClip ? opacity : 1
            float4 emissionCutoff;     // rgb = emission, a = alphaClip ? threshold : -1
        };

        struct GpuTriangle
        {
            float4 v0;
            float4 e1;
            float4 e2;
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
            float4 countsAndFlags;  // x = patchCount, y = lightCount, z = tlasNodeCount, w = multiBounce
            float4 sliceRange;      // x = startPatch, y = batchCount (0 = all), z = 0, w = 0
        };

        [[vk::binding(0, 1)]] StructuredBuffer<GpuEstimateParams> _Params : register(t0);
        [[vk::binding(1, 1)]] StructuredBuffer<GpuBvhNode> _TlasNodes : register(t1);
        [[vk::binding(2, 1)]] StructuredBuffer<GpuInstance> _Instances : register(t2);
        [[vk::binding(3, 1)]] StructuredBuffer<GpuBvhNode> _BlasNodes : register(t3);
        [[vk::binding(4, 1)]] StructuredBuffer<GpuTriangle> _Triangles : register(t4);
        [[vk::binding(5, 1)]] StructuredBuffer<GpuLight> _Lights : register(t5);

        // Metal shares one buffer index space for t/u/b; keep UAV at binding/u8 away from t0..t5.
        // D3D11 cs_5_0 caps UAV registers at u0..u7, so map to u0 under XENGINE_D3D11.
        #if defined(XENGINE_D3D11)
        RWStructuredBuffer<SurfaceCachePatch> _Patches : register(u0);
        #else
        [[vk::binding(8, 1)]] RWStructuredBuffer<SurfaceCachePatch> _Patches : register(u8);
        #endif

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

        float3 SafeInvDir(float3 d)
        {
            return float3(
                abs(d.x) > 1e-8 ? (1.0 / d.x) : (d.x < 0.0 ? -1e8 : 1e8),
                abs(d.y) > 1e-8 ? (1.0 / d.y) : (d.y < 0.0 ? -1e8 : 1e8),
                abs(d.z) > 1e-8 ? (1.0 / d.z) : (d.z < 0.0 ? -1e8 : 1e8));
        }

        bool IntersectAabb(float3 bmin, float3 bmax, float3 orig, float3 invDir, float tMin, float tMax, out float tEnter)
        {
            float3 t0s = (bmin - orig) * invDir;
            float3 t1s = (bmax - orig) * invDir;
            float3 tsmaller = min(t0s, t1s);
            float3 tbigger = max(t0s, t1s);
            tEnter = max(tMin, max(tsmaller.x, max(tsmaller.y, tsmaller.z)));
            float tExit = min(tMax, min(tbigger.x, min(tbigger.y, tbigger.z)));
            return tExit >= tEnter;
        }

        bool IntersectTri(float3 orig, float3 dir, float tMin, float closest, GpuTriangle tri, out float dist)
        {
            float3 p = cross(dir, tri.e2.xyz);
            float det = dot(tri.e1.xyz, p);
            if (abs(det) < 1e-8) { dist = 0.0; return false; }
            float inv = 1.0 / det;
            float3 t = orig - tri.v0.xyz;
            float u = dot(t, p) * inv;
            if (u < 0.0 || u > 1.0) { dist = 0.0; return false; }
            float3 q = cross(t, tri.e1.xyz);
            float v = dot(dir, q) * inv;
            if (v < 0.0 || (u + v) > 1.0) { dist = 0.0; return false; }
            dist = dot(tri.e2.xyz, q) * inv;
            return dist >= tMin && dist < closest;
        }

        struct GpuHit
        {
            float dist;
            float3 pos;
            float3 normal;
            float3 albedo;
            float3 emission;
            bool hit;
        };

        bool TraceScene(float3 rayOrig, float3 rayDir, float tMin, float tMax, uint tlasCount, bool anyHit, out GpuHit outHit)
        {
            outHit.dist = tMax;
            outHit.pos = 0.0.xxx;
            outHit.normal = float3(0.0, 1.0, 0.0);
            outHit.albedo = 0.0.xxx;
            outHit.emission = 0.0.xxx;
            outHit.hit = false;

            if (tlasCount == 0u)
                return false;

            float3 worldInvDir = SafeInvDir(rayDir);
            float tRoot;
            if (!IntersectAabb(_TlasNodes[0].minLeft.xyz, _TlasNodes[0].maxRight.xyz, rayOrig, worldInvDir, tMin, tMax, tRoot))
                return false;

            float closest = tMax;
            int hitInstIdx = -1;
            int hitTriIdx = -1;

            int tlasStack[32];
            int blasStack[32];
            int tsp = 1;
            tlasStack[0] = 0;

            [loop]
            while (tsp > 0)
            {
                GpuBvhNode tNode = _TlasNodes[tlasStack[--tsp]];
                int leftOrFirst = asint(tNode.minLeft.w);
                int rightOrCount = asint(tNode.maxRight.w);

                if (leftOrFirst < 0)
                {
                    int firstInst = -leftOrFirst - 1;
                    int endInst = firstInst + rightOrCount;
                    [loop]
                    for (int ii = firstInst; ii < endInst; ii++)
                    {
                        GpuInstance inst = _Instances[ii];
                        float tInst;
                        if (!IntersectAabb(inst.worldMinBlasOffset.xyz, inst.worldMaxTriOffset.xyz, rayOrig, worldInvDir, tMin, closest, tInst))
                            continue;

                        float3 localOrig = mul(inst.worldToLocal, float4(rayOrig, 1.0)).xyz;
                        float3 localDir = mul(inst.worldToLocal, float4(rayDir, 0.0)).xyz;
                        float3 localInvDir = SafeInvDir(localDir);

                        int blasOffset = asint(inst.worldMinBlasOffset.w);
                        int triOffset = asint(inst.worldMaxTriOffset.w);

                        float tBlasRoot;
                        if (!IntersectAabb(_BlasNodes[blasOffset].minLeft.xyz, _BlasNodes[blasOffset].maxRight.xyz, localOrig, localInvDir, tMin, closest, tBlasRoot))
                            continue;

                        int bsp = 1;
                        blasStack[0] = 0;

                        [loop]
                        while (bsp > 0)
                        {
                            GpuBvhNode bNode = _BlasNodes[blasOffset + blasStack[--bsp]];
                            int bLeftOrFirst = asint(bNode.minLeft.w);
                            int bRightOrCount = asint(bNode.maxRight.w);

                            if (bLeftOrFirst < 0)
                            {
                                int firstTri = triOffset + (-bLeftOrFirst - 1);
                                int endTri = firstTri + bRightOrCount;
                                [loop]
                                for (int ti = firstTri; ti < endTri; ti++)
                                {
                                    float d;
                                    if (IntersectTri(localOrig, localDir, tMin, closest, _Triangles[ti], d))
                                    {
                                        if (anyHit)
                                        {
                                            outHit.hit = true;
                                            outHit.dist = d;
                                            return true;
                                        }
                                        closest = d;
                                        hitInstIdx = ii;
                                        hitTriIdx = ti;
                                    }
                                }
                            }
                            else
                            {
                                float tL, tR;
                                bool hL = IntersectAabb(_BlasNodes[blasOffset + bLeftOrFirst].minLeft.xyz,
                                    _BlasNodes[blasOffset + bLeftOrFirst].maxRight.xyz, localOrig, localInvDir, tMin, closest, tL);
                                bool hR = IntersectAabb(_BlasNodes[blasOffset + bRightOrCount].minLeft.xyz,
                                    _BlasNodes[blasOffset + bRightOrCount].maxRight.xyz, localOrig, localInvDir, tMin, closest, tR);
                                if (hL && hR && bsp + 2 <= 32)
                                {
                                    if (tL <= tR) { blasStack[bsp++] = bRightOrCount; blasStack[bsp++] = bLeftOrFirst; }
                                    else { blasStack[bsp++] = bLeftOrFirst; blasStack[bsp++] = bRightOrCount; }
                                }
                                else if (hL && bsp < 32) blasStack[bsp++] = bLeftOrFirst;
                                else if (hR && bsp < 32) blasStack[bsp++] = bRightOrCount;
                            }
                        }
                    }
                }
                else
                {
                    float tL, tR;
                    bool hL = IntersectAabb(_TlasNodes[leftOrFirst].minLeft.xyz, _TlasNodes[leftOrFirst].maxRight.xyz,
                        rayOrig, worldInvDir, tMin, closest, tL);
                    bool hR = IntersectAabb(_TlasNodes[rightOrCount].minLeft.xyz, _TlasNodes[rightOrCount].maxRight.xyz,
                        rayOrig, worldInvDir, tMin, closest, tR);
                    if (hL && hR && tsp + 2 <= 32)
                    {
                        if (tL <= tR) { tlasStack[tsp++] = rightOrCount; tlasStack[tsp++] = leftOrFirst; }
                        else { tlasStack[tsp++] = leftOrFirst; tlasStack[tsp++] = rightOrCount; }
                    }
                    else if (hL && tsp < 32) tlasStack[tsp++] = leftOrFirst;
                    else if (hR && tsp < 32) tlasStack[tsp++] = rightOrCount;
                }
            }

            if (hitInstIdx < 0)
                return false;

            GpuInstance winInst = _Instances[hitInstIdx];
            GpuTriangle winTri = _Triangles[hitTriIdx];
            float3 wE1 = mul(winInst.localToWorld, float4(winTri.e1.xyz, 0.0)).xyz;
            float3 wE2 = mul(winInst.localToWorld, float4(winTri.e2.xyz, 0.0)).xyz;
            float3 wn = cross(wE1, wE2);
            float lenSq = dot(wn, wn);
            outHit.normal = lenSq > 1e-12 ? (wn * rsqrt(lenSq)) : float3(0.0, 1.0, 0.0);
            outHit.pos = rayOrig + rayDir * closest;
            outHit.dist = closest;
            outHit.albedo = winInst.albedoAlpha.rgb;
            outHit.emission = winInst.emissionCutoff.rgb;
            outHit.hit = true;
            return true;
        }

        float3 EvaluateDirectGpu(float3 pos, float3 nrm, float3 albedo, uint lightCount, uint tlasCount, float3 sky, float skyIntensity)
        {
            float3 result = max(sky, 0.0.xxx) * max(skyIntensity, 0.0) * albedo;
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
                    if (dist <= 1e-5 || dist > rng) continue;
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
                if (cosTheta <= 0.0 || atten <= 0.0) continue;
                if (l.spotShadow.z > 0.5)
                {
                    float bias = lType == 0 ? 0.005 : clamp(maxDist * 0.004, 0.005, 0.04);
                    GpuHit occ;
                    if (TraceScene(pos + nrm * bias, toLight, 0.001, maxDist, tlasCount, true, occ))
                        continue;
                }
                result += albedo * l.colorIntensity.rgb * (l.colorIntensity.a * atten * cosTheta);
            }
            return clamp(result, 0.0.xxx, float3(64.0, 64.0, 64.0));
        }

        // One workgroup covers eight patches. Each patch has eight independent
        // bounce lanes instead of one worker serially traversing both BVHs eight
        // times. Even the unused lanes of the last group must reach the barrier.
        groupshared float3 s_energy[64];

        [numthreads(64, 1, 1)]
        void main(uint3 groupId : SV_GroupID, uint lane : SV_GroupIndex)
        {
            GpuEstimateParams p = _Params[0];
            uint patchCount = (uint)p.countsAndFlags.x;
            uint startPatch = (uint)p.sliceRange.x;
            uint batchCount = (uint)p.sliceRange.y;
            if (batchCount == 0u) batchCount = patchCount;
            uint localPatch = lane & 7u;
            uint rayIndex = lane >> 3u;
            uint offset = groupId.x * 8u + localPatch;
            uint idx = startPatch + offset;
            bool valid = offset < batchCount && idx < patchCount;
            float3 energy = 0.0.xxx;
            SurfaceCachePatch patch;
            if (valid)
            {
                uint lightCount = (uint)p.countsAndFlags.y;
                uint tlasCount = (uint)p.countsAndFlags.z;
                bool multiBounce = p.countsAndFlags.w > 0.5;
                float3 sky = p.skyAndIntensity.rgb;
                float skyIntensity = p.skyAndIntensity.a;
                patch = _Patches[idx];
                float3 pos = patch.position.xyz;
                float3 nrm = normalize(patch.normal.xyz + float3(0.0, 1e-6, 0.0));
                float3 axis = abs(nrm.y) < 0.95 ? float3(0,1,0) : float3(1,0,0);
                float3 tangent = normalize(cross(axis, nrm));
                float3 bitangent = cross(nrm, tangent);
                float3 xi = kBounceDirs[rayIndex];
                float3 dir = tangent * xi.x + bitangent * xi.y + nrm * xi.z;
                GpuHit hit;
                float3 ambient = max(sky, 0.0.xxx) * max(skyIntensity, 0.0);
                if (TraceScene(pos + nrm * 0.003, dir, 0.001, 1e6, tlasCount, false, hit))
                {
                    float3 incoming = hit.emission;
                    if (multiBounce)
                    {
                        float3 face = dot(hit.normal, dir) > 0.0 ? -hit.normal : hit.normal;
                        incoming += EvaluateDirectGpu(hit.pos, face, hit.albedo, lightCount, tlasCount, ambient, 0.12);
                    }
                    energy = incoming * (0.5 / 8.0);
                }
                else
                {
                    energy = ambient * (saturate(0.25 + dir.y * 1.5) / 8.0);
                }
            }
            s_energy[lane] = energy;
            GroupMemoryBarrierWithGroupSync();
            if (!valid || rayIndex != 0u)
                return;

            float3 irr = s_energy[localPatch];
            [unroll]
            for (uint i = 1u; i < 8u; i++)
                irr += s_energy[localPatch + i * 8u];

            irr = clamp(irr, 0.0.xxx, float3(64.0, 64.0, 64.0));
            float prevConf = saturate(patch.irradianceConfidence.w);
            float response = prevConf <= 0.001 ? 1.0 : 0.25;
            float3 blended = lerp(max(patch.irradianceConfidence.xyz, 0.0.xxx), irr, response);
            patch.irradianceConfidence = float4(blended, min(1.0, prevConf + 0.25));
            _Patches[idx] = patch;
        }
    }
    ENDSLANG
}
