// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Runtime.RHI;

namespace XEngine.Runtime;

/// <summary>
/// Backend-neutral GPU ray-tracing acceleration structure (BLAS or TLAS).
/// Constructors record <see cref="CommandOpcode.CreateAccelerationStructure"/> on the active
/// graphics device; headless tests creating standalone devices may pass <c>submitCreate: false</c>
/// and record <see cref="CommandBuffer.EncodeCreateAccelerationStructure"/> explicitly.
/// </summary>
public sealed class GraphicsAccelerationStructure : IDisposable
{
    private readonly IGraphicsDevice? _ownerDevice;

    public uint Handle { get; internal set; }
    public GpuHandle NativeHandle => new(Handle);
    public AccelerationStructureLevel Level { get; }
    public AccelerationStructureBuildFlags BuildFlags { get; }

    /// <summary>Device-allocated acceleration structure storage size in bytes after the latest build.</summary>
    public ulong ResultSizeBytes { get; internal set; }

    /// <summary>Scratch buffer size in bytes required by the latest build.</summary>
    public ulong ScratchSizeBytes { get; internal set; }

    public bool IsDisposed { get; private set; }

    public GraphicsAccelerationStructure(
        AccelerationStructureLevel level,
        AccelerationStructureBuildFlags buildFlags = AccelerationStructureBuildFlags.PreferFastTrace)
        : this(level, buildFlags, submitCreate: true)
    {
    }

    internal GraphicsAccelerationStructure(
        AccelerationStructureLevel level,
        AccelerationStructureBuildFlags buildFlags,
        bool submitCreate,
        IGraphicsDevice? ownerDevice = null)
    {
        if (!Enum.IsDefined(level))
            throw new ArgumentOutOfRangeException(nameof(level), level, null);

        Level = level;
        BuildFlags = buildFlags;
        _ownerDevice = ownerDevice ?? Graphics.Device;
        Handle = 0;

        if (submitCreate && _ownerDevice != null)
        {
            using var cmd = Graphics.GetCommandBuffer("GraphicsAccelerationStructure.Create");
            cmd.EncodeCreateAccelerationStructure(this);
            if (ReferenceEquals(_ownerDevice, Graphics.Device))
                Graphics.Submit(cmd);
            else
                _ownerDevice.Execute(cmd, wait: false);
        }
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
            using var cmd = Graphics.GetCommandBuffer("GraphicsAccelerationStructure.Dispose");
            cmd.EncodeDisposeAccelerationStructure(this);
            Graphics.Submit(cmd);
        }
        else if (Handle != 0 && _ownerDevice.IsInitialized && !_ownerDevice.IsDeviceLost)
        {
            using var cmd = Graphics.GetCommandBuffer();
            cmd.EncodeDisposeAccelerationStructure(this);
            try { _ownerDevice.Execute(cmd, wait: false); }
            catch (InvalidOperationException) { /* Device shut down or disposed concurrently. */ }
        }
    }

    public override string ToString() => $"{Level}AS({Handle})";
}
