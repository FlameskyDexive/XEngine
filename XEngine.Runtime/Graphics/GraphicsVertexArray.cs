// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

namespace XEngine.Runtime;

public class GraphicsVertexArray : IDisposable
{
    private readonly RHI.IGraphicsDevice? _ownerDevice;

    public uint Handle { get; internal set; }
    public RHI.GpuHandle NativeHandle => new(Handle);
    public bool IsDisposed { get; protected set; }

    // Construction params retained for deferred creation by each backend.
    private readonly VertexFormat _format;
    private readonly GraphicsBuffer[] _vertexBuffers;
    private readonly GraphicsBuffer? _indices;
    private readonly VertexFormat? _instanceFormat;
    private readonly GraphicsBuffer? _instanceBuffer;

    internal VertexFormat Format => _format;
    /// <summary>First per-vertex stream, retained for existing single-stream backend paths.</summary>
    internal GraphicsBuffer Vertices => _vertexBuffers[0];
    /// <summary>Per-vertex buffers in the compact binding order described by <see cref="VertexFormat.Streams"/>.</summary>
    internal GraphicsBuffer[] VertexBuffers => _vertexBuffers;
    internal GraphicsBuffer? Indices => _indices;
    internal VertexFormat? InstanceFormat => _instanceFormat;
    internal GraphicsBuffer? InstanceBuffer => _instanceBuffer;

    public GraphicsVertexArray(
        VertexFormat format,
        GraphicsBuffer vertices,
        GraphicsBuffer? indices,
        VertexFormat? instanceFormat = null,
        GraphicsBuffer? instanceBuffer = null)
        : this(format, [vertices], indices, instanceFormat, instanceBuffer)
    {
    }

    public GraphicsVertexArray(
        VertexFormat format,
        GraphicsBuffer[] vertexBuffers,
        GraphicsBuffer? indices,
        VertexFormat? instanceFormat = null,
        GraphicsBuffer? instanceBuffer = null)
    {
        ArgumentNullException.ThrowIfNull(format);
        ArgumentNullException.ThrowIfNull(vertexBuffers);
        if (format.Streams.Length != vertexBuffers.Length)
            throw new ArgumentException($"Vertex format declares {format.Streams.Length} streams but {vertexBuffers.Length} buffers were supplied.", nameof(vertexBuffers));
        if (vertexBuffers.Length == 0)
            throw new ArgumentException("At least one per-vertex stream is required.", nameof(vertexBuffers));
        for (int i = 0; i < vertexBuffers.Length; i++)
            ArgumentNullException.ThrowIfNull(vertexBuffers[i]);

        _format = format;
        _ownerDevice = Graphics.Device;
        _vertexBuffers = (GraphicsBuffer[])vertexBuffers.Clone();
        _indices = indices;
        _instanceFormat = instanceFormat;
        _instanceBuffer = instanceBuffer;
        Handle = 0;

        using var cmd = Graphics.GetCommandBuffer("GraphicsVertexArray.Create");
        cmd.EncodeCreateVertexArray(this);
        Graphics.Submit(cmd);
    }

    public void Dispose()
    {
        if (IsDisposed)
            return;
        IsDisposed = true;

        if (Graphics.Device == null || !ReferenceEquals(_ownerDevice, Graphics.Device))
            return;

        using var cmd = Graphics.GetCommandBuffer("GraphicsVertexArray.Dispose");
        cmd.EncodeDisposeVertexArray(this);
        Graphics.Submit(cmd);
    }

    public override string ToString()
    {
        return Handle.ToString();
    }
}
