// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

using Vortice.Direct3D12;

using XEngine.Runtime.RHI;
using XEngine.Runtime.RHI.Shaders;

namespace XEngine.Runtime.Backends.D3D12;

internal sealed class D3D12RayTracingPipelineResource : IDisposable
{
    public ID3D12StateObject? StateObject;
    public D3D12ShaderLayoutResource Layout = null!;
    public ID3D12Resource? SbtBuffer;
    public GpuVirtualAddressRange RayGenRecord;
    public GpuVirtualAddressRangeAndStride MissTable;
    public GpuVirtualAddressRangeAndStride HitGroupTable;
    public ulong MissStride;
    public uint MissCount;

    public void Dispose()
    {
        SbtBuffer?.Dispose();
        SbtBuffer = null;
        StateObject?.Dispose();
        StateObject = null;
        Layout?.RootSignature?.Dispose();
    }
}

internal static unsafe class D3D12RayTracingPipelineBuilder
{
    private const ulong ShaderIdentifierSize = 32ul;
    private const ulong ShaderRecordAlignment = 32ul;
    private const ulong ShaderTableAlignment = 64ul;

    internal static D3D12RayTracingPipelineResource Create(
        D3D12GraphicsDevice device,
        RayTracingPipelineDesc desc)
    {
        if (device.Device5 == null || !device.Capabilities.SupportsRayTracingPipeline)
            throw new NotSupportedException("D3D12 hardware ray tracing pipeline (DXR Tier 1.0/1.1) is not supported on this device.");
        if (desc.Format != ShaderBytecodeFormat.Dxil || desc.LibraryBytecode.Length == 0)
            throw new InvalidOperationException("D3D12 ray tracing pipeline requires non-empty DXIL library bytecode.");

        D3D12ShaderLayoutResource layout = device.CreateShaderLayout(desc.BindingLayout, hasGraphics: false);
        ID3D12StateObject? stateObject = null;
        ID3D12Resource? sbtBuffer = null;

        try
        {
            // Collect all unique exported shader symbols from the DXIL library.
            var exportList = new List<ExportDescription>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            void AddExport(string? name)
            {
                if (!string.IsNullOrWhiteSpace(name) && seen.Add(name))
                    exportList.Add(new ExportDescription(name, null!, ExportFlags.None));
            }

            AddExport(desc.RayGenEntryPoint);
            for (int i = 0; i < desc.MissEntryPoints.Length; i++)
                AddExport(desc.MissEntryPoints[i]);
            for (int i = 0; i < desc.HitGroups.Length; i++)
            {
                AddExport(desc.HitGroups[i].ClosestHitExport);
                AddExport(desc.HitGroups[i].AnyHitExport);
                AddExport(desc.HitGroups[i].IntersectionExport);
            }

            var subObjects = new List<StateSubObject>(4 + desc.HitGroups.Length)
            {
                new StateSubObject(new DxilLibraryDescription(desc.LibraryBytecode, exportList.ToArray())),
            };

            for (int i = 0; i < desc.HitGroups.Length; i++)
            {
                RayTracingHitGroupDesc hg = desc.HitGroups[i];
                HitGroupType hgType = string.IsNullOrWhiteSpace(hg.IntersectionExport)
                    ? HitGroupType.Triangles
                    : HitGroupType.ProceduralPrimitive;
                subObjects.Add(new StateSubObject(new HitGroupDescription(
                    hg.Name,
                    hgType,
                    hg.AnyHitExport ?? string.Empty,
                    hg.ClosestHitExport,
                    hg.IntersectionExport ?? string.Empty)));
            }

            subObjects.Add(new StateSubObject(new RaytracingShaderConfig(
                Math.Max(desc.MaxPayloadSizeBytes, 4u),
                Math.Max(desc.MaxAttributeSizeBytes, 8u))));
            subObjects.Add(new StateSubObject(new RaytracingPipelineConfig(
                Math.Clamp(desc.MaxRecursionDepth, 1u, Math.Max(device.Capabilities.RayTracing.MaxRayRecursionDepth, 1u)))));
            subObjects.Add(new StateSubObject(new GlobalRootSignature(layout.RootSignature)));

            var soDesc = new StateObjectDescription(StateObjectType.RaytracingPipeline, subObjects.ToArray());
            stateObject = device.Device5.CreateStateObject(soDesc);

            // Build aligned Shader Binding Table (RayGen | Misses | HitGroups).
            uint missCount = (uint)desc.MissEntryPoints.Length;
            uint hitGroupCount = (uint)desc.HitGroups.Length;
            ulong recordStride = AlignUp(ShaderIdentifierSize, ShaderRecordAlignment);

            ulong rayGenOffset = 0ul;
            ulong rayGenSize = recordStride;

            ulong missOffset = AlignUp(rayGenOffset + rayGenSize, ShaderTableAlignment);
            ulong missSize = Math.Max(missCount, 1u) * recordStride;

            ulong hitOffset = AlignUp(missOffset + missSize, ShaderTableAlignment);
            ulong hitSize = Math.Max(hitGroupCount, 1u) * recordStride;

            ulong totalSbtBytes = AlignUp(hitOffset + hitSize, ShaderTableAlignment);
            sbtBuffer = device.CreateCommittedBuffer(totalSbtBytes, HeapType.Upload, ResourceStates.GenericRead);

            using ID3D12StateObjectProperties props = stateObject.QueryInterface<ID3D12StateObjectProperties>();
            byte* mapped = sbtBuffer.Map<byte>(0);
            try
            {
                NativeMemory.Clear(mapped, (nuint)totalSbtBytes);

                CopyShaderIdentifier(props, desc.RayGenEntryPoint, mapped + rayGenOffset);
                for (int i = 0; i < desc.MissEntryPoints.Length; i++)
                    CopyShaderIdentifier(props, desc.MissEntryPoints[i], mapped + missOffset + (ulong)i * recordStride);
                for (int i = 0; i < desc.HitGroups.Length; i++)
                    CopyShaderIdentifier(props, desc.HitGroups[i].Name, mapped + hitOffset + (ulong)i * recordStride);
            }
            finally
            {
                sbtBuffer.Unmap(0);
            }

            ulong gpuBase = sbtBuffer.GPUVirtualAddress;
            return new D3D12RayTracingPipelineResource
            {
                StateObject = stateObject,
                Layout = layout,
                SbtBuffer = sbtBuffer,
                RayGenRecord = new GpuVirtualAddressRange(gpuBase + rayGenOffset, rayGenSize),
                MissTable = missCount > 0
                    ? new GpuVirtualAddressRangeAndStride(gpuBase + missOffset, missCount * recordStride, recordStride)
                    : default,
                HitGroupTable = hitGroupCount > 0
                    ? new GpuVirtualAddressRangeAndStride(gpuBase + hitOffset, hitGroupCount * recordStride, recordStride)
                    : default,
                MissStride = recordStride,
                MissCount = missCount,
            };
        }
        catch
        {
            sbtBuffer?.Dispose();
            stateObject?.Dispose();
            layout.RootSignature?.Dispose();
            throw;
        }
    }

    internal static void Dispatch(
        D3D12RayTracingPipelineResource res,
        ID3D12GraphicsCommandList list,
        uint width,
        uint height,
        uint depth,
        uint missShaderIndex)
    {
        if (res.StateObject == null || res.SbtBuffer == null || width == 0 || height == 0 || depth == 0)
            return;

        using ID3D12GraphicsCommandList4? list4 = list.QueryInterfaceOrNull<ID3D12GraphicsCommandList4>();
        if (list4 == null)
            return;

        GpuVirtualAddressRangeAndStride missTable = res.MissTable;
        if (res.MissCount > 0 && missShaderIndex > 0)
        {
            uint clamped = Math.Min(missShaderIndex, res.MissCount - 1u);
            ulong shift = clamped * res.MissStride;
            missTable = new GpuVirtualAddressRangeAndStride(
                res.MissTable.StartAddress + shift,
                res.MissTable.SizeInBytes - shift,
                res.MissStride);
        }

        list4.SetPipelineState1(res.StateObject);
        list4.DispatchRays(new DispatchRaysDescription(
            res.RayGenRecord,
            missTable,
            res.HitGroupTable,
            default,
            width,
            height,
            depth));
    }

    private static void CopyShaderIdentifier(ID3D12StateObjectProperties props, string exportName, byte* dst)
    {
        nint idPtr = props.GetShaderIdentifier(exportName);
        if (idPtr == 0)
            throw new InvalidOperationException($"DXR GetShaderIdentifier failed for export '{exportName}'.");
        Buffer.MemoryCopy((void*)idPtr, dst, ShaderIdentifierSize, ShaderIdentifierSize);
    }

    private static ulong AlignUp(ulong value, ulong alignment)
    {
        if (alignment <= 1ul) return value;
        return (value + alignment - 1ul) & ~(alignment - 1ul);
    }
}
