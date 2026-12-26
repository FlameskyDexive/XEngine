// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

using XEngine.Runtime.RHI;
using XEngine.Vector;

namespace XEngine.Runtime.Rendering.RayTracing;

/// <summary>
/// Hardware acceleration structure implementation (<see cref="RayTracingBackend.Hardware"/>) backed by
/// D3D12 DXR 1.1, Vulkan <c>VK_KHR_acceleration_structure</c>, or Metal <c>MTLAccelerationStructure</c>.
/// Shares unified <c>_XEngineRtVertices</c>/<c>_XEngineRtIndices</c> buffers directly as BLAS build inputs
/// with zero duplicate vertex/index GPU memory.
/// </summary>
internal sealed class HardwareRayTracingAccelStruct : IRayTracingAccelStruct
{
    private readonly RayTracingGeometryTable _table;
    private readonly AccelerationStructureBuildFlags _tlasFlags;
    private RayTracingSkinningPass? _skinningPass;
    private GraphicsAccelerationStructure? _tlas;
    private RayTracingInstanceDesc[] _tlasInstances = Array.Empty<RayTracingInstanceDesc>();
    private GraphicsAccelerationStructure[] _tlasBlasRefs = Array.Empty<GraphicsAccelerationStructure>();
    private bool _tlasDirty = true;
    private bool _hasBuiltOnce;
    private bool _disposed;

    public RayTracingBackend Backend => RayTracingBackend.Hardware;
    public int InstanceCount => _table.InstanceCount;
    public int UniqueMeshCount => _table.UniqueMeshCount;
    public uint Version => _table.Version;

    public ulong EstimatedGpuMemoryBytes
    {
        get
        {
            ulong bytes = _table.TableGpuMemoryBytes + (_tlas?.ResultSizeBytes ?? 0ul);
            List<RayTracingGeometryTable.MeshEntry> meshes = _table.AllMeshes;
            for (int i = 0; i < meshes.Count; i++)
                bytes += meshes[i].HardwareBlas?.ResultSizeBytes ?? 0ul;
            return bytes;
        }
    }

    public HardwareRayTracingAccelStruct(IGraphicsDevice device, AccelerationStructureBuildFlags buildFlags)
    {
        _table = new RayTracingGeometryTable(device);
        _tlasFlags = buildFlags;
    }

    public int AddInstance(in RayTracingMeshInstanceDesc desc)
    {
        int handle = _table.AddInstance(in desc);
        _tlasDirty = true;
        return handle;
    }

    public void UpdateInstanceTransform(int handle, in Float4x4 localToWorld)
    {
        uint prev = _table.Version;
        _table.UpdateInstanceTransform(handle, in localToWorld);
        if (_table.Version != prev)
            _tlasDirty = true;
    }

    public void UpdateInstanceMask(int handle, uint mask)
    {
        uint prev = _table.Version;
        _table.UpdateInstanceMask(handle, mask);
        if (_table.Version != prev)
            _tlasDirty = true;
    }

    public void UpdateInstanceMaterial(int handle, in RayTracingMaterialDesc material)
    {
        bool prevInstDirty = _table.InstancesDirty;
        _table.UpdateInstanceMaterial(handle, in material);
        if (!prevInstDirty && _table.InstancesDirty)
            _tlasDirty = true;
    }

    public void UpdateInstanceGeometry(int handle, Float3[] positions, Float3[]? normals = null)
    {
        _table.UpdateInstanceGeometry(handle, positions, normals);
        _tlasDirty = true;
    }

    public void UpdateInstanceSkinning(int handle, Float4[] boneIndices, Float4[] boneWeights, ReadOnlySpan<Float4x4> skinMatrices)
    {
        _table.QueueInstanceGpuSkinning(handle, boneIndices, boneWeights, skinMatrices, cpuFallbackSkinning: false);
        _tlasDirty = true;
    }

    public void RemoveInstance(int handle)
    {
        _table.RemoveInstance(handle);
        _tlasDirty = true;
    }

    public void ClearInstances()
    {
        _table.ClearInstances();
        _tlasDirty = true;
    }

    public void Build(CommandBuffer cmd)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(cmd);

        if (_hasBuiltOnce && !_tlasDirty && !_table.AnyDirty)
            return;

        bool geometryReallocated = _table.SyncGeometryBuffers(cmd);
        _table.SyncInstanceAndMaterialBuffers(cmd);

        GraphicsBuffer vb = _table.VerticesBuffer!;
        GraphicsBuffer ib = _table.IndicesBuffer!;
        uint vertexStride = (uint)Unsafe.SizeOf<GpuRtVertex>();

        // Dispatch GPU compute vertex skinning directly into _XEngineRtVertices before BLAS refit.
        bool anyGpuSkinned = false;
        List<RayTracingGeometryTable.MeshEntry> meshes = _table.AllMeshes;
        for (int i = 0; i < meshes.Count; i++)
        {
            RayTracingGeometryTable.MeshEntry mesh = meshes[i];
            if (mesh.GpuSkinning == null || mesh.BindGpuVertices == null)
                continue;
            if (geometryReallocated && mesh.GpuSkinning.PendingMatrices != null)
                mesh.GpuSkinning.PendingDispatch = true;
            if (!mesh.GpuSkinning.PendingDispatch)
                continue;

            _skinningPass ??= new RayTracingSkinningPass(_table.Device);
            if (_skinningPass.DispatchSkinning(cmd, _table, mesh.GpuSkinning, mesh.BindGpuVertices, vb, mesh.VertexOffset))
                anyGpuSkinned = true;
        }
        if (anyGpuSkinned)
            cmd.ResourceBarrier(GpuBarrierKind.ComputeToAccelStructBuild, vb);

        // Ensure every unique mesh has an up-to-date hardware BLAS.
        GraphicsAccelerationStructure? lastBuiltBlas = null;
        for (int i = 0; i < meshes.Count; i++)
        {
            RayTracingGeometryTable.MeshEntry mesh = meshes[i];
            bool needsBuild = mesh.HardwareBlas == null || mesh.NeedsFullRebuild || mesh.GeometryDirty || geometryReallocated;
            if (!needsBuild)
                continue;

            bool doRefit = mesh.HardwareBlas != null
                && !mesh.NeedsFullRebuild
                && !geometryReallocated
                && mesh.IsDynamicGeometry
                && (mesh.HardwareBlas.BuildFlags & AccelerationStructureBuildFlags.AllowUpdate) != 0;

            if (mesh.HardwareBlas == null)
            {
                AccelerationStructureBuildFlags blasFlags = mesh.IsDynamicGeometry
                    ? (AccelerationStructureBuildFlags.PreferFastBuild | AccelerationStructureBuildFlags.AllowUpdate)
                    : AccelerationStructureBuildFlags.PreferFastTrace;
                mesh.HardwareBlas = new GraphicsAccelerationStructure(
                    AccelerationStructureLevel.BottomLevel,
                    blasFlags,
                    submitCreate: false,
                    ownerDevice: _table.Device);
                cmd.EncodeCreateAccelerationStructure(mesh.HardwareBlas);
            }

            // Leave geometry non-opaque so static meshes can be shared across both opaque and alpha-clip
            // instances; per-instance ForceOpaque / ForceNonOpaque controls hardware AnyHit skipping.
            var geom = new RayTracingTriangleGeometryDesc
            {
                VertexBuffer = vb,
                VertexByteOffset = (uint)(mesh.VertexOffset * (int)vertexStride),
                VertexCount = (uint)mesh.Positions.Length,
                VertexStride = vertexStride,
                IndexBuffer = ib,
                IndexByteOffset = (uint)(mesh.IndexOffset * sizeof(uint)),
                IndexCount = (uint)mesh.Indices.Length,
                Index32Bit = true,
                Flags = RayTracingGeometryFlags.None,
            };

            cmd.BuildBottomLevelAS(mesh.HardwareBlas, [geom], isUpdate: doRefit);
            mesh.GeometryDirty = false;
            mesh.NeedsFullRebuild = false;
            lastBuiltBlas = mesh.HardwareBlas;
        }

        if (lastBuiltBlas != null)
            cmd.ResourceBarrier(GpuBarrierKind.AccelStructBuildToTrace, lastBuiltBlas);

        if (_tlas == null)
        {
            _tlas = new GraphicsAccelerationStructure(
                AccelerationStructureLevel.TopLevel,
                _tlasFlags,
                submitCreate: false,
                ownerDevice: _table.Device);
            cmd.EncodeCreateAccelerationStructure(_tlas);
            _tlasDirty = true;
        }

        if (_tlasDirty || lastBuiltBlas != null || !_hasBuiltOnce)
        {
            List<RayTracingGeometryTable.InstanceEntry> instances = _table.DenseInstances;
            if (_tlasInstances.Length != instances.Count)
            {
                _tlasInstances = instances.Count == 0
                    ? Array.Empty<RayTracingInstanceDesc>()
                    : new RayTracingInstanceDesc[instances.Count];
                _tlasBlasRefs = instances.Count == 0
                    ? Array.Empty<GraphicsAccelerationStructure>()
                    : new GraphicsAccelerationStructure[instances.Count];
            }

            for (int i = 0; i < instances.Count; i++)
            {
                RayTracingGeometryTable.InstanceEntry inst = instances[i];
                RayTracingInstanceFlags flags = inst.Opaque
                    ? RayTracingInstanceFlags.ForceOpaque
                    : RayTracingInstanceFlags.ForceNonOpaque;
                if (!inst.EnableTriangleCulling)
                    flags |= RayTracingInstanceFlags.TriangleCullDisable;
                if (inst.FrontTriangleCounterClockwise)
                    flags |= RayTracingInstanceFlags.TriangleFrontCounterClockwise;

                // CustomInstanceId stores the dense index into _XEngineRtInstances so hardware
                // RayQuery.CommittedInstanceID() resolves attributes in O(1) with zero indirection.
                GraphicsAccelerationStructure blas = inst.Mesh.HardwareBlas!;
                _tlasBlasRefs[i] = blas;
                _tlasInstances[i] = RayTracingInstanceDesc.Create(
                    in inst.LocalToWorld,
                    blas,
                    instanceId: (uint)i,
                    mask: (byte)inst.Mask,
                    flags: flags);
            }

            cmd.BuildTopLevelAS(_tlas, _tlasInstances, _tlasBlasRefs, isUpdate: false);
            cmd.ResourceBarrier(GpuBarrierKind.AccelStructBuildToTrace, _tlas);
            _tlasDirty = false;
        }

        _hasBuiltOnce = true;
    }

    public void Bind(CommandBuffer cmd)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(cmd);

        _table.BindUnifiedTables(cmd);
        if (_tlas != null)
            cmd.SetAccelerationStructure("_XEngineRtSceneAS", _tlas);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _tlas?.Dispose();
        _tlas = null;
        _skinningPass?.Dispose();
        _skinningPass = null;
        _table.Dispose();
    }
}
