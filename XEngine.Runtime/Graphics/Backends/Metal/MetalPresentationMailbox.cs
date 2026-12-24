// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Threading;
using System.Threading.Tasks;

using XEngine.Runtime.Backends.Metal.Native;

namespace XEngine.Runtime.Backends.Metal;

/// <summary>
/// macOS can block nextDrawable for a display interval even with display sync off.
/// Keep one pending image and let a worker present the newest one when a drawable
/// is available. The last frame is delivered even if the editor goes idle.
/// </summary>
internal sealed class MetalPresentationMailbox : IDisposable
{
    private readonly object _gate = new();
    private readonly nint _queue;
    private nint _layer;
    private long _presentedFrames;
    private nint _pendingTexture;
    private nint _lastPresent;
    private Task? _worker;

    public int Width { get; }
    public int Height { get; }
    public nint RenderTexture { get; private set; }
    public long PresentedFrames => Interlocked.Read(ref _presentedFrames);

    public MetalPresentationMailbox(nint device, nint queue, nint layer, int width, int height)
    {
        _queue = queue;
        _layer = MetalNative.Retain(layer);
        Width = width;
        Height = height;
        RenderTexture = CreateTexture(device);
        _pendingTexture = CreateTexture(device);
        if (RenderTexture == 0 || _pendingTexture == 0)
        {
            Dispose();
            throw new InvalidOperationException("Could not allocate Metal presentation textures.");
        }
    }

    private nint CreateTexture(nint device) => MetalNative.NewTexture2D(device,
        MetalGraphicsDevice.DrawableFormat, (uint)Width, (uint)Height, false,
        MTLTextureUsage.RenderTarget, MTLStorageMode.Private);

    // Only the render thread calls Publish, Drain and Dispose. The worker never
    // touches the device lock or the window and only holds _gate to submit a blit.
    public void Publish()
    {
        lock (_gate)
        {
            if (_worker is { IsFaulted: true }) _worker.GetAwaiter().GetResult();
            (_pendingTexture, RenderTexture) = (RenderTexture, _pendingTexture);
            _worker ??= Task.Run(Present);
        }
    }

    private void Present()
    {
        using var pool = MetalNative.CreateAutoreleasePool();
        nint drawable = MetalNative.NextDrawable(_layer);

        lock (_gate)
        {
            // A minimized or occluded layer may time out. Retry on the next frame.
            if (drawable == 0)
            {
                _worker = null;
                return;
            }

            // The draw and the copy use the same ordered Metal queue. Commit before
            // handing this texture back to the renderer so it is safe to reuse.
            nint command = MetalNative.NewCommandBuffer(_queue);
            if (command == 0)
                throw new InvalidOperationException("MTLCommandQueue commandBuffer returned nil.");
            nint blit = MetalNative.BlitCommandEncoder(command);
            if (blit == 0)
                throw new InvalidOperationException("Metal presentation blit encoder returned nil.");
            MetalNative.CopyTextureToTexture(blit, _pendingTexture, MetalNative.DrawableTexture(drawable),
                (uint)Width, (uint)Height);
            MetalNative.EndEncoding(blit);
            MetalNative.PresentDrawable(command, drawable);
            MetalNative.Commit(command);
            MetalNative.Release(_lastPresent);
            _lastPresent = MetalNative.Retain(command);
            Interlocked.Increment(ref _presentedFrames);
            _worker = null;
        }
    }

    public void Drain()
    {
        Task? worker;
        lock (_gate) worker = _worker;
        try { worker?.GetAwaiter().GetResult(); }
        finally
        {
            if (_lastPresent != 0)
            {
                MetalNative.WaitUntilCompleted(_lastPresent);
                MetalNative.Release(_lastPresent);
                _lastPresent = 0;
            }
        }
    }

    public void Dispose()
    {
        try { Drain(); }
        finally
        {
            MetalNative.Release(RenderTexture);
            MetalNative.Release(_pendingTexture);
            MetalNative.Release(_layer);
            RenderTexture = _pendingTexture = _layer = 0;
        }
    }
}
