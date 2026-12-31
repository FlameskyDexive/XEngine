// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

using XEngine.Runtime.VirtualGeometry;
using XEngine.Vector;

namespace XEngine.Runtime.Rendering.VirtualGeometry;

/// <summary>
/// GPU cluster culling (Vulkan/D3D12/D3D11/WebGPU): uploads the per-cluster selection data once
/// per <see cref="VirtualGeometryData"/> and encodes the three-pass compute cull
/// (count → prefix → write) plus the indirect draw args for each view. The per-cluster
/// decision mirrors <see cref="VirtualGeometrySelector"/> exactly, so both paths select
/// the same clusters for the same view.
/// </summary>
public static class VirtualGeometryGpuCulling
{
    public const int ThreadGroupSize = 64;

    // One instance owns its index buffer and one indirect argument per
    // material. A single dispatch sequence fills every material range.
    // Scope reuse to one viewer and pass. Other cameras and shadow cascades
    // may need a different cut even in the same command buffer.
    internal sealed class ViewDispatch
    {
        private readonly HashSet<VirtualGeometryRenderer> _prepared = new(ReferenceEqualityComparer.Instance);

        public bool Prepare(CommandBuffer cmd, VirtualGeometryRenderable item, in ViewerData viewer, string? tagValue)
        {
            var owner = item.Owner;
            if (!owner.GpuCullingActive || owner.Resources is not { } resources || !_prepared.Add(owner))
                return false;

            var model = item.World;
            float scaleX = Float3.Length(new Float3(model[0, 0], model[1, 0], model[2, 0]));
            float scaleY = Float3.Length(new Float3(model[0, 1], model[1, 1], model[2, 1]));
            float scaleZ = Float3.Length(new Float3(model[0, 2], model[1, 2], model[2, 2]));
            EncodeCull(cmd, resources, owner.GpuOutIndices!, owner.GpuCounters!, owner.GpuArgs!,
                owner.GpuParams!, model, Math.Max(scaleX, Math.Max(scaleY, scaleZ)), viewer, owner.ThresholdFor(tagValue));
            return true;
        }

        public void Clear() => _prepared.Clear();
    }

    // Counts, cursors and offsets per submesh, then one persistent word
    // per cluster for the per-view cut and perspective hysteresis bits.
    internal static int CounterWords(int subMeshCount, int clusterCount) =>
        checked(Math.Max(1, subMeshCount) * 3 + clusterCount);

    /// <summary>Per-cluster GPU record (see VirtualGeometryCull.shader for the layout).</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct VgClusterGpu
    {
        public Float4 CenterRadius;
        public Float4 ErrorStartCount;
        public Float4 ParentCenterRadius;
        public Float4 ParentErrorRoot;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct VgParamsGpu
    {
        public Float4x4 World;
        public Float4 CamPosMaxScale;
        public Float4 CamFwdTanY;
        public Float4 CamRightTanX;
        public Float4 CamUpSseFactor;
        public Float4 ThresholdCounts;
    }

    private static RHI.Shaders.ShaderVariant? _countVariant;
    private static RHI.Shaders.ShaderVariant? _prefixVariant;
    private static RHI.Shaders.ShaderVariant? _writeVariant;

    /// <summary>True when the active device can run the compute cull.</summary>
    public static bool IsSupported => Graphics.Device?.Capabilities.SupportsCompute == true
        && SupportsIndirectSelection(Graphics.BackendDevice!.Backend);

    // Metal currently translates dispatches but skips DrawIndexedIndirect.
    internal static bool SupportsIndirectSelection(RHI.GraphicsBackend backend) => backend is
        RHI.GraphicsBackend.Vulkan or RHI.GraphicsBackend.Direct3D12
            or RHI.GraphicsBackend.Direct3D11 or RHI.GraphicsBackend.WebGPU;

    private static bool TryGetVariants(out RHI.Shaders.ShaderVariant count, out RHI.Shaders.ShaderVariant prefix, out RHI.Shaders.ShaderVariant write)
    {
        if (_countVariant != null && _prefixVariant != null && _writeVariant != null)
        {
            count = _countVariant;
            prefix = _prefixVariant;
            write = _writeVariant;
            return true;
        }

        if (!IsSupported)
        {
            count = prefix = write = null!;
            return false;
        }

        Resources.Shader shader = Resources.Shader.LoadDefault(Resources.DefaultShader.VirtualGeometryCull);
        Rendering.Shaders.ShaderPass countPass = shader.GetPass("CullCount");
        Rendering.Shaders.ShaderPass prefixPass = shader.GetPass("CullPrefix");
        Rendering.Shaders.ShaderPass writePass = shader.GetPass("CullWrite");
        if (!countPass.HasCompute || !prefixPass.HasCompute || !writePass.HasCompute)
            throw new InvalidOperationException("VirtualGeometryCull shader is missing compute stages.");

        // Compute-only passes have no material; the keyword-less variant is the base one.
        if (!countPass.TryGetVariant(null, out count!)) throw new InvalidOperationException("CullCount variant failed.");
        if (!prefixPass.TryGetVariant(null, out prefix!)) throw new InvalidOperationException("CullPrefix variant failed.");
        if (!writePass.TryGetVariant(null, out write!)) throw new InvalidOperationException("CullWrite variant failed.");

        _countVariant = count;
        _prefixVariant = prefix;
        _writeVariant = write;
        return true;
    }

    /// <summary>Uploads the per-cluster records and the full index stream (once per data asset).</summary>
    internal static void EnsureDataBuffers(VirtualGeometryData data, VirtualGeometryGpuResources resources)
    {
        if (resources.ClusterBuffer != null) return;

        var clusters = new VgClusterGpu[data.Clusters.Length];
        var hierarchy = data.Hierarchy;
        for (int i = 0; i < clusters.Length; i++)
        {
            ref readonly var c = ref data.Clusters[i];
            int parent = hierarchy.Parent[i];
            clusters[i] = new VgClusterGpu
            {
                CenterRadius = hierarchy.Sphere[i],
                ErrorStartCount = new Float4(hierarchy.Error[i], c.IndexStart, c.IndexCount, c.SubMesh),
                ParentCenterRadius = parent < 0 ? default : hierarchy.Sphere[parent],
                ParentErrorRoot = new Float4(parent < 0 ? 0f : hierarchy.Error[parent], parent < 0 ? 1f : 0f, 0f, 0f),
            };
        }

        resources.ClusterCount = clusters.Length;
        resources.IndexCount = data.Indices.Length;
        resources.ClusterBuffer = Graphics.CreateBuffer(BufferType.StructuredBuffer, clusters, dynamic: false);
        resources.IndexBufferGpu = Graphics.CreateBuffer(BufferType.StructuredBuffer, data.Indices, dynamic: false);
    }

    /// <summary>Creates the per-renderer GPU cull state: output index buffer (also the VAO's
    /// index buffer), counters, and indirect args. Sized once per data asset.</summary>
    internal static void CreateRendererBuffers(VirtualGeometryData data, int subMeshCount,
        out GraphicsBuffer outIndices, out GraphicsBuffer counters, out GraphicsBuffer args)
    {
        outIndices = Graphics.CreateBuffer(BufferType.IndirectBuffer, new byte[data.Indices.Length * sizeof(uint)], dynamic: true);
        counters = Graphics.CreateBuffer(BufferType.StructuredBuffer, new uint[CounterWords(subMeshCount, data.Clusters.Length)], dynamic: true);
        args = Graphics.CreateBuffer(BufferType.IndirectBuffer, new byte[Math.Max(1, subMeshCount) * 5 * sizeof(uint)], dynamic: true);
    }

    /// <summary>Encodes the three-pass compute cull for one view. The renderer's scratch
    /// index buffer must be the same buffer wrapped by the draw VAO (the compute writes it).</summary>
    internal static void EncodeCull(
        CommandBuffer cmd,
        VirtualGeometryGpuResources resources,
        GraphicsBuffer outIndices,
        GraphicsBuffer counters,
        GraphicsBuffer args,
        GraphicsBuffer paramsBuffer,
        in Float4x4 world,
        float maxWorldScale,
        in ViewerData viewer,
        float threshold)
    {
        if (!TryGetVariants(out var count, out var prefix, out var write))
            return;

        float proj11 = Math.Abs(viewer.ProjectionMatrix[1, 1]);
        float proj00 = Math.Abs(viewer.ProjectionMatrix[0, 0]);
        var parameters = new VgParamsGpu
        {
            World = world,
            CamPosMaxScale = new Float4(viewer.Position, maxWorldScale),
            CamFwdTanY = new Float4(viewer.Forward, proj11 != 0f ? 1f / proj11 : 10f),
            CamRightTanX = new Float4(viewer.Right, proj00 != 0f ? 1f / proj00 : 10f),
            CamUpSseFactor = new Float4(viewer.Up, viewer.PixelHeight * 0.5f * proj11 * maxWorldScale),
            ThresholdCounts = new Float4(threshold, resources.ClusterCount, resources.SubMeshCount, viewer.ProjectionMatrix[3, 3] == 1f ? 1f : 0f),
        };
        cmd.UpdateBuffer(paramsBuffer, MemoryMarshal.CreateReadOnlySpan(ref parameters, 1));

        uint groups = (uint)((resources.ClusterCount + ThreadGroupSize - 1) / ThreadGroupSize);
        uint subMeshCount = (uint)resources.SubMeshCount;

        // One persistent history and draw word follows the three counters per submesh.
        // Count
        cmd.SetComputeShader(count);
        cmd.SetBuffer("_Clusters", resources.ClusterBuffer!);
        cmd.SetBuffer("_Params", paramsBuffer);
        cmd.SetBuffer("_Counters", counters);
        cmd.DispatchCompute(Math.Max(groups, 1u), 1, 1);
        cmd.ResourceBarrier(GpuBarrierKind.ComputeToCompute, counters);

        // Prefix + args
        cmd.SetComputeShader(prefix);
        cmd.SetBuffer("_Params", paramsBuffer);
        cmd.SetBuffer("_Counters", counters);
        cmd.SetBuffer("_Args", args);
        cmd.DispatchCompute(1, 1, 1);
        cmd.ResourceBarrier(GpuBarrierKind.ComputeToCompute, counters);
        cmd.ResourceBarrier(GpuBarrierKind.ComputeToCompute, args);

        // Write
        cmd.SetComputeShader(write);
        cmd.SetBuffer("_Clusters", resources.ClusterBuffer!);
        cmd.SetBuffer("_Indices", resources.IndexBufferGpu!);
        cmd.SetBuffer("_Params", paramsBuffer);
        cmd.SetBuffer("_Counters", counters);
        cmd.SetBuffer("_OutIndices", outIndices);
        cmd.DispatchCompute(Math.Max(groups, 1u), 1, 1);
        cmd.ResourceBarrier(GpuBarrierKind.ComputeToVertex, outIndices);
        cmd.ResourceBarrier(GpuBarrierKind.ComputeToIndirect, args);
    }
}
