// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

using XEngine.Runtime.Backends.Metal.Native;
using XEngine.Runtime.RHI;

namespace XEngine.Runtime.Backends.Metal;

internal sealed class MetalAccelerationStructureResource : IDisposable
{
    public nint Handle;
    public AccelerationStructureLevel Level;
    public AccelerationStructureBuildFlags BuildFlags;
    public ulong ResultSizeBytes;
    public ulong ScratchSizeBytes;
    public nint[] ReferencedBlasHandles = Array.Empty<nint>();

    public void Dispose()
    {
        if (Handle != 0)
        {
            MetalNative.Release(Handle);
            Handle = 0;
        }
        ReferencedBlasHandles = Array.Empty<nint>();
    }
}

internal static unsafe class MetalRayTracing
{
    private const nuint MtlResourceStorageModeShared = 0u;
    private const nuint MtlResourceStorageModePrivate = 2u << 4;

    internal static nuint ToMetalUsage(AccelerationStructureBuildFlags flags)
    {
        nuint usage = 0;
        if ((flags & AccelerationStructureBuildFlags.AllowUpdate) != 0)
            usage |= 1u; // MTLAccelerationStructureUsageRefit
        if ((flags & AccelerationStructureBuildFlags.PreferFastBuild) != 0)
            usage |= 2u; // MTLAccelerationStructureUsagePreferFastBuild
        return usage;
    }

    internal static void BuildBottomLevel(
        MetalGraphicsDevice device,
        nint commandBuffer,
        GraphicsAccelerationStructure blas,
        RayTracingTriangleGeometryDesc[] geometries,
        bool isUpdate,
        List<nint> transientBuffers)
    {
        if (!device.Capabilities.SupportsInlineRayTracing || blas.Handle == 0)
            return;
        if (!device.AccelerationStructures.TryGetValue(blas.Handle, out MetalAccelerationStructureResource? res))
            return;
        if (geometries.Length == 0)
            return;

        nint* geomPtrs = stackalloc nint[geometries.Length];
        for (int i = 0; i < geometries.Length; i++)
        {
            RayTracingTriangleGeometryDesc g = geometries[i];
            if (g.VertexBuffer == null || g.VertexBuffer.Handle == 0
                || !device.Buffers.TryGetValue(g.VertexBuffer.Handle, out MetalBufferResource? vb) || vb.Buffer == 0)
                throw new InvalidOperationException("Metal BLAS build requires a valid vertex buffer.");

            nint ibHandle = 0;
            uint triCount;
            if (g.IndexBuffer != null && g.IndexBuffer.Handle != 0)
            {
                if (!device.Buffers.TryGetValue(g.IndexBuffer.Handle, out MetalBufferResource? ib) || ib.Buffer == 0)
                    throw new InvalidOperationException("Metal BLAS build requires a valid index buffer.");
                ibHandle = ib.Buffer;
                triCount = g.IndexCount / 3u;
            }
            else
            {
                triCount = g.VertexCount / 3u;
            }

            geomPtrs[i] = MetalRayTracingNative.NewTriangleGeometryDescriptor(
                vb.Buffer, g.VertexByteOffset, g.VertexStride,
                ibHandle, g.IndexByteOffset, g.Index32Bit,
                triCount,
                opaque: (g.Flags & RayTracingGeometryFlags.Opaque) != 0,
                noDuplicateAnyHit: (g.Flags & RayTracingGeometryFlags.NoDuplicateAnyHitInvocation) != 0);
        }

        nint primDesc = MetalRayTracingNative.NewPrimitiveDescriptor(geomPtrs, geometries.Length, ToMetalUsage(res.BuildFlags));
        MTLAccelerationStructureSizes sizes = MetalRayTracingNative.GetSizes(device.NativeDevice, primDesc);

        bool doRefit = isUpdate && res.Handle != 0 && (res.BuildFlags & AccelerationStructureBuildFlags.AllowUpdate) != 0
            && (ulong)sizes.AccelerationStructureSize <= res.ResultSizeBytes;

        if (!doRefit)
        {
            if (res.Handle != 0)
                MetalNative.Release(res.Handle);
            res.Handle = MetalRayTracingNative.NewAccelerationStructure(device.NativeDevice, sizes.AccelerationStructureSize);
            res.ResultSizeBytes = sizes.AccelerationStructureSize;
        }

        nuint scratchBytes = Math.Max((nuint)256, doRefit ? sizes.RefitScratchBufferSize : sizes.BuildScratchBufferSize);
        res.ScratchSizeBytes = scratchBytes;
        blas.ResultSizeBytes = res.ResultSizeBytes;
        blas.ScratchSizeBytes = res.ScratchSizeBytes;

        nint scratch = MetalNative.NewBuffer(device.NativeDevice, scratchBytes, MtlResourceStorageModePrivate);
        transientBuffers.Add(scratch);

        nint encoder = MetalRayTracingNative.NewAccelerationStructureCommandEncoder(commandBuffer);
        if (doRefit)
            MetalRayTracingNative.Refit(encoder, res.Handle, primDesc, res.Handle, scratch, 0);
        else
            MetalRayTracingNative.Build(encoder, res.Handle, primDesc, scratch, 0);
        MetalNative.EndEncoding(encoder);
    }

    internal static void BuildTopLevel(
        MetalGraphicsDevice device,
        nint commandBuffer,
        GraphicsAccelerationStructure tlas,
        RayTracingInstanceDesc[] instances,
        bool isUpdate,
        List<nint> transientBuffers)
    {
        if (!device.Capabilities.SupportsInlineRayTracing || tlas.Handle == 0)
            return;
        if (!device.AccelerationStructures.TryGetValue(tlas.Handle, out MetalAccelerationStructureResource? res))
            return;

        var uniqueBlas = new List<nint>(instances.Length);
        var blasIndexMap = new Dictionary<uint, uint>(instances.Length);
        var mtlInstances = new MTLAccelerationStructureInstanceDescriptor[Math.Max(instances.Length, 1)];

        for (int i = 0; i < instances.Length; i++)
        {
            RayTracingInstanceDesc inst = instances[i];
            if (!blasIndexMap.TryGetValue(inst.BlasHandle, out uint blasIdx))
            {
                if (!device.AccelerationStructures.TryGetValue(inst.BlasHandle, out MetalAccelerationStructureResource? blasRes)
                    || blasRes.Handle == 0)
                    throw new InvalidOperationException($"Metal TLAS references missing BLAS handle {inst.BlasHandle}.");
                blasIdx = (uint)uniqueBlas.Count;
                uniqueBlas.Add(blasRes.Handle);
                blasIndexMap[inst.BlasHandle] = blasIdx;
            }

            uint options = 0;
            if ((inst.Flags & RayTracingInstanceFlags.TriangleCullDisable) != 0) options |= 1u;
            if ((inst.Flags & RayTracingInstanceFlags.TriangleFrontCounterClockwise) != 0) options |= 2u;
            if ((inst.Flags & RayTracingInstanceFlags.ForceOpaque) != 0) options |= 4u;
            if ((inst.Flags & RayTracingInstanceFlags.ForceNonOpaque) != 0) options |= 8u;

            // Metal MTLPackedFloat4x3 is column-major (4 columns of float3).
            mtlInstances[i] = new MTLAccelerationStructureInstanceDescriptor
            {
                M00 = inst.TransformRow0.X, M01 = inst.TransformRow1.X, M02 = inst.TransformRow2.X,
                M10 = inst.TransformRow0.Y, M11 = inst.TransformRow1.Y, M12 = inst.TransformRow2.Y,
                M20 = inst.TransformRow0.Z, M21 = inst.TransformRow1.Z, M22 = inst.TransformRow2.Z,
                M30 = inst.TransformRow0.W, M31 = inst.TransformRow1.W, M32 = inst.TransformRow2.W,
                Options = options,
                Mask = inst.InstanceMask,
                IntersectionFunctionTableOffset = inst.ShaderBindingTableOffset,
                AccelerationStructureIndex = blasIdx,
            };
        }

        nuint instBufSize = (nuint)Math.Max(mtlInstances.Length * sizeof(MTLAccelerationStructureInstanceDescriptor), 64);
        nint instBuf = MetalNative.NewBuffer(device.NativeDevice, instBufSize, MtlResourceStorageModeShared);
        transientBuffers.Add(instBuf);
        if (instances.Length > 0)
        {
            nint contents = MetalNative.BufferContents(instBuf);
            fixed (MTLAccelerationStructureInstanceDescriptor* src = mtlInstances)
                Buffer.MemoryCopy(src, (void*)contents, (long)instBufSize,
                    (long)instances.Length * sizeof(MTLAccelerationStructureInstanceDescriptor));
        }

        nint[] blasArray = uniqueBlas.ToArray();
        res.ReferencedBlasHandles = blasArray;

        fixed (nint* pBlas = blasArray)
        {
            nint instDesc = MetalRayTracingNative.NewInstanceDescriptor(
                instBuf, (nuint)instances.Length, pBlas, blasArray.Length, ToMetalUsage(res.BuildFlags));
            MTLAccelerationStructureSizes sizes = MetalRayTracingNative.GetSizes(device.NativeDevice, instDesc);

            if (res.Handle == 0 || (ulong)sizes.AccelerationStructureSize > res.ResultSizeBytes || !isUpdate)
            {
                if (res.Handle != 0)
                    MetalNative.Release(res.Handle);
                res.Handle = MetalRayTracingNative.NewAccelerationStructure(device.NativeDevice, sizes.AccelerationStructureSize);
                res.ResultSizeBytes = sizes.AccelerationStructureSize;
            }

            nuint scratchBytes = Math.Max((nuint)256, sizes.BuildScratchBufferSize);
            res.ScratchSizeBytes = scratchBytes;
            tlas.ResultSizeBytes = res.ResultSizeBytes;
            tlas.ScratchSizeBytes = res.ScratchSizeBytes;

            nint scratch = MetalNative.NewBuffer(device.NativeDevice, scratchBytes, MtlResourceStorageModePrivate);
            transientBuffers.Add(scratch);

            nint encoder = MetalRayTracingNative.NewAccelerationStructureCommandEncoder(commandBuffer);
            MetalRayTracingNative.Build(encoder, res.Handle, instDesc, scratch, 0);
            MetalNative.EndEncoding(encoder);
        }
    }
}
