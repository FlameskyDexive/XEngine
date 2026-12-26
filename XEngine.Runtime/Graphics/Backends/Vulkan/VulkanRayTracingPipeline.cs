// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;

using XEngine.Runtime.RHI;
using XEngine.Runtime.RHI.Shaders;

using VkBuffer = Silk.NET.Vulkan.Buffer;
using VkCommandBuffer = Silk.NET.Vulkan.CommandBuffer;

namespace XEngine.Runtime.Backends.Vulkan;

internal sealed class VkRayTracingPipelineResource
{
    public ShaderModule Module;
    public Pipeline Pipeline;
    public VkShaderLayoutResource Layout = null!;
    public VkBuffer SbtBuffer;
    public DeviceMemory SbtMemory;
    public StridedDeviceAddressRegionKHR RayGenRegion;
    public StridedDeviceAddressRegionKHR MissRegion;
    public StridedDeviceAddressRegionKHR HitGroupRegion;
    public StridedDeviceAddressRegionKHR CallableRegion;
    public ulong MissStride;
    public uint MissCount;
}

internal static unsafe class VulkanRayTracingPipelineBuilder
{
    private const uint ShaderUnusedKhr = ~0u;

    internal static VkRayTracingPipelineResource Create(
        VulkanGraphicsDevice device,
        RayTracingPipelineDesc desc)
    {
        KhrRayTracingPipeline? khrRt = device.KhrRayTracingPipeline;
        if (khrRt == null || !device.SupportsRayTracingPipeline)
            throw new NotSupportedException("Vulkan VK_KHR_ray_tracing_pipeline is not supported on this device.");
        if (desc.Format != ShaderBytecodeFormat.SpirV || desc.LibraryBytecode.Length == 0)
            throw new InvalidOperationException("Vulkan ray tracing pipeline requires non-empty SPIR-V library bytecode.");

        VkShaderLayoutResource layout = device.CreateShaderLayout(desc.BindingLayout);
        ShaderModule module = default;
        Pipeline pipeline = default;
        VkBuffer sbtBuffer = default;
        DeviceMemory sbtMemory = default;

        var allocatedEntryNames = new List<nint>();
        try
        {
            module = device.CreateShaderModule(desc.LibraryBytecode, "raytracing");

            var stages = new List<PipelineShaderStageCreateInfo>();
            var stageIndexByKey = new Dictionary<(ShaderStageFlags, string), uint>();

            uint AddStage(ShaderStageFlags stageFlag, string entryName)
            {
                var key = (stageFlag, entryName);
                if (stageIndexByKey.TryGetValue(key, out uint existing))
                    return existing;

                nint namePtr = SilkMarshal.StringToPtr(entryName);
                allocatedEntryNames.Add(namePtr);
                uint idx = (uint)stages.Count;
                stages.Add(new PipelineShaderStageCreateInfo
                {
                    SType = StructureType.PipelineShaderStageCreateInfo,
                    Stage = stageFlag,
                    Module = module,
                    PName = (byte*)namePtr,
                });
                stageIndexByKey[key] = idx;
                return idx;
            }

            // Group order: [0] RayGen, [1..M] Misses, [1+M..1+M+H-1] HitGroups.
            var groups = new List<RayTracingShaderGroupCreateInfoKHR>();

            // Group 0: RayGen
            uint rayGenStage = AddStage(ShaderStageFlags.RaygenBitKhr, desc.RayGenEntryPoint);
            groups.Add(new RayTracingShaderGroupCreateInfoKHR
            {
                SType = StructureType.RayTracingShaderGroupCreateInfoKhr,
                Type = RayTracingShaderGroupTypeKHR.GeneralKhr,
                GeneralShader = rayGenStage,
                ClosestHitShader = ShaderUnusedKhr,
                AnyHitShader = ShaderUnusedKhr,
                IntersectionShader = ShaderUnusedKhr,
            });

            // Groups 1..M: Miss shaders
            uint missCount = (uint)desc.MissEntryPoints.Length;
            for (int i = 0; i < desc.MissEntryPoints.Length; i++)
            {
                uint missStage = AddStage(ShaderStageFlags.MissBitKhr, desc.MissEntryPoints[i]);
                groups.Add(new RayTracingShaderGroupCreateInfoKHR
                {
                    SType = StructureType.RayTracingShaderGroupCreateInfoKhr,
                    Type = RayTracingShaderGroupTypeKHR.GeneralKhr,
                    GeneralShader = missStage,
                    ClosestHitShader = ShaderUnusedKhr,
                    AnyHitShader = ShaderUnusedKhr,
                    IntersectionShader = ShaderUnusedKhr,
                });
            }

            // Groups 1+M..: HitGroups
            uint hitGroupCount = (uint)desc.HitGroups.Length;
            for (int i = 0; i < desc.HitGroups.Length; i++)
            {
                RayTracingHitGroupDesc hg = desc.HitGroups[i];
                uint chStage = AddStage(ShaderStageFlags.ClosestHitBitKhr, hg.ClosestHitExport);
                uint ahStage = !string.IsNullOrWhiteSpace(hg.AnyHitExport)
                    ? AddStage(ShaderStageFlags.AnyHitBitKhr, hg.AnyHitExport!)
                    : ShaderUnusedKhr;
                uint isectStage = !string.IsNullOrWhiteSpace(hg.IntersectionExport)
                    ? AddStage(ShaderStageFlags.IntersectionBitKhr, hg.IntersectionExport!)
                    : ShaderUnusedKhr;

                groups.Add(new RayTracingShaderGroupCreateInfoKHR
                {
                    SType = StructureType.RayTracingShaderGroupCreateInfoKhr,
                    Type = isectStage != ShaderUnusedKhr
                        ? RayTracingShaderGroupTypeKHR.ProceduralHitGroupKhr
                        : RayTracingShaderGroupTypeKHR.TrianglesHitGroupKhr,
                    GeneralShader = ShaderUnusedKhr,
                    ClosestHitShader = chStage,
                    AnyHitShader = ahStage,
                    IntersectionShader = isectStage,
                });
            }

            PipelineShaderStageCreateInfo[] stageArr = stages.ToArray();
            RayTracingShaderGroupCreateInfoKHR[] groupArr = groups.ToArray();
            uint maxRec = Math.Clamp(desc.MaxRecursionDepth, 1u, Math.Max(device.Capabilities.RayTracing.MaxRayRecursionDepth, 1u));

            fixed (PipelineShaderStageCreateInfo* pStages = stageArr)
            fixed (RayTracingShaderGroupCreateInfoKHR* pGroups = groupArr)
            {
                var pipeInfo = new RayTracingPipelineCreateInfoKHR
                {
                    SType = StructureType.RayTracingPipelineCreateInfoKhr,
                    StageCount = (uint)stageArr.Length,
                    PStages = pStages,
                    GroupCount = (uint)groupArr.Length,
                    PGroups = pGroups,
                    MaxPipelineRayRecursionDepth = maxRec,
                    Layout = layout.PipelineLayout,
                };
                Result res = khrRt.CreateRayTracingPipelines(
                    device.Device,
                    default,
                    device.PipelineCache,
                    1,
                    &pipeInfo,
                    null,
                    &pipeline);
                if (res != Result.Success)
                    throw new InvalidOperationException($"vkCreateRayTracingPipelinesKHR failed: {res}.");
            }

            // Fetch packed shader group handles and lay out aligned Shader Binding Table regions.
            uint handleSize = Math.Max(device.Capabilities.RayTracing.ShaderGroupHandleSize, 32u);
            uint handleAlign = Math.Max(device.Capabilities.RayTracing.ShaderGroupHandleAlignment, 32u);
            uint baseAlign = Math.Max(device.Capabilities.RayTracing.ShaderGroupBaseAlignment, 64u);

            uint totalGroups = (uint)groupArr.Length;
            byte[] rawHandles = new byte[totalGroups * handleSize];
            fixed (byte* pRaw = rawHandles)
            {
                Result handleRes = khrRt.GetRayTracingShaderGroupHandles(
                    device.Device,
                    pipeline,
                    0,
                    totalGroups,
                    (nuint)rawHandles.Length,
                    pRaw);
                if (handleRes != Result.Success)
                    throw new InvalidOperationException($"vkGetRayTracingShaderGroupHandlesKHR failed: {handleRes}.");
            }

            // Per Vulkan spec: RayGen region Size MUST equal Stride, and each region start must be aligned to baseAlign.
            ulong handleStride = AlignUp(handleSize, handleAlign);
            ulong rayGenSize = AlignUp(handleStride, baseAlign);
            ulong missSize = AlignUp(Math.Max(missCount, 1u) * handleStride, baseAlign);
            ulong hitSize = AlignUp(Math.Max(hitGroupCount, 1u) * handleStride, baseAlign);

            ulong rayGenOffset = 0ul;
            ulong missOffset = rayGenSize;
            ulong hitOffset = missOffset + missSize;
            ulong totalSbtBytes = hitOffset + hitSize;

            CreateSbtBuffer(device, totalSbtBytes, out sbtBuffer, out sbtMemory);

            void* mapped = null;
            Result mapRes = device.Vk.MapMemory(device.Device, sbtMemory, 0, totalSbtBytes, 0, &mapped);
            if (mapRes != Result.Success)
                throw new InvalidOperationException($"vkMapMemory(SBT) failed: {mapRes}.");
            try
            {
                byte* dst = (byte*)mapped;
                NativeMemory.Clear(dst, (nuint)totalSbtBytes);

                fixed (byte* pRaw = rawHandles)
                {
                    // Group 0 -> RayGen
                    System.Buffer.MemoryCopy(pRaw, dst + rayGenOffset, handleSize, handleSize);

                    // Groups 1..M -> Miss
                    for (uint i = 0; i < missCount; i++)
                    {
                        uint g = 1u + i;
                        System.Buffer.MemoryCopy(
                            pRaw + g * handleSize,
                            dst + missOffset + i * handleStride,
                            handleSize,
                            handleSize);
                    }

                    // Groups 1+M.. -> HitGroups
                    for (uint i = 0; i < hitGroupCount; i++)
                    {
                        uint g = 1u + missCount + i;
                        System.Buffer.MemoryCopy(
                            pRaw + g * handleSize,
                            dst + hitOffset + i * handleStride,
                            handleSize,
                            handleSize);
                    }
                }
            }
            finally
            {
                device.Vk.UnmapMemory(device.Device, sbtMemory);
            }

            ulong sbtAddr = device.GetBufferDeviceAddress(sbtBuffer);
            return new VkRayTracingPipelineResource
            {
                Module = module,
                Pipeline = pipeline,
                Layout = layout,
                SbtBuffer = sbtBuffer,
                SbtMemory = sbtMemory,
                RayGenRegion = new StridedDeviceAddressRegionKHR
                {
                    DeviceAddress = sbtAddr + rayGenOffset,
                    Stride = rayGenSize,
                    Size = rayGenSize,
                },
                MissRegion = missCount > 0
                    ? new StridedDeviceAddressRegionKHR
                    {
                        DeviceAddress = sbtAddr + missOffset,
                        Stride = handleStride,
                        Size = missCount * handleStride,
                    }
                    : default,
                HitGroupRegion = hitGroupCount > 0
                    ? new StridedDeviceAddressRegionKHR
                    {
                        DeviceAddress = sbtAddr + hitOffset,
                        Stride = handleStride,
                        Size = hitGroupCount * handleStride,
                    }
                    : default,
                CallableRegion = default,
                MissStride = handleStride,
                MissCount = missCount,
            };
        }
        catch
        {
            if (sbtBuffer.Handle != 0) device.Vk.DestroyBuffer(device.Device, sbtBuffer, null);
            if (sbtMemory.Handle != 0) device.Vk.FreeMemory(device.Device, sbtMemory, null);
            if (pipeline.Handle != 0) device.Vk.DestroyPipeline(device.Device, pipeline, null);
            if (module.Handle != 0) device.Vk.DestroyShaderModule(device.Device, module, null);
            if (layout.PipelineLayout.Handle != 0) device.Vk.DestroyPipelineLayout(device.Device, layout.PipelineLayout, null);
            if (layout.DescriptorSetLayout.Handle != 0) device.Vk.DestroyDescriptorSetLayout(device.Device, layout.DescriptorSetLayout, null);
            throw;
        }
        finally
        {
            for (int i = 0; i < allocatedEntryNames.Count; i++)
                SilkMarshal.Free(allocatedEntryNames[i]);
        }
    }

    internal static void Dispatch(
        VulkanGraphicsDevice device,
        VkCommandBuffer vkCmd,
        VkRayTracingPipelineResource res,
        uint width,
        uint height,
        uint depth,
        uint missShaderIndex)
    {
        KhrRayTracingPipeline? khrRt = device.KhrRayTracingPipeline;
        if (khrRt == null || res.Pipeline.Handle == 0 || width == 0 || height == 0 || depth == 0)
            return;

        StridedDeviceAddressRegionKHR rayGen = res.RayGenRegion;
        StridedDeviceAddressRegionKHR miss = res.MissRegion;
        if (res.MissCount > 0 && missShaderIndex > 0)
        {
            uint clamped = Math.Min(missShaderIndex, res.MissCount - 1u);
            ulong shift = clamped * res.MissStride;
            miss.DeviceAddress += shift;
            miss.Size -= shift;
        }
        StridedDeviceAddressRegionKHR hit = res.HitGroupRegion;
        StridedDeviceAddressRegionKHR callable = res.CallableRegion;

        khrRt.CmdTraceRays(vkCmd, &rayGen, &miss, &hit, &callable, width, height, depth);
    }

    internal static void Destroy(VulkanGraphicsDevice device, VkRayTracingPipelineResource res)
    {
        if (res.SbtBuffer.Handle != 0)
            device.Vk.DestroyBuffer(device.Device, res.SbtBuffer, null);
        if (res.SbtMemory.Handle != 0)
            device.Vk.FreeMemory(device.Device, res.SbtMemory, null);
        if (res.Pipeline.Handle != 0)
            device.Vk.DestroyPipeline(device.Device, res.Pipeline, null);
        if (res.Module.Handle != 0)
            device.Vk.DestroyShaderModule(device.Device, res.Module, null);
        if (res.Layout != null)
        {
            if (res.Layout.PipelineLayout.Handle != 0)
                device.Vk.DestroyPipelineLayout(device.Device, res.Layout.PipelineLayout, null);
            if (res.Layout.DescriptorSetLayout.Handle != 0)
                device.Vk.DestroyDescriptorSetLayout(device.Device, res.Layout.DescriptorSetLayout, null);
        }
        res.SbtBuffer = default;
        res.SbtMemory = default;
        res.Pipeline = default;
        res.Module = default;
    }

    private static void CreateSbtBuffer(
        VulkanGraphicsDevice device,
        ulong sizeBytes,
        out VkBuffer buffer,
        out DeviceMemory memory)
    {
        var bufInfo = new BufferCreateInfo
        {
            SType = StructureType.BufferCreateInfo,
            Size = sizeBytes,
            Usage = BufferUsageFlags.ShaderBindingTableBitKhr | BufferUsageFlags.ShaderDeviceAddressBit,
            SharingMode = SharingMode.Exclusive,
        };
        Result res = device.Vk.CreateBuffer(device.Device, &bufInfo, null, out buffer);
        if (res != Result.Success)
            throw new InvalidOperationException($"vkCreateBuffer(SBT) failed: {res}.");

        device.Vk.GetBufferMemoryRequirements(device.Device, buffer, out MemoryRequirements reqs);
        uint memType = device.FindMemoryType(
            reqs.MemoryTypeBits,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);

        var flagsInfo = new MemoryAllocateFlagsInfo
        {
            SType = StructureType.MemoryAllocateFlagsInfo,
            Flags = MemoryAllocateFlags.DeviceAddressBit,
        };
        var allocInfo = new MemoryAllocateInfo
        {
            SType = StructureType.MemoryAllocateInfo,
            PNext = &flagsInfo,
            AllocationSize = reqs.Size,
            MemoryTypeIndex = memType,
        };
        res = device.Vk.AllocateMemory(device.Device, &allocInfo, null, out memory);
        if (res != Result.Success)
        {
            device.Vk.DestroyBuffer(device.Device, buffer, null);
            buffer = default;
            throw new InvalidOperationException($"vkAllocateMemory(SBT) failed: {res}.");
        }
        res = device.Vk.BindBufferMemory(device.Device, buffer, memory, 0);
        if (res != Result.Success)
        {
            device.Vk.FreeMemory(device.Device, memory, null);
            device.Vk.DestroyBuffer(device.Device, buffer, null);
            buffer = default;
            memory = default;
            throw new InvalidOperationException($"vkBindBufferMemory(SBT) failed: {res}.");
        }
    }

    private static ulong AlignUp(ulong value, ulong alignment)
    {
        if (alignment <= 1ul) return value;
        return (value + alignment - 1ul) & ~(alignment - 1ul);
    }
}
