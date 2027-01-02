// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

namespace XEngine.Runtime;

public class GraphicsBuffer : IDisposable
{
    private readonly RHI.IGraphicsDevice? _ownerDevice;

    public bool IsDisposed { get; protected set; }

    // Handle and SizeInBytes are filled by the active backend's CreateBuffer opcode.
    public uint Handle { get; internal set; }
    public RHI.GpuHandle NativeHandle => new(Handle);
    public readonly BufferType OriginalType;
    /// <summary>Typed element byte stride captured by <see cref="Graphics.CreateBuffer{T}(BufferType, T[], bool)"/> (0 when created from raw bytes).</summary>
    public readonly uint ElementStride;
    public uint SizeInBytes { get; internal set; }

    public GraphicsBuffer(BufferType type, ReadOnlySpan<byte> initialData, bool dynamic)
        : this(type, initialData, dynamic, elementStride: 0)
    {
    }

    internal GraphicsBuffer(BufferType type, ReadOnlySpan<byte> initialData, bool dynamic, uint elementStride)
    {
        if (type == BufferType.Count)
            throw new ArgumentOutOfRangeException(nameof(type), type, null);

        OriginalType = type;
        ElementStride = elementStride;
        _ownerDevice = Graphics.Device;
        // CPU mirror of the backend allocation size. The command translator updates it when
        // storage is replaced by a later full-buffer update.
        SizeInBytes = (uint)initialData.Length;
        Handle = 0;

        // WASM shares its linear heap with both the command payload and the
        // mapped range returned by WebGPU. A large initial buffer can otherwise
        // occupy three times its size, exceeding WASM32 during scene startup.
        const int batchBytes = 4 << 20;
        if (OperatingSystem.IsBrowser() && initialData.Length > batchBytes &&
            Graphics.BackendDevice?.Backend == RHI.GraphicsBackend.WebGPU)
        {
            using (var create = Graphics.GetCommandBuffer("GraphicsBuffer.Allocate"))
            {
                create.EncodeCreateBuffer(this, dynamic, ReadOnlySpan<byte>.Empty);
                Graphics.SubmitAndWait(create);
            }
            // Separate submissions let every block reuse the same transient
            // page. Only the final block needs queue-write alignment padding.
            for (int offset = 0; offset < initialData.Length;)
            {
                int count = Math.Min(batchBytes, initialData.Length - offset);
                using var upload = Graphics.GetCommandBuffer("GraphicsBuffer.Upload");
                upload.UpdateBuffer<byte>(this, initialData.Slice(offset, count), (uint)offset);
                Graphics.SubmitAndWait(upload);
                offset += count;
            }
            return;
        }

        using var cmd = Graphics.GetCommandBuffer("GraphicsBuffer.Create");
        cmd.EncodeCreateBuffer(this, dynamic, initialData);
        Graphics.Submit(cmd);
    }

    internal GraphicsBuffer(BufferType type, uint sizeInBytes, uint elementStride, RHI.IGraphicsDevice? ownerDevice)
    {
        if (type == BufferType.Count)
            throw new ArgumentOutOfRangeException(nameof(type), type, null);

        OriginalType = type;
        ElementStride = elementStride;
        _ownerDevice = ownerDevice;
        SizeInBytes = sizeInBytes;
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
            using var cmd = Graphics.GetCommandBuffer("GraphicsBuffer.Dispose");
            cmd.EncodeDisposeBuffer(this);
            Graphics.Submit(cmd);
        }
        else if (Handle != 0 && _ownerDevice.IsInitialized && !_ownerDevice.IsDeviceLost)
        {
            using var cmd = Graphics.GetCommandBuffer();
            cmd.EncodeDisposeBuffer(this);
            try { _ownerDevice.Execute(cmd, wait: false); }
            catch (InvalidOperationException) { /* Device shut down or disposed concurrently. */ }
        }
    }

    public override string ToString()
    {
        return Handle.ToString();
    }
}
