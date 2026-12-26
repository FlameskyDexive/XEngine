// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;
using XEngine.Runtime.RHI.Shaders;
using XEngine.Vector;

namespace XEngine.Runtime.Rendering.RayTracing;

/// <summary>
/// GPU compute vertex skinning helper for hardware ray tracing BLAS refit.
/// Reads bind-pose vertices, 1-based bone indices, bone weights, and the frame's skin matrix
/// palette, writing deformed <see cref="GpuRtVertex"/> records directly into the unified
/// <c>_XEngineRtVertices</c> buffer in VRAM so hardware BLAS refit runs with zero CPU skinning
/// or full-vertex upload.
/// </summary>
internal sealed class RayTracingSkinningPass : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct GpuSkinParams
    {
        public uint VertexCount;
        public uint OutputVertexOffset;
        public uint BoneCount;
        public uint Pad0;
    }

    internal sealed class SkinnedMeshGpuState : IDisposable
    {
        public GraphicsBuffer? BindVerticesBuffer;
        public GraphicsBuffer? BoneIndicesBuffer;
        public GraphicsBuffer? BoneWeightsBuffer;
        public GraphicsBuffer? SkinMatricesBuffer;
        public GraphicsBuffer? ParamsBuffer;
        public int BoneCapacity;
        public int VertexCount;
        public bool BindPoseUploaded;
        public bool PendingDispatch;
        public Float4x4[]? PendingMatrices;
        public Float4[]? SourceBoneIndices;
        public Float4[]? SourceBoneWeights;

        public void Dispose()
        {
            BindVerticesBuffer?.Dispose();
            BoneIndicesBuffer?.Dispose();
            BoneWeightsBuffer?.Dispose();
            SkinMatricesBuffer?.Dispose();
            ParamsBuffer?.Dispose();
            BindVerticesBuffer = null;
            BoneIndicesBuffer = null;
            BoneWeightsBuffer = null;
            SkinMatricesBuffer = null;
            ParamsBuffer = null;
            PendingMatrices = null;
            BindPoseUploaded = false;
            PendingDispatch = false;
        }
    }

    private readonly IGraphicsDevice _device;
    private ShaderVariant? _skinVariant;
    private bool _ownsVariant;
    private bool _compileAttempted;
    private bool _disposed;

    public RayTracingSkinningPass(IGraphicsDevice device)
    {
        _device = device ?? throw new ArgumentNullException(nameof(device));
    }

    public bool EnsureShaderReady()
    {
        if (_skinVariant != null)
            return true;
        if (_compileAttempted || !_device.Capabilities.SupportsCompute)
            return false;
        _compileAttempted = true;

        // Global Graphics.Device path: reuse engine's cached DefaultShader variant.
        if (ReferenceEquals(_device, Graphics.Device))
        {
            Shader shader = Shader.LoadDefault(DefaultShader.RayTracingSkinning);
            Rendering.Shaders.ShaderPass pass = shader.GetPass("SkinVertices");
            if (pass.HasCompute && pass.TryGetVariant(null, out ShaderVariant variant) && variant != null)
            {
                _skinVariant = variant;
                _ownsVariant = false;
                return true;
            }
            return false;
        }

#if !XENGINE_MOBILE && !XENGINE_OFFLINE_SHADERS_ONLY
        // Standalone device path (headless tests / secondary devices): compile embedded compute source directly.
        Shader shaderAsset = Shader.LoadDefault(DefaultShader.RayTracingSkinning);
        Rendering.Shaders.ShaderPass skinPass = shaderAsset.GetPass("SkinVertices");
        if (!skinPass.HasCompute)
            return false;

        IShaderCompiler compiler = new RuntimeSlangShaderCompiler();
        ShaderCompileResult compile = compiler.Compile(new ShaderCompileRequest
        {
            TargetBackend = _device.Backend,
            Language = ShaderLanguage.Hlsl,
            VertexSource = string.Empty,
            FragmentSource = string.Empty,
            ComputeSource = skinPass.HlslComputeSource,
            ComputeEntryPoint = "main",
            ShaderName = "XEngine/Ray Tracing Skinning",
            PassName = "SkinVertices",
        });
        if (!compile.Success || compile.ComputeBytecode == null || compile.ComputeBytecode.Length == 0)
            return false;

        var bytecode = new CompiledShaderBytecode(
            ShaderLanguage.Hlsl,
            compile.Format,
            Array.Empty<byte>(),
            Array.Empty<byte>(),
            compile.BindingLayout,
            computeBytecode: compile.ComputeBytecode,
            computeThreadsX: compile.ComputeThreadsX,
            computeThreadsY: compile.ComputeThreadsY,
            computeThreadsZ: compile.ComputeThreadsZ);
        _skinVariant = new ShaderVariant(bytecode);
        _ownsVariant = true;
        return true;
#else
        return false;
#endif
    }

    /// <summary>
    /// Uploads bind-pose attributes (once) and current bone matrices, then dispatches GPU compute
    /// skinning directly into <paramref name="targetVerticesBuffer"/> at <paramref name="outputVertexOffset"/>.
    /// </summary>
    public bool DispatchSkinning(
        CommandBuffer cmd,
        RayTracingGeometryTable table,
        SkinnedMeshGpuState state,
        ReadOnlySpan<GpuRtVertex> bindPoseVertices,
        GraphicsBuffer targetVerticesBuffer,
        int outputVertexOffset)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!EnsureShaderReady() || _skinVariant == null)
            return false;
        if (state.PendingMatrices == null || state.PendingMatrices.Length == 0)
            return false;
        if (state.SourceBoneIndices == null || state.SourceBoneWeights == null)
            return false;
        if (bindPoseVertices.Length == 0
            || state.SourceBoneIndices.Length != bindPoseVertices.Length
            || state.SourceBoneWeights.Length != bindPoseVertices.Length)
            return false;

        if (!state.BindPoseUploaded || state.VertexCount != bindPoseVertices.Length)
        {
            table.UploadStructuredBuffer(cmd, ref state.BindVerticesBuffer, bindPoseVertices);
            table.UploadStructuredBuffer(cmd, ref state.BoneIndicesBuffer, state.SourceBoneIndices.AsSpan());
            table.UploadStructuredBuffer(cmd, ref state.BoneWeightsBuffer, state.SourceBoneWeights.AsSpan());
            state.VertexCount = bindPoseVertices.Length;
            state.BindPoseUploaded = true;
        }

        Float4x4[] matrices = state.PendingMatrices;
        if (state.SkinMatricesBuffer == null || state.BoneCapacity < matrices.Length)
        {
            table.UploadStructuredBuffer(cmd, ref state.SkinMatricesBuffer, matrices.AsSpan());
            state.BoneCapacity = matrices.Length;
        }
        else
        {
            cmd.UpdateBuffer(state.SkinMatricesBuffer, MemoryMarshal.AsBytes(matrices.AsSpan()), 0u);
        }

        var skinParams = new GpuSkinParams
        {
            VertexCount = (uint)bindPoseVertices.Length,
            OutputVertexOffset = (uint)outputVertexOffset,
            BoneCount = (uint)matrices.Length,
            Pad0 = 0u,
        };
        table.UploadStructuredBuffer(cmd, ref state.ParamsBuffer, MemoryMarshal.CreateReadOnlySpan(ref skinParams, 1));

        cmd.SetComputeShader(_skinVariant);
        cmd.SetBuffer("_SkinParams", state.ParamsBuffer!);
        cmd.SetBuffer("_BindVertices", state.BindVerticesBuffer!);
        cmd.SetBuffer("_BoneIndices", state.BoneIndicesBuffer!);
        cmd.SetBuffer("_BoneWeights", state.BoneWeightsBuffer!);
        cmd.SetBuffer("_SkinMatrices", state.SkinMatricesBuffer!);
        cmd.SetBuffer("_OutVertices", targetVerticesBuffer);

        uint groups = (uint)((bindPoseVertices.Length + 63) / 64);
        cmd.DispatchCompute(Math.Max(groups, 1u), 1u, 1u);
        state.PendingDispatch = false;
        return true;
    }

    /// <summary>
    /// CPU fallback skinning matching XEngine's exact 1-based bone index convention
    /// (<c>XSkinPosition</c> / <c>XSkinNormal</c> in <c>XEngineCG.hlsl</c>) used by
    /// <see cref="ComputeRayTracingAccelStruct"/> before O(N) SAH BVH refit.
    /// </summary>
    internal static void SkinOnCpu(
        ReadOnlySpan<Float3> bindPositions,
        ReadOnlySpan<Float3> bindNormals,
        ReadOnlySpan<Float4> boneIndices,
        ReadOnlySpan<Float4> boneWeights,
        ReadOnlySpan<Float4x4> skinMatrices,
        Span<Float3> outPositions,
        Span<Float3> outNormals)
    {
        int boneCount = skinMatrices.Length;
        bool hasNormals = bindNormals.Length == bindPositions.Length && outNormals.Length == bindPositions.Length;

        for (int v = 0; v < bindPositions.Length; v++)
        {
            Float3 p = bindPositions[v];
            Float3 n = hasNormals ? bindNormals[v] : Float3.UnitY;
            Float4 bIdx = boneIndices[v];
            Float4 bWgt = boneWeights[v];

            float wSum = bWgt.X + bWgt.Y + bWgt.Z + bWgt.W;
            if (wSum < 0.01f || boneCount == 0)
            {
                outPositions[v] = p;
                if (hasNormals) outNormals[v] = n;
                continue;
            }

            Float3 accP = Float3.Zero;
            Float3 accN = Float3.Zero;

            AccumulateBone(p, n, (int)MathF.Round(bIdx.X), bWgt.X, skinMatrices, boneCount, hasNormals, ref accP, ref accN);
            AccumulateBone(p, n, (int)MathF.Round(bIdx.Y), bWgt.Y, skinMatrices, boneCount, hasNormals, ref accP, ref accN);
            AccumulateBone(p, n, (int)MathF.Round(bIdx.Z), bWgt.Z, skinMatrices, boneCount, hasNormals, ref accP, ref accN);
            AccumulateBone(p, n, (int)MathF.Round(bIdx.W), bWgt.W, skinMatrices, boneCount, hasNormals, ref accP, ref accN);

            outPositions[v] = accP;
            if (hasNormals)
                outNormals[v] = Float3.NormalizeSafe(accN, n);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AccumulateBone(
        Float3 p,
        Float3 n,
        int oneBasedBone,
        float weight,
        ReadOnlySpan<Float4x4> skinMatrices,
        int boneCount,
        bool hasNormals,
        ref Float3 accP,
        ref Float3 accN)
    {
        if (oneBasedBone <= 0 || weight <= 0f || oneBasedBone > boneCount)
            return;
        ref readonly Float4x4 m = ref skinMatrices[oneBasedBone - 1];
        accP += new Float3(
            m.c0.X * p.X + m.c1.X * p.Y + m.c2.X * p.Z + m.c3.X,
            m.c0.Y * p.X + m.c1.Y * p.Y + m.c2.Y * p.Z + m.c3.Y,
            m.c0.Z * p.X + m.c1.Z * p.Y + m.c2.Z * p.Z + m.c3.Z) * weight;
        if (hasNormals)
        {
            accN += new Float3(
                m.c0.X * n.X + m.c1.X * n.Y + m.c2.X * n.Z,
                m.c0.Y * n.X + m.c1.Y * n.Y + m.c2.Y * n.Z,
                m.c0.Z * n.X + m.c1.Z * n.Y + m.c2.Z * n.Z) * weight;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (_ownsVariant)
            _skinVariant?.Dispose();
        _skinVariant = null;
    }
}
