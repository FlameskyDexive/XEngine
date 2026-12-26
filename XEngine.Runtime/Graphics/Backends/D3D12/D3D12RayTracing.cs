// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

using Vortice.Direct3D12;
using Vortice.DXGI;

using XEngine.Runtime.RHI;

namespace XEngine.Runtime.Backends.D3D12;

internal sealed class D3D12AccelerationStructureResource
{
    public ID3D12Resource? ResultBuffer;
    public ulong ResultSizeBytes;
    public ulong ScratchSizeBytes;
    public AccelerationStructureLevel Level;
    public AccelerationStructureBuildFlags BuildFlags;
}

/// <summary>Exact 64-byte D3D12_RAYTRACING_INSTANCE_DESC layout matching DXR 1.0 / 1.1 hardware ABI.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct D3D12RaytracingInstanceDescNative
{
    public float M00, M01, M02, M03;
    public float M10, M11, M12, M13;
    public float M20, M21, M22, M23;
    public uint InstanceIDAndMask;
    public uint SbtOffsetAndFlags;
    public ulong AccelerationStructure;
}

internal static unsafe class D3D12RayTracing
{
    internal static RaytracingAccelerationStructureBuildFlags ToD3D12BuildFlags(
        AccelerationStructureBuildFlags flags,
        bool isUpdate)
    {
        var result = RaytracingAccelerationStructureBuildFlags.None;
        if ((flags & AccelerationStructureBuildFlags.AllowUpdate) != 0)
            result |= RaytracingAccelerationStructureBuildFlags.AllowUpdate;
        if ((flags & AccelerationStructureBuildFlags.AllowCompaction) != 0)
            result |= RaytracingAccelerationStructureBuildFlags.AllowCompaction;
        if ((flags & AccelerationStructureBuildFlags.PreferFastTrace) != 0)
            result |= RaytracingAccelerationStructureBuildFlags.PreferFastTrace;
        if ((flags & AccelerationStructureBuildFlags.PreferFastBuild) != 0)
            result |= RaytracingAccelerationStructureBuildFlags.PreferFastBuild;
        if ((flags & AccelerationStructureBuildFlags.MinimizeMemory) != 0)
            result |= RaytracingAccelerationStructureBuildFlags.MinimizeMemory;
        if (isUpdate)
            result |= RaytracingAccelerationStructureBuildFlags.PerformUpdate;
        return result;
    }

    internal static RaytracingGeometryFlags ToD3D12GeometryFlags(RayTracingGeometryFlags flags)
    {
        var result = RaytracingGeometryFlags.None;
        if ((flags & RayTracingGeometryFlags.Opaque) != 0)
            result |= RaytracingGeometryFlags.Opaque;
        if ((flags & RayTracingGeometryFlags.NoDuplicateAnyHitInvocation) != 0)
            result |= RaytracingGeometryFlags.NoDuplicateAnyHitInvocation;
        return result;
    }

    internal static void BuildBottomLevel(
        D3D12GraphicsDevice device,
        ID3D12GraphicsCommandList list,
        GraphicsAccelerationStructure blas,
        RayTracingTriangleGeometryDesc[] geometries,
        bool isUpdate,
        D3D12SubmissionResources submissionResources,
        Action<ID3D12GraphicsCommandList, D3D12BufferResource, ResourceStates> transitionBuffer)
    {
        if (device.Device5 == null || !device.Capabilities.SupportsInlineRayTracing || blas.Handle == 0)
            return;
        if (!device.AccelerationStructures.TryGetValue(blas.Handle, out D3D12AccelerationStructureResource? res))
            return;
        if (geometries.Length == 0)
            return;

        using ID3D12GraphicsCommandList4? list4 = list.QueryInterfaceOrNull<ID3D12GraphicsCommandList4>();
        if (list4 == null)
            return;

        var geomDescs = new RaytracingGeometryDescription[geometries.Length];
        for (int i = 0; i < geometries.Length; i++)
        {
            RayTracingTriangleGeometryDesc g = geometries[i];
            if (g.VertexBuffer == null || g.VertexBuffer.Handle == 0
                || !device.Buffers.TryGetValue(g.VertexBuffer.Handle, out D3D12BufferResource? vb)
                || vb.Resource == null)
            {
                throw new InvalidOperationException("D3D12 BLAS build requires a valid vertex buffer.");
            }
            if (vb.HeapType == HeapType.Default)
                transitionBuffer(list, vb, ResourceStates.NonPixelShaderResource);

            ulong ibAddress = 0;
            Format indexFormat = Format.Unknown;
            uint indexCount = 0;
            if (g.IndexBuffer != null && g.IndexBuffer.Handle != 0)
            {
                if (!device.Buffers.TryGetValue(g.IndexBuffer.Handle, out D3D12BufferResource? ib)
                    || ib.Resource == null)
                {
                    throw new InvalidOperationException("D3D12 BLAS build requires a valid index buffer.");
                }
                if (ib.HeapType == HeapType.Default)
                    transitionBuffer(list, ib, ResourceStates.NonPixelShaderResource);
                ibAddress = ib.Resource.GPUVirtualAddress + g.IndexByteOffset;
                indexFormat = g.Index32Bit ? Format.R32_UInt : Format.R16_UInt;
                indexCount = g.IndexCount;
            }

            var triDesc = new RaytracingGeometryTrianglesDescription
            {
                Transform3x4 = 0,
                IndexFormat = indexFormat,
                VertexFormat = Format.R32G32B32_Float,
                IndexCount = indexCount,
                VertexCount = g.VertexCount,
                IndexBuffer = ibAddress,
                VertexBuffer = new GpuVirtualAddressAndStride(vb.Resource.GPUVirtualAddress + g.VertexByteOffset, g.VertexStride),
            };
            geomDescs[i] = new RaytracingGeometryDescription(triDesc, ToD3D12GeometryFlags(g.Flags));
        }

        bool canUpdate = isUpdate && res.ResultBuffer != null
            && (res.BuildFlags & AccelerationStructureBuildFlags.AllowUpdate) != 0;

        var inputs = new BuildRaytracingAccelerationStructureInputs
        {
            Type = RaytracingAccelerationStructureType.BottomLevel,
            Flags = ToD3D12BuildFlags(res.BuildFlags, canUpdate),
            Layout = ElementsLayout.Array,
            DescriptorsCount = (uint)geomDescs.Length,
            GeometryDescriptions = geomDescs,
        };

        RaytracingAccelerationStructurePrebuildInfo info = device.Device5.GetRaytracingAccelerationStructurePrebuildInfo(inputs);
        ulong resultBytes = AlignUp(Math.Max(info.ResultDataMaxSizeInBytes, 256ul), 256ul);
        ulong scratchBytes = AlignUp(
            Math.Max(canUpdate ? info.UpdateScratchDataSizeInBytes : info.ScratchDataSizeInBytes, 256ul),
            256ul);

        if (res.ResultBuffer == null || resultBytes > res.ResultSizeBytes)
        {
            if (res.ResultBuffer != null)
                submissionResources.Add(res.ResultBuffer);
            res.ResultBuffer = device.CreateCommittedBuffer(
                resultBytes,
                HeapType.Default,
                ResourceStates.RaytracingAccelerationStructure,
                ResourceFlags.AllowUnorderedAccess);
            res.ResultSizeBytes = resultBytes;
            canUpdate = false;
            inputs.Flags = ToD3D12BuildFlags(res.BuildFlags, isUpdate: false);
            scratchBytes = AlignUp(Math.Max(info.ScratchDataSizeInBytes, 256ul), 256ul);
        }

        ID3D12Resource scratch = device.CreateCommittedBuffer(
            scratchBytes,
            HeapType.Default,
            ResourceStates.Common,
            ResourceFlags.AllowUnorderedAccess);
        submissionResources.Add(scratch);

        res.ScratchSizeBytes = scratchBytes;
        blas.ResultSizeBytes = res.ResultSizeBytes;
        blas.ScratchSizeBytes = scratchBytes;

        var buildDesc = new BuildRaytracingAccelerationStructureDescription
        {
            DestinationAccelerationStructureData = res.ResultBuffer.GPUVirtualAddress,
            Inputs = inputs,
            SourceAccelerationStructureData = canUpdate ? res.ResultBuffer.GPUVirtualAddress : 0ul,
            ScratchAccelerationStructureData = scratch.GPUVirtualAddress,
        };
        list4.BuildRaytracingAccelerationStructure(buildDesc);
        list.ResourceBarrierUnorderedAccessView(res.ResultBuffer);
    }

    internal static void BuildTopLevel(
        D3D12GraphicsDevice device,
        ID3D12GraphicsCommandList list,
        GraphicsAccelerationStructure tlas,
        RayTracingInstanceDesc[] instances,
        bool isUpdate,
        D3D12SubmissionResources submissionResources)
    {
        if (device.Device5 == null || !device.Capabilities.SupportsInlineRayTracing || tlas.Handle == 0)
            return;
        if (!device.AccelerationStructures.TryGetValue(tlas.Handle, out D3D12AccelerationStructureResource? res))
            return;

        using ID3D12GraphicsCommandList4? list4 = list.QueryInterfaceOrNull<ID3D12GraphicsCommandList4>();
        if (list4 == null)
            return;

        uint instCount = (uint)instances.Length;
        ulong instBufBytes = AlignUp(Math.Max((ulong)instCount * (ulong)sizeof(D3D12RaytracingInstanceDescNative), 64ul), 256ul);
        ID3D12Resource instanceUpload = device.CreateCommittedBuffer(
            instBufBytes,
            HeapType.Upload,
            ResourceStates.GenericRead);
        submissionResources.Add(instanceUpload);

        if (instCount > 0)
        {
            D3D12RaytracingInstanceDescNative* dst = instanceUpload.Map<D3D12RaytracingInstanceDescNative>(0);
            try
            {
                for (int i = 0; i < instances.Length; i++)
                {
                    RayTracingInstanceDesc src = instances[i];
                    if (!device.AccelerationStructures.TryGetValue(src.BlasHandle, out D3D12AccelerationStructureResource? blasRes)
                        || blasRes.ResultBuffer == null)
                    {
                        throw new InvalidOperationException($"D3D12 TLAS references missing or unbuilt BLAS handle {src.BlasHandle}.");
                    }

                    dst[i] = new D3D12RaytracingInstanceDescNative
                    {
                        M00 = src.TransformRow0.X, M01 = src.TransformRow0.Y, M02 = src.TransformRow0.Z, M03 = src.TransformRow0.W,
                        M10 = src.TransformRow1.X, M11 = src.TransformRow1.Y, M12 = src.TransformRow1.Z, M13 = src.TransformRow1.W,
                        M20 = src.TransformRow2.X, M21 = src.TransformRow2.Y, M22 = src.TransformRow2.Z, M23 = src.TransformRow2.W,
                        InstanceIDAndMask = src.InstanceIDAndMask,
                        SbtOffsetAndFlags = src.SbtOffsetAndFlags,
                        AccelerationStructure = blasRes.ResultBuffer.GPUVirtualAddress,
                    };
                }
            }
            finally
            {
                instanceUpload.Unmap(0);
            }
        }

        bool canUpdate = isUpdate && res.ResultBuffer != null
            && (res.BuildFlags & AccelerationStructureBuildFlags.AllowUpdate) != 0;

        var inputs = new BuildRaytracingAccelerationStructureInputs
        {
            Type = RaytracingAccelerationStructureType.TopLevel,
            Flags = ToD3D12BuildFlags(res.BuildFlags, canUpdate),
            Layout = ElementsLayout.Array,
            DescriptorsCount = instCount,
            InstanceDescriptions = instCount > 0 ? instanceUpload.GPUVirtualAddress : 0ul,
        };

        RaytracingAccelerationStructurePrebuildInfo info = device.Device5.GetRaytracingAccelerationStructurePrebuildInfo(inputs);
        ulong resultBytes = AlignUp(Math.Max(info.ResultDataMaxSizeInBytes, 256ul), 256ul);
        ulong scratchBytes = AlignUp(
            Math.Max(canUpdate ? info.UpdateScratchDataSizeInBytes : info.ScratchDataSizeInBytes, 256ul),
            256ul);

        if (res.ResultBuffer == null || resultBytes > res.ResultSizeBytes)
        {
            if (res.ResultBuffer != null)
                submissionResources.Add(res.ResultBuffer);
            res.ResultBuffer = device.CreateCommittedBuffer(
                resultBytes,
                HeapType.Default,
                ResourceStates.RaytracingAccelerationStructure,
                ResourceFlags.AllowUnorderedAccess);
            res.ResultSizeBytes = resultBytes;
            canUpdate = false;
            inputs.Flags = ToD3D12BuildFlags(res.BuildFlags, isUpdate: false);
            scratchBytes = AlignUp(Math.Max(info.ScratchDataSizeInBytes, 256ul), 256ul);
        }

        ID3D12Resource scratch = device.CreateCommittedBuffer(
            scratchBytes,
            HeapType.Default,
            ResourceStates.Common,
            ResourceFlags.AllowUnorderedAccess);
        submissionResources.Add(scratch);

        res.ScratchSizeBytes = scratchBytes;
        tlas.ResultSizeBytes = res.ResultSizeBytes;
        tlas.ScratchSizeBytes = scratchBytes;

        var buildDesc = new BuildRaytracingAccelerationStructureDescription
        {
            DestinationAccelerationStructureData = res.ResultBuffer.GPUVirtualAddress,
            Inputs = inputs,
            SourceAccelerationStructureData = canUpdate ? res.ResultBuffer.GPUVirtualAddress : 0ul,
            ScratchAccelerationStructureData = scratch.GPUVirtualAddress,
        };
        list4.BuildRaytracingAccelerationStructure(buildDesc);
        list.ResourceBarrierUnorderedAccessView(res.ResultBuffer);
    }

    private static ulong AlignUp(ulong value, ulong alignment)
        => (value + alignment - 1ul) & ~(alignment - 1ul);
}
