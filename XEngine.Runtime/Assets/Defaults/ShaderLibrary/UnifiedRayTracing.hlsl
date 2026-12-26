// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.
//
// UnifiedRayTracing.hlsl — Single-source ray tracing shader library for XEngine.
// Compiles identically against:
//   - XENGINE_RT_HARDWARE : Hardware Inline RayQuery (D3D12 DXR 1.1 / Vulkan VK_KHR_ray_query / Metal 2.3+)
//   - XENGINE_RT_COMPUTE  : GPU Compute SAH BVH fallback (D3D12 / Vulkan / Metal / D3D11 / WebGPU)
//
// Reserved SRV registers: t20..t25 (space 0). User shaders may freely use t0..t15, u0..u7, b0..b7, s0..s7.

#ifndef XENGINE_UNIFIED_RAYTRACING_HLSL
#define XENGINE_UNIFIED_RAYTRACING_HLSL

// Ray traversal flags (bit-compatible with DXR / Vulkan RayFlags).
static const uint XENGINE_RT_FLAG_NONE                              = 0x00u;
static const uint XENGINE_RT_FLAG_FORCE_OPAQUE                      = 0x01u;
static const uint XENGINE_RT_FLAG_FORCE_NON_OPAQUE                  = 0x02u;
static const uint XENGINE_RT_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH   = 0x04u;
static const uint XENGINE_RT_FLAG_CULL_BACK_FACING_TRIANGLES        = 0x10u;
static const uint XENGINE_RT_FLAG_CULL_FRONT_FACING_TRIANGLES       = 0x20u;
static const uint XENGINE_RT_FLAG_CULL_OPAQUE                       = 0x40u;
static const uint XENGINE_RT_FLAG_CULL_NON_OPAQUE                   = 0x80u;

// Instance geometryInfo.w bit layout.
static const uint XENGINE_RT_INST_MASK_BITS        = 0x000000FFu;
static const uint XENGINE_RT_INST_FLAG_OPAQUE      = 0x00000100u;
static const uint XENGINE_RT_INST_FLAG_ALPHACLIP   = 0x00000200u;
static const uint XENGINE_RT_INST_FLAG_CULL_BACK   = 0x00000400u;
static const uint XENGINE_RT_INST_FLAG_FRONT_CCW   = 0x00000800u;

struct XEngineRtVertex
{
    float4 posU;    // xyz = local position, w = uv.x
    float4 normalV; // xyz = local normal,   w = uv.y
};

struct XEngineRtInstance
{
    float4x4 localToWorld;
    float4x4 worldToLocal;
    uint4 geometryInfo; // x = vertexOffset, y = indexOffset, z = materialIndex, w = packedFlagsMask
    uint4 bvhInfo;      // x = blasNodeOffset, y = blasTriOffset, z = customInstanceId, w = subMeshFlags
};

struct XEngineRtMaterial
{
    float4 albedoOpacity;             // rgb = albedo, a = opacity
    float4 emissionAlphaCutoff;       // rgb = emission, a = alphaClip ? threshold : -1.0
    float4 roughnessMetallicIorTrans; // x = roughness, y = metallic, z = ior, w = transmission
};

struct XEngineRtBvhNode
{
    float4 minLeft;  // xyz = aabbMin, w = asfloat(isLeaf ? -(first + 1) : left)
    float4 maxRight; // xyz = aabbMax, w = asfloat(isLeaf ? count : right)
};

struct XEngineRtBvhTriangle
{
    float4 v0PrimIdx; // xyz = v0, w = asfloat(primitiveIndex)
    float4 e1;        // xyz = v1 - v0, w = 0
    float4 e2;        // xyz = v2 - v0, w = 0
};

struct XEngineRtRay
{
    float3 Origin;
    float  TMin;
    float3 Direction;
    float  TMax;
};

struct XEngineRtHit
{
    bool   IsHit;
    float  Distance;
    uint   InstanceIndex;
    uint   PrimitiveIndex;
    float2 Barycentrics;
    bool   FrontFace;
    float3 WorldPosition;
    float3 WorldNormal;
    float3 GeometricNormal;
    float2 UV;
    uint   MaterialIndex;
    uint   CustomInstanceId;
};

// Unified scene geometry & material tables (shared by Hardware and Compute backends).
StructuredBuffer<XEngineRtVertex>   _XEngineRtVertices  : register(t20);
StructuredBuffer<uint>              _XEngineRtIndices   : register(t21);
StructuredBuffer<XEngineRtInstance> _XEngineRtInstances : register(t22);
StructuredBuffer<XEngineRtMaterial> _XEngineRtMaterials : register(t23);

#if defined(XENGINE_RT_HARDWARE)
RaytracingAccelerationStructure     _XEngineRtSceneAS      : register(t24);
#else
StructuredBuffer<XEngineRtBvhNode>     _XEngineRtBvhNodes     : register(t24);
StructuredBuffer<XEngineRtBvhTriangle> _XEngineRtBvhTriangles : register(t25);
#endif

XEngineRtMaterial XEngineRtGetMaterial(uint materialIndex)
{
    return _XEngineRtMaterials[materialIndex];
}

XEngineRtInstance XEngineRtGetInstance(uint instanceIndex)
{
    return _XEngineRtInstances[instanceIndex];
}

float3 XEngineRtOffsetRayOrigin(float3 worldPos, float3 geometricNormal, float bias)
{
    return worldPos + geometricNormal * bias;
}

XEngineRtHit XEngineRtMakeMiss(float tMax)
{
    XEngineRtHit hit;
    hit.IsHit = false;
    hit.Distance = tMax;
    hit.InstanceIndex = 0u;
    hit.PrimitiveIndex = 0u;
    hit.Barycentrics = float2(0.0, 0.0);
    hit.FrontFace = true;
    hit.WorldPosition = float3(0.0, 0.0, 0.0);
    hit.WorldNormal = float3(0.0, 1.0, 0.0);
    hit.GeometricNormal = float3(0.0, 1.0, 0.0);
    hit.UV = float2(0.0, 0.0);
    hit.MaterialIndex = 0u;
    hit.CustomInstanceId = 0u;
    return hit;
}

XEngineRtHit XEngineRtResolveHit(
    uint instanceIndex,
    uint primitiveIndex,
    float2 bary,
    float distance,
    float3 rayOrigin,
    float3 rayDir)
{
    XEngineRtInstance inst = _XEngineRtInstances[instanceIndex];
    uint vOff = inst.geometryInfo.x;
    uint iOff = inst.geometryInfo.y + primitiveIndex * 3u;

    uint i0 = vOff + _XEngineRtIndices[iOff + 0u];
    uint i1 = vOff + _XEngineRtIndices[iOff + 1u];
    uint i2 = vOff + _XEngineRtIndices[iOff + 2u];

    XEngineRtVertex v0 = _XEngineRtVertices[i0];
    XEngineRtVertex v1 = _XEngineRtVertices[i1];
    XEngineRtVertex v2 = _XEngineRtVertices[i2];

    float w0 = 1.0 - bary.x - bary.y;
    float w1 = bary.x;
    float w2 = bary.y;

    float3 localPos = v0.posU.xyz * w0 + v1.posU.xyz * w1 + v2.posU.xyz * w2;
    float3 localNrm = v0.normalV.xyz * w0 + v1.normalV.xyz * w1 + v2.normalV.xyz * w2;
    float2 uv = float2(
        v0.posU.w * w0 + v1.posU.w * w1 + v2.posU.w * w2,
        v0.normalV.w * w0 + v1.normalV.w * w1 + v2.normalV.w * w2);

    float3 localGeoN = cross(v1.posU.xyz - v0.posU.xyz, v2.posU.xyz - v0.posU.xyz);
    float3x3 invTrans = transpose((float3x3)inst.worldToLocal);

    float3 worldGeoN = mul(invTrans, localGeoN);
    float geoLenSq = dot(worldGeoN, worldGeoN);
    worldGeoN = geoLenSq > 1e-12 ? worldGeoN * rsqrt(geoLenSq) : float3(0.0, 1.0, 0.0);

    float3 worldNrm = mul(invTrans, localNrm);
    float nrmLenSq = dot(worldNrm, worldNrm);
    worldNrm = nrmLenSq > 1e-12 ? worldNrm * rsqrt(nrmLenSq) : worldGeoN;

    bool frontFace = dot(worldGeoN, rayDir) < 0.0;
    if (!frontFace)
    {
        worldGeoN = -worldGeoN;
        worldNrm = -worldNrm;
    }

    XEngineRtHit hit;
    hit.IsHit = true;
    hit.Distance = distance;
    hit.InstanceIndex = instanceIndex;
    hit.PrimitiveIndex = primitiveIndex;
    hit.Barycentrics = bary;
    hit.FrontFace = frontFace;
    hit.WorldPosition = mul(inst.localToWorld, float4(localPos, 1.0)).xyz;
    hit.WorldNormal = worldNrm;
    hit.GeometricNormal = worldGeoN;
    hit.UV = uv;
    hit.MaterialIndex = inst.geometryInfo.z;
    hit.CustomInstanceId = inst.bvhInfo.z;
    return hit;
}

#if defined(XENGINE_RT_HARDWARE)

bool _XEngineRtTestNonOpaqueCandidate(uint instanceIndex)
{
    XEngineRtInstance inst = _XEngineRtInstances[instanceIndex];
    XEngineRtMaterial mat = _XEngineRtMaterials[inst.geometryInfo.z];
    return mat.emissionAlphaCutoff.w < 0.0 || mat.albedoOpacity.w >= mat.emissionAlphaCutoff.w;
}

XEngineRtHit XEngineRtTraceClosestHit(XEngineRtRay ray, uint rayFlags, uint instanceMask)
{
    RayDesc desc;
    desc.Origin = ray.Origin;
    desc.TMin = ray.TMin;
    desc.Direction = ray.Direction;
    desc.TMax = ray.TMax;

    RayQuery<RAY_FLAG_NONE> q;
    q.TraceRayInline(_XEngineRtSceneAS, rayFlags, instanceMask, desc);
    while (q.Proceed())
    {
        if (q.CandidateType() == CANDIDATE_NON_OPAQUE_TRIANGLE)
        {
            if (_XEngineRtTestNonOpaqueCandidate(q.CandidateInstanceID()))
                q.CommitNonOpaqueTriangleHit();
        }
    }

    if (q.CommittedStatus() != COMMITTED_TRIANGLE_HIT)
        return XEngineRtMakeMiss(ray.TMax);

    return XEngineRtResolveHit(
        q.CommittedInstanceID(),
        q.CommittedPrimitiveIndex(),
        q.CommittedTriangleBarycentrics(),
        q.CommittedRayT(),
        ray.Origin,
        ray.Direction);
}

bool XEngineRtTraceAnyHit(XEngineRtRay ray, uint rayFlags, uint instanceMask)
{
    RayDesc desc;
    desc.Origin = ray.Origin;
    desc.TMin = ray.TMin;
    desc.Direction = ray.Direction;
    desc.TMax = ray.TMax;

    RayQuery<RAY_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH> q;
    q.TraceRayInline(_XEngineRtSceneAS, rayFlags | XENGINE_RT_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH, instanceMask, desc);
    while (q.Proceed())
    {
        if (q.CandidateType() == CANDIDATE_NON_OPAQUE_TRIANGLE)
        {
            if (_XEngineRtTestNonOpaqueCandidate(q.CandidateInstanceID()))
                q.CommitNonOpaqueTriangleHit();
        }
    }
    return q.CommittedStatus() == COMMITTED_TRIANGLE_HIT;
}

#else // XENGINE_RT_COMPUTE

float3 _XEngineRtSafeInvDir(float3 d)
{
    return float3(
        abs(d.x) > 1e-8 ? (1.0 / d.x) : (d.x < 0.0 ? -1e8 : 1e8),
        abs(d.y) > 1e-8 ? (1.0 / d.y) : (d.y < 0.0 ? -1e8 : 1e8),
        abs(d.z) > 1e-8 ? (1.0 / d.z) : (d.z < 0.0 ? -1e8 : 1e8));
}

bool _XEngineRtIntersectAabb(float3 bmin, float3 bmax, float3 orig, float3 invDir, float tMin, float tMax, out float tEnter)
{
    float3 t0s = (bmin - orig) * invDir;
    float3 t1s = (bmax - orig) * invDir;
    float3 tsmaller = min(t0s, t1s);
    float3 tbigger = max(t0s, t1s);
    tEnter = max(tMin, max(tsmaller.x, max(tsmaller.y, tsmaller.z)));
    float tExit = min(tMax, min(tbigger.x, min(tbigger.y, tbigger.z)));
    return tExit >= tEnter;
}

bool _XEngineRtIntersectTriangle(
    float3 orig,
    float3 dir,
    float tMin,
    float closest,
    XEngineRtBvhTriangle tri,
    uint rayFlags,
    uint instFlags,
    out float dist,
    out float2 bary)
{
    float3 e1 = tri.e1.xyz;
    float3 e2 = tri.e2.xyz;
    float3 p = cross(dir, e2);
    float det = dot(e1, p);
    if (abs(det) < 1e-8)
    {
        dist = 0.0;
        bary = float2(0.0, 0.0);
        return false;
    }

    // Standard CCW geometric normal is cross(e1, e2); det = -dot(dir, cross(e1, e2)).
    bool isCcwFront = det > 0.0;
    bool isFront = ((instFlags & XENGINE_RT_INST_FLAG_FRONT_CCW) != 0u) ? isCcwFront : !isCcwFront;
    if ((instFlags & XENGINE_RT_INST_FLAG_CULL_BACK) != 0u)
    {
        if ((rayFlags & XENGINE_RT_FLAG_CULL_BACK_FACING_TRIANGLES) != 0u && !isFront)
        {
            dist = 0.0;
            bary = float2(0.0, 0.0);
            return false;
        }
        if ((rayFlags & XENGINE_RT_FLAG_CULL_FRONT_FACING_TRIANGLES) != 0u && isFront)
        {
            dist = 0.0;
            bary = float2(0.0, 0.0);
            return false;
        }
    }

    float invDet = 1.0 / det;
    float3 tvec = orig - tri.v0PrimIdx.xyz;
    float u = dot(tvec, p) * invDet;
    if (u < 0.0 || u > 1.0)
    {
        dist = 0.0;
        bary = float2(0.0, 0.0);
        return false;
    }
    float3 qvec = cross(tvec, e1);
    float v = dot(dir, qvec) * invDet;
    if (v < 0.0 || (u + v) > 1.0)
    {
        dist = 0.0;
        bary = float2(0.0, 0.0);
        return false;
    }

    dist = dot(e2, qvec) * invDet;
    bary = float2(u, v);
    return dist >= tMin && dist < closest;
}

bool _XEngineRtTraceComputeCore(
    XEngineRtRay ray,
    uint rayFlags,
    uint instanceMask,
    bool anyHit,
    out uint hitInstIdx,
    out uint hitPrimIdx,
    out float2 hitBary,
    out float closest)
{
    hitInstIdx = 0u;
    hitPrimIdx = 0u;
    hitBary = float2(0.0, 0.0);
    closest = ray.TMax;

    float3 worldInvDir = _XEngineRtSafeInvDir(ray.Direction);
    XEngineRtBvhNode rootNode = _XEngineRtBvhNodes[0];
    if (asint(rootNode.minLeft.w) == 0 && asint(rootNode.maxRight.w) == 0)
        return false;
    float tRoot;
    if (!_XEngineRtIntersectAabb(rootNode.minLeft.xyz, rootNode.maxRight.xyz, ray.Origin, worldInvDir, ray.TMin, ray.TMax, tRoot))
        return false;

    bool found = false;
    int tlasStack[32];
    int blasStack[32];
    int tsp = 1;
    tlasStack[0] = 0;

    [loop]
    while (tsp > 0)
    {
        XEngineRtBvhNode tNode = _XEngineRtBvhNodes[tlasStack[--tsp]];
        int leftOrFirst = asint(tNode.minLeft.w);
        int rightOrCount = asint(tNode.maxRight.w);

        if (leftOrFirst < 0)
        {
            // TLAS leaves store 1 instance each: instanceIdx = -leftOrFirst - 1.
            uint instIdx = (uint)(-leftOrFirst - 1);
            XEngineRtInstance inst = _XEngineRtInstances[instIdx];
            uint packedFlags = inst.geometryInfo.w;
            if (((packedFlags & XENGINE_RT_INST_MASK_BITS) & instanceMask) == 0u)
                continue;

            bool instOpaque = (packedFlags & XENGINE_RT_INST_FLAG_OPAQUE) != 0u;
            if ((rayFlags & XENGINE_RT_FLAG_FORCE_OPAQUE) != 0u)
                instOpaque = true;
            else if ((rayFlags & XENGINE_RT_FLAG_FORCE_NON_OPAQUE) != 0u)
                instOpaque = false;

            if ((rayFlags & XENGINE_RT_FLAG_CULL_OPAQUE) != 0u && instOpaque)
                continue;
            if ((rayFlags & XENGINE_RT_FLAG_CULL_NON_OPAQUE) != 0u && !instOpaque)
                continue;

            if (!instOpaque)
            {
                XEngineRtMaterial mat = _XEngineRtMaterials[inst.geometryInfo.z];
                if (mat.emissionAlphaCutoff.w >= 0.0 && mat.albedoOpacity.w < mat.emissionAlphaCutoff.w)
                    continue;
            }

            float3 localOrig = mul(inst.worldToLocal, float4(ray.Origin, 1.0)).xyz;
            float3 localDir = mul(inst.worldToLocal, float4(ray.Direction, 0.0)).xyz;
            float3 localInvDir = _XEngineRtSafeInvDir(localDir);

            int blasOffset = (int)inst.bvhInfo.x;
            int triOffset = (int)inst.bvhInfo.y;

            float tBlasRoot;
            XEngineRtBvhNode blasRoot = _XEngineRtBvhNodes[blasOffset];
            if (!_XEngineRtIntersectAabb(blasRoot.minLeft.xyz, blasRoot.maxRight.xyz, localOrig, localInvDir, ray.TMin, closest, tBlasRoot))
                continue;

            int bsp = 1;
            blasStack[0] = 0;

            [loop]
            while (bsp > 0)
            {
                XEngineRtBvhNode bNode = _XEngineRtBvhNodes[blasOffset + blasStack[--bsp]];
                int bLeftOrFirst = asint(bNode.minLeft.w);
                int bRightOrCount = asint(bNode.maxRight.w);

                if (bLeftOrFirst < 0)
                {
                    int firstTri = triOffset + (-bLeftOrFirst - 1);
                    int endTri = firstTri + bRightOrCount;
                    [loop]
                    for (int ti = firstTri; ti < endTri; ti++)
                    {
                        XEngineRtBvhTriangle tri = _XEngineRtBvhTriangles[ti];
                        float d;
                        float2 b;
                        if (_XEngineRtIntersectTriangle(localOrig, localDir, ray.TMin, closest, tri, rayFlags, packedFlags, d, b))
                        {
                            found = true;
                            closest = d;
                            hitInstIdx = instIdx;
                            hitPrimIdx = asuint(tri.v0PrimIdx.w);
                            hitBary = b;
                            if (anyHit || (rayFlags & XENGINE_RT_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH) != 0u)
                                return true;
                        }
                    }
                }
                else
                {
                    float tL, tR;
                    XEngineRtBvhNode leftNode = _XEngineRtBvhNodes[blasOffset + bLeftOrFirst];
                    XEngineRtBvhNode rightNode = _XEngineRtBvhNodes[blasOffset + bRightOrCount];
                    bool hL = _XEngineRtIntersectAabb(leftNode.minLeft.xyz, leftNode.maxRight.xyz, localOrig, localInvDir, ray.TMin, closest, tL);
                    bool hR = _XEngineRtIntersectAabb(rightNode.minLeft.xyz, rightNode.maxRight.xyz, localOrig, localInvDir, ray.TMin, closest, tR);
                    if (hL && hR && bsp + 2 <= 32)
                    {
                        if (tL <= tR)
                        {
                            blasStack[bsp++] = bRightOrCount;
                            blasStack[bsp++] = bLeftOrFirst;
                        }
                        else
                        {
                            blasStack[bsp++] = bLeftOrFirst;
                            blasStack[bsp++] = bRightOrCount;
                        }
                    }
                    else if (hL && bsp < 32)
                    {
                        blasStack[bsp++] = bLeftOrFirst;
                    }
                    else if (hR && bsp < 32)
                    {
                        blasStack[bsp++] = bRightOrCount;
                    }
                }
            }
        }
        else
        {
            float tL, tR;
            XEngineRtBvhNode leftNode = _XEngineRtBvhNodes[leftOrFirst];
            XEngineRtBvhNode rightNode = _XEngineRtBvhNodes[rightOrCount];
            bool hL = _XEngineRtIntersectAabb(leftNode.minLeft.xyz, leftNode.maxRight.xyz, ray.Origin, worldInvDir, ray.TMin, closest, tL);
            bool hR = _XEngineRtIntersectAabb(rightNode.minLeft.xyz, rightNode.maxRight.xyz, ray.Origin, worldInvDir, ray.TMin, closest, tR);
            if (hL && hR && tsp + 2 <= 32)
            {
                if (tL <= tR)
                {
                    tlasStack[tsp++] = rightOrCount;
                    tlasStack[tsp++] = leftOrFirst;
                }
                else
                {
                    tlasStack[tsp++] = leftOrFirst;
                    tlasStack[tsp++] = rightOrCount;
                }
            }
            else if (hL && tsp < 32)
            {
                tlasStack[tsp++] = leftOrFirst;
            }
            else if (hR && tsp < 32)
            {
                tlasStack[tsp++] = rightOrCount;
            }
        }
    }

    return found;
}

XEngineRtHit XEngineRtTraceClosestHit(XEngineRtRay ray, uint rayFlags, uint instanceMask)
{
    uint instIdx, primIdx;
    float2 bary;
    float dist;
    if (!_XEngineRtTraceComputeCore(ray, rayFlags, instanceMask, false, instIdx, primIdx, bary, dist))
        return XEngineRtMakeMiss(ray.TMax);
    return XEngineRtResolveHit(instIdx, primIdx, bary, dist, ray.Origin, ray.Direction);
}

bool XEngineRtTraceAnyHit(XEngineRtRay ray, uint rayFlags, uint instanceMask)
{
    uint instIdx, primIdx;
    float2 bary;
    float dist;
    return _XEngineRtTraceComputeCore(ray, rayFlags, instanceMask, true, instIdx, primIdx, bary, dist);
}

#endif // XENGINE_RT_HARDWARE / XENGINE_RT_COMPUTE

#endif // XENGINE_UNIFIED_RAYTRACING_HLSL
