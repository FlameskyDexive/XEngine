Shader "XEngine/Virtual Geometry Cull"

Variants
{
}
    // Compute-only shader: per-view cluster culling for virtual geometry. Three passes:
    //   CullCount  — one thread per cluster, decides visibility, atomically accumulates the
    //                selected index count per submesh;
    //   CullPrefix — single thread, turns counts into per-submesh base offsets, indirect
    //                draw args, and resets the write cursors;
    //   CullWrite  — one thread per cluster, uses the saved cut, reserves a slice via an
    //                atomic cursor and copies the cluster's indices into the output buffer.
    //
    // A cluster renders when it is inside the view frustum, its screen-space error is within
    // the threshold, and its parent's error is NOT within the threshold (or it is a root /
    // its parent fell outside the frustum). This is the per-cluster O(1) form of the CPU
    // selector's descent, so both paths select the same clusters for the same view.

    Pass "CullCount"
    {
        SLANGPROGRAM
        Compute
        {
            struct VgCluster
            {
                float4 centerRadius;       // xyz local-space center, w local-space radius
                float4 errorStartCount;    // x error, y indexStart, z indexCount, w submesh
                float4 parentCenterRadius; // xyz parent center, w parent radius
                float4 parentErrorRoot;    // x parent error, y isRoot (1/0), zw unused
            };

            struct VgParams
            {
                float4x4 world;          // renderer local-to-world
                float4 camPosMaxScale;   // xyz camera position, w renderer max axis scale
                float4 camFwdTanY;       // xyz camera forward, w tan(fovY/2)
                float4 camRightTanX;     // xyz camera right,   w tan(fovX/2)
                float4 camUpSseFactor;   // xyz camera up,      w pixels per unit-error at unit distance
                float4 thresholdCounts;  // x pixel-error threshold, y clusterCount, z subMeshCount, w orthographic
            };

            [[vk::binding(0, 1)]] StructuredBuffer<VgCluster> _Clusters : register(t0);
            [[vk::binding(2, 1)]] StructuredBuffer<VgParams> _Params : register(t2);

            // Metal shares one buffer index space for t/u/b resources, so keep this UAV
            // register aligned with the explicit Vulkan binding and away from t0/t2.
            // D3D11 cs_5_0 caps UAV registers at u0..u7, so map to u0 under XENGINE_D3D11.
            #if defined(XENGINE_D3D11)
            RWStructuredBuffer<uint> _Counters : register(u0);
            #elif defined(XENGINE_WEBGPU)
            RWStructuredBuffer<Atomic<uint>> _Counters : register(u8);
            #else
            [[vk::binding(8, 1)]] RWStructuredBuffer<uint> _Counters : register(u8);
            #endif

            float VgProjectedError(VgParams p, float3 center, float radius, float error)
            {
                float3 wc = mul(p.world, float4(center, 1.0)).xyz;
                float r = radius * p.camPosMaxScale.w;
                float3 rel = wc - p.camPosMaxScale.xyz;
                float z = dot(rel, p.camFwdTanY.xyz);
                float x = dot(rel, p.camRightTanX.xyz);
                float y = dot(rel, p.camUpSseFactor.xyz);
                bool ortho = p.thresholdCounts.w > 0.5;
                float tx = p.camRightTanX.w;
                float ty = p.camFwdTanY.w;
                float zt = ortho ? tx + r : z * tx + r * sqrt(1.0 + tx * tx);
                float yt = ortho ? ty + r : z * ty + r * sqrt(1.0 + ty * ty);
                if (z < -r || x < -zt || x > zt || y < -yt || y > yt)
                    return -1.0;
                // Match VirtualGeometrySelector.SelectionView.Project.
                float depth = max(z - r, 0.01);
                float stretch = min(sqrt(1.0 + tx * tx + ty * ty), max(1.0, (length(rel) + r) / depth));
                float sse = error * p.camUpSseFactor.w * (ortho ? 1.0 : stretch / depth);
                return sse;
            }

            [numthreads(64, 1, 1)]
            void main(uint3 tid : SV_DispatchThreadID)
            {
                VgParams p = _Params[0];
                uint count = (uint)p.thresholdCounts.y;
                if (tid.x >= count)
                    return;

                VgCluster c = _Clusters[tid.x];
                // Each thread owns one state word. Evaluate its parent even
                // when this child is clipped so all siblings remember the
                // same decision. No thread reads another thread's write.
                uint stateIndex = 3u * (uint)p.thresholdCounts.z + tid.x;
                #if defined(XENGINE_WEBGPU)
                uint previous = _Counters[stateIndex].load();
                #else
                uint previous = _Counters[stateIndex];
                #endif
                float threshold = p.thresholdCounts.x;
                bool camera = p.thresholdCounts.w < 0.5;
                float error = VgProjectedError(p, c.centerRadius.xyz, c.centerRadius.w, c.errorStartCount.x);
                float parentError = c.parentErrorRoot.y > 0.5f ? -1.0 :
                    VgProjectedError(p, c.parentCenterRadius.xyz, c.parentCenterRadius.w, c.parentErrorRoot.x);
                if (camera && (previous & 1u) != 0u) error *= 1.16;
                if (camera && (previous & 2u) != 0u) parentError *= 1.16;
                bool refine = error > threshold;
                bool refineParent = parentError > threshold;
                bool draw = error >= 0 && !refine && (parentError < 0 || refineParent);
                // Orthographic passes use the selection bit without
                // overwriting either of the perspective history bits.
                uint state = camera ? ((refine ? 1u : 0u) | (refineParent ? 2u : 0u)) : (previous & 3u);
                if (draw) state |= 4u;
                #if defined(XENGINE_WEBGPU)
                _Counters[stateIndex].store(state);
                #else
                _Counters[stateIndex] = state;
                #endif
                if (!draw) return;

                uint subMesh = (uint)c.errorStartCount.w;
                #if defined(XENGINE_WEBGPU)
                _Counters[subMesh].add((uint)c.errorStartCount.z);
                #else
                InterlockedAdd(_Counters[subMesh], (uint)c.errorStartCount.z);
                #endif
            }
        }
        ENDSLANG
    }

    Pass "CullPrefix"
    {
        SLANGPROGRAM
        Compute
        {
            struct VgParams
            {
                float4x4 world;
                float4 camPosMaxScale;
                float4 camFwdTanY;
                float4 camRightTanX;
                float4 camUpSseFactor;
                float4 thresholdCounts;
            };

            [[vk::binding(2, 1)]] StructuredBuffer<VgParams> _Params : register(t2);

            #if defined(XENGINE_D3D11)
            RWStructuredBuffer<uint> _Counters : register(u0);  // [0..n): counts, [n..2n): cursors, [2n..3n): base offsets
            RWStructuredBuffer<uint> _Args : register(u2);      // 5 uints per submesh
            #else
            [[vk::binding(8, 1)]] RWStructuredBuffer<uint> _Counters : register(u8);  // [0..n): counts, [n..2n): cursors, [2n..3n): base offsets
            [[vk::binding(10, 1)]] RWStructuredBuffer<uint> _Args : register(u10);    // 5 uints per submesh
            #endif

            [numthreads(1, 1, 1)]
            void main(uint3 tid : SV_DispatchThreadID)
            {
                uint n = (uint)_Params[0].thresholdCounts.z;
                uint sum = 0;
                for (uint i = 0; i < n; i++)
                {
                    uint count = _Counters[i];
                    _Counters[i] = 0;             // next view starts with fresh counts
                    _Counters[2 * n + i] = sum;   // base offset for submesh i
                    _Counters[n + i] = 0;         // reset write cursor
                    _Args[i * 5 + 0] = count;     // indexCount
                    _Args[i * 5 + 1] = 1;         // instanceCount
                    _Args[i * 5 + 2] = sum;       // firstIndex
                    _Args[i * 5 + 3] = 0;         // vertexOffset
                    _Args[i * 5 + 4] = 0;         // startInstance
                    sum += count;
                }
            }
        }
        ENDSLANG
    }

    Pass "CullWrite"
    {
        SLANGPROGRAM
        Compute
        {
            struct VgCluster
            {
                float4 centerRadius;
                float4 errorStartCount;
                float4 parentCenterRadius;
                float4 parentErrorRoot;
            };

            struct VgParams
            {
                float4x4 world;
                float4 camPosMaxScale;
                float4 camFwdTanY;
                float4 camRightTanX;
                float4 camUpSseFactor;
                float4 thresholdCounts;
            };

            [[vk::binding(0, 1)]] StructuredBuffer<VgCluster> _Clusters : register(t0);
            [[vk::binding(1, 1)]] StructuredBuffer<uint> _Indices : register(t1);
            [[vk::binding(2, 1)]] StructuredBuffer<VgParams> _Params : register(t2);

            #if defined(XENGINE_D3D11)
            RWStructuredBuffer<uint> _Counters : register(u0);
            RWStructuredBuffer<uint> _OutIndices : register(u1);
            #elif defined(XENGINE_WEBGPU)
            RWStructuredBuffer<Atomic<uint>> _Counters : register(u8);
            RWStructuredBuffer<uint> _OutIndices : register(u9);
            #else
            [[vk::binding(8, 1)]] RWStructuredBuffer<uint> _Counters : register(u8);
            [[vk::binding(9, 1)]] RWStructuredBuffer<uint> _OutIndices : register(u9);
            #endif

            [numthreads(64, 1, 1)]
            void main(uint3 tid : SV_DispatchThreadID)
            {
                VgParams p = _Params[0];
                uint count = (uint)p.thresholdCounts.y;
                uint n = (uint)p.thresholdCounts.z;
                if (tid.x >= count)
                    return;

                // Consume exactly the cut that sized the indirect draw.
                uint stateIndex = 3u * n + tid.x;
                #if defined(XENGINE_WEBGPU)
                uint state = _Counters[stateIndex].load();
                #else
                uint state = _Counters[stateIndex];
                #endif
                if ((state & 4u) == 0u) return;
                VgCluster c = _Clusters[tid.x];
                uint indexCount = (uint)c.errorStartCount.z;
                uint subMesh = (uint)c.errorStartCount.w;
                uint slot;
                #if defined(XENGINE_WEBGPU)
                slot = _Counters[n + subMesh].add(indexCount);
                uint dst = _Counters[2 * n + subMesh].load() + slot;
                #else
                InterlockedAdd(_Counters[n + subMesh], indexCount, slot);
                uint dst = _Counters[2 * n + subMesh] + slot;
                #endif
                uint src = (uint)c.errorStartCount.y;
                for (uint k = 0; k < indexCount; k++)
                    _OutIndices[dst + k] = _Indices[src + k];
            }
        }
        ENDSLANG
    }

    // The CPU has selected a complete cut and assigned non-overlapping ranges.
    // Parallel expansion preserves the order of coplanar triangles between frames.
    Pass "ExpandPages"
    {
        SLANGPROGRAM
        Compute
        {
            [[vk::binding(0, 1)]] StructuredBuffer<uint4> _PageClusters : register(t0);
            [[vk::binding(1, 1)]] StructuredBuffer<uint> _PageIndices : register(t1);
            #if defined(XENGINE_D3D11)
            RWStructuredBuffer<uint> _ExpandedIndices : register(u0);
            #else
            [[vk::binding(8, 1)]] RWStructuredBuffer<uint> _ExpandedIndices : register(u8);
            #endif
            [numthreads(64, 1, 1)]
            void main(uint3 group : SV_GroupID, uint3 lane : SV_GroupThreadID)
            {
                // One upload and dispatch even above the WebGPU 65535 group limit.
                uint2 grid = _PageClusters[0].xy;
                uint id = group.x + group.y * grid.y;
                if (id >= grid.x) return;
                uint4 run = _PageClusters[1 + id];
                // Both layouts share one pipeline. Packed source offsets may be
                // odd at a triangle or material boundary.
                uint packing = _PageClusters[0].z;
                for (uint i = lane.x; i < run.z; i += 64)
                {
                    uint address = run.x + i;
                    uint word = _PageIndices[address >> packing];
                    uint value = word >> ((address & packing) * 16u);
                    _ExpandedIndices[run.y + i] = (run.w << 16) | (value & 65535u);
                }
            }
        }
        ENDSLANG
    }

    // Use this frame's depth prepass to identify visible sections for
    // stable compaction of the subsequent color draw.
    Pass "ClearVisibleSections"
    {
        SLANGPROGRAM
        Compute
        {
            #if defined(XENGINE_D3D11)
            RWStructuredBuffer<uint> _VgVisible : register(u0);
            #else
            [[vk::binding(8, 1)]] RWStructuredBuffer<uint> _VgVisible : register(u8);
            #endif

            [numthreads(256, 1, 1)]
            void main(uint3 tid : SV_DispatchThreadID)
            {
                _VgVisible[tid.x] = 0u;
            }
        }
        ENDSLANG
    }

    Pass "MarkVisibleSections"
    {
        SLANGPROGRAM
        Compute
        {
            Texture2D<float4> _VgCoverage : register(t0);
            #if defined(XENGINE_WEBGPU)
            RWStructuredBuffer<Atomic<uint>> _VgVisible : register(u8);
            #elif defined(XENGINE_D3D11)
            RWStructuredBuffer<uint> _VgVisible : register(u0);
            #else
            [[vk::binding(8, 1)]] RWStructuredBuffer<uint> _VgVisible : register(u8);
            #endif

            // The prepass stores low byte, high byte, partition + 1 in linear RGBA8.
            // Use four exact texel loads, including the last odd row and column.
            uint keyAt(uint2 p)
            {
                uint3 rgb = uint3(_VgCoverage.Load(int3(p, 0)).rgb * 255.0 + 0.5);
                return rgb.x | (rgb.y << 8) | (rgb.z << 16);
            }
            void markSection(uint id)
            {
                // A zero blue channel is the background. Non-participating draws
                // cannot index beyond the sixteen allocated physical partitions.
                if (id < 65536u || id >= 17u * 65536u) return;
                #if defined(XENGINE_WEBGPU)
                _VgVisible[id - 65536u].store(1u);
                #else
                uint previous;
                InterlockedExchange(_VgVisible[id - 65536u], 1u, previous);
                #endif
            }
            [numthreads(8, 8, 1)]
            void main(uint3 tid : SV_DispatchThreadID)
            {
                uint2 p = tid.xy * 2u;
                uint w, h;
                _VgCoverage.GetDimensions(w,h);
                if (p.x >= w || p.y >= h) return;
                uint2 hi = min(p + 1u, uint2(w,h) - 1u);
                uint a = keyAt(p);
                uint b = keyAt(uint2(hi.x,p.y));
                uint c = keyAt(uint2(p.x,hi.y));
                uint d = keyAt(hi);
                markSection(a);
                if (b != a) markSection(b);
                if (c != a && c != b) markSection(c);
                if (d != a && d != b && d != c) markSection(d);
            }
        }
        ENDSLANG
    }

    Pass "ScanVisibleSections"
    {
        SLANGPROGRAM
        Compute
        {
            [[vk::binding(0, 1)]] StructuredBuffer<uint4> _PageClusters : register(t0);
            [[vk::binding(1, 1)]] StructuredBuffer<uint> _VgVisible : register(t1);
            #if defined(XENGINE_D3D11)
            RWStructuredBuffer<uint> _VgAddresses : register(u0);
            #else
            [[vk::binding(8, 1)]] RWStructuredBuffer<uint> _VgAddresses : register(u8);
            #endif
            groupshared uint vgScan[256];

            // Inclusive scan in one workgroup. Tail lanes contribute zero.
            uint scanSum(uint lane, uint x)
            {
                vgScan[lane] = x;
                GroupMemoryBarrierWithGroupSync();
                for (uint stride = 1u; stride < 256u; stride *= 2u)
                {
                    uint step = vgScan[lane >= stride ? lane - stride : 0u];
                    GroupMemoryBarrierWithGroupSync();
                    x += lane >= stride ? step : 0u;
                    vgScan[lane] = x;
                    GroupMemoryBarrierWithGroupSync();
                }
                return x;
            }

            // One descriptor covers at most 1536 indices. Offsets are exclusive.
            // The sign bit marks a rejected descriptor for the parallel expansion.
            [numthreads(256, 1, 1)]
            void main(uint3 group : SV_GroupID, uint3 tid : SV_DispatchThreadID, uint3 l : SV_GroupThreadID)
            {
                uint4 header = _PageClusters[0];
                uint n = header.x;
                uint k = tid.x;
                uint size = 0u;
                if (k < n)
                {
                    uint4 run = _PageClusters[k + 1u];
                    uint pageStart = (header.w & 0xffff0000u) - 65536u;
                    if (_VgVisible[pageStart + run.w] != 0u) size = run.z;
                }
                uint sum = scanSum(l.x, size);
                if (k < n)
                    _VgAddresses[k] = (sum - size) | (size == 0u ? 0x80000000u : 0u);
                if (l.x == 255u)
                    _VgAddresses[n + group.x] = sum;
            }
        }
        ENDSLANG
    }

    Pass "VisibleSectionArgs"
    {
        SLANGPROGRAM
        Compute
        {
            [[vk::binding(0, 1)]] StructuredBuffer<uint4> _PageClusters : register(t0);
            #if defined(XENGINE_D3D11)
            RWStructuredBuffer<uint> _VgAddresses : register(u0);
            #else
            [[vk::binding(8, 1)]] RWStructuredBuffer<uint> _VgAddresses : register(u8);
            #endif
            #if defined(XENGINE_D3D11)
            RWStructuredBuffer<uint> _VgArguments : register(u1);
            #else
            [[vk::binding(9, 1)]] RWStructuredBuffer<uint> _VgArguments : register(u9);
            #endif
            groupshared uint vgScan[256];

            // Inclusive scan in one workgroup. Tail lanes contribute zero.
            uint scanSum(uint lane, uint x)
            {
                vgScan[lane] = x;
                GroupMemoryBarrierWithGroupSync();
                for (uint stride = 1u; stride < 256u; stride *= 2u)
                {
                    uint step = vgScan[lane >= stride ? lane - stride : 0u];
                    GroupMemoryBarrierWithGroupSync();
                    x += lane >= stride ? step : 0u;
                    vgScan[lane] = x;
                    GroupMemoryBarrierWithGroupSync();
                }
                return x;
            }

            // With 65535 sections and 32 Mi indices each partition has at most
            // 87381 descriptors, well below 512 * 256. Scan two tiles per lane.
            groupshared uint vgTiles[512];

            uint boundary(uint k, uint n, uint total)
            {
                if (k >= n) return total;
                return vgTiles[k / 256u] + (_VgAddresses[k] & 0x7fffffffu);
            }

            [numthreads(256, 1, 1)]
            void main(uint3 l : SV_GroupThreadID)
            {
                uint4 header = _PageClusters[0];
                uint n = header.x;
                uint m = header.w & 65535u;
                uint tiles = (n + 255u) / 256u;
                uint lo = 2u * l.x;
                uint a = 0u;
                uint b = 0u;
                if (lo < tiles) a = _VgAddresses[n + lo];
                if (lo + 1u < tiles) b = _VgAddresses[n + lo + 1u];
                uint end = scanSum(l.x, a + b);
                vgTiles[lo] = end - a - b;
                vgTiles[lo + 1u] = end - b;
                if (lo < tiles) _VgAddresses[n + lo] = end - a - b;
                if (lo + 1u < tiles) _VgAddresses[n + lo + 1u] = end - b;
                GroupMemoryBarrierWithGroupSync();
                uint total = vgScan[255];
                // One indexed indirect command per material. Scan boundaries stay
                // valid even for empty or fully occluded material ranges.
                for (uint i = l.x; i < m; i += 256u)
                {
                    uint2 range = _PageClusters[1u + n + i].xy;
                    uint start = boundary(range.x, n, total);
                    uint stop = boundary(range.y, n, total);
                    _VgArguments[i * 5u] = stop - start;
                    _VgArguments[i * 5u + 1u] = 1u;
                    _VgArguments[i * 5u + 2u] = start;
                    _VgArguments[i * 5u + 3u] = 0u;
                    _VgArguments[i * 5u + 4u] = 0u;
                }
            }
        }
        ENDSLANG
    }

    Pass "ExpandVisibleSections"
    {
        SLANGPROGRAM
        Compute
        {
            [[vk::binding(0, 1)]] StructuredBuffer<uint4> _PageClusters : register(t0);
            [[vk::binding(1, 1)]] StructuredBuffer<uint> _PageIndices : register(t1);
            [[vk::binding(2, 1)]] StructuredBuffer<uint> _VgAddresses : register(t2);
            #if defined(XENGINE_D3D11)
            RWStructuredBuffer<uint> _ExpandedIndices : register(u0);
            #else
            [[vk::binding(8, 1)]] RWStructuredBuffer<uint> _ExpandedIndices : register(u8);
            #endif

            [numthreads(64, 1, 1)]
            void main(uint3 group : SV_GroupID, uint3 lane : SV_GroupThreadID)
            {
                uint4 header = _PageClusters[0];
                uint k = group.x + group.y * header.y;
                if (k >= header.x) return;
                uint local = _VgAddresses[k];
                if ((local & 0x80000000u) != 0u) return;
                uint4 run = _PageClusters[k + 1u];
                uint first = local + _VgAddresses[header.x + k / 256u];
                for (uint i = lane.x; i < run.z; i += 64u)
                {
                    uint address = run.x + i;
                    uint word = _PageIndices[address >> header.z];
                    uint value = word >> ((address & header.z) * 16u);
                    _ExpandedIndices[first + i] = (run.w << 16) | (value & 65535u);
                }
            }
        }
        ENDSLANG
    }

    // Build one coverage bit per tile from the *current* undistorted
    // camera depth. A caller can also restrict receivers to a depth range
    // and a minimum absolute normal alignment with the horizontal plane.
    Pass "ReceiverCoverage"
    {
        SLANGPROGRAM
        Compute
        {
            Texture2D<float> _CameraDepthTexture : register(t0);
            [[vk::binding(1, 1)]] StructuredBuffer<float4> _VgPlaneView : register(t1);
            [[vk::binding(2, 1)]] Texture2D<float4> _CameraNormalsTexture : register(t2);
            #if defined(XENGINE_D3D11)
            RWStructuredBuffer<uint> _VgTiles : register(u0);
            #else
            [[vk::binding(8, 1)]] RWStructuredBuffer<uint> _VgTiles : register(u8);
            #endif

            groupshared uint touched[128];
            [numthreads(16, 8, 1)]
            void main(uint3 group : SV_GroupID, uint3 lane : SV_GroupThreadID, uint tid : SV_GroupIndex)
            {
                uint w, h;
                _CameraDepthTexture.GetDimensions(w,h);
                uint2 dims = uint2(w,h);
                uint2 begin = group.xy * dims / 32u;
                uint2 stop = (group.xy + 1u) * dims / 32u;
                float4 eye = _VgPlaneView[0];
                float4 forward = _VgPlaneView[1];
                float4 right = _VgPlaneView[2];
                float4 up = _VgPlaneView[3];
                float4 limits = _VgPlaneView[4];
                float4 raster = _VgPlaneView[5];
                float2 rule = _VgPlaneView[6].xy;
                float2 unit = float2(2.0, 2.0*raster.z) / float2(dims);
                float2 bias = -float2(1.0,raster.z) - 2.0*raster.xy;
                uint hit = 0u;
                for (uint y = begin.y + lane.y; y < stop.y && hit == 0u; y += 8u)
                {
                    float vertical = ((float(y) + 0.5) * unit.y + bias.y) * up.w;
                    for (uint x = begin.x + lane.x; x < stop.x; x += 16u)
                    {
                        float d = _CameraDepthTexture.Load(int3(x,y,0));
                        float z = eye.w / (1.0 - d * (1.0 - eye.w / forward.w));
                        float horizontal = ((float(x) + 0.5) * unit.x + bias.x) * right.w;
                        float yWorld = eye.y + z * (forward.y + right.y * horizontal + up.y * vertical);
                        // A few depth ulps at grazing angles must not clip
                        // a receiver. Overflow or an invalid depth keeps it.
                        float pad = 0.0001 + 0.000002 * z * (1.0 + abs(yWorld-eye.y) / eye.w);
                        float zPad = .0001 + .000002*z*(1.0 + z/eye.w);
                        if (!(yWorld + pad < limits.x || yWorld - pad > limits.y || z - zPad > rule.x))
                        {
                            if (rule.y > 0.0)
                            {
                                // Keep either side of a two-sided receiver. Comparing
                                // squared values avoids a divide for degenerate normals.
                                float3 n = _CameraNormalsTexture.Load(int3(x,y,0)).xyz*2.0-1.0;
                                float verticalNormal = dot(n, float3(right.y,up.y,forward.y));
                                if (verticalNormal*verticalNormal < rule.y*rule.y*dot(n,n)) continue;
                            }
                            hit = 1u;
                            break;
                        }
                    }
                }
                touched[tid] = hit;
                GroupMemoryBarrierWithGroupSync();
                [unroll]
                for (uint k = 64u; k != 0u; k >>= 1u)
                {
                    if (tid < k) touched[tid] |= touched[tid+k];
                    GroupMemoryBarrierWithGroupSync();
                }
                if (tid == 0u) _VgTiles[group.y*32u + group.x] = touched[0];
            }
        }
        ENDSLANG
    }

    Pass "ReceiverPrefix"
    {
        SLANGPROGRAM
        Compute
        {
            #if defined(XENGINE_D3D11)
            RWStructuredBuffer<uint> _VgTiles : register(u0);
            #else
            [[vk::binding(8, 1)]] RWStructuredBuffer<uint> _VgTiles : register(u8);
            #endif
            // Inclusive 2-D prefix sum for constant-time box queries.
            groupshared uint verticalSum[32 * 33];
            [numthreads(32, 1, 1)]
            void main(uint tid : SV_GroupIndex)
            {
                uint sum = 0u;
                [unroll]
                for (uint j = 0u; j < 32u; ++j)
                {
                    sum += _VgTiles[j*32u + tid];
                    verticalSum[j*33u + tid] = sum;
                }
                GroupMemoryBarrierWithGroupSync();
                sum = 0u;
                [unroll]
                for (uint i = 0u; i < 32u; ++i)
                {
                    sum += verticalSum[tid*33u + i];
                    _VgTiles[1024u + tid*32u + i] = sum;
                }
            }
        }
        ENDSLANG
    }

    Pass "CullReceiverSections"
    {
        SLANGPROGRAM
        Compute
        {
            [[vk::binding(0, 1)]] StructuredBuffer<uint4> _PageClusters : register(t0);
            [[vk::binding(1, 1)]] StructuredBuffer<uint4> _VgSections : register(t1);
            [[vk::binding(2, 1)]] StructuredBuffer<float4> _VgInstances : register(t2);
            [[vk::binding(3, 1)]] StructuredBuffer<float4> _VgPlaneView : register(t3);
            [[vk::binding(4, 1)]] StructuredBuffer<uint> _VgTiles : register(t4);
            #if defined(XENGINE_D3D11)
            RWStructuredBuffer<uint> _VgVisible : register(u0);
            #else
            [[vk::binding(8, 1)]] RWStructuredBuffer<uint> _VgVisible : register(u8);
            #endif
            uint prefix(int x, int y)
            {
                return min(x,y) < 0 ? 0u : _VgTiles[1024u + uint(max(y,0))*32u + uint(max(x,0))];
            }
            float3 viewSpace(float3 p, float3 right, float3 up, float3 forward)
            {
                return float3(dot(p,right), dot(p,up), dot(p,forward));
            }
            // Instance axes bound every position produced from the [0,1]
            // source box, irrespective of page selection or instance scale.
            bool touches(uint section)
            {
                if (_VgTiles[2047] == 0u) return false;
                uint at = _VgSections[section].y * 4u;
                float4 x = _VgInstances[at+1u];
                float4 y = _VgInstances[at+2u];
                float4 z = _VgInstances[at+3u];
                float4 eye = _VgPlaneView[0];
                float4 forward = _VgPlaneView[1];
                float4 right = _VgPlaneView[2];
                float4 up = _VgPlaneView[3];
                float4 raster = _VgPlaneView[5];
                float2 pad = _VgPlaneView[4].zw;
                float3 center = _VgInstances[at].xyz;
                center.y = 2.0*raster.w - center.y;
                float3 p = viewSpace(center-eye.xyz, right.xyz, up.xyz, forward.xyz);
                float3 reflectAxis = float3(1,-1,1);
                float3 halfBox = (abs(viewSpace(x.xyz * reflectAxis, right.xyz, up.xyz, forward.xyz)*x.w)
                                 + abs(viewSpace(y.xyz * reflectAxis, right.xyz, up.xyz, forward.xyz)*y.w)
                                 + abs(viewSpace(z.xyz * reflectAxis, right.xyz, up.xyz, forward.xyz)*z.w))*0.5;
                halfBox += 0.001 + 0.00001 * (length(center) + length(eye.xyz) + length(halfBox));
                float3 lo = p-halfBox, hi = p+halfBox;
                if (hi.z < eye.w || lo.z > forward.w) return false;
                float2 extent = hi.z * float2(right.w,up.w);
                if (any(lo.xy > extent) || any(hi.xy < -extent)) return false;
                if (lo.z <= 0.0) return true;
                float2 scale = 0.5 / float2(right.w,up.w);
                float2 lower = 0.5 + scale * min(lo.xy / lo.z, lo.xy / hi.z);
                float2 upper = 0.5 + scale * max(hi.xy / lo.z, hi.xy / hi.z);
                if (raster.z < 0.0)
                {
                    float bottom = lower.y;
                    lower.y = 1.0 - upper.y;
                    upper.y = 1.0 - bottom;
                }
                int2 a = int2(saturate(lower - pad) * 31.99999);
                int2 b = min(int2(saturate(upper + pad) * 32.0), 31);
                // Inclusive rectangle. A pixel close to a boundary is
                // included even on a non-multiple-of-32 viewport.
                return prefix(b.x,b.y) + prefix(a.x-1,a.y-1) != prefix(a.x-1,b.y) + prefix(b.x,a.y-1);
            }
            [numthreads(128,1,1)]
            void main(uint3 tid : SV_DispatchThreadID)
            {
                uint4 header = _PageClusters[0];
                uint last = _PageClusters[header.x].w;
                if (tid.x > last) return;
                uint pageStart = (header.w & 0xffff0000u) - 65536u;
                _VgVisible[pageStart + tid.x] = touches(tid.x) ? 1u : 0u;
            }
        }
        ENDSLANG
    }
