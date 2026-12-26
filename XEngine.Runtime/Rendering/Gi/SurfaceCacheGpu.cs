// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Runtime.InteropServices;

using XEngine.Runtime.Rendering.RayTracing;
using XEngine.Runtime.Rendering.Shaders;
using XEngine.Runtime.RHI;
using XEngine.Runtime.Resources;

namespace XEngine.Runtime.Rendering;

/// <summary>Portable storage layout uploaded to the Surface Cache compute update.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct SurfaceCachePatchGpu
{
    public XEngine.Vector.Float4 Position;
    public XEngine.Vector.Float4 Normal;
    public XEngine.Vector.Float4 IrradianceConfidence;
}

/// <summary>Backend-neutral compute update and GPU BVH raytracing dispatch for Surface Cache GI.</summary>
internal static class SurfaceCacheGpu
{
    private static RHI.Shaders.ShaderVariant? s_updateVariant;
    private static RHI.Shaders.ShaderVariant? s_estimateVariant;

    internal static bool IsSupported => Graphics.Device?.Capabilities.SupportsCompute == true;

    /// <summary>
    /// True when the active backend supports both Compute Shaders and SLANG StructuredBuffer reads
    /// in the SurfaceCacheComposite fragment shader (Vulkan, Direct3D12, Direct3D11, Metal, WebGPU).
    /// </summary>
    internal static bool IsGpuRayTracingSupported =>
        IsSupported && Graphics.BackendDevice?.Backend is
            GraphicsBackend.Vulkan or GraphicsBackend.Direct3D12 or GraphicsBackend.Direct3D11
                or GraphicsBackend.Metal or GraphicsBackend.WebGPU;

    internal static bool IsHardwareRayTracingSupported =>
        RayTracingContext.IsBackendSupported(RayTracingBackend.Hardware);

    internal static bool TryGetUpdateVariant(out RHI.Shaders.ShaderVariant variant)
    {
        if (s_updateVariant != null)
        {
            variant = s_updateVariant;
            return true;
        }
        if (!IsSupported)
        {
            variant = null!;
            return false;
        }

        Shader shader = Shader.LoadDefault(DefaultShader.SurfaceCacheCompute);
        ShaderPass pass = shader.GetPass("PatchUpdate");
        if (!pass.HasCompute || !pass.TryGetVariant(null, out RHI.Shaders.ShaderVariant? resolved)
            || resolved == null)
        {
            variant = null!;
            return false;
        }
        variant = resolved;
        s_updateVariant = variant;
        return true;
    }

    internal static bool TryGetEstimateVariant(out RHI.Shaders.ShaderVariant variant)
    {
        if (s_estimateVariant != null)
        {
            variant = s_estimateVariant;
            return true;
        }
        if (!IsGpuRayTracingSupported)
        {
            variant = null!;
            return false;
        }

        Shader shader = Shader.LoadDefault(DefaultShader.SurfaceCacheCompute);
        ShaderPass pass = shader.GetPass("EstimateCompute");
        if (!pass.HasCompute || !pass.TryGetVariant(null, out RHI.Shaders.ShaderVariant? resolved)
            || resolved == null)
        {
            variant = null!;
            return false;
        }
        variant = resolved;
        s_estimateVariant = variant;
        return true;
    }

    internal static bool EncodePatchUpdate(CommandBuffer cmd,
        GraphicsBuffer patchBuffer, ReadOnlySpan<SurfaceCachePatchGpu> patches)
    {
        if (!TryGetUpdateVariant(out RHI.Shaders.ShaderVariant variant))
            return false;
        if (patches.Length == 0)
            return false;

        cmd.UpdateBuffer(patchBuffer, MemoryMarshal.AsBytes(patches));
        cmd.SetComputeShader(variant);
        cmd.SetBuffer("_Patches", patchBuffer);
        cmd.SetInt("_PatchCount", patches.Length);
        uint groups = (uint)((patches.Length + 63) / 64);
        cmd.DispatchCompute(Math.Max(groups, 1u), 1, 1);
        cmd.ResourceBarrier(GpuBarrierKind.ComputeToPixel, patchBuffer);
        return true;
    }

    /// <summary>
    /// Dispatches the full GPU Compute BVH raytracing pass (<c>EstimateCompute</c>) followed by
    /// spatial patch exchange (<c>PatchUpdate</c>), leaving the converged irradiance in
    /// <paramref name="patchBuffer"/> ready for direct Pixel shader consumption.
    /// </summary>
    internal static bool EncodeEstimateCompute(
        CommandBuffer cmd,
        SurfaceCacheGpuBvh gpuBvh,
        GraphicsBuffer paramsBuffer,
        GraphicsBuffer lightsBuffer,
        GraphicsBuffer patchBuffer,
        int totalPatchCount,
        int batchCount,
        bool runSpatialFilter)
    {
        if (totalPatchCount <= 0 || batchCount <= 0 || !gpuBvh.IsReady || !TryGetEstimateVariant(out RHI.Shaders.ShaderVariant estimateVariant))
            return false;

        uint estimateGroups = (uint)((batchCount + 63) / 64);

        cmd.SetComputeShader(estimateVariant);
        cmd.SetBuffer("_Params", paramsBuffer);
        cmd.SetBuffer("_TlasNodes", gpuBvh.TlasNodesBuffer!);
        cmd.SetBuffer("_Instances", gpuBvh.InstancesBuffer!);
        cmd.SetBuffer("_BlasNodes", gpuBvh.BlasNodesBuffer!);
        cmd.SetBuffer("_Triangles", gpuBvh.TrianglesBuffer!);
        cmd.SetBuffer("_Lights", lightsBuffer);
        cmd.SetBuffer("_Patches", patchBuffer);
        cmd.DispatchCompute(Math.Max(estimateGroups, 1u), 1, 1);

        if (runSpatialFilter && TryGetUpdateVariant(out RHI.Shaders.ShaderVariant filterVariant))
        {
            uint filterGroups = (uint)((totalPatchCount + 63) / 64);
            cmd.ResourceBarrier(GpuBarrierKind.ComputeToCompute, patchBuffer);
            cmd.SetComputeShader(filterVariant);
            cmd.SetBuffer("_Patches", patchBuffer);
            cmd.SetInt("_PatchCount", totalPatchCount);
            cmd.DispatchCompute(Math.Max(filterGroups, 1u), 1, 1);
        }

        cmd.ResourceBarrier(GpuBarrierKind.ComputeToPixel, patchBuffer);
        return true;
    }

    /// <summary>
    /// Dispatches the Unified Ray Tracing Surface Cache GI estimator (<c>SurfaceCacheUnified.shader</c>)
    /// over either Hardware Inline RayQuery (<see cref="RayTracingBackend.Hardware"/>) or GPU Compute
    /// 8-bin SAH BVH (<see cref="RayTracingBackend.Compute"/>), followed by optional spatial patch filtering.
    /// </summary>
    internal static bool EncodeEstimateUnified(
        CommandBuffer cmd,
        IRayTracingShader unifiedShader,
        IRayTracingAccelStruct accelStruct,
        GraphicsBuffer paramsBuffer,
        GraphicsBuffer lightsBuffer,
        GraphicsBuffer patchBuffer,
        int totalPatchCount,
        int batchCount,
        bool runSpatialFilter)
    {
        if (totalPatchCount <= 0 || batchCount <= 0 || accelStruct.InstanceCount == 0)
            return false;

        accelStruct.Build(cmd);
        unifiedShader.SetBuffer(cmd, "_Params", paramsBuffer);
        unifiedShader.SetBuffer(cmd, "_Lights", lightsBuffer);
        unifiedShader.SetBuffer(cmd, "_Patches", patchBuffer);
        unifiedShader.Dispatch(cmd, accelStruct, (uint)batchCount, 1u, 1u);

        if (runSpatialFilter && TryGetUpdateVariant(out RHI.Shaders.ShaderVariant filterVariant))
        {
            uint filterGroups = (uint)((totalPatchCount + 63) / 64);
            cmd.ResourceBarrier(GpuBarrierKind.ComputeToCompute, patchBuffer);
            cmd.SetComputeShader(filterVariant);
            cmd.SetBuffer("_Patches", patchBuffer);
            cmd.SetInt("_PatchCount", totalPatchCount);
            cmd.DispatchCompute(Math.Max(filterGroups, 1u), 1, 1);
        }

        cmd.ResourceBarrier(GpuBarrierKind.ComputeToPixel, patchBuffer);
        return true;
    }
}
