Shader "XEngine/Ray Tracing Skinning"

Variants
{
}

Pass "SkinVertices"
{
    SLANGPROGRAM
    Compute
    {
        struct GpuRtVertex
        {
            float4 posU;    // xyz = local position, w = uv.x
            float4 normalV; // xyz = local normal,   w = uv.y
        };

        struct GpuSkinParams
        {
            uint vertexCount;
            uint outputVertexOffset;
            uint boneCount;
            uint pad0;
        };

        StructuredBuffer<GpuSkinParams> _SkinParams   : register(t0);
        StructuredBuffer<GpuRtVertex>   _BindVertices : register(t1);
        StructuredBuffer<float4>        _BoneIndices  : register(t2);
        StructuredBuffer<float4>        _BoneWeights  : register(t3);
        StructuredBuffer<float4x4>      _SkinMatrices : register(t4);

        RWStructuredBuffer<GpuRtVertex> _OutVertices  : register(u0);

        [numthreads(64, 1, 1)]
        void main(uint3 tid : SV_DispatchThreadID)
        {
            GpuSkinParams p = _SkinParams[0];
            uint v = tid.x;
            if (v >= p.vertexCount)
                return;

            GpuRtVertex bind = _BindVertices[v];
            float4 bIdx = _BoneIndices[v];
            float4 bWgt = _BoneWeights[v];

            float3 pos = bind.posU.xyz;
            float3 nrm = bind.normalV.xyz;

            float weightSum = bWgt.x + bWgt.y + bWgt.z + bWgt.w;
            if (weightSum >= 0.01 && p.boneCount > 0u)
            {
                float3 accPos = float3(0.0, 0.0, 0.0);
                float3 accNrm = float3(0.0, 0.0, 0.0);

                // XEngine stores 1-based bone indices in Mesh.BoneIndices (0 = unused slot).
                int idx0 = (int)(bIdx.x + 0.5);
                if (idx0 > 0 && bWgt.x > 0.0 && (uint)idx0 <= p.boneCount)
                {
                    float4x4 m = _SkinMatrices[idx0 - 1];
                    accPos += mul(m, float4(pos, 1.0)).xyz * bWgt.x;
                    accNrm += mul((float3x3)m, nrm) * bWgt.x;
                }

                int idx1 = (int)(bIdx.y + 0.5);
                if (idx1 > 0 && bWgt.y > 0.0 && (uint)idx1 <= p.boneCount)
                {
                    float4x4 m = _SkinMatrices[idx1 - 1];
                    accPos += mul(m, float4(pos, 1.0)).xyz * bWgt.y;
                    accNrm += mul((float3x3)m, nrm) * bWgt.y;
                }

                int idx2 = (int)(bIdx.z + 0.5);
                if (idx2 > 0 && bWgt.z > 0.0 && (uint)idx2 <= p.boneCount)
                {
                    float4x4 m = _SkinMatrices[idx2 - 1];
                    accPos += mul(m, float4(pos, 1.0)).xyz * bWgt.z;
                    accNrm += mul((float3x3)m, nrm) * bWgt.z;
                }

                int idx3 = (int)(bIdx.w + 0.5);
                if (idx3 > 0 && bWgt.w > 0.0 && (uint)idx3 <= p.boneCount)
                {
                    float4x4 m = _SkinMatrices[idx3 - 1];
                    accPos += mul(m, float4(pos, 1.0)).xyz * bWgt.w;
                    accNrm += mul((float3x3)m, nrm) * bWgt.w;
                }

                pos = accPos;
                float nLenSq = dot(accNrm, accNrm);
                nrm = nLenSq > 1e-12 ? accNrm * rsqrt(nLenSq) : nrm;
            }

            GpuRtVertex outV;
            outV.posU = float4(pos, bind.posU.w);
            outV.normalV = float4(nrm, bind.normalV.w);
            _OutVertices[p.outputVertexOffset + v] = outV;
        }
    }
    ENDSLANG
}
