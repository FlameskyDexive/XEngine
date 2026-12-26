// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Runtime.RHI;
using XEngine.Runtime.RHI.Shaders;
using XEngine.Vector;

namespace XEngine.Runtime.Resources;

/// <summary>
/// RT-7: Unity-aligned high-level handle to a native hardware ray-tracing shader library
/// (<c>.raytrace</c> / multi-stage HLSL library containing <c>[shader("raygeneration")]</c>,
/// <c>[shader("miss")]</c>, <c>[shader("closesthit")]</c>, and optional <c>[shader("anyhit")]</c> /
/// <c>[shader("intersection")]</c> entry points). Compiles via Slang to DXIL <c>lib_6_5</c> on D3D12
/// DXR and <c>SPV_KHR_ray_tracing</c> on Vulkan <c>VK_KHR_ray_tracing_pipeline</c>, manages the
/// hardware state object and Shader Binding Table (SBT), and dispatches rays via
/// <see cref="CommandBuffer.DispatchRays"/>.
/// </summary>
public sealed class RayTracingShader : IDisposable
{
    private readonly IGraphicsDevice _device;
    private readonly GraphicsRayTracingPipeline _pipeline;
    private bool _disposed;

    public string Name { get; }
    public uint MaxRecursionDepth => _pipeline.Description.MaxRecursionDepth;
    public uint MaxPayloadSizeBytes => _pipeline.Description.MaxPayloadSizeBytes;
    public uint MaxAttributeSizeBytes => _pipeline.Description.MaxAttributeSizeBytes;
    public GraphicsRayTracingPipeline Pipeline => _pipeline;
    public bool IsDisposed => _disposed;

    private RayTracingShader(string name, IGraphicsDevice device, GraphicsRayTracingPipeline pipeline)
    {
        Name = name;
        _device = device;
        _pipeline = pipeline;
    }

    /// <summary>Returns true when <paramref name="device"/> (or <see cref="Graphics.Device"/>) supports native hardware ray tracing pipelines.</summary>
    public static bool IsSupported(IGraphicsDevice? device = null)
    {
        IGraphicsDevice? dev = device ?? Graphics.Device;
        return dev != null && dev.Capabilities.SupportsRayTracingPipeline;
    }

    /// <summary>
    /// Compiles a multi-stage HLSL/Slang ray-tracing library and creates its GPU pipeline state object + SBT.
    /// </summary>
    public static RayTracingShader CreateFromSource(
        string name,
        string hlslSource,
        string rayGenEntryPoint,
        string[] missEntryPoints,
        RayTracingHitGroupDesc[] hitGroups,
        uint maxPayloadSizeBytes = 64,
        uint maxAttributeSizeBytes = 16,
        uint maxRecursionDepth = 4,
        IGraphicsDevice? device = null,
        IReadOnlyList<string>? extraDefines = null)
    {
        IGraphicsDevice targetDevice = device ?? Graphics.Device
            ?? throw new InvalidOperationException("No active graphics device is initialized.");
        if (!targetDevice.Capabilities.SupportsRayTracingPipeline)
            throw new NotSupportedException($"Native hardware ray tracing pipelines are not supported on backend {targetDevice.Backend}.");

#if !XENGINE_OFFLINE_SHADERS_ONLY
        var request = new RayTracingLibraryCompileRequest
        {
            TargetBackend = targetDevice.Backend,
            Source = hlslSource,
            Name = name,
            RayGenEntryPoint = rayGenEntryPoint,
            MissEntryPoints = missEntryPoints,
            HitGroups = hitGroups,
            MaxPayloadSizeBytes = maxPayloadSizeBytes,
            MaxAttributeSizeBytes = maxAttributeSizeBytes,
            MaxRecursionDepth = maxRecursionDepth,
            ExtraDefines = extraDefines,
        };
        RayTracingLibraryCompileResult compiled = RuntimeSlangShaderCompiler.CompileRayTracingLibrary(request);
        if (!compiled.Success)
            throw new InvalidOperationException($"Failed to compile RayTracingShader '{name}': {compiled.ErrorMessage}");

        var desc = RayTracingPipelineDesc.FromCompileResult(name, compiled);
        var pipeline = new GraphicsRayTracingPipeline(desc, targetDevice);
        using (var cmd = Graphics.GetCommandBuffer())
        {
            cmd.EncodeCreateRayTracingPipeline(pipeline);
            targetDevice.Execute(cmd, wait: true);
        }
        return new RayTracingShader(name, targetDevice, pipeline);
#else
        throw new PlatformNotSupportedException($"Runtime RayTracingShader compilation ('{name}') is unavailable in offline-shaders-only builds.");
#endif
    }

    /// <summary>Binds a top-level acceleration structure to <paramref name="name"/>.</summary>
    public void SetAccelerationStructure(CommandBuffer cmd, string name, GraphicsAccelerationStructure tlas)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cmd.SetAccelerationStructure(name, tlas);
    }

    /// <summary>Binds a structured, storage, or constant buffer to <paramref name="name"/>.</summary>
    public void SetBuffer(CommandBuffer cmd, string name, GraphicsBuffer buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cmd.SetBuffer(name, buffer);
    }

    /// <summary>Binds a read-only sampled texture to <paramref name="name"/>.</summary>
    public void SetTexture(CommandBuffer cmd, string name, GraphicsTexture texture)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cmd.SetTexture(name, texture);
    }

    /// <summary>Binds a random-write storage texture (<c>RWTexture2D</c>) to <paramref name="name"/>.</summary>
    public void SetStorageTexture(CommandBuffer cmd, string name, GraphicsTexture texture)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cmd.SetStorageTexture(name, texture);
    }

    public void SetInt(CommandBuffer cmd, string name, int value)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cmd.SetInt(name, value);
    }

    public void SetFloat(CommandBuffer cmd, string name, float value)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cmd.SetFloat(name, value);
    }

    public void SetVector(CommandBuffer cmd, string name, Float4 value)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cmd.SetVector(name, value);
    }

    public void SetMatrix(CommandBuffer cmd, string name, Float4x4 value)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cmd.SetMatrix(name, value);
    }

    /// <summary>Records a native hardware <see cref="CommandBuffer.DispatchRays"/> command.</summary>
    public void Dispatch(
        CommandBuffer cmd,
        uint width,
        uint height,
        uint depth = 1,
        uint missShaderIndex = 0)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(cmd);
        cmd.DispatchRays(_pipeline, width, height, depth, missShaderIndex);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _pipeline.Dispose();
    }
}
