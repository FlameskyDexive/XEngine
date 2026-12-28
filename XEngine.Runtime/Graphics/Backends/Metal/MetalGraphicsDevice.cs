// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

using XEngine.Runtime.Backends.Metal.Native;
using XEngine.Runtime.RHI;

namespace XEngine.Runtime.Backends.Metal;

/// <summary>
/// Metal <see cref="IGraphicsDevice"/>. M1 owns device/queue/drawable/fence. M2 owns
/// buffer / texture / sampler resources and blit mipgen. M3 owns format mapping, explicit
/// bind-points, and the <see cref="GraphicsPipelineKey"/> + attachment-format PSO cache.
/// M4 owns opcode translation and render-pass recombination.
/// </summary>
public sealed partial class MetalGraphicsDevice : IGraphicsDevice, IPipelineWarmer, IPresentationSurfaceLifecycle, IQueuedCommandBatch
{
    void IPipelineWarmer.Warmup(PipelineWarmup job)
    {
        lock (_gate)
        {
            if (!VertexArrays.ContainsKey(job.Vao.Handle)) return;
            using var pool = MetalNative.CreateAutoreleasePool();
            var color = ScratchTexture != 0 ? MTLPixelFormat.BGRA8Unorm : DrawableFormat;
            var depth = MTLPixelFormat.Invalid;
            if (job.Target != null)
            {
                if (!Framebuffers.TryGetValue(job.Target.Handle, out var fb)) return;
                color = fb.ColorHandles.Length > 0 && Textures.TryGetValue(fb.ColorHandles[0], out var c)
                    ? c.Format : MTLPixelFormat.Invalid;
                if (fb.DepthHandle != 0 && Textures.TryGetValue(fb.DepthHandle, out var d)) depth = d.Format;
            }
            var (vertex, fragment) = GetOrCreateShaderFunctions_NoLock(job.Shader);
            if (vertex == 0 || fragment == 0) return;
            var descriptor = GetOrCreateVertexDescriptor_NoLock(job.Vao.Format, job.Vao.InstanceFormat,
                job.Shader.Bytecode?.VertexInputLayout, job.Shader.Id);
            GetOrCreateGraphicsPipeline_NoLock(job.Key(), vertex, fragment,
                new MetalRenderTargetFormats(color, depth), descriptor);
            GetOrCreateDepthStencilState_NoLock(job.Raster);
        }
    }

    // The final blit and editor UI write linear RGB. Only window drawables encode it for display.
    internal const MTLPixelFormat DrawableFormat = MTLPixelFormat.BGRA8UnormSrgb;

    private readonly object _gate = new();
    private readonly PresentationSurfaceRegistry _surfaces = new();
    private readonly Dictionary<PresentationSurfaceId, LayerState> _layers = new();

    private sealed class LayerState
    {
        public readonly nint Layer;
        private readonly IWindowSurface _window;
        private bool? _vsync;
        private int _width, _height;

        public LayerState(IWindowSurface window, nint layer, nint device)
        {
            _window = window;
            Layer = layer;
            MetalNative.SetLayerDevice(layer, device);
            MetalNative.SetLayerPixelFormat(layer, DrawableFormat);
            ApplyVSync(VSync);
        }

        public bool VSync => !OperatingSystem.IsMacOS() || _window.VSync;

        public void Prepare(int width, int height, bool vsync)
        {
            ApplyVSync(vsync);
            if (_width != width || _height != height)
            {
                MetalNative.SetLayerDrawableSize(Layer, width, height);
                _width = width;
                _height = height;
            }
        }

        private void ApplyVSync(bool enabled)
        {
            // iOS paces presentation through CADisplayLink and has no displaySyncEnabled.
            if (!OperatingSystem.IsMacOS()) return;
            if (_vsync == enabled) return;
            MetalNative.SetDisplaySyncEnabled(Layer, enabled);
            _vsync = enabled;
        }
    }

    private PresentationSurfaceId _primarySurface;
    private PresentationSurfaceId _activeSurface;
    private nint _device;
    private nint _queue;
    private nint _metalLayer;
    private nint _scratchTexture;
    private nint _currentDrawable;
    private MetalPresentationMailbox? _mailbox;
    private bool _initialized;
    private bool _shutdown;
    private bool _frameBegun;
    private int _scratchWidth = 64;
    private int _scratchHeight = 64;
    private int _frameWidth, _frameHeight;
    private ulong _submittedFence;
    private ulong _completedFence;
    private ulong _lastFrameFence;
    private ulong _previousFrameFence;
    private nint _batch;
    private int _batchCount;
    private const int MaxBatchCommands = 32;
    private readonly Queue<(ulong Fence, nint Command)> _pending = new();
    private readonly Queue<(ulong Fence, nint Object)> _retiredNativeObjects = new();
    // Match a full desktop atlas stripe / default upload budget. A 2 MiB
    // page forced a temporary texture allocation for each 4 MiB clear.
    private static readonly int UploadPageBytes = (OperatingSystem.IsMacOS() ? 4 : 2) * 1024 * 1024;
    private struct UploadPage
    {
        public nint Buffer;
        public int Used;
        public ulong LastFence;
    }
    private readonly UploadPage[] _uploadPages = new UploadPage[4];
    private GraphicsDeviceCapabilities _capabilities = new() { BackendName = "Metal" };
    private uint _nextHandle = 1;
    private MetalCommandTranslator? _translator;
    private bool _supportsAstc;
    private readonly Dictionary<MetalGraphicsPipelineKey, nint> _graphicsPipelines = new();
    private readonly Dictionary<(MTLCompareFunction CompareFunction, bool DepthWriteEnabled), nint> _depthStencilStates = new();
    private readonly Dictionary<int, (nint Vertex, nint Fragment)> _shaderFunctions = new();
    private readonly Dictionary<int, nint> _computeFunctions = new();
    private readonly Dictionary<int, nint> _computePipelines = new();
    private readonly Dictionary<(int VertexLayoutId, int InstanceLayoutId, int ShaderVariantId), nint> _vertexDescriptors = new();
    private int _pipelineCacheHitCount;
    private int _pipelineCreateCount;

    internal Dictionary<uint, MetalBufferResource> Buffers { get; } = new();
    internal Dictionary<uint, MetalTextureResource> Textures { get; } = new();
    // Sampler-only state shared by the cookie atlas, GI and image-based lighting.
    internal MetalTextureResource LinearClampSampler { get; } = new()
    {
        WrapS = TextureWrap.ClampToEdge,
        WrapT = TextureWrap.ClampToEdge,
        WrapR = TextureWrap.ClampToEdge,
        MinFilter = TextureMin.LinearMipmapLinear,
    };
    internal Dictionary<uint, MetalVertexArrayResource> VertexArrays { get; } = new();
    internal Dictionary<uint, MetalFramebufferResource> Framebuffers { get; } = new();
    internal Dictionary<uint, MetalAccelerationStructureResource> AccelerationStructures { get; } = new();
    internal int ScratchWidth => _activeSurface.IsValid ? _frameWidth : _scratchWidth;
    internal int ScratchHeight => _activeSurface.IsValid ? _frameHeight : _scratchHeight;

    public MetalGraphicsDevice(GraphicsDeviceOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (!MetalAvailability.IsAppleMetalHost)
        {
            throw new PlatformNotSupportedException(
                "Metal requires iOS or macOS. The I0 binding is objc_msgSend P/Invoke; this OS has no Metal.framework.");
        }

        try
        {
            _device = MetalNative.CreateSystemDefaultDevice();
            if (_device == 0)
            {
                throw new InvalidOperationException(
                    "MTLCreateSystemDefaultDevice returned nil. Metal is unavailable on this machine.");
            }

            _queue = MetalNative.NewCommandQueue(_device);
            if (_queue == 0)
            {
                throw new InvalidOperationException("MTLDevice newCommandQueue returned nil.");
            }

            string? name = MetalNative.GetDeviceName(_device);
            _supportsAstc = MetalNative.SupportsFamily(_device, MTLGPUFamily.Apple2);
            bool supportsRaytracing = MetalNative.SupportsRaytracing(_device);
            _capabilities = new GraphicsDeviceCapabilities
            {
                MaxTextureSize = 16384,
                MaxCubeMapTextureSize = 16384,
                MaxArrayTextureLayers = 2048,
                MaxFramebufferColorAttachments = 8,
                MaxFramesInFlight = 3,
                SupportsCompute = true,
                SupportsGeometryShader = false,
                SupportsStorageTextures = true,
                RayTracing = new RayTracingCapabilities
                {
                    Tier = supportsRaytracing ? RayTracingHardwareTier.InlineRayQuery : RayTracingHardwareTier.ComputeFallback,
                    SupportsComputeRayTracing = true,
                    MaxRayRecursionDepth = supportsRaytracing ? 1u : 0u,
                },
                BackendName = string.IsNullOrEmpty(name) ? "Metal" : $"Metal ({name})",
            };
            _translator = new MetalCommandTranslator(this);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            DisposeCore();
            throw new PlatformNotSupportedException(
                "Metal native libraries (libobjc / Metal.framework) are unavailable.",
                ex);
        }
        catch
        {
            DisposeCore();
            throw;
        }
    }

    public GraphicsBackend Backend => GraphicsBackend.Metal;
    public bool IsSwapchainSrgb => HasMetalLayer;
    public GraphicsDeviceCapabilities Capabilities => _capabilities;
    public bool IsInitialized => _initialized && !_shutdown;
    internal nint NativeDevice => _device;
    internal nint NativeQueue => _queue;
    internal nint ScratchTexture => _scratchTexture;
    internal long? MailboxPresentCount => System.Threading.Volatile.Read(ref _mailbox)?.PresentedFrames;
    internal nint WindowTexture => _currentDrawable != 0 ? MetalNative.DrawableTexture(_currentDrawable)
        : _activeSurface.IsValid ? _mailbox?.RenderTexture ?? 0 : 0;
    internal bool HasMetalLayer => _metalLayer != 0;
    internal bool SupportsAstc => _supportsAstc;

    internal uint AllocateHandle()
    {
        uint handle = _nextHandle++;
        if (handle == 0)
            handle = _nextHandle++;
        return handle;
    }

    /// <summary>
    /// Metal presents through a <c>CAMetalLayer*</c> when the surface provides one; a zero
    /// layer means headless (scratch-target) operation. There is deliberately no fallback to
    /// <see cref="IWindowSurface.NativeHandle"/>: a GLFW/Win32 handle is not a layer, and
    /// calling ObjC methods on it crashes <c>objc_msgSend</c>.
    /// </summary>
    internal static nint ResolveMetalLayer(IWindowSurface? surface) => surface?.MetalLayer ?? 0;

    public void Initialize(IWindowSurface? surface)
    {
        lock (_gate)
        {
            if (_shutdown)
                throw new ObjectDisposedException(nameof(MetalGraphicsDevice));
            if (_device == 0)
                throw new InvalidOperationException("Metal device was not created.");

            using var autoreleasePool = MetalNative.CreateAutoreleasePool();
            DrainCommands_NoLock();
            ReleaseFrameResources_NoLock();
            ReleaseScratch_NoLock();
            ClearSurfaces_NoLock();
            _metalLayer = ResolveMetalLayer(surface);

            if (_metalLayer != 0)
            {
                _primarySurface = _surfaces.Create(surface!);
                _layers.Add(_primarySurface, new LayerState(surface!, _metalLayer, _device));
                (int width, int height) = surface!.FramebufferSize;
                if (width > 0)
                    _scratchWidth = width;
                if (height > 0)
                    _scratchHeight = height;
                // The primary frame API cannot skip a frame. Keep a nonzero size
                // until the window reports its first usable framebuffer.
                if (width == 0 || height == 0)
                    _surfaces.Resize(_primarySurface, _scratchWidth, _scratchHeight);
            }
            else
            {
                EnsureScratch_NoLock();
            }

            _initialized = true;
            _frameBegun = false;
        }
    }

    public void Shutdown() => DisposeCore();

    // The editor presents secondary windows serially after the main frame.
    // Layers belong to their window views. Only the active drawable is retained.
    public bool TryGetPrimaryPresentationSurface(out PresentationSurfaceId surface)
    {
        lock (_gate)
        {
            surface = _primarySurface;
            return surface.IsValid;
        }
    }

    public PresentationSurfaceId CreatePresentationSurface(IWindowSurface surface)
    {
        ArgumentNullException.ThrowIfNull(surface);
        lock (_gate)
        {
            EnsureReady_NoLock();
            if (!_primarySurface.IsValid)
                throw new InvalidOperationException("Secondary Metal windows require a windowed device.");
            nint layer = ResolveMetalLayer(surface);
            if (layer == 0)
                throw new InvalidOperationException("A new Metal window needs its own CAMetalLayer.");
            foreach (var existing in _layers.Values)
                if (existing.Layer == layer)
                    throw new InvalidOperationException("A new Metal window needs its own CAMetalLayer.");
            PresentationSurfaceId id = _surfaces.Create(surface);
            _layers.Add(id, new LayerState(surface, layer, _device));
            return id;
        }
    }

    public bool DestroyPresentationSurface(PresentationSurfaceId surface)
    {
        lock (_gate)
        {
            if (surface == _primarySurface || !_surfaces.Destroy(surface)) return false;
            DrainCommands_NoLock();
            return _layers.Remove(surface);
        }
    }

    public bool ResizePresentationSurface(PresentationSurfaceId surface, int width, int height)
    {
        lock (_gate)
        {
            if (surface.IsValid && surface == _primarySurface)
            {
                Resize(width, height);
                return true;
            }
            return _surfaces.Resize(surface, width, height);
        }
    }

    public bool TryGetPresentationSurface(PresentationSurfaceId surface, out PresentationSurfaceInfo info)
    {
        lock (_gate) return _surfaces.TryGet(surface, out info);
    }

    private void ClearSurfaces_NoLock()
    {
        _surfaces.Clear();
        _layers.Clear();
        _mailbox?.Dispose();
        _mailbox = null;
        _primarySurface = _activeSurface = default;
        _metalLayer = 0;
    }

    public void BeginFrame()
    {
        lock (_gate)
        {
            EnsureReady_NoLock();
            if (_frameBegun)
                throw new InvalidOperationException("Metal BeginFrame was called while a frame is already in progress.");

            if (!_primarySurface.IsValid)
                _frameBegun = true; // Headless scratch target.
            else if (!BeginFrame(_primarySurface))
                throw new InvalidOperationException("Metal primary drawable is unavailable.");
        }
    }

    public bool BeginFrame(PresentationSurfaceId surface)
    {
        lock (_gate)
        {
            EnsureReady_NoLock();
            if (_frameBegun || !_surfaces.TryGet(surface, out var info) || !_surfaces.Begin(surface))
                return false;
            try
            {
                using var autoreleasePool = MetalNative.CreateAutoreleasePool();
                Retire_NoLock(0);
                LayerState state = _layers[surface];
                bool vsync = state.VSync;
                bool mailbox = surface == _primarySurface && !vsync;
                if (surface == _primarySurface && _mailbox != null &&
                    (!mailbox || _mailbox.Width != info.Width || _mailbox.Height != info.Height))
                {
                    _mailbox.Dispose();
                    _mailbox = null;
                }
                state.Prepare(info.Width, info.Height, vsync);
                if (mailbox)
                {
                    _mailbox ??= new MetalPresentationMailbox(_device, _queue, state.Layer, info.Width, info.Height);
                }
                else
                {
                    nint drawable = MetalNative.NextDrawable(state.Layer);
                    if (drawable == 0) return false;
                    _currentDrawable = MetalNative.Retain(drawable);
                }
                _activeSurface = surface;
                _frameWidth = info.Width;
                _frameHeight = info.Height;
                _frameBegun = true;
                return true;
            }
            finally
            {
                if (!_frameBegun) _surfaces.End(surface);
            }
        }
    }

    public bool EndFrame(PresentationSurfaceId surface)
    {
        lock (_gate)
        {
            if (!surface.IsValid || surface != _activeSurface) return false;
            EndFrame();
            return true;
        }
    }

    public void EndFrame()
    {
        lock (_gate)
        {
            EnsureReady_NoLock();
            if (!_frameBegun)
                throw new InvalidOperationException("Metal EndFrame was called without BeginFrame.");

            using var autoreleasePool = MetalNative.CreateAutoreleasePool();
            try
            {
                nint command = GetCommand_NoLock();
                bool pipeline = OperatingSystem.IsMacOS() && _activeSurface.IsValid;
                if (_currentDrawable != 0)
                    MetalNative.PresentDrawable(command, _currentDrawable);

                // The mailbox copies the newest completed submission on this same queue.
                // Allow one extra GPU frame of slack here, bounded to three in flight.
                // Direct drawables keep their old latency, scratch and mobile stay synchronous.
                bool mailbox = pipeline && _activeSurface == _primarySurface && _mailbox != null;
                ulong waitThrough = !pipeline ? _submittedFence + 1
                    : mailbox ? _previousFrameFence : _lastFrameFence;
                Commit_NoLock(command, waitThrough);
                _previousFrameFence = _lastFrameFence;
                _lastFrameFence = _submittedFence;
                if (_activeSurface == _primarySurface) _mailbox?.Publish();
            }
            finally
            {
                ReleaseFrameResources_NoLock();
                if (_activeSurface.IsValid) _surfaces.End(_activeSurface);
                _activeSurface = default;
                _frameBegun = false;
            }
        }
    }

    public void Resize(int width, int height)
    {
        if (width <= 0 || height <= 0)
            return;

        lock (_gate)
        {
            using var autoreleasePool = MetalNative.CreateAutoreleasePool();
            _scratchWidth = width;
            _scratchHeight = height;
            if (_initialized && _metalLayer == 0)
            {
                ReleaseScratch_NoLock();
                EnsureScratch_NoLock();
            }
            else if (_metalLayer != 0)
            {
                _surfaces.Resize(_primarySurface, width, height);
            }
        }
    }

    bool IQueuedCommandBatch.CanBatchOutsideFrame => OperatingSystem.IsMacOS() && !_frameBegun;

    void IQueuedCommandBatch.ExecuteBeforeNext(CommandBuffer command)
        => Execute(command, wait: false, followedBySubmit: true);

    public void Execute(CommandBuffer commandBuffer, bool wait)
        => Execute(commandBuffer, wait, followedBySubmit: false);

    private void Execute(CommandBuffer commandBuffer, bool wait, bool followedBySubmit)
    {
        ArgumentNullException.ThrowIfNull(commandBuffer);
        if (commandBuffer._inPool)
            throw new InvalidOperationException("CommandBuffer has already been submitted (it's in the pool).");

        commandBuffer._submitted = true;
        commandBuffer._ownerReleased = true;
        try
        {
            lock (_gate)
            {
                EnsureReady_NoLock();
                if (commandBuffer.PresentationSurface.IsValid && commandBuffer.PresentationSurface != _activeSurface)
                    throw new InvalidOperationException("Metal submission targets an inactive window.");
                using var autoreleasePool = MetalNative.CreateAutoreleasePool();
                nint native = GetCommand_NoLock();
                try
                {
                    _translator!.Translate(native, commandBuffer);
                }
                catch
                {
                    // Never submit a partially encoded frame after a translation error.
                    if (_batch != 0) MetalNative.Release(_batch);
                    _batch = 0;
                    _batchCount = 0;
                    throw;
                }
                _translator.DrainRetiredNativeObjects(_submittedFence + 1, _retiredNativeObjects);
                // getBytes is a host-side copy and requires completed GPU writes.
                bool readback = _translator.HasPendingReadbacks;
                // Translate ends every encoder. Small asynchronous submissions can
                // share one ordered native command buffer until a real sync boundary.
                if (!wait && !readback && (_frameBegun || followedBySubmit) && OperatingSystem.IsMacOS()
                    && ++_batchCount < MaxBatchCommands)
                {
                    if (_batch == 0) _batch = MetalNative.Retain(native);
                    return;
                }
                Commit_NoLock(native, wait || readback ? _submittedFence + 1 : 0);
                if (readback)
                    _translator.FlushPendingReadbacks_NoLock();
            }
        }
        finally
        {
            CommandBufferPool.Return(commandBuffer);
        }
    }

    public void WaitIdle()
    {
        lock (_gate)
        {
            EnsureReady_NoLock();
            _mailbox?.Drain();
            DrainCommands_NoLock();
        }
    }

    public ulong GetFenceValue()
    {
        lock (_gate)
        {
            Retire_NoLock(0);
            return _completedFence;
        }
    }

    public void WaitFence(ulong fenceValue)
    {
        lock (_gate)
        {
            EnsureReady_NoLock();
            if (_batch != 0 && fenceValue > _submittedFence)
                Commit_NoLock(_batch, fenceValue);
            else
                Retire_NoLock(fenceValue);
        }
    }

    public void Dispose() => DisposeCore();

    internal byte[] ReadBuffer(MetalBufferResource resource, ulong offset, int length)
    {
        lock (_gate)
        {
            EnsureReady_NoLock();
            DrainCommands_NoLock();
            if (resource.Buffer == 0)
                throw new InvalidOperationException("Metal buffer has been released.");
            nint contents = MetalNative.BufferContents(resource.Buffer);
            if (contents == 0)
                throw new InvalidOperationException("MTLBuffer contents returned null.");
            byte[] destination = new byte[length];
            Marshal.Copy(contents + (nint)offset, destination, 0, length);
            return destination;
        }
    }

    internal byte[] ReadTexture2D(MetalTextureResource resource, uint mip)
    {
        lock (_gate)
        {
            EnsureReady_NoLock();
            DrainCommands_NoLock();
            if (resource.Texture == 0)
                throw new InvalidOperationException("Metal texture has been released.");
            uint width = Math.Max(1u, resource.Width >> (int)mip);
            uint height = Math.Max(1u, resource.Height >> (int)mip);
            int bpp = MetalFormats.BytesPerPixel(resource.EngineFormat);
            int row = checked((int)(width * (uint)bpp));
            byte[] destination = new byte[checked(row * (int)height)];
            unsafe
            {
                fixed (byte* dest = destination)
                {
                    MetalNative.GetBytes(
                        resource.Texture,
                        mip,
                        0,
                        0,
                        width,
                        height,
                        (nint)dest,
                        (nuint)row);
                }
            }
            return destination;
        }
    }

    /// <summary>Read back one cube face (<paramref name="face"/> 0..5 = +X, -X, +Y, -Y, +Z, -Z).</summary>
    internal byte[] ReadTextureCubeFace(MetalTextureResource resource, int face, int mip)
    {
        lock (_gate)
        {
            EnsureReady_NoLock();
            DrainCommands_NoLock();
            if (resource.Texture == 0)
                throw new InvalidOperationException("Metal texture has been released.");
            uint level = (uint)Math.Max(0, mip);
            uint width = Math.Max(1u, resource.Width >> (int)level);
            uint height = Math.Max(1u, resource.Height >> (int)level);
            int bpp = MetalFormats.BytesPerPixel(resource.EngineFormat);
            int row = checked((int)(width * (uint)bpp));
            byte[] destination = new byte[checked(row * (int)height)];
            unsafe
            {
                fixed (byte* dest = destination)
                {
                    MetalNative.GetBytesCube(
                        resource.Texture,
                        (uint)Math.Max(0, face),
                        level,
                        width,
                        height,
                        (nint)dest,
                        (nuint)row);
                }
            }
            return destination;
        }
    }

    // The translator runs under _gate. Append into unused ranges even while older
    // copies are in flight, but only rewind a page once its last reader has retired.
    // Saturation and oversized updates fall back to a one-shot upload, never a wait.
    internal bool TryReserveUpload(int bytes, out nint buffer, out int offset)
    {
        buffer = 0;
        offset = 0;
        if (bytes > UploadPageBytes) return false;
        foreach (ref var page in _uploadPages.AsSpan())
        {
            if (page.LastFence <= _completedFence) page.Used = 0;
            if (bytes > UploadPageBytes - page.Used) continue;
            if (page.Buffer == 0)
            {
                page.Buffer = MetalNative.NewBuffer(_device, (nuint)UploadPageBytes, 0);
                if (page.Buffer == 0) return false;
            }
            buffer = page.Buffer;
            offset = page.Used;
            page.Used += bytes;
            page.LastFence = _submittedFence + 1;
            return true;
        }
        return false;
    }

    private void DrainCommands_NoLock()
    {
        if (_batch != 0)
            Commit_NoLock(_batch, _submittedFence + 1);
        else
            Retire_NoLock(_submittedFence);
    }

    private nint GetCommand_NoLock()
    {
        if (_batch != 0) return _batch;
        nint command = MetalNative.NewCommandBuffer(_queue);
        if (command == 0)
            throw new InvalidOperationException("MTLCommandQueue commandBuffer returned nil.");
        return command;
    }

    private void Commit_NoLock(nint command, ulong waitThrough)
    {
        MetalNative.Commit(command);
        // Transfer the batch's retain to the retirement queue. Single-use commands
        // are autoreleased and need a retain of their own.
        _pending.Enqueue((++_submittedFence, _batch != 0 ? _batch : MetalNative.Retain(command)));
        _batch = 0;
        _batchCount = 0;
        Retire_NoLock(waitThrough);
    }

    private void Retire_NoLock(ulong waitThrough)
    {
        while (_pending.TryPeek(out var next))
        {
            var status = MetalNative.GetCommandBufferStatus(next.Command);
            if (status < MTLCommandBufferStatus.Completed)
            {
                if (next.Fence > waitThrough) break;
                MetalNative.WaitUntilCompleted(next.Command);
            }
            _pending.Dequeue();
            _completedFence = next.Fence;
            MetalNative.Release(next.Command);
        }
        while (_retiredNativeObjects.TryPeek(out var retired) && retired.Fence <= _completedFence)
        {
            _retiredNativeObjects.Dequeue();
            if (retired.Object != 0)
                MetalNative.Release(retired.Object);
        }
    }

    private void EnsureScratch_NoLock()
    {
        if (_scratchTexture != 0)
            return;
        _scratchTexture = MetalNative.NewScratchTexture(_device, _scratchWidth, _scratchHeight);
        if (_scratchTexture == 0)
        {
            throw new InvalidOperationException(
                "Failed to create a headless Metal scratch texture (MTLTextureDescriptor / newTextureWithDescriptor).");
        }
    }

    private void EnsureReady_NoLock()
    {
        if (_shutdown)
            throw new ObjectDisposedException(nameof(MetalGraphicsDevice));
        if (!_initialized)
            throw new InvalidOperationException("MetalGraphicsDevice has not been initialized.");
        if (_device == 0 || _queue == 0)
            throw new InvalidOperationException("Metal device or queue is nil.");
    }

    private void ReleaseFrameResources_NoLock()
    {
        if (_currentDrawable != 0)
        {
            MetalNative.Release(_currentDrawable);
            _currentDrawable = 0;
        }
    }

    private void ReleaseScratch_NoLock()
    {
        if (_scratchTexture != 0)
        {
            MetalNative.Release(_scratchTexture);
            _scratchTexture = 0;
        }
    }

    private void DisposeCore()
    {
        lock (_gate)
        {
            if (_shutdown)
                return;
            DrainCommands_NoLock();
            _shutdown = true;
            _initialized = false;
            _frameBegun = false;
            foreach (var page in _uploadPages)
                if (page.Buffer != 0) MetalNative.Release(page.Buffer);
            foreach (MetalBufferResource buffer in Buffers.Values)
                buffer.Release();
            Buffers.Clear();
            foreach (MetalAccelerationStructureResource accel in AccelerationStructures.Values)
                accel.Dispose();
            AccelerationStructures.Clear();
            while (_retiredNativeObjects.Count > 0)
            {
                nint obj = _retiredNativeObjects.Dequeue().Object;
                if (obj != 0)
                    MetalNative.Release(obj);
            }
            foreach (MetalTextureResource texture in Textures.Values)
                texture.Release();
            Textures.Clear();
            LinearClampSampler.ReleaseSampler();
            VertexArrays.Clear();
            Framebuffers.Clear();
            ReleasePipelines_NoLock();
            foreach (nint pipeline in _computePipelines.Values)
                MetalNative.Release(pipeline);
            _computePipelines.Clear();
            ReleaseDepthStencilStates_NoLock();
            foreach ((nint vertex, nint fragment) in _shaderFunctions.Values)
            {
                if (vertex != 0)
                    MetalNative.Release(vertex);
                if (fragment != 0)
                    MetalNative.Release(fragment);
            }
            _shaderFunctions.Clear();
            foreach (nint function in _computeFunctions.Values)
            {
                if (function != 0)
                    MetalNative.Release(function);
            }
            _computeFunctions.Clear();
            foreach (nint descriptor in _vertexDescriptors.Values)
                MetalNative.Release(descriptor);
            _vertexDescriptors.Clear();
            _translator?.ReleaseMslFunctions();
            ReleaseFrameResources_NoLock();
            ClearSurfaces_NoLock();
            ReleaseScratch_NoLock();
            if (_queue != 0)
            {
                MetalNative.Release(_queue);
                _queue = 0;
            }
            if (_device != 0)
            {
                MetalNative.Release(_device);
                _device = 0;
            }
        }
    }
}
