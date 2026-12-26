// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;

using XEngine.Runtime.RHI;

using VkBuffer = Silk.NET.Vulkan.Buffer;
using VkCommandBuffer = Silk.NET.Vulkan.CommandBuffer;

namespace XEngine.Runtime.Backends.Vulkan;

internal sealed class VkAccelerationStructureResource
{
    public AccelerationStructureKHR AccelerationStructure;
    public VkBuffer Buffer;
    public DeviceMemory Memory;
    public ulong DeviceAddress;
    public ulong ResultSizeBytes;
    public ulong ScratchSizeBytes;
    public AccelerationStructureLevel Level;
    public AccelerationStructureBuildFlags BuildFlags;

    public VkAccelerationStructureResource CloneForRetirement() => new()
    {
        AccelerationStructure = AccelerationStructure,
        Buffer = Buffer,
        Memory = Memory,
        DeviceAddress = DeviceAddress,
        ResultSizeBytes = ResultSizeBytes,
        ScratchSizeBytes = ScratchSizeBytes,
        Level = Level,
        BuildFlags = BuildFlags,
    };
}

/// <summary>Exact 64-byte VkAccelerationStructureInstanceKHR ABI layout.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct VkRayTracingInstanceNative
{
    public float M00, M01, M02, M03;
    public float M10, M11, M12, M13;
    public float M20, M21, M22, M23;
    public uint InstanceCustomIndexAndMask;
    public uint SbtOffsetAndFlags;
    public ulong AccelerationStructureReference;
}

internal static unsafe class VulkanRayTracing
{
    internal static BuildAccelerationStructureFlagsKHR ToVkBuildFlags(AccelerationStructureBuildFlags flags)
    {
        BuildAccelerationStructureFlagsKHR result = 0;
        if ((flags & AccelerationStructureBuildFlags.AllowUpdate) != 0)
            result |= BuildAccelerationStructureFlagsKHR.AllowUpdateBitKhr;
        if ((flags & AccelerationStructureBuildFlags.AllowCompaction) != 0)
            result |= BuildAccelerationStructureFlagsKHR.AllowCompactionBitKhr;
        if ((flags & AccelerationStructureBuildFlags.PreferFastTrace) != 0)
            result |= BuildAccelerationStructureFlagsKHR.PreferFastTraceBitKhr;
        if ((flags & AccelerationStructureBuildFlags.PreferFastBuild) != 0)
            result |= BuildAccelerationStructureFlagsKHR.PreferFastBuildBitKhr;
        if ((flags & AccelerationStructureBuildFlags.MinimizeMemory) != 0)
            result |= BuildAccelerationStructureFlagsKHR.LowMemoryBitKhr;
        return result;
    }

    internal static GeometryFlagsKHR ToVkGeometryFlags(RayTracingGeometryFlags flags)
    {
        GeometryFlagsKHR result = 0;
        if ((flags & RayTracingGeometryFlags.Opaque) != 0)
            result |= GeometryFlagsKHR.OpaqueBitKhr;
        if ((flags & RayTracingGeometryFlags.NoDuplicateAnyHitInvocation) != 0)
            result |= GeometryFlagsKHR.NoDuplicateAnyHitInvocationBitKhr;
        return result;
    }

    internal static void BuildBottomLevel(
        VulkanGraphicsDevice device,
        VkCommandBuffer vkCmd,
        GraphicsAccelerationStructure blas,
        RayTracingTriangleGeometryDesc[] geometries,
        bool isUpdate,
        List<VkBufferResource> transientBuffers,
        List<VkAccelerationStructureResource> transientAccelStructs)
    {
        KhrAccelerationStructure? ext = device.KhrAccelerationStructure;
        if (ext == null || !device.SupportsAccelerationStructure || blas.Handle == 0)
            return;
        if (!device.AccelerationStructures.TryGetValue(blas.Handle, out VkAccelerationStructureResource? res))
            return;
        if (geometries.Length == 0)
            return;

        int count = geometries.Length;
        var vkGeoms = new AccelerationStructureGeometryKHR[count];
        var ranges = new AccelerationStructureBuildRangeInfoKHR[count];
        var maxPrimCounts = new uint[count];

        for (int i = 0; i < count; i++)
        {
            RayTracingTriangleGeometryDesc g = geometries[i];
            if (g.VertexBuffer == null || g.VertexBuffer.Handle == 0
                || !device.Buffers.TryGetValue(g.VertexBuffer.Handle, out VkBufferResource? vb)
                || vb.Buffer.Handle == 0)
            {
                throw new InvalidOperationException("Vulkan BLAS build requires a valid vertex buffer.");
            }

            ulong vbAddr = device.GetBufferDeviceAddress(vb.Buffer) + g.VertexByteOffset;
            ulong ibAddr = 0;
            IndexType indexType = IndexType.NoneKhr;
            uint primitiveCount;
            if (g.IndexBuffer != null && g.IndexBuffer.Handle != 0)
            {
                if (!device.Buffers.TryGetValue(g.IndexBuffer.Handle, out VkBufferResource? ib)
                    || ib.Buffer.Handle == 0)
                {
                    throw new InvalidOperationException("Vulkan BLAS build requires a valid index buffer.");
                }
                ibAddr = device.GetBufferDeviceAddress(ib.Buffer) + g.IndexByteOffset;
                indexType = g.Index32Bit ? IndexType.Uint32 : IndexType.Uint16;
                primitiveCount = g.IndexCount / 3u;
            }
            else
            {
                primitiveCount = g.VertexCount / 3u;
            }

            var triangles = new AccelerationStructureGeometryTrianglesDataKHR
            {
                SType = StructureType.AccelerationStructureGeometryTrianglesDataKhr,
                VertexFormat = Format.R32G32B32Sfloat,
                VertexData = new DeviceOrHostAddressConstKHR { DeviceAddress = vbAddr },
                VertexStride = g.VertexStride,
                MaxVertex = g.VertexCount > 0 ? g.VertexCount - 1u : 0u,
                IndexType = indexType,
                IndexData = new DeviceOrHostAddressConstKHR { DeviceAddress = ibAddr },
            };

            vkGeoms[i] = new AccelerationStructureGeometryKHR
            {
                SType = StructureType.AccelerationStructureGeometryKhr,
                GeometryType = GeometryTypeKHR.TrianglesKhr,
                Flags = ToVkGeometryFlags(g.Flags),
                Geometry = new AccelerationStructureGeometryDataKHR { Triangles = triangles },
            };
            ranges[i] = new AccelerationStructureBuildRangeInfoKHR
            {
                PrimitiveCount = primitiveCount,
                PrimitiveOffset = 0,
                FirstVertex = 0,
                TransformOffset = 0,
            };
            maxPrimCounts[i] = primitiveCount;
        }

        BuildAccelerationStructureFlagsKHR vkFlags = ToVkBuildFlags(res.BuildFlags);
        bool canUpdate = isUpdate && res.AccelerationStructure.Handle != 0
            && (res.BuildFlags & AccelerationStructureBuildFlags.AllowUpdate) != 0;

        fixed (AccelerationStructureGeometryKHR* pGeoms = vkGeoms)
        fixed (uint* pMaxPrims = maxPrimCounts)
        fixed (AccelerationStructureBuildRangeInfoKHR* pRanges = ranges)
        {
            var buildInfo = new AccelerationStructureBuildGeometryInfoKHR
            {
                SType = StructureType.AccelerationStructureBuildGeometryInfoKhr,
                Type = AccelerationStructureTypeKHR.BottomLevelKhr,
                Flags = vkFlags,
                Mode = canUpdate ? BuildAccelerationStructureModeKHR.UpdateKhr : BuildAccelerationStructureModeKHR.BuildKhr,
                GeometryCount = (uint)count,
                PGeometries = pGeoms,
            };

            var sizeInfo = new AccelerationStructureBuildSizesInfoKHR
            {
                SType = StructureType.AccelerationStructureBuildSizesInfoKhr,
            };
            ext.GetAccelerationStructureBuildSizes(
                device.Device,
                AccelerationStructureBuildTypeKHR.DeviceKhr,
                &buildInfo,
                pMaxPrims,
                &sizeInfo);

            ulong resultBytes = Math.Max(sizeInfo.AccelerationStructureSize, 256ul);
            if (res.AccelerationStructure.Handle == 0 || resultBytes > res.ResultSizeBytes)
            {
                if (res.AccelerationStructure.Handle != 0)
                    transientAccelStructs.Add(res.CloneForRetirement());

                AllocateAccelerationStructure(
                    device,
                    ext,
                    AccelerationStructureTypeKHR.BottomLevelKhr,
                    resultBytes,
                    out AccelerationStructureKHR handle,
                    out VkBuffer storageBuf,
                    out DeviceMemory storageMem,
                    out ulong deviceAddr);
                res.AccelerationStructure = handle;
                res.Buffer = storageBuf;
                res.Memory = storageMem;
                res.DeviceAddress = deviceAddr;
                res.ResultSizeBytes = resultBytes;
                canUpdate = false;
                buildInfo.Mode = BuildAccelerationStructureModeKHR.BuildKhr;
            }

            ulong scratchAlignment = Math.Max(device.Capabilities.RayTracing.MinAccelerationStructureScratchOffsetAlignment, 256ul);
            ulong rawScratch = Math.Max(canUpdate ? sizeInfo.UpdateScratchSize : sizeInfo.BuildScratchSize, 256ul);
            ulong allocScratch = rawScratch + scratchAlignment;
            device.CreateBuffer(
                allocScratch,
                BufferUsageFlags.StorageBufferBit | BufferUsageFlags.ShaderDeviceAddressBit,
                MemoryPropertyFlags.DeviceLocalBit,
                out VkBuffer scratchBuf,
                out DeviceMemory scratchMem);
            transientBuffers.Add(new VkBufferResource
            {
                Buffer = scratchBuf,
                Memory = scratchMem,
                Size = allocScratch,
                Type = BufferType.StructuredBuffer,
                Dynamic = false,
            });

            ulong scratchAddr = AlignUp(device.GetBufferDeviceAddress(scratchBuf), scratchAlignment);
            res.ScratchSizeBytes = rawScratch;
            blas.ResultSizeBytes = res.ResultSizeBytes;
            blas.ScratchSizeBytes = rawScratch;

            buildInfo.SrcAccelerationStructure = canUpdate ? res.AccelerationStructure : default;
            buildInfo.DstAccelerationStructure = res.AccelerationStructure;
            buildInfo.ScratchData = new DeviceOrHostAddressKHR { DeviceAddress = scratchAddr };

            AccelerationStructureBuildRangeInfoKHR* pRangePtr = pRanges;
            ext.CmdBuildAccelerationStructures(vkCmd, 1, &buildInfo, &pRangePtr);

            EmitBuildBarrier(device, vkCmd);
        }
    }

    internal static void BuildTopLevel(
        VulkanGraphicsDevice device,
        VkCommandBuffer vkCmd,
        GraphicsAccelerationStructure tlas,
        RayTracingInstanceDesc[] instances,
        bool isUpdate,
        List<VkBufferResource> transientBuffers,
        List<VkAccelerationStructureResource> transientAccelStructs)
    {
        KhrAccelerationStructure? ext = device.KhrAccelerationStructure;
        if (ext == null || !device.SupportsAccelerationStructure || tlas.Handle == 0)
            return;
        if (!device.AccelerationStructures.TryGetValue(tlas.Handle, out VkAccelerationStructureResource? res))
            return;

        uint instCount = (uint)instances.Length;
        ulong instBufBytes = Math.Max((ulong)instCount * (ulong)sizeof(VkRayTracingInstanceNative), 64ul);
        device.CreateBuffer(
            instBufBytes,
            BufferUsageFlags.AccelerationStructureBuildInputReadOnlyBitKhr | BufferUsageFlags.ShaderDeviceAddressBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit,
            out VkBuffer instBuf,
            out DeviceMemory instMem);
        transientBuffers.Add(new VkBufferResource
        {
            Buffer = instBuf,
            Memory = instMem,
            Size = instBufBytes,
            Type = BufferType.StructuredBuffer,
            Dynamic = true,
        });

        if (instCount > 0)
        {
            void* mapped;
            VulkanGraphicsDevice.Check(
                device.Vk.MapMemory(device.Device, instMem, 0, instBufBytes, 0, &mapped),
                "vkMapMemory(TLAS instances)");
            try
            {
                var dst = (VkRayTracingInstanceNative*)mapped;
                for (int i = 0; i < instances.Length; i++)
                {
                    RayTracingInstanceDesc src = instances[i];
                    if (!device.AccelerationStructures.TryGetValue(src.BlasHandle, out VkAccelerationStructureResource? blasRes)
                        || blasRes.DeviceAddress == 0)
                    {
                        throw new InvalidOperationException($"Vulkan TLAS references missing or unbuilt BLAS handle {src.BlasHandle}.");
                    }

                    dst[i] = new VkRayTracingInstanceNative
                    {
                        M00 = src.TransformRow0.X, M01 = src.TransformRow0.Y, M02 = src.TransformRow0.Z, M03 = src.TransformRow0.W,
                        M10 = src.TransformRow1.X, M11 = src.TransformRow1.Y, M12 = src.TransformRow1.Z, M13 = src.TransformRow1.W,
                        M20 = src.TransformRow2.X, M21 = src.TransformRow2.Y, M22 = src.TransformRow2.Z, M23 = src.TransformRow2.W,
                        InstanceCustomIndexAndMask = src.InstanceIDAndMask,
                        SbtOffsetAndFlags = src.SbtOffsetAndFlags,
                        AccelerationStructureReference = blasRes.DeviceAddress,
                    };
                }
            }
            finally
            {
                device.Vk.UnmapMemory(device.Device, instMem);
            }
        }

        ulong instAddr = device.GetBufferDeviceAddress(instBuf);
        var instData = new AccelerationStructureGeometryInstancesDataKHR
        {
            SType = StructureType.AccelerationStructureGeometryInstancesDataKhr,
            ArrayOfPointers = false,
            Data = new DeviceOrHostAddressConstKHR { DeviceAddress = instAddr },
        };
        var geometry = new AccelerationStructureGeometryKHR
        {
            SType = StructureType.AccelerationStructureGeometryKhr,
            GeometryType = GeometryTypeKHR.InstancesKhr,
            Geometry = new AccelerationStructureGeometryDataKHR { Instances = instData },
        };
        var range = new AccelerationStructureBuildRangeInfoKHR
        {
            PrimitiveCount = instCount,
            PrimitiveOffset = 0,
            FirstVertex = 0,
            TransformOffset = 0,
        };

        BuildAccelerationStructureFlagsKHR vkFlags = ToVkBuildFlags(res.BuildFlags);
        bool canUpdate = isUpdate && res.AccelerationStructure.Handle != 0
            && (res.BuildFlags & AccelerationStructureBuildFlags.AllowUpdate) != 0;

        var buildInfo = new AccelerationStructureBuildGeometryInfoKHR
        {
            SType = StructureType.AccelerationStructureBuildGeometryInfoKhr,
            Type = AccelerationStructureTypeKHR.TopLevelKhr,
            Flags = vkFlags,
            Mode = canUpdate ? BuildAccelerationStructureModeKHR.UpdateKhr : BuildAccelerationStructureModeKHR.BuildKhr,
            GeometryCount = 1,
            PGeometries = &geometry,
        };

        var sizeInfo = new AccelerationStructureBuildSizesInfoKHR
        {
            SType = StructureType.AccelerationStructureBuildSizesInfoKhr,
        };
        ext.GetAccelerationStructureBuildSizes(
            device.Device,
            AccelerationStructureBuildTypeKHR.DeviceKhr,
            &buildInfo,
            &instCount,
            &sizeInfo);

        ulong resultBytes = Math.Max(sizeInfo.AccelerationStructureSize, 256ul);
        if (res.AccelerationStructure.Handle == 0 || resultBytes > res.ResultSizeBytes)
        {
            if (res.AccelerationStructure.Handle != 0)
                transientAccelStructs.Add(res.CloneForRetirement());

            AllocateAccelerationStructure(
                device,
                ext,
                AccelerationStructureTypeKHR.TopLevelKhr,
                resultBytes,
                out AccelerationStructureKHR handle,
                out VkBuffer storageBuf,
                out DeviceMemory storageMem,
                out ulong deviceAddr);
            res.AccelerationStructure = handle;
            res.Buffer = storageBuf;
            res.Memory = storageMem;
            res.DeviceAddress = deviceAddr;
            res.ResultSizeBytes = resultBytes;
            canUpdate = false;
            buildInfo.Mode = BuildAccelerationStructureModeKHR.BuildKhr;
        }

        ulong scratchAlignment = Math.Max(device.Capabilities.RayTracing.MinAccelerationStructureScratchOffsetAlignment, 256ul);
        ulong rawScratch = Math.Max(canUpdate ? sizeInfo.UpdateScratchSize : sizeInfo.BuildScratchSize, 256ul);
        ulong allocScratch = rawScratch + scratchAlignment;
        device.CreateBuffer(
            allocScratch,
            BufferUsageFlags.StorageBufferBit | BufferUsageFlags.ShaderDeviceAddressBit,
            MemoryPropertyFlags.DeviceLocalBit,
            out VkBuffer scratchBuf,
            out DeviceMemory scratchMem);
        transientBuffers.Add(new VkBufferResource
        {
            Buffer = scratchBuf,
            Memory = scratchMem,
            Size = allocScratch,
            Type = BufferType.StructuredBuffer,
            Dynamic = false,
        });

        ulong scratchAddr = AlignUp(device.GetBufferDeviceAddress(scratchBuf), scratchAlignment);
        res.ScratchSizeBytes = rawScratch;
        tlas.ResultSizeBytes = res.ResultSizeBytes;
        tlas.ScratchSizeBytes = rawScratch;

        buildInfo.SrcAccelerationStructure = canUpdate ? res.AccelerationStructure : default;
        buildInfo.DstAccelerationStructure = res.AccelerationStructure;
        buildInfo.ScratchData = new DeviceOrHostAddressKHR { DeviceAddress = scratchAddr };

        AccelerationStructureBuildRangeInfoKHR* pRange = &range;
        ext.CmdBuildAccelerationStructures(vkCmd, 1, &buildInfo, &pRange);

        EmitBuildBarrier(device, vkCmd);
    }

    private static void AllocateAccelerationStructure(
        VulkanGraphicsDevice device,
        KhrAccelerationStructure ext,
        AccelerationStructureTypeKHR type,
        ulong sizeBytes,
        out AccelerationStructureKHR handle,
        out VkBuffer buffer,
        out DeviceMemory memory,
        out ulong deviceAddress)
    {
        device.CreateBuffer(
            sizeBytes,
            BufferUsageFlags.AccelerationStructureStorageBitKhr | BufferUsageFlags.ShaderDeviceAddressBit,
            MemoryPropertyFlags.DeviceLocalBit,
            out buffer,
            out memory);

        var createInfo = new AccelerationStructureCreateInfoKHR
        {
            SType = StructureType.AccelerationStructureCreateInfoKhr,
            Buffer = buffer,
            Offset = 0,
            Size = sizeBytes,
            Type = type,
        };
        VulkanGraphicsDevice.Check(
            ext.CreateAccelerationStructure(device.Device, &createInfo, null, out handle),
            "vkCreateAccelerationStructureKHR");

        var addrInfo = new AccelerationStructureDeviceAddressInfoKHR
        {
            SType = StructureType.AccelerationStructureDeviceAddressInfoKhr,
            AccelerationStructure = handle,
        };
        deviceAddress = ext.GetAccelerationStructureDeviceAddress(device.Device, &addrInfo);
    }

    private static void EmitBuildBarrier(VulkanGraphicsDevice device, VkCommandBuffer vkCmd)
    {
        var barrier = new MemoryBarrier
        {
            SType = StructureType.MemoryBarrier,
            SrcAccessMask = AccessFlags.AccelerationStructureWriteBitKhr,
            DstAccessMask = AccessFlags.AccelerationStructureReadBitKhr | AccessFlags.AccelerationStructureWriteBitKhr | AccessFlags.ShaderReadBit,
        };
        PipelineStageFlags dstStage = PipelineStageFlags.AccelerationStructureBuildBitKhr
            | PipelineStageFlags.ComputeShaderBit
            | PipelineStageFlags.FragmentShaderBit;
        if (device.SupportsRayTracingPipeline)
            dstStage |= PipelineStageFlags.RayTracingShaderBitKhr;

        device.Vk.CmdPipelineBarrier(
            vkCmd,
            PipelineStageFlags.AccelerationStructureBuildBitKhr,
            dstStage,
            0,
            1, &barrier,
            0, null,
            0, null);
    }

    private static ulong AlignUp(ulong value, ulong alignment)
        => (value + alignment - 1ul) & ~(alignment - 1ul);
}
