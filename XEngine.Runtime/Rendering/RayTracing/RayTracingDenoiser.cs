// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Runtime.InteropServices;

using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;
using XEngine.Runtime.RHI.Shaders;
using XEngine.Vector;

namespace XEngine.Runtime.Rendering.RayTracing;

/// <summary>Configuration parameters for <see cref="RayTracingDenoiser"/>.</summary>
public struct RayTracingDenoiserSettings
{
    public float MinTemporalAlpha;
    public float MaxHistoryFrames;
    public float DepthDisocclusionThreshold;
    public float NormalDisocclusionThreshold;
    public float VarianceClampSigma;
    public float PhiColor;
    public float PhiNormal;
    public float PhiDepth;
    public int ATrousIterations;
    public float PenumbraScale;
    public bool ResetHistory;

    public static RayTracingDenoiserSettings DefaultColor => new()
    {
        MinTemporalAlpha = 0.08f,
        MaxHistoryFrames = 24f,
        DepthDisocclusionThreshold = 0.06f,
        NormalDisocclusionThreshold = 0.90f,
        VarianceClampSigma = 1.75f,
        PhiColor = 4.0f,
        PhiNormal = 64.0f,
        PhiDepth = 0.04f,
        ATrousIterations = 3,
        PenumbraScale = 1.0f,
        ResetHistory = false,
    };

    public static RayTracingDenoiserSettings DefaultShadow => new()
    {
        MinTemporalAlpha = 0.12f,
        MaxHistoryFrames = 16f,
        DepthDisocclusionThreshold = 0.05f,
        NormalDisocclusionThreshold = 0.92f,
        VarianceClampSigma = 1.5f,
        PhiColor = 2.0f,
        PhiNormal = 32.0f,
        PhiDepth = 0.03f,
        ATrousIterations = 2,
        PenumbraScale = 1.0f,
        ResetHistory = false,
    };

    public static RayTracingDenoiserSettings DefaultAo => new()
    {
        MinTemporalAlpha = 0.10f,
        MaxHistoryFrames = 16f,
        DepthDisocclusionThreshold = 0.05f,
        NormalDisocclusionThreshold = 0.90f,
        VarianceClampSigma = 1.5f,
        PhiColor = 0.35f,
        PhiNormal = 32.0f,
        PhiDepth = 0.03f,
        ATrousIterations = 2,
        PenumbraScale = 1.0f,
        ResetHistory = false,
    };
}

/// <summary>
/// Shared GPU Compute spatio-temporal denoiser (RT-4) powering real-time ray-traced shadows,
/// ambient occlusion, reflections, and per-pixel GI.
/// Implements motion-compensated temporal reprojection with neighborhood variance clamping &amp;
/// disocclusion rejection, variance-guided 5×5 À-Trous SVGF wavelet filtering, penumbra-aware
/// soft shadow filtering, and bilateral scalar AO filtering.
/// </summary>
public sealed class RayTracingDenoiser : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct GpuDenoiserParams
    {
        public Float4 TexSizeInvSize;
        public Float4 TemporalParams;
        public Float4 FilterParams;
        public Float4 ExtraParams;
    }

    private const int MaxATrousPasses = 5;

    private readonly IGraphicsDevice _device;
    private ShaderVariant? _temporalVariant;
    private ShaderVariant? _atrousVariant;
    private ShaderVariant? _shadowVariant;
    private ShaderVariant? _aoVariant;
    private bool _ownsVariants;
    private bool _compileAttempted;

    // Dedicated per-pass parameter buffers so multiple dispatches in one CommandBuffer never overwrite each other.
    private GraphicsBuffer? _temporalParamsBuf;
    private readonly GraphicsBuffer?[] _atrousParamsBufs = new GraphicsBuffer?[MaxATrousPasses];
    private GraphicsBuffer? _shadowParamsBuf;
    private GraphicsBuffer? _aoParamsBuf;
    private bool _disposed;

    public bool IsSupported => _device.Capabilities.SupportsCompute && _device.Capabilities.SupportsStorageTextures;

    public RayTracingDenoiser(IGraphicsDevice? device = null)
    {
        _device = device ?? Graphics.Device
            ?? throw new InvalidOperationException("RayTracingDenoiser requires an active graphics device.");
    }

    public bool EnsureShadersReady()
    {
        if (_temporalVariant != null && _atrousVariant != null && _shadowVariant != null && _aoVariant != null)
            return true;
        if (_compileAttempted || !IsSupported)
            return false;
        _compileAttempted = true;

        Shader shader = Shader.LoadDefault(DefaultShader.RayTracingDenoiser);
        if (ReferenceEquals(_device, Graphics.Device))
        {
            bool ok = TryGetGlobalPass(shader, "TemporalAccumulate", out _temporalVariant)
                && TryGetGlobalPass(shader, "ATrousFilter", out _atrousVariant)
                && TryGetGlobalPass(shader, "ShadowFilter", out _shadowVariant)
                && TryGetGlobalPass(shader, "AoFilter", out _aoVariant);
            _ownsVariants = false;
            return ok;
        }

#if !XENGINE_MOBILE && !XENGINE_OFFLINE_SHADERS_ONLY
        IShaderCompiler compiler = new RuntimeSlangShaderCompiler();
        _temporalVariant = CompileStandalonePass(compiler, shader, "TemporalAccumulate");
        _atrousVariant = CompileStandalonePass(compiler, shader, "ATrousFilter");
        _shadowVariant = CompileStandalonePass(compiler, shader, "ShadowFilter");
        _aoVariant = CompileStandalonePass(compiler, shader, "AoFilter");
        _ownsVariants = true;
        return _temporalVariant != null && _atrousVariant != null && _shadowVariant != null && _aoVariant != null;
#else
        return false;
#endif
    }

    /// <summary>
    /// Runs temporal accumulation (reprojection + variance clamping + disocclusion rejection + moments).
    /// </summary>
    public bool EncodeTemporalAccumulate(
        CommandBuffer cmd,
        GraphicsTexture currentInput,
        GraphicsTexture historyInput,
        GraphicsTexture historyMoments,
        GraphicsTexture motionDepth,
        GraphicsTexture normalRoughness,
        GraphicsTexture prevNormalDepth,
        GraphicsTexture outAccum,
        GraphicsTexture outMoments,
        uint width,
        uint height,
        in RayTracingDenoiserSettings settings)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!EnsureShadersReady() || _temporalVariant == null || width == 0 || height == 0)
            return false;

        var p = new GpuDenoiserParams
        {
            TexSizeInvSize = new Float4(width, height, 1f / width, 1f / height),
            TemporalParams = new Float4(
                Math.Clamp(settings.MinTemporalAlpha, 0.01f, 1f),
                Math.Max(settings.MaxHistoryFrames, 1f),
                Math.Max(settings.DepthDisocclusionThreshold, 0.001f),
                Math.Clamp(settings.NormalDisocclusionThreshold, 0f, 0.999f)),
            FilterParams = new Float4(1f, settings.PhiColor, settings.PhiNormal, settings.PhiDepth),
            ExtraParams = new Float4(
                Math.Max(settings.VarianceClampSigma, 0.5f),
                settings.ResetHistory ? 1f : 0f,
                Math.Max(settings.PenumbraScale, 0.25f),
                0f),
        };
        UploadParams(cmd, ref _temporalParamsBuf, in p);

        cmd.SetComputeShader(_temporalVariant);
        cmd.SetTexture("_CurrentInput", currentInput);
        cmd.SetTexture("_HistoryInput", historyInput);
        cmd.SetTexture("_HistoryMoments", historyMoments);
        cmd.SetTexture("_MotionDepth", motionDepth);
        cmd.SetTexture("_NormalRoughness", normalRoughness);
        cmd.SetTexture("_PrevNormalDepth", prevNormalDepth);
        cmd.SetBuffer("_Params", _temporalParamsBuf!);
        cmd.SetStorageTexture("_OutAccum", outAccum);
        cmd.SetStorageTexture("_OutMoments", outMoments);
        cmd.DispatchCompute((width + 7u) / 8u, (height + 7u) / 8u, 1u);
        cmd.ResourceBarrier(GpuBarrierKind.ComputeWriteToSample, outAccum);
        cmd.ResourceBarrier(GpuBarrierKind.ComputeWriteToSample, outMoments);
        return true;
    }

    /// <summary>
    /// Runs <c>settings.ATrousIterations</c> (1..5) passes of edge-stopping variance-guided À-Trous
    /// wavelet filtering (strides 1, 2, 4, 8, 16) ping-ponging between <paramref name="pingTex"/> and
    /// <paramref name="pongTex"/>. Returns the texture containing the final denoised result.
    /// </summary>
    public GraphicsTexture? EncodeATrousFilter(
        CommandBuffer cmd,
        GraphicsTexture initialColor,
        GraphicsTexture momentsTex,
        GraphicsTexture normalDepth,
        GraphicsTexture pingTex,
        GraphicsTexture pongTex,
        uint width,
        uint height,
        in RayTracingDenoiserSettings settings)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!EnsureShadersReady() || _atrousVariant == null || width == 0 || height == 0)
            return null;

        int iterations = Math.Clamp(settings.ATrousIterations, 1, MaxATrousPasses);
        GraphicsTexture src = initialColor;
        GraphicsTexture dst = pingTex;

        for (int pass = 0; pass < iterations; pass++)
        {
            int stepSize = 1 << pass;
            var p = new GpuDenoiserParams
            {
                TexSizeInvSize = new Float4(width, height, 1f / width, 1f / height),
                TemporalParams = Float4.Zero,
                FilterParams = new Float4(
                    stepSize,
                    Math.Max(settings.PhiColor, 0.05f),
                    Math.Max(settings.PhiNormal, 1f),
                    Math.Max(settings.PhiDepth, 1e-4f)),
                ExtraParams = Float4.Zero,
            };
            UploadParams(cmd, ref _atrousParamsBufs[pass], in p);

            cmd.SetComputeShader(_atrousVariant);
            cmd.SetTexture("_ColorInput", src);
            cmd.SetTexture("_MomentsInput", momentsTex);
            cmd.SetTexture("_NormalDepth", normalDepth);
            cmd.SetBuffer("_Params", _atrousParamsBufs[pass]!);
            cmd.SetStorageTexture("_OutFiltered", dst);
            cmd.DispatchCompute((width + 7u) / 8u, (height + 7u) / 8u, 1u);
            cmd.ResourceBarrier(GpuBarrierKind.ComputeWriteToSample, dst);

            src = dst;
            dst = ReferenceEquals(dst, pingTex) ? pongTex : pingTex;
        }

        return src;
    }

    /// <summary>Runs penumbra-aware edge-stopping soft shadow filtering.</summary>
    public bool EncodeShadowFilter(
        CommandBuffer cmd,
        GraphicsTexture rawShadow,
        GraphicsTexture normalDepth,
        GraphicsTexture outShadow,
        uint width,
        uint height,
        in RayTracingDenoiserSettings settings,
        int stepSize = 1)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!EnsureShadersReady() || _shadowVariant == null || width == 0 || height == 0)
            return false;

        var p = new GpuDenoiserParams
        {
            TexSizeInvSize = new Float4(width, height, 1f / width, 1f / height),
            TemporalParams = Float4.Zero,
            FilterParams = new Float4(Math.Max(stepSize, 1), settings.PhiColor, settings.PhiNormal, settings.PhiDepth),
            ExtraParams = new Float4(0f, 0f, Math.Max(settings.PenumbraScale, 0.25f), 0f),
        };
        UploadParams(cmd, ref _shadowParamsBuf, in p);

        cmd.SetComputeShader(_shadowVariant);
        cmd.SetTexture("_ShadowInput", rawShadow);
        cmd.SetTexture("_NormalDepth", normalDepth);
        cmd.SetBuffer("_Params", _shadowParamsBuf!);
        cmd.SetStorageTexture("_OutShadow", outShadow);
        cmd.DispatchCompute((width + 7u) / 8u, (height + 7u) / 8u, 1u);
        cmd.ResourceBarrier(GpuBarrierKind.ComputeWriteToSample, outShadow);
        return true;
    }

    /// <summary>Runs bilateral edge-stopping scalar ambient occlusion filtering.</summary>
    public bool EncodeAoFilter(
        CommandBuffer cmd,
        GraphicsTexture rawAo,
        GraphicsTexture normalDepth,
        GraphicsTexture outAo,
        uint width,
        uint height,
        in RayTracingDenoiserSettings settings,
        int stepSize = 1)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!EnsureShadersReady() || _aoVariant == null || width == 0 || height == 0)
            return false;

        var p = new GpuDenoiserParams
        {
            TexSizeInvSize = new Float4(width, height, 1f / width, 1f / height),
            TemporalParams = Float4.Zero,
            FilterParams = new Float4(Math.Max(stepSize, 1), settings.PhiColor, settings.PhiNormal, settings.PhiDepth),
            ExtraParams = Float4.Zero,
        };
        UploadParams(cmd, ref _aoParamsBuf, in p);

        cmd.SetComputeShader(_aoVariant);
        cmd.SetTexture("_AoInput", rawAo);
        cmd.SetTexture("_NormalDepth", normalDepth);
        cmd.SetBuffer("_Params", _aoParamsBuf!);
        cmd.SetStorageTexture("_OutAo", outAo);
        cmd.DispatchCompute((width + 7u) / 8u, (height + 7u) / 8u, 1u);
        cmd.ResourceBarrier(GpuBarrierKind.ComputeWriteToSample, outAo);
        return true;
    }

    private void UploadParams(CommandBuffer cmd, ref GraphicsBuffer? buffer, in GpuDenoiserParams data)
    {
        uint size = (uint)Marshal.SizeOf<GpuDenoiserParams>();
        GpuDenoiserParams copy = data;
        ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref copy, 1));
        if (buffer != null && !buffer.IsDisposed && buffer.SizeInBytes == size)
        {
            cmd.UpdateBuffer(buffer, bytes, 0u);
            return;
        }
        if (buffer != null && !buffer.IsDisposed)
        {
            cmd.EncodeDisposeBuffer(buffer);
            buffer.Handle = 0;
        }
        var created = new GraphicsBuffer(BufferType.StructuredBuffer, size, size, _device);
        cmd.EncodeCreateBuffer(created, dynamic: false, bytes);
        buffer = created;
    }

    private static bool TryGetGlobalPass(Shader shader, string passName, out ShaderVariant? variant)
    {
        Rendering.Shaders.ShaderPass pass = shader.GetPass(passName);
        if (pass.HasCompute && pass.TryGetVariant(null, out ShaderVariant resolved) && resolved != null)
        {
            variant = resolved;
            return true;
        }
        variant = null;
        return false;
    }

#if !XENGINE_MOBILE && !XENGINE_OFFLINE_SHADERS_ONLY
    private ShaderVariant? CompileStandalonePass(IShaderCompiler compiler, Shader shader, string passName)
    {
        Rendering.Shaders.ShaderPass pass = shader.GetPass(passName);
        if (!pass.HasCompute)
            return null;

        ShaderCompileResult compile = compiler.Compile(new ShaderCompileRequest
        {
            TargetBackend = _device.Backend,
            Language = ShaderLanguage.Hlsl,
            VertexSource = string.Empty,
            FragmentSource = string.Empty,
            ComputeSource = pass.HlslComputeSource,
            ComputeEntryPoint = "main",
            ShaderName = "XEngine/Ray Tracing Denoiser",
            PassName = passName,
        });
        if (!compile.Success || compile.ComputeBytecode == null || compile.ComputeBytecode.Length == 0)
            return null;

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
        return new ShaderVariant(bytecode);
    }
#endif

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        _temporalParamsBuf?.Dispose();
        _temporalParamsBuf = null;
        for (int i = 0; i < _atrousParamsBufs.Length; i++)
        {
            _atrousParamsBufs[i]?.Dispose();
            _atrousParamsBufs[i] = null;
        }
        _shadowParamsBuf?.Dispose();
        _shadowParamsBuf = null;
        _aoParamsBuf?.Dispose();
        _aoParamsBuf = null;

        if (_ownsVariants)
        {
            _temporalVariant?.Dispose();
            _atrousVariant?.Dispose();
            _shadowVariant?.Dispose();
            _aoVariant?.Dispose();
        }
        _temporalVariant = null;
        _atrousVariant = null;
        _shadowVariant = null;
        _aoVariant = null;
    }
}
