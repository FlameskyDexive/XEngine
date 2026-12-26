// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;

namespace XEngine.Runtime.Rendering.RayTracing;

/// <summary>
/// Unified Ray Tracing context (aligned with Unity 7's <c>RayTracingContext</c>).
/// Resolves <see cref="RayTracingBackend.Auto"/> to hardware inline RayQuery when supported by
/// the active device and falls back transparently to GPU compute SAH BVH traversal otherwise.
/// Creates paired <see cref="IRayTracingAccelStruct"/> and <see cref="IRayTracingShader"/>
/// objects that execute identically across both paths.
/// </summary>
public sealed class RayTracingContext : IDisposable
{
    private readonly IGraphicsDevice _device;
    private bool _disposed;

    /// <summary>Resolved concrete backend (<see cref="RayTracingBackend.Hardware"/> or <see cref="RayTracingBackend.Compute"/>).</summary>
    public RayTracingBackend ActiveBackend { get; }

    /// <summary>Underlying graphics device backing this context.</summary>
    public IGraphicsDevice Device => _device;

    /// <summary>True when hardware inline ray tracing is active.</summary>
    public bool IsHardwareAccelerated => ActiveBackend == RayTracingBackend.Hardware;

    public RayTracingContext(RayTracingBackend requestedBackend = RayTracingBackend.Auto, IGraphicsDevice? device = null)
    {
        _device = device ?? Graphics.Device
            ?? throw new InvalidOperationException("Cannot create RayTracingContext without an active graphics device.");

        ActiveBackend = ResolveBackend(requestedBackend, _device);
    }

    /// <summary>Checks whether <paramref name="backend"/> is supported on <paramref name="device"/> (or active <see cref="Graphics.Device"/>).</summary>
    public static bool IsBackendSupported(RayTracingBackend backend, IGraphicsDevice? device = null)
    {
        IGraphicsDevice? target = device ?? Graphics.Device;
        if (target == null)
            return false;

        GraphicsDeviceCapabilities caps = target.Capabilities;
        return backend switch
        {
            RayTracingBackend.Hardware => caps.SupportsInlineRayTracing && caps.SupportsCompute,
            RayTracingBackend.Compute => caps.SupportsCompute && IsComputeSlangBackend(target.Backend),
            RayTracingBackend.Auto => (caps.SupportsInlineRayTracing && caps.SupportsCompute)
                || (caps.SupportsCompute && IsComputeSlangBackend(target.Backend)),
            _ => false,
        };
    }

    /// <summary>Creates a backend-appropriate <see cref="IRayTracingAccelStruct"/>.</summary>
    public IRayTracingAccelStruct CreateAccelerationStructure(
        AccelerationStructureBuildFlags buildFlags = AccelerationStructureBuildFlags.PreferFastTrace)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return ActiveBackend == RayTracingBackend.Hardware
            ? new HardwareRayTracingAccelStruct(_device, buildFlags)
            : new ComputeRayTracingAccelStruct(_device);
    }

    /// <summary>Compiles a single-source HLSL / <c>.urtshader</c> shader for the context's active backend.</summary>
    public IRayTracingShader CreateShaderFromSource(
        string name,
        string hlslSource,
        string entryPoint = "main",
        IReadOnlyDictionary<string, string>? extraDefines = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return UnifiedRayTracingShader.CompileFromSource(_device, ActiveBackend, name, hlslSource, entryPoint, extraDefines);
    }

    /// <summary>Resolves a <see cref="IRayTracingShader"/> from a parsed engine <see cref="Shader"/> asset.</summary>
    public IRayTracingShader CreateShader(Shader shader, string passName = "RayTracing")
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return UnifiedRayTracingShader.FromShaderPass(ActiveBackend, shader, passName);
    }

    /// <summary>Resolves a <see cref="IRayTracingShader"/> from a built-in <see cref="DefaultShader"/>.</summary>
    public IRayTracingShader CreateDefaultShader(DefaultShader defaultShader, string passName = "RayTracing")
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return UnifiedRayTracingShader.FromShaderPass(ActiveBackend, Shader.LoadDefault(defaultShader), passName);
    }

    private static RayTracingBackend ResolveBackend(RayTracingBackend requested, IGraphicsDevice device)
    {
        bool hwSupported = IsBackendSupported(RayTracingBackend.Hardware, device);
        bool computeSupported = IsBackendSupported(RayTracingBackend.Compute, device);

        switch (requested)
        {
            case RayTracingBackend.Auto:
                if (hwSupported)
                    return RayTracingBackend.Hardware;
                if (computeSupported)
                    return RayTracingBackend.Compute;
                throw new NotSupportedException(
                    $"Neither hardware ray tracing nor GPU compute ray tracing is supported on backend {device.Backend} ({device.Capabilities.BackendName}).");

            case RayTracingBackend.Hardware:
                if (!hwSupported)
                    throw new NotSupportedException(
                        $"Hardware ray tracing (Inline RayQuery) is not supported on backend {device.Backend} ({device.Capabilities.BackendName}). Use RayTracingBackend.Auto or RayTracingBackend.Compute.");
                return RayTracingBackend.Hardware;

            case RayTracingBackend.Compute:
                if (!computeSupported)
                    throw new NotSupportedException(
                        $"GPU compute ray tracing is not supported on backend {device.Backend} ({device.Capabilities.BackendName}).");
                return RayTracingBackend.Compute;

            default:
                throw new ArgumentOutOfRangeException(nameof(requested), requested, null);
        }
    }

    private static bool IsComputeSlangBackend(GraphicsBackend backend) => backend is
        GraphicsBackend.Direct3D12
        or GraphicsBackend.Vulkan
        or GraphicsBackend.Metal
        or GraphicsBackend.Direct3D11
        or GraphicsBackend.WebGPU;

    public void Dispose()
    {
        _disposed = true;
    }
}
