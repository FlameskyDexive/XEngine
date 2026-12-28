// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Runtime.RHI;

namespace XEngine.Runtime;

/// <summary>
/// GPU handle representing a native hardware ray tracing pipeline state object
/// (<c>ID3D12StateObject</c> on D3D12 DXR / <c>VkPipeline</c> on Vulkan <c>VK_KHR_ray_tracing_pipeline</c>)
/// together with its device-aligned Shader Binding Table (SBT).
/// </summary>
public sealed class GraphicsRayTracingPipeline : IDisposable
{
    private readonly IGraphicsDevice? _ownerDevice;

    public bool IsDisposed { get; private set; }

    /// <summary>Backend-assigned handle, filled when <see cref="CommandOpcode.CreateRayTracingPipeline"/> executes.</summary>
    public uint Handle { get; internal set; }

    public GpuHandle NativeHandle => new(Handle);
    public RayTracingPipelineDesc Description { get; }
    public ShaderBindingLayout BindingLayout => Description.BindingLayout;

    /// <summary>Creates a pipeline wrapper and immediately submits creation to <see cref="Graphics.Device"/>.</summary>
    public GraphicsRayTracingPipeline(RayTracingPipelineDesc description)
    {
        Description = description ?? throw new ArgumentNullException(nameof(description));
        _ownerDevice = Graphics.Device;
        Handle = 0;

        using var cmd = Graphics.GetCommandBuffer("GraphicsRayTracingPipeline.Create");
        cmd.EncodeCreateRayTracingPipeline(this);
        Graphics.Submit(cmd);
    }

    /// <summary>Creates an unsubmitted wrapper bound to an explicit <see cref="IGraphicsDevice"/> (for headless tests or multi-device contexts).</summary>
    internal GraphicsRayTracingPipeline(RayTracingPipelineDesc description, IGraphicsDevice? ownerDevice)
    {
        Description = description ?? throw new ArgumentNullException(nameof(description));
        _ownerDevice = ownerDevice;
        Handle = 0;
    }

    public void Dispose()
    {
        if (IsDisposed)
            return;
        IsDisposed = true;
        if (_ownerDevice == null)
            return;
        if (Graphics.Device != null && ReferenceEquals(_ownerDevice, Graphics.Device))
        {
            using var cmd = Graphics.GetCommandBuffer("GraphicsRayTracingPipeline.Dispose");
            cmd.EncodeDisposeRayTracingPipeline(this);
            Graphics.Submit(cmd);
        }
        else if (Handle != 0 && _ownerDevice.IsInitialized && !_ownerDevice.IsDeviceLost)
        {
            using var cmd = Graphics.GetCommandBuffer();
            cmd.EncodeDisposeRayTracingPipeline(this);
            try { _ownerDevice.Execute(cmd, wait: false); }
            catch (InvalidOperationException) { /* Device shut down or disposed concurrently. */ }
        }
    }

    public override string ToString() => $"{Description.Name}#{Handle}";
}
