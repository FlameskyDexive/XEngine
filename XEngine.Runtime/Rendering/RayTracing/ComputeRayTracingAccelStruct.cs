// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Runtime.RHI;
using XEngine.Vector;

namespace XEngine.Runtime.Rendering.RayTracing;

/// <summary>
/// Software GPU Compute acceleration structure (<see cref="RayTracingBackend.Compute"/>) powered by
/// an 8-bin Surface Area Heuristic (SAH) BLAS + single-instance-leaf TLAS packed into a compact
/// pair of buffers (<c>_XEngineRtBvhNodes</c> + <c>_XEngineRtBvhTriangles</c>).
/// Works across D3D12, Vulkan, Metal, D3D11, and WebGPU without hardware ray tracing extensions.
/// </summary>
internal sealed class ComputeRayTracingAccelStruct : IRayTracingAccelStruct
{
    private readonly RayTracingGeometryTable _table;
    private GraphicsBuffer? _bvhNodesBuffer;
    private GraphicsBuffer? _bvhTrianglesBuffer;

    private GpuRtBvhNode[] _cpuBvhNodes = Array.Empty<GpuRtBvhNode>();
    private GpuRtBvhTriangle[] _cpuBvhTriangles = Array.Empty<GpuRtBvhTriangle>();
    private Float3[] _tlasMins = Array.Empty<Float3>();
    private Float3[] _tlasMaxs = Array.Empty<Float3>();

    private bool _bvhDirty = true;
    private bool _hasBuiltOnce;
    private bool _disposed;

    public RayTracingBackend Backend => RayTracingBackend.Compute;
    public int InstanceCount => _table.InstanceCount;
    public int UniqueMeshCount => _table.UniqueMeshCount;
    public uint Version => _table.Version;

    public ulong EstimatedGpuMemoryBytes =>
        _table.TableGpuMemoryBytes
        + (ulong)(_bvhNodesBuffer?.SizeInBytes ?? 0u)
        + (ulong)(_bvhTrianglesBuffer?.SizeInBytes ?? 0u);

    public ComputeRayTracingAccelStruct(IGraphicsDevice device)
    {
        _table = new RayTracingGeometryTable(device);
    }

    public int AddInstance(in RayTracingMeshInstanceDesc desc)
    {
        int handle = _table.AddInstance(in desc);
        _bvhDirty = true;
        return handle;
    }

    public void UpdateInstanceTransform(int handle, in Float4x4 localToWorld)
    {
        uint prev = _table.Version;
        _table.UpdateInstanceTransform(handle, in localToWorld);
        if (_table.Version != prev)
            _bvhDirty = true;
    }

    public void UpdateInstanceMask(int handle, uint mask)
    {
        _table.UpdateInstanceMask(handle, mask);
    }

    public void UpdateInstanceMaterial(int handle, in RayTracingMaterialDesc material)
    {
        _table.UpdateInstanceMaterial(handle, in material);
    }

    public void UpdateInstanceGeometry(int handle, Float3[] positions, Float3[]? normals = null)
    {
        _table.UpdateInstanceGeometry(handle, positions, normals);
        _bvhDirty = true;
    }

    public void UpdateInstanceSkinning(int handle, Float4[] boneIndices, Float4[] boneWeights, ReadOnlySpan<Float4x4> skinMatrices)
    {
        _table.QueueInstanceGpuSkinning(handle, boneIndices, boneWeights, skinMatrices, cpuFallbackSkinning: true);
        _bvhDirty = true;
    }

    public void RemoveInstance(int handle)
    {
        _table.RemoveInstance(handle);
        _bvhDirty = true;
    }

    public void ClearInstances()
    {
        _table.ClearInstances();
        _bvhDirty = true;
    }

    public void Build(CommandBuffer cmd)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(cmd);

        if (_hasBuiltOnce && !_bvhDirty && !_table.AnyDirty)
            return;

        _table.SyncGeometryBuffers(cmd);

        if (_bvhDirty || _bvhNodesBuffer == null || _bvhTrianglesBuffer == null)
        {
            RebuildOrRefitBvhBuffers(cmd);
            _bvhDirty = false;
        }

        // Sync instances after BVH packing because instances carry BlasNodeOffset and BlasTriOffset.
        _table.SyncInstanceAndMaterialBuffers(cmd);
        _hasBuiltOnce = true;
    }

    public void Bind(CommandBuffer cmd)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(cmd);

        _table.BindUnifiedTables(cmd);
        if (_bvhNodesBuffer != null) cmd.SetBuffer("_XEngineRtBvhNodes", _bvhNodesBuffer);
        if (_bvhTrianglesBuffer != null) cmd.SetBuffer("_XEngineRtBvhTriangles", _bvhTrianglesBuffer);
    }

    private void RebuildOrRefitBvhBuffers(CommandBuffer cmd)
    {
        List<RayTracingGeometryTable.MeshEntry> meshes = _table.AllMeshes;
        List<RayTracingGeometryTable.InstanceEntry> instances = _table.DenseInstances;

        if (instances.Count == 0 || meshes.Count == 0)
        {
            if (_cpuBvhNodes.Length != 1)
                _cpuBvhNodes = new GpuRtBvhNode[1];
            _cpuBvhNodes[0] = GpuRtBvhNode.CreateEmptySentinel();

            if (_cpuBvhTriangles.Length != 1)
                _cpuBvhTriangles = new GpuRtBvhTriangle[1];
            _cpuBvhTriangles[0] = default;

            _table.UploadStructuredBuffer(cmd, ref _bvhNodesBuffer, _cpuBvhNodes.AsSpan());
            _table.UploadStructuredBuffer(cmd, ref _bvhTrianglesBuffer, _cpuBvhTriangles.AsSpan());
            return;
        }

        // Build or refit per-mesh SAH BLASes.
        int totalBlasNodes = 0;
        int totalBlasTris = 0;
        for (int m = 0; m < meshes.Count; m++)
        {
            RayTracingGeometryTable.MeshEntry mesh = meshes[m];
            if (mesh.ComputeBlas.Nodes == null || mesh.ComputeBlas.Nodes.Length == 0 || mesh.NeedsFullRebuild)
            {
                mesh.ComputeBlas = SahBvhBuilder.BuildTriangles(mesh.Positions, mesh.Indices, maxLeafSize: 4);
                mesh.NeedsFullRebuild = false;
                mesh.GeometryDirty = false;
            }
            else if (mesh.GeometryDirty)
            {
                SahBvhBuilder.RefitTriangles(mesh.ComputeBlas.Nodes, mesh.ComputeBlas.Order, mesh.Positions, mesh.Indices);
                mesh.GeometryDirty = false;
            }

            totalBlasNodes += mesh.ComputeBlas.Nodes.Length;
            totalBlasTris += mesh.Indices.Length / 3;
        }

        // Build single-instance-leaf SAH TLAS over active instance world AABBs.
        if (_tlasMins.Length != instances.Count)
        {
            _tlasMins = new Float3[instances.Count];
            _tlasMaxs = new Float3[instances.Count];
        }
        for (int i = 0; i < instances.Count; i++)
        {
            _tlasMins[i] = instances[i].WorldMin;
            _tlasMaxs[i] = instances[i].WorldMax;
        }

        SahBvhBuilder.BuildResult tlas = SahBvhBuilder.BuildAabbs(_tlasMins, _tlasMaxs, maxLeafSize: 1);
        int tlasNodeCount = tlas.Nodes.Length;
        int totalNodes = tlasNodeCount + totalBlasNodes;
        int allocTris = Math.Max(totalBlasTris, 1);

        if (_cpuBvhNodes.Length != totalNodes)
            _cpuBvhNodes = new GpuRtBvhNode[totalNodes];
        if (_cpuBvhTriangles.Length != allocTris)
            _cpuBvhTriangles = new GpuRtBvhTriangle[allocTris];

        // Pack TLAS nodes at [0 .. tlasNodeCount). Each leaf directly stores -(denseInstanceIndex + 1).
        for (int i = 0; i < tlasNodeCount; i++)
            _cpuBvhNodes[i] = SahBvhBuilder.ToGpuNode(in tlas.Nodes[i], singleLeafRemapOrder: tlas.Order);

        // Pack unique mesh BLAS nodes at [tlasNodeCount .. end) and flattened triangles in leaf order.
        int nodeCursor = tlasNodeCount;
        int triCursor = 0;
        for (int m = 0; m < meshes.Count; m++)
        {
            RayTracingGeometryTable.MeshEntry mesh = meshes[m];
            if (mesh.BlasNodeOffset != nodeCursor || mesh.BlasTriOffset != triCursor)
            {
                mesh.BlasNodeOffset = nodeCursor;
                mesh.BlasTriOffset = triCursor;
                _table.MarkInstancesDirty();
            }

            SahBvhBuilder.Node[] srcNodes = mesh.ComputeBlas.Nodes;
            for (int n = 0; n < srcNodes.Length; n++)
                _cpuBvhNodes[nodeCursor + n] = SahBvhBuilder.ToGpuNode(in srcNodes[n]);
            nodeCursor += srcNodes.Length;

            int[] order = mesh.ComputeBlas.Order;
            Float3[] positions = mesh.Positions;
            uint[] indices = mesh.Indices;
            for (int t = 0; t < order.Length; t++)
            {
                int primIdx = order[t];
                int baseIdx = primIdx * 3;
                Float3 v0 = positions[(int)indices[baseIdx]];
                Float3 v1 = positions[(int)indices[baseIdx + 1]];
                Float3 v2 = positions[(int)indices[baseIdx + 2]];
                Float3 e1 = v1 - v0;
                Float3 e2 = v2 - v0;
                _cpuBvhTriangles[triCursor + t] = new GpuRtBvhTriangle
                {
                    V0PrimIdx = new Float4(v0.X, v0.Y, v0.Z, BitConverter.UInt32BitsToSingle((uint)primIdx)),
                    E1 = new Float4(e1.X, e1.Y, e1.Z, 0f),
                    E2 = new Float4(e2.X, e2.Y, e2.Z, 0f),
                };
            }
            triCursor += order.Length;
        }

        _table.UploadStructuredBuffer(cmd, ref _bvhNodesBuffer, _cpuBvhNodes.AsSpan());
        _table.UploadStructuredBuffer(cmd, ref _bvhTrianglesBuffer, _cpuBvhTriangles.AsSpan());
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _bvhNodesBuffer?.Dispose();
        _bvhTrianglesBuffer?.Dispose();
        _bvhNodesBuffer = null;
        _bvhTrianglesBuffer = null;
        _table.Dispose();
    }
}
