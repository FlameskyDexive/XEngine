// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using Silk.NET.OpenGL;
using XEngine.Runtime.RHI;

namespace XEngine.Runtime.Backends.OpenGL;

public sealed unsafe partial class OpenGLGraphicsDevice
{
    // Render-thread owned. UI/window teardown submits a FIFO job and waits for its ack.
    private readonly List<ContextState> _contexts = new(4);
    private readonly OpenGLContainerLifetime _containerLifetime = new();
    private IWindowSurface? _renderSurface;
    private ContextState? _renderContext;

    private sealed class ContextState(IWindowSurface surface, OpenGLCommandExecutor executor)
    {
        internal readonly IWindowSurface Surface = surface;
        internal readonly OpenGLCommandExecutor Executor = executor;
    }

    private static bool SameContext(IWindowSurface? a, IWindowSurface? b) =>
        ReferenceEquals(a, b) || (a is SilkWindowSurface sa && b is SilkWindowSurface sb
            && ReferenceEquals(sa.Window.GLContext, sb.Window.GLContext));

    private void InitializeContextPolicy()
    {
        GL gl = _gl!;
        if ((PendingDebug || _options.Debug || _options.EnableValidation) && OperatingSystem.IsWindows())
        {
            gl.DebugMessageCallback(DebugCallback, null);
            gl.Enable(EnableCap.DebugOutput);
            gl.Enable(EnableCap.DebugOutputSynchronous);
        }
        gl.Enable(EnableCap.LineSmooth);
        gl.Enable(EnableCap.TextureCubeMapSeamless);
        gl.Enable((EnableCap)0x8DB9); // FRAMEBUFFER_SRGB, same policy on every native window
    }

    private void ActivateContext(IWindowSurface target)
    {
        bool switched = !SameContext(_renderSurface, target);
        if (switched)
        {
            // One FIFO orders CPU submission; the fence orders the distinct native
            // GPU streams. Keep a single handoff, with no retained per-frame sync list.
            IWindowSurface? previous = _renderSurface;
            nint fence = 0;
            if (previous != null)
            {
                fence = _gl!.FenceSync(SyncCondition.SyncGpuCommandsComplete, 0u);
                if (fence == 0) throw new InvalidOperationException("OpenGL context handoff fence creation failed.");
                _gl.Flush();
                previous.ClearCurrent();
                _renderSurface = null;
            }
            try
            {
                target.MakeCurrent();
                _renderSurface = target;
                if (fence != 0) _gl!.WaitSync(fence, 0u, ulong.MaxValue);
            }
            catch
            {
                try
                {
                    _renderSurface?.ClearCurrent();
                    _renderSurface = null;
                    previous?.MakeCurrent();
                    _renderSurface = previous;
                    if (previous != null) _renderContext?.Executor.ResumeContext();
                }
                catch { _renderSurface = null; _renderContext = null; }
                throw;
            }
            finally { if (fence != 0 && _renderSurface != null) _gl!.DeleteSync(fence); }
        }

        ContextState? context = null;
        for (int i = 0; i < _contexts.Count; i++)
            if (SameContext(_contexts[i].Surface, target)) { context = _contexts[i]; break; }
        if (context == null)
        {
            InitializeContextPolicy();
            context = new ContextState(target, new OpenGLCommandExecutor(_gl!,
                DeleteFramebufferAcrossContexts, DeleteVertexArrayAcrossContexts, _containerLifetime));
            _contexts.Add(context);
            switched = true;
        }
        if (!ReferenceEquals(_renderContext, context)) switched = true;
        _renderContext = context;
        if (switched) context.Executor.ResumeContext();
        if (SameContext(context.Surface, _surface)) TryInitializeTimestampQueries();
    }

    private void DeleteFramebufferAcrossContexts(GraphicsFrameBuffer resource)
    {
        IWindowSurface restore = _renderSurface!;
        try
        {
            for (int i = 0; i < _contexts.Count; i++)
            {
                ContextState context = _contexts[i];
                if (!context.Executor.HasFramebuffer(resource)) continue;
                ActivateContext(context.Surface);
                context.Executor.DeleteLocalFramebuffer(resource);
            }
        }
        finally { ActivateContext(restore); }
    }

    private void DeleteVertexArrayAcrossContexts(GraphicsVertexArray resource)
    {
        IWindowSurface restore = _renderSurface!;
        try
        {
            for (int i = 0; i < _contexts.Count; i++)
            {
                ContextState context = _contexts[i];
                if (!context.Executor.HasVertexArray(resource)) continue;
                ActivateContext(context.Surface);
                context.Executor.DeleteLocalVertexArray(resource);
            }
        }
        finally { ActivateContext(restore); }
    }

    private void RetireContext(IWindowSurface surface)
    {
        // Unregistering the primary surface does not transfer ownership of the
        // device's root/share context. It stays alive until device shutdown.
        if (SameContext(surface, _surface)) return;
        for (int i = 0; i < _contexts.Count; i++)
        {
            ContextState context = _contexts[i];
            if (!SameContext(context.Surface, surface)) continue;
            ActivateContext(context.Surface);
            context.Executor.Dispose();
            ActivateContext(_surface!);
            _contexts.RemoveAt(i);
            return;
        }
    }

    private void DisposeContexts()
    {
        for (int i = _contexts.Count - 1; i >= 0; i--)
        {
            ContextState context = _contexts[i];
            try
            {
                ActivateContext(context.Surface);
                context.Executor.Dispose();
            }
            catch (Exception ex) { Debug.LogError($"OpenGL context cleanup failed: {ex}"); }
        }
        if (_gl != null && _surface != null)
        {
            ActivateContext(_surface);
            if (_timestampQueriesReady) _gl.DeleteQueries(_timestampQueries.AsSpan());
        }
        _contexts.Clear();
        _renderContext = null;
        _timestampQueriesReady = false;
    }
}
