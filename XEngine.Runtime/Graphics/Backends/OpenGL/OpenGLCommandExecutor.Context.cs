// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace XEngine.Runtime.Backends.OpenGL;

internal sealed partial class OpenGLCommandExecutor
{
    private readonly Action<GraphicsFrameBuffer>? _deleteFramebuffer;
    private readonly Action<GraphicsVertexArray>? _deleteVertexArray;
    private readonly Dictionary<GraphicsFrameBuffer, uint> _framebuffers = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<GraphicsVertexArray, uint> _vertexArrays = new(ReferenceEqualityComparer.Instance);
    private readonly OpenGLContainerLifetime _containerLifetime;

    // Called only after making this executor's native context current. Rebinding
    // also makes producer changes to shared attachments/buffers visible after WaitSync.
    internal void ResumeContext()
    {
        _gl.BindFramebuffer(Silk.NET.OpenGL.FramebufferTarget.DrawFramebuffer, _lastDrawFb);
        _gl.BindFramebuffer(Silk.NET.OpenGL.FramebufferTarget.ReadFramebuffer, _lastReadFb);
        _gl.BindVertexArray(_lastBoundVAO);
        // Shared program uniforms can change while this context is inactive.
        // Explicitly unbind before rebinding: Intel WGL otherwise retains the
        // old GPU uniform state when glUseProgram receives the same handle.
        _gl.UseProgram(0);
        GraphicsProgram.currentProgram = null;
        OpenGLProgramOperations.Use(_gl, _boundProgram);
        if (_rasterInitialized) _rasterStateApply.Apply(in _raster);
    }

    private uint GetFramebuffer(GraphicsFrameBuffer resource)
    {
        if (_framebuffers.TryGetValue(resource, out uint handle)) return handle;
        if (_containerLifetime.IsRetired(resource)) return ThrowRetiredContainer();
        return CreateLocalFramebuffer(resource);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private uint CreateLocalFramebuffer(GraphicsFrameBuffer resource)
    {
        uint handle;
        try { handle = OpenGLFramebufferOperations.Create(_gl, resource, _isWebGL2); }
        finally { _lastDrawFb = _lastReadFb = 0; } // also on incomplete-target failure
        _framebuffers.Add(resource, handle);
        // Legacy diagnostic handle only. Rendering always resolves through this map.
        if (resource.Handle == 0) resource.Handle = handle;
        return handle;
    }

    private uint GetVertexArray(GraphicsVertexArray resource)
    {
        if (_vertexArrays.TryGetValue(resource, out uint handle)) return handle;
        if (_containerLifetime.IsRetired(resource)) return ThrowRetiredContainer();
        return CreateLocalVertexArray(resource);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private uint CreateLocalVertexArray(GraphicsVertexArray resource)
    {
        uint handle;
        try { handle = OpenGLVertexArrayOperations.Create(_gl, resource); }
        finally { _lastBoundVAO = 0; }
        _vertexArrays.Add(resource, handle);
        if (resource.Handle == 0) resource.Handle = handle;
        return handle;
    }

    internal bool HasFramebuffer(GraphicsFrameBuffer resource) => _framebuffers.ContainsKey(resource);
    internal bool HasVertexArray(GraphicsVertexArray resource) => _vertexArrays.ContainsKey(resource);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static uint ThrowRetiredContainer() => throw new ObjectDisposedException(
        "OpenGL container", "A command referenced a container after its FIFO disposal.");

    internal void DeleteLocalFramebuffer(GraphicsFrameBuffer resource)
    {
        if (!_framebuffers.Remove(resource, out uint handle)) return;
        _gl.DeleteFramebuffer(handle);
        if (_lastDrawFb == handle) _lastDrawFb = 0;
        if (_lastReadFb == handle) _lastReadFb = 0;
        if (resource.Handle == handle) resource.Handle = 0;
    }

    internal void DeleteLocalVertexArray(GraphicsVertexArray resource)
    {
        if (!_vertexArrays.Remove(resource, out uint handle)) return;
        _gl.DeleteVertexArray(handle);
        if (_lastBoundVAO == handle) _lastBoundVAO = 0;
        if (resource.Handle == handle) resource.Handle = 0;
    }

    private void ReleaseContextContainers()
    {
        foreach (var entry in _framebuffers)
        {
            _gl.DeleteFramebuffer(entry.Value);
            if (entry.Key.Handle == entry.Value) entry.Key.Handle = 0;
        }
        foreach (var entry in _vertexArrays)
        {
            _gl.DeleteVertexArray(entry.Value);
            if (entry.Key.Handle == entry.Value) entry.Key.Handle = 0;
        }
        _framebuffers.Clear();
        _vertexArrays.Clear();
        _lastDrawFb = _lastReadFb = _lastBoundVAO = 0;
        _boundProgram = null;
        _boundProperties = _boundInstanceProperties = null;
        _boundShader = null;
        _pendingDirectTextures.Clear();
    }
}

// Retirement follows FIFO execution, not the CPU IsDisposed flag: an earlier
// queued create/draw remains valid even if its owner has already called Dispose.
// Weak keys avoid retaining every disposed resource for the life of the device.
internal sealed class OpenGLContainerLifetime
{
    private readonly ConditionalWeakTable<object, object> _retired = new();
    private static readonly object s_marker = new();
    internal bool IsRetired(object resource) => _retired.TryGetValue(resource, out _);
    internal void Retire(object resource) => _retired.TryAdd(resource, s_marker);
}
