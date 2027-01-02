// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;

using SharpGen.Runtime;

using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

using XEngine.Runtime.RHI;
using XEngine.Runtime.RHI.Shaders;

using static Vortice.Direct3D11.D3D11;
using static Vortice.DXGI.DXGI;

namespace XEngine.Runtime.Backends.D3D11;

/// <summary>
/// Direct3D 11 (Feature Level 11.0 / 11.1) <see cref="IGraphicsDevice"/> with multi-surface
/// DXGI flip-model presentation, cached pipeline state objects, GPU timestamp &amp; occlusion
/// queries, and per-submit command translation via <see cref="D3D11CommandTranslator"/>.
/// </summary>
public sealed unsafe class D3D11GraphicsDevice : IGraphicsDevice, IPresentationSurfaceLifecycle
{
    public const int MaxFramesInFlight = 2;
    private const int TimestampRingSize = 4;
    private const int MaxGpuCommandTimingsPerFrame = 32;
    private const uint FrameUniformRingBytes = 2 * 1024 * 1024;
    private const uint DynamicCbMaxSize = 65536;

    private readonly GraphicsDeviceOptions _options;
    private readonly object _gate = new();

    private IDXGIFactory2? _factory;
    private IDXGIAdapter1? _adapter;
    private bool _allowTearing;
    private ID3D11Device? _device;
    private ID3D11DeviceContext? _context;
    private ID3D11DeviceContext1? _context1;
    private FeatureLevel _featureLevel;
    private bool _supportsConstantBufferOffsetting;
    private bool _isWarp;

    // Persistent 2 MiB dynamic CB ring for D3D11.1 ConstantBufferOffsetting + MapNoOverwrite.
    private ID3D11Buffer? _uniformRingBuffer;
    private uint _uniformRingOffset;
    private uint _uniformRingGeneration;
    // Fallback size-bucketed dynamic CB pool for WDDM 1.1 drivers lacking CB offsetting.
    // Each bucket holds a per-frame growable list of buffers so distinct CB slots in the same
    // draw never clobber each other via WriteDiscard.
    private readonly Dictionary<uint, List<ID3D11Buffer>> _fallbackDynamicCbPools = new();
    private readonly Dictionary<uint, int> _fallbackDynamicCbCursors = new();

    // Timestamp query ring (disjoint + begin + end).
    private readonly ID3D11Query?[] _tsDisjoint = new ID3D11Query?[TimestampRingSize];
    private readonly ID3D11Query?[] _tsBegin = new ID3D11Query?[TimestampRingSize];
    private readonly ID3D11Query?[] _tsEnd = new ID3D11Query?[TimestampRingSize];
    private readonly ulong[] _tsFrameIds = new ulong[TimestampRingSize];
    private readonly bool[] _tsSubmitted = new bool[TimestampRingSize];
    private int _tsWriteSlot;
    private ulong _nextTimestampFrameId;
    private GpuTimestampFrame _lastGpuTimestampFrame;
    private bool _hasGpuTimestampFrame;
    private bool _timestampActive;
    private ID3D11Query?[,]? _tsCmdBegin;
    private ID3D11Query?[,]? _tsCmdEnd;
    private readonly int[] _tsCmdCounts = new int[TimestampRingSize];
    private readonly string?[,] _tsCmdNames = new string?[TimestampRingSize, MaxGpuCommandTimingsPerFrame];
    private readonly PresentationSurfaceId[] _tsCmdSurfaces = new PresentationSurfaceId[TimestampRingSize];
    private readonly GpuCommandTimingBuffer _gpuCommandTimings = new();

    // Occlusion queries (B7b).
    private readonly Stack<ID3D11Query> _freeOcclusionQueries = new();
    private readonly Dictionary<ulong, ID3D11Query> _activeOcclusionQueries = new();
    private readonly Dictionary<ulong, bool> _completedOcclusionResults = new();
    private readonly List<ulong> _occlusionPollKeys = new();

    // Headless 1x1 default render target (when Initialize(null) is used for tests/capture).
    private ID3D11Texture2D? _headlessRenderTarget;
    private ID3D11RenderTargetView? _headlessRtv;
    private ID3D11ShaderResourceView? _headlessSrv;

    // Multi-surface presentation state.
    private readonly PresentationSurfaceRegistry _presentationSurfaceRegistry = new();
    private readonly Dictionary<PresentationSurfaceId, D3D11PresentationSurfaceState> _presentationSurfaces = new();
    private PresentationSurfaceId _activePresentationSurface;
    private PresentationSurfaceId _primaryPresentationSurface;
    private D3D11PresentationSurfaceState? _activeSurfaceState;

    // Resource tables.
    private readonly Dictionary<uint, D3D11BufferResource> _buffers = new();
    private readonly Dictionary<uint, D3D11TextureResource> _textures = new();
    private readonly Dictionary<uint, D3D11FramebufferResource> _framebuffers = new();
    private readonly Dictionary<uint, D3D11VertexArrayResource> _vertexArrays = new();
    private readonly Dictionary<int, D3D11ShaderResource> _shaders = new();

    // Immutable D3D11 state-object caches.
    private readonly Dictionary<D3D11RasterizerKey, ID3D11RasterizerState> _rasterizerStates = new();
    private readonly Dictionary<D3D11DepthStencilKey, ID3D11DepthStencilState> _depthStencilStates = new();
    private readonly Dictionary<D3D11BlendKey, ID3D11BlendState> _blendStates = new();
    private readonly Dictionary<D3D11SamplerKey, ID3D11SamplerState> _samplerStates = new();
    private readonly Dictionary<D3D11InputLayoutKey, ID3D11InputLayout> _inputLayouts = new();
    private ID3D11SamplerState? _defaultLinearClampSampler;

    private D3D11BlitShader? _blitShader;
    private D3D11CommandTranslator? _translator;
    private GraphicsDeviceCapabilities _capabilities = new() { BackendName = "Direct3D 11" };
    private bool _initialized;
    private bool _shutdown;
    private bool _frameBegun;
    private bool _deviceLost;
    private ulong _fenceValue;
    private uint _nextHandle = 1;

    public D3D11GraphicsDevice(GraphicsDeviceOptions options)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Direct3D 11 is only available on Windows.");

        _options = options ?? throw new ArgumentNullException(nameof(options));

        try
        {
            Result factoryResult = CreateDXGIFactory1(out _factory);
            if (factoryResult.Failure || _factory == null)
                throw new InvalidOperationException($"Failed to create DXGI factory: {factoryResult}.");

            using (IDXGIFactory5? factory5 = _factory.QueryInterfaceOrNull<IDXGIFactory5>())
                _allowTearing = factory5 != null && factory5.PresentAllowTearing;

            _adapter = PickAdapter(_factory, _options.PreferredAdapterIndex);

            DeviceCreationFlags creationFlags = DeviceCreationFlags.BgraSupport;
            bool debug = _options.Debug || _options.EnableValidation;
            FeatureLevel[] levels = [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0];

            Result deviceResult = TryCreateDevice(_adapter, DriverType.Unknown, creationFlags, debug, levels);
            if (deviceResult.Failure || _device == null || _context == null)
            {
                // Fallback to WARP software rasterizer when no hardware FL 11_0 adapter exists
                // (for example remote sessions, VMs without GPU passthrough, or legacy drivers).
                _adapter?.Dispose();
                _adapter = null;
                deviceResult = TryCreateDevice(null, DriverType.Warp, creationFlags, debug, levels);
                if (deviceResult.Failure || _device == null || _context == null)
                    throw new InvalidOperationException($"Failed to create D3D11 device (hardware and WARP): {deviceResult}.");
                _isWarp = true;
            }

            _context1 = _context.QueryInterfaceOrNull<ID3D11DeviceContext1>();
            if (_context1 != null)
            {
                try
                {
                    FeatureDataD3D11Options opts = _device.CheckFeatureSupport<FeatureDataD3D11Options>(Vortice.Direct3D11.Feature.D3D11Options);
                    _supportsConstantBufferOffsetting = opts.ConstantBufferOffsetting && opts.MapNoOverwriteOnDynamicConstantBuffer;
                }
                catch
                {
                    _supportsConstantBufferOffsetting = false;
                }
            }
        }
        catch (Exception ex) when (ex is not PlatformNotSupportedException and not InvalidOperationException)
        {
            DisposeCore();
            throw new InvalidOperationException(
                "Failed to create Direct3D 11 device. D3D11 is unavailable on this machine.",
                ex);
        }
        catch (InvalidOperationException)
        {
            DisposeCore();
            throw;
        }
    }

    private Result TryCreateDevice(
        IDXGIAdapter1? adapter,
        DriverType driverType,
        DeviceCreationFlags baseFlags,
        bool tryDebug,
        FeatureLevel[] levels)
    {
        if (tryDebug)
        {
            Result debugRes = D3D11CreateDevice(
                adapter,
                adapter != null ? DriverType.Unknown : driverType,
                baseFlags | DeviceCreationFlags.Debug,
                levels,
                out _device,
                out _featureLevel,
                out _context);
            if (debugRes.Success && _device != null && _context != null)
                return debugRes;
            _context?.Dispose();
            _context = null;
            _device?.Dispose();
            _device = null;
        }

        return D3D11CreateDevice(
            adapter,
            adapter != null ? DriverType.Unknown : driverType,
            baseFlags,
            levels,
            out _device,
            out _featureLevel,
            out _context);
    }

    public GraphicsBackend Backend => GraphicsBackend.Direct3D11;
    public GraphicsDeviceCapabilities Capabilities => _capabilities;
    public bool IsInitialized => _initialized && !_shutdown;
    public bool IsDeviceLost => _deviceLost;
    public bool IsSwapchainSrgb => HasSwapchain;
    public bool SupportsOcclusionQueries => _initialized && !_shutdown;

    internal ID3D11Device Device => _device!;
    internal ID3D11DeviceContext Context => _context!;
    internal ID3D11DeviceContext1? Context1 => _context1;
    internal bool SupportsConstantBufferOffsetting => _supportsConstantBufferOffsetting;
    internal uint UniformRingGeneration => _uniformRingGeneration;
    internal bool HasSwapchain => _activeSurfaceState is { Swapchain: not null, BackBufferRtv: not null };
    internal ID3D11RenderTargetView CurrentRtv =>
        HasSwapchain
            ? _activeSurfaceState!.BackBufferRtv!
            : _headlessRtv ?? throw new InvalidOperationException("The D3D11 default render target is unavailable.");
    internal ID3D11ShaderResourceView GetCurrentRenderTargetSrvForRead(ID3D11DeviceContext context)
    {
        if (!HasSwapchain)
            return _headlessSrv ?? throw new InvalidOperationException("The D3D11 default render target SRV is unavailable.");

        D3D11PresentationSurfaceState state = _activeSurfaceState!;
        if (state.BackBufferSrgbCopy == null)
        {
            // DXGI flip-model swapchains expose R8G8B8A8_UNorm backbuffers, which allow an
            // R8G8B8A8_UNorm_SRgb RTV directly but reject sRGB SRVs with E_INVALIDARG. Mirror
            // via GPU CopyResource into a same-family R8G8B8A8_Typeless texture so backdrop reads
            // decode sRGB -> linear once, matching D3D12/Vulkan.
            state.BackBufferSrgbCopy = _device!.CreateTexture2D(new Texture2DDescription
            {
                Width = state.Width,
                Height = state.Height,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.R8G8B8A8_Typeless,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource,
            });
            state.BackBufferSrgbSrv = _device.CreateShaderResourceView(state.BackBufferSrgbCopy, new ShaderResourceViewDescription
            {
                Format = Format.R8G8B8A8_UNorm_SRgb,
                ViewDimension = ShaderResourceViewDimension.Texture2D,
                Texture2D = new Texture2DShaderResourceView { MostDetailedMip = 0, MipLevels = 1 },
            });
        }
        context.CopyResource(state.BackBufferSrgbCopy, state.BackBuffer!);
        return state.BackBufferSrgbSrv!;
    }
    internal ID3D11Texture2D CurrentRenderTargetTexture =>
        HasSwapchain
            ? _activeSurfaceState!.BackBuffer!
            : _headlessRenderTarget ?? throw new InvalidOperationException("The D3D11 default render target is unavailable.");
    internal uint CurrentRenderTargetWidth => HasSwapchain ? _activeSurfaceState!.Width : 1u;
    internal uint CurrentRenderTargetHeight => HasSwapchain ? _activeSurfaceState!.Height : 1u;
    internal ID3D11SamplerState DefaultLinearClampSampler => _defaultLinearClampSampler!;
    internal D3D11BlitShader BlitShader => _blitShader!;

    internal Dictionary<uint, D3D11BufferResource> Buffers => _buffers;
    internal Dictionary<uint, D3D11TextureResource> Textures => _textures;
    internal Dictionary<uint, D3D11FramebufferResource> Framebuffers => _framebuffers;
    internal Dictionary<uint, D3D11VertexArrayResource> VertexArrays => _vertexArrays;

    internal uint AllocateHandle() => Interlocked.Increment(ref _nextHandle) - 1;

    public void Initialize(IWindowSurface? surface)
    {
        if (_initialized)
            return;

        lock (_gate)
        {
            if (_initialized)
                return;

            _defaultLinearClampSampler = _device!.CreateSamplerState(SamplerDescription.LinearClamp);
            _blitShader = new D3D11BlitShader(_device);

            if (_supportsConstantBufferOffsetting)
            {
                _uniformRingBuffer = _device.CreateBuffer(new BufferDescription
                {
                    ByteWidth = FrameUniformRingBytes,
                    Usage = ResourceUsage.Dynamic,
                    BindFlags = BindFlags.ConstantBuffer,
                    CPUAccessFlags = CpuAccessFlags.Write,
                });
                _uniformRingOffset = 0;
            }

            CreateTimestampQueries();
            QueryCapabilities();

            if (surface != null)
            {
                D3D11PresentationSurfaceState state = CreatePresentationSurfaceState(surface);
                _primaryPresentationSurface = _presentationSurfaceRegistry.Create(surface);
                _presentationSurfaces.Add(_primaryPresentationSurface, state);
                _activePresentationSurface = _primaryPresentationSurface;
                _activeSurfaceState = state;
            }
            else
            {
                CreateHeadlessTarget();
            }

            _translator = new D3D11CommandTranslator(this);
            _initialized = true;
        }

        _translator.InitializeMissingBindingFallbacks();
    }

    public void Shutdown()
    {
        if (_shutdown)
            return;

        lock (_gate)
        {
            if (_shutdown)
                return;
            _shutdown = true;

            try { _context?.ClearState(); _context?.Flush(); } catch { }

            foreach (var kv in _buffers) kv.Value.Dispose();
            _buffers.Clear();
            foreach (var kv in _textures) kv.Value.Dispose();
            _textures.Clear();
            foreach (var kv in _framebuffers) kv.Value.Dispose();
            _framebuffers.Clear();
            _vertexArrays.Clear();
            foreach (var kv in _shaders) kv.Value.Dispose();
            _shaders.Clear();

            foreach (var kv in _rasterizerStates) kv.Value.Dispose();
            _rasterizerStates.Clear();
            foreach (var kv in _depthStencilStates) kv.Value.Dispose();
            _depthStencilStates.Clear();
            foreach (var kv in _blendStates) kv.Value.Dispose();
            _blendStates.Clear();
            foreach (var kv in _samplerStates) kv.Value.Dispose();
            _samplerStates.Clear();
            foreach (var kv in _inputLayouts) kv.Value.Dispose();
            _inputLayouts.Clear();

            _defaultLinearClampSampler?.Dispose();
            _defaultLinearClampSampler = null;
            _blitShader?.Dispose();
            _blitShader = null;

            _uniformRingBuffer?.Dispose();
            _uniformRingBuffer = null;
            foreach (var kv in _fallbackDynamicCbPools)
            {
                List<ID3D11Buffer> list = kv.Value;
                for (int i = 0; i < list.Count; i++)
                    list[i].Dispose();
            }
            _fallbackDynamicCbPools.Clear();
            _fallbackDynamicCbCursors.Clear();

            for (int i = 0; i < TimestampRingSize; i++)
            {
                _tsDisjoint[i]?.Dispose(); _tsDisjoint[i] = null;
                _tsBegin[i]?.Dispose(); _tsBegin[i] = null;
                _tsEnd[i]?.Dispose(); _tsEnd[i] = null;
                if (_tsCmdBegin != null && _tsCmdEnd != null)
                {
                    for (int s = 0; s < MaxGpuCommandTimingsPerFrame; s++)
                    {
                        _tsCmdBegin[i, s]?.Dispose(); _tsCmdBegin[i, s] = null;
                        _tsCmdEnd[i, s]?.Dispose(); _tsCmdEnd[i, s] = null;
                    }
                }
            }
            _tsCmdBegin = null;
            _tsCmdEnd = null;

            foreach (var kv in _activeOcclusionQueries) kv.Value.Dispose();
            _activeOcclusionQueries.Clear();
            while (_freeOcclusionQueries.Count > 0)
                _freeOcclusionQueries.Pop().Dispose();
            _completedOcclusionResults.Clear();

            foreach (var kv in _presentationSurfaces) kv.Value.Dispose();
            _presentationSurfaces.Clear();
            _presentationSurfaceRegistry.Clear();
            _activeSurfaceState = null;
            _activePresentationSurface = default;
            _primaryPresentationSurface = default;

            _headlessSrv?.Dispose(); _headlessSrv = null;
            _headlessRtv?.Dispose(); _headlessRtv = null;
            _headlessRenderTarget?.Dispose(); _headlessRenderTarget = null;

            DisposeCore();
            _initialized = false;
        }
    }

    public void Dispose() => Shutdown();

    public void BeginFrame()
    {
        EnsureInitialized();
        lock (_gate)
        {
            if (_primaryPresentationSurface.IsValid)
                ActivatePresentationSurface(_primaryPresentationSurface);
            BeginFrameLocked();
        }
    }

    public void EndFrame()
    {
        EnsureInitialized();
        lock (_gate)
            EndFrameLocked();
    }

    public void Resize(int width, int height)
    {
        if (!_initialized)
            return;
        lock (_gate)
        {
            if (_activeSurfaceState != null)
            {
                _activeSurfaceState.PendingResizeWidth = width;
                _activeSurfaceState.PendingResizeHeight = height;
            }
        }
    }

    public void Execute(CommandBuffer commandBuffer, bool wait)
    {
        ArgumentNullException.ThrowIfNull(commandBuffer);
        EnsureInitialized();

        try
        {
            lock (_gate)
            {
                if (_deviceLost)
                    return;

                int timingSlot = BeginGpuCommandTimingLocked(commandBuffer);
                _translator!.Translate(commandBuffer, _context!, preserveUniformArena: _frameBegun);
                EndGpuCommandTimingLocked(timingSlot);
                _fenceValue++;

                if (wait)
                    _context!.Flush();
            }
        }
        finally
        {
            CommandBufferPool.Return(commandBuffer);
        }
    }

    public void WaitIdle()
    {
        if (!_initialized || _shutdown)
            return;
        lock (_gate)
        {
            if (_deviceLost || _context == null || _device == null)
                return;
            _context.Flush();
            using ID3D11Query eventQuery = _device.CreateQuery(new QueryDescription(QueryType.Event));
            _context.End(eventQuery);
            int spins = 0;
            while (!_context.GetData(eventQuery, AsyncGetDataFlags.None, out int _))
            {
                if (CheckDeviceRemovedLocked())
                    break;
                if (++spins > 100)
                    Thread.Sleep(0);
            }
        }
    }

    public ulong GetFenceValue()
    {
        lock (_gate) return _fenceValue;
    }

    public void WaitFence(ulong value)
    {
        if (value == 0)
            return;
        WaitIdle();
    }

    public bool TryGetCompletedGpuTimestampFrame(out GpuTimestampFrame frame)
    {
        lock (_gate)
        {
            if (_hasGpuTimestampFrame)
            {
                frame = _lastGpuTimestampFrame;
                return true;
            }
            frame = default;
            return false;
        }
    }

    public bool SupportsGpuCommandTimings => _tsDisjoint[0] != null;
    public long DroppedGpuCommandTimings => _gpuCommandTimings.Dropped;
    public bool TryDequeueGpuCommandTiming(out GpuCommandTiming timing) => _gpuCommandTimings.TryRead(out timing);

    public bool TryCaptureMemorySnapshot(out RhiMemorySnapshot snapshot)
    {
        snapshot = default;
        if (!_initialized || _shutdown)
            return false;

        lock (_gate)
        {
            if (!_initialized || _shutdown)
                return false;

            var entries = new List<RhiResourceEntry>(_textures.Count + _buffers.Count);
            long texBytes = 0, bufBytes = 0;
            int texCount = 0, bufCount = 0;

            foreach (var kv in _textures)
            {
                D3D11TextureResource tex = kv.Value;
                long bytes = RhiMemoryHelper.EstimateImageBytes(
                    tex.EngineFormat, tex.Type, tex.Width, tex.Height, tex.Depth, tex.MipLevels, tex.SampleCount);
                texBytes += bytes;
                texCount++;
                entries.Add(new RhiResourceEntry(
                    kv.Key,
                    $"Texture #{kv.Key} ({tex.Type})",
                    RhiResourceCategory.Texture,
                    bytes,
                    (int)tex.Width, (int)tex.Height, (int)tex.Depth, (int)tex.MipLevels, (int)tex.SampleCount,
                    tex.EngineFormat.ToString()));
            }

            foreach (var kv in _buffers)
            {
                D3D11BufferResource buf = kv.Value;
                long bytes = buf.Size;
                bufBytes += bytes;
                bufCount++;
                entries.Add(new RhiResourceEntry(
                    kv.Key,
                    $"Buffer #{kv.Key} ({buf.Type})",
                    RhiResourceCategory.Buffer,
                    bytes,
                    0, 0, 0, 0, 1,
                    buf.Dynamic ? $"{buf.Type} (Dynamic)" : buf.Type.ToString()));
            }

            long budgetBytes = 0;
            long usageBytes = 0;
            string adapterName = _capabilities.BackendName;
            if (_adapter != null)
            {
                try
                {
                    adapterName = _adapter.Description1.Description;
                    using IDXGIAdapter3? adapter3 = _adapter.QueryInterfaceOrNull<IDXGIAdapter3>();
                    if (adapter3 != null)
                    {
                        QueryVideoMemoryInfo info = adapter3.QueryVideoMemoryInfo(0, MemorySegmentGroup.Local);
                        budgetBytes = (long)info.Budget;
                        usageBytes = (long)info.CurrentUsage;
                    }
                    else
                    {
                        budgetBytes = (long)_adapter.Description1.DedicatedVideoMemory;
                    }
                }
                catch { }
            }

            snapshot = new RhiMemorySnapshot(
                GraphicsBackend.Direct3D11,
                adapterName,
                texBytes + bufBytes,
                budgetBytes,
                usageBytes,
                texBytes,
                0,
                bufBytes,
                0,
                texCount,
                0,
                bufCount,
                _shaders.Count,
                0,
                entries.ToArray());
            return true;
        }
    }

    private int BeginGpuCommandTimingLocked(CommandBuffer buffer)
    {
        if (!buffer.CaptureGpuTiming || !_timestampActive || _device == null || _context == null)
            return -1;
        int slot = _tsCmdCounts[_tsWriteSlot];
        if (slot >= MaxGpuCommandTimingsPerFrame)
        {
            _gpuCommandTimings.RecordDropped(1);
            return -1;
        }
        _tsCmdBegin ??= new ID3D11Query?[TimestampRingSize, MaxGpuCommandTimingsPerFrame];
        _tsCmdEnd ??= new ID3D11Query?[TimestampRingSize, MaxGpuCommandTimingsPerFrame];
        _tsCmdBegin[_tsWriteSlot, slot] ??= _device.CreateQuery(new QueryDescription(QueryType.Timestamp));
        _tsCmdEnd[_tsWriteSlot, slot] ??= _device.CreateQuery(new QueryDescription(QueryType.Timestamp));
        _tsCmdCounts[_tsWriteSlot] = slot + 1;
        _tsCmdNames[_tsWriteSlot, slot] = buffer.Name ?? string.Empty;
        _context.End(_tsCmdBegin[_tsWriteSlot, slot]!);
        return slot;
    }

    private void EndGpuCommandTimingLocked(int slot)
    {
        if (slot < 0 || _context == null || _tsCmdEnd == null) return;
        ID3D11Query? endQuery = _tsCmdEnd[_tsWriteSlot, slot];
        if (endQuery != null)
            _context.End(endQuery);
    }

    public bool TryGetOcclusionQueryResult(ulong queryId, out bool visible)
    {
        lock (_gate)
        {
            if (_completedOcclusionResults.Remove(queryId, out visible))
                return true;
            if (_activeOcclusionQueries.TryGetValue(queryId, out ID3D11Query? query))
            {
                if (_context!.GetData(query, AsyncGetDataFlags.DoNotFlush, out ulong samplesPassed))
                {
                    visible = samplesPassed > 0;
                    _activeOcclusionQueries.Remove(queryId);
                    _freeOcclusionQueries.Push(query);
                    return true;
                }
            }
            visible = true;
            return false;
        }
    }

    internal void BeginOcclusionQuery(ulong queryId)
    {
        if (_activeOcclusionQueries.TryGetValue(queryId, out ID3D11Query? stale))
        {
            _activeOcclusionQueries.Remove(queryId);
            _freeOcclusionQueries.Push(stale);
        }
        _completedOcclusionResults.Remove(queryId);
        ID3D11Query query = _freeOcclusionQueries.Count > 0
            ? _freeOcclusionQueries.Pop()
            : _device!.CreateQuery(new QueryDescription(QueryType.Occlusion));
        _activeOcclusionQueries[queryId] = query;
        _context!.Begin(query);
    }

    internal void EndOcclusionQuery(ulong queryId)
    {
        if (_activeOcclusionQueries.TryGetValue(queryId, out ID3D11Query? query))
            _context!.End(query);
    }

    // ─────────────────────── IPresentationSurfaceLifecycle ───────────────────────

    public bool TryGetPrimaryPresentationSurface(out PresentationSurfaceId surface)
    {
        lock (_gate)
        {
            surface = _primaryPresentationSurface;
            return surface.IsValid && _presentationSurfaces.ContainsKey(surface);
        }
    }

    public PresentationSurfaceId CreatePresentationSurface(IWindowSurface surface)
    {
        ArgumentNullException.ThrowIfNull(surface);
        EnsureInitialized();
        lock (_gate)
        {
            if (_frameBegun)
                throw new InvalidOperationException("Cannot create a D3D11 presentation surface while a frame is active.");
            PresentationSurfaceId id = _presentationSurfaceRegistry.Create(surface);
            try
            {
                D3D11PresentationSurfaceState state = CreatePresentationSurfaceState(surface);
                _presentationSurfaces.Add(id, state);
                return id;
            }
            catch
            {
                _presentationSurfaceRegistry.Destroy(id);
                throw;
            }
        }
    }

    public bool DestroyPresentationSurface(PresentationSurfaceId surface)
    {
        lock (_gate)
        {
            if (!_initialized || _shutdown)
                return false;
            if (!_presentationSurfaceRegistry.TryGet(surface, out _)
                || !_presentationSurfaces.ContainsKey(surface)
                || (_frameBegun && _activePresentationSurface == surface))
                return false;

            if (!_presentationSurfaces.Remove(surface, out D3D11PresentationSurfaceState? state))
                return false;

            _context!.ClearState();
            _context.Flush();
            state.Dispose();
            _presentationSurfaceRegistry.Destroy(surface);
            if (_primaryPresentationSurface == surface)
                _primaryPresentationSurface = default;

            if (_activePresentationSurface == surface)
            {
                if (_primaryPresentationSurface.IsValid && _presentationSurfaces.TryGetValue(_primaryPresentationSurface, out D3D11PresentationSurfaceState? primary))
                {
                    _activePresentationSurface = _primaryPresentationSurface;
                    _activeSurfaceState = primary;
                }
                else if (_presentationSurfaces.Count > 0)
                {
                    using var enumerator = _presentationSurfaces.GetEnumerator();
                    enumerator.MoveNext();
                    _activePresentationSurface = enumerator.Current.Key;
                    _activeSurfaceState = enumerator.Current.Value;
                }
                else
                {
                    _activePresentationSurface = default;
                    _activeSurfaceState = null;
                }
                _translator?.InvalidateTrackedTargets();
            }
            return true;
        }
    }

    public bool ResizePresentationSurface(PresentationSurfaceId surface, int width, int height)
    {
        if (width < 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (height < 0) throw new ArgumentOutOfRangeException(nameof(height));
        lock (_gate)
        {
            if (!_initialized || _shutdown)
                return false;
            if (!_presentationSurfaceRegistry.TryGet(surface, out _)
                || !_presentationSurfaces.TryGetValue(surface, out D3D11PresentationSurfaceState? state)
                || (_frameBegun && _activePresentationSurface != surface))
                return false;

            state.PendingResizeWidth = width;
            state.PendingResizeHeight = height;
            _presentationSurfaceRegistry.Resize(surface, width, height);
            return true;
        }
    }

    public bool TryGetPresentationSurface(PresentationSurfaceId surface, out PresentationSurfaceInfo info)
    {
        lock (_gate)
            return _presentationSurfaceRegistry.TryGet(surface, out info);
    }

    public bool BeginFrame(PresentationSurfaceId surface)
    {
        EnsureInitialized();
        lock (_gate)
        {
            if (!_presentationSurfaceRegistry.Begin(surface))
                return false;
            try
            {
                if (_frameBegun)
                    throw new InvalidOperationException("A D3D11 frame is already active.");
                ActivatePresentationSurface(surface);
                BeginFrameLocked();
                return true;
            }
            catch
            {
                _presentationSurfaceRegistry.End(surface);
                throw;
            }
        }
    }

    public bool EndFrame(PresentationSurfaceId surface)
    {
        EnsureInitialized();
        lock (_gate)
        {
            if (_activePresentationSurface != surface || !_frameBegun)
                return false;
            EndFrameLocked();
            return _presentationSurfaceRegistry.End(surface);
        }
    }

    // ─────────────────────── Frame & Swapchain Lifecycle ───────────────────────

    private void BeginFrameLocked()
    {
        if (_frameBegun)
            return;

        if (CheckDeviceRemovedLocked())
            return;

        ApplyPendingResizeLocked();
        PollCompletedTimestampsLocked();
        PollCompletedOcclusionsLocked();

        ResetTransientUniformArena();
        _translator!.BeginFrameReset();

        // Begin GPU timestamp frame bracket on the primary surface.
        if (_activePresentationSurface == _primaryPresentationSurface && _tsDisjoint[_tsWriteSlot] != null)
        {
            _tsCmdCounts[_tsWriteSlot] = 0;
            _tsCmdSurfaces[_tsWriteSlot] = _activePresentationSurface;
            _context!.Begin(_tsDisjoint[_tsWriteSlot]!);
            _context.End(_tsBegin[_tsWriteSlot]!);
            _timestampActive = true;
        }
        else
        {
            _timestampActive = false;
        }

        _frameBegun = true;
    }

    private void EndFrameLocked()
    {
        if (!_frameBegun)
            return;
        _frameBegun = false;

        if (_deviceLost)
            return;

        if (_timestampActive && _tsDisjoint[_tsWriteSlot] != null)
        {
            _context!.End(_tsEnd[_tsWriteSlot]!);
            _context.End(_tsDisjoint[_tsWriteSlot]!);
            _tsFrameIds[_tsWriteSlot] = ++_nextTimestampFrameId;
            _tsSubmitted[_tsWriteSlot] = true;
            _tsWriteSlot = (_tsWriteSlot + 1) % TimestampRingSize;
            _timestampActive = false;
        }

        if (_activeSurfaceState is { Swapchain: not null } surface)
        {
            uint syncInterval = _options.VSync ? 1u : 0u;
            PresentFlags flags = (!_options.VSync && _allowTearing) ? PresentFlags.AllowTearing : PresentFlags.None;
            Result presentResult = surface.Swapchain.Present(syncInterval, flags);
            if (presentResult.Failure)
            {
                if (presentResult == Vortice.DXGI.ResultCode.DeviceRemoved || presentResult == Vortice.DXGI.ResultCode.DeviceReset)
                    MarkDeviceLostLocked("Present", presentResult);
            }
        }
        else
        {
            _context!.Flush();
        }

        _fenceValue++;
    }

    private D3D11PresentationSurfaceState CreatePresentationSurfaceState(IWindowSurface surface)
    {
        nint hwnd = surface.NativeHandle;
        if (hwnd == nint.Zero)
            throw new InvalidOperationException("D3D11 swapchain requires a non-zero HWND from IWindowSurface.NativeHandle.");

        (int fbW, int fbH) = surface.FramebufferSize;
        uint w = fbW > 0 ? (uint)fbW : 1u;
        uint h = fbH > 0 ? (uint)fbH : 1u;

        var swapDesc = new SwapChainDescription1
        {
            Width = w,
            Height = h,
            Format = Format.R8G8B8A8_UNorm,
            Stereo = false,
            SampleDescription = new SampleDescription(1, 0),
            BufferUsage = Usage.RenderTargetOutput,
            BufferCount = MaxFramesInFlight,
            Scaling = Scaling.Stretch,
            SwapEffect = SwapEffect.FlipDiscard,
            AlphaMode = AlphaMode.Unspecified,
            Flags = _allowTearing ? SwapChainFlags.AllowTearing : SwapChainFlags.None,
        };

        IDXGISwapChain1 swapchain;
        try
        {
            swapchain = _factory!.CreateSwapChainForHwnd(_device!, hwnd, swapDesc);
        }
        catch
        {
            // Legacy Windows 7 / WDDM 1.1 fallback when FlipDiscard is unsupported.
            swapDesc.SwapEffect = SwapEffect.Discard;
            swapDesc.Flags = SwapChainFlags.None;
            swapDesc.BufferCount = 1;
            _allowTearing = false;
            swapchain = _factory!.CreateSwapChainForHwnd(_device!, hwnd, swapDesc);
        }

        _factory.MakeWindowAssociation(hwnd, WindowAssociationFlags.IgnoreAltEnter);

        var state = new D3D11PresentationSurfaceState
        {
            WindowSurface = surface,
            Swapchain = swapchain,
            Width = w,
            Height = h,
        };
        CreateBackBufferViews(state);
        return state;
    }

    private void CreateBackBufferViews(D3D11PresentationSurfaceState state)
    {
        state.DisposeViews();
        ID3D11Texture2D backBuffer = state.Swapchain!.GetBuffer<ID3D11Texture2D>(0);
        Texture2DDescription desc = backBuffer.Description;
        state.BackBuffer = backBuffer;
        state.Width = desc.Width;
        state.Height = desc.Height;

        var rtvDesc = new RenderTargetViewDescription
        {
            Format = Format.R8G8B8A8_UNorm_SRgb,
            ViewDimension = RenderTargetViewDimension.Texture2D,
            Texture2D = new Texture2DRenderTargetView { MipSlice = 0 },
        };
        state.BackBufferRtv = _device!.CreateRenderTargetView(backBuffer, rtvDesc);
    }

    private void ApplyPendingResizeLocked()
    {
        if (_activeSurfaceState is not { Swapchain: not null } state)
            return;

        int targetW = state.PendingResizeWidth;
        int targetH = state.PendingResizeHeight;
        if (targetW < 0 || targetH < 0)
        {
            if (state.WindowSurface != null)
            {
                (int curW, int curH) = state.WindowSurface.FramebufferSize;
                if (curW > 0 && curH > 0 && ((uint)curW != state.Width || (uint)curH != state.Height))
                {
                    targetW = curW;
                    targetH = curH;
                }
            }
        }

        state.PendingResizeWidth = -1;
        state.PendingResizeHeight = -1;
        if (targetW <= 0 || targetH <= 0)
            return;
        if ((uint)targetW == state.Width && (uint)targetH == state.Height)
            return;

        _context!.OMSetRenderTargets((ID3D11RenderTargetView?)null, null);
        _context.Flush();
        state.DisposeViews();

        SwapChainFlags flags = _allowTearing ? SwapChainFlags.AllowTearing : SwapChainFlags.None;
        Result hr = state.Swapchain.ResizeBuffers(0, (uint)targetW, (uint)targetH, Format.Unknown, flags);
        if (hr.Failure)
        {
            if (hr == Vortice.DXGI.ResultCode.DeviceRemoved || hr == Vortice.DXGI.ResultCode.DeviceReset)
            {
                MarkDeviceLostLocked("ResizeBuffers", hr);
                return;
            }
            throw new InvalidOperationException($"D3D11 ResizeBuffers({targetW}x{targetH}) failed: {hr}.");
        }
        CreateBackBufferViews(state);
        _translator?.InvalidateTrackedTargets();
    }

    private void ActivatePresentationSurface(PresentationSurfaceId surface)
    {
        if (_activePresentationSurface == surface && _activeSurfaceState != null)
            return;
        if (!_presentationSurfaces.TryGetValue(surface, out D3D11PresentationSurfaceState? state))
            throw new KeyNotFoundException($"Unknown D3D11 presentation surface {surface.Value}.");
        _activePresentationSurface = surface;
        _activeSurfaceState = state;
        _translator?.InvalidateTrackedTargets();
    }

    private void CreateHeadlessTarget()
    {
        _headlessRenderTarget = _device!.CreateTexture2D(new Texture2DDescription
        {
            Width = 1,
            Height = 1,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.R8G8B8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
        });
        _headlessRtv = _device.CreateRenderTargetView(_headlessRenderTarget);
        _headlessSrv = _device.CreateShaderResourceView(_headlessRenderTarget);
    }

    // ─────────────────────── Dynamic Uniform Allocation ───────────────────────

    internal void ResetTransientUniformArena()
    {
        _uniformRingOffset = 0;
        _uniformRingGeneration++;
        _fallbackDynamicCbCursors.Clear();
    }

    internal D3D11TransientUniformBinding AllocateTransientUniform(ReadOnlySpan<byte> data)
    {
        uint alignedBytes = (uint)((data.Length + 255) & ~255);
        if (alignedBytes == 0)
            alignedBytes = 256;

        if (_supportsConstantBufferOffsetting && _uniformRingBuffer != null && alignedBytes <= DynamicCbMaxSize)
        {
            MapMode mode;
            if (_uniformRingOffset == 0 || _uniformRingOffset + alignedBytes > FrameUniformRingBytes)
            {
                _uniformRingOffset = 0;
                _uniformRingGeneration++;
                mode = MapMode.WriteDiscard;
            }
            else
            {
                mode = MapMode.WriteNoOverwrite;
            }

            uint offset = _uniformRingOffset;
            MappedSubresource mapped = _context!.Map(_uniformRingBuffer, mode, Vortice.Direct3D11.MapFlags.None);
            try
            {
                byte* dst = (byte*)mapped.DataPointer + offset;
                if (data.Length > 0)
                {
                    fixed (byte* src = data)
                        System.Buffer.MemoryCopy(src, dst, alignedBytes, data.Length);
                }
                if (alignedBytes > (uint)data.Length)
                    Unsafe.InitBlockUnaligned(dst + data.Length, 0, alignedBytes - (uint)data.Length);
            }
            finally
            {
                _context.Unmap(_uniformRingBuffer, 0);
            }

            _uniformRingOffset += alignedBytes;
            return new D3D11TransientUniformBinding(
                _uniformRingBuffer,
                offset / 16u,
                alignedBytes / 16u,
                UsesOffset: true);
        }

        // Fallback path for WDDM 1.1 drivers without ConstantBufferOffsetting.
        uint bucketBytes = (uint)((data.Length + 15) & ~15);
        if (bucketBytes == 0) bucketBytes = 16;
        uint bucketKey = RoundUpPowerOfTwoOrAlign(bucketBytes);
        if (!_fallbackDynamicCbPools.TryGetValue(bucketKey, out List<ID3D11Buffer>? pool))
        {
            pool = new List<ID3D11Buffer>();
            _fallbackDynamicCbPools[bucketKey] = pool;
        }
        _fallbackDynamicCbCursors.TryGetValue(bucketKey, out int cursor);
        ID3D11Buffer cb;
        if (cursor < pool.Count)
        {
            cb = pool[cursor];
        }
        else
        {
            cb = _device!.CreateBuffer(new BufferDescription
            {
                ByteWidth = bucketKey,
                Usage = ResourceUsage.Dynamic,
                BindFlags = BindFlags.ConstantBuffer,
                CPUAccessFlags = CpuAccessFlags.Write,
            });
            pool.Add(cb);
        }
        _fallbackDynamicCbCursors[bucketKey] = cursor + 1;

        MappedSubresource map = _context!.Map(cb, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
        try
        {
            byte* dst = (byte*)map.DataPointer;
            if (data.Length > 0)
            {
                fixed (byte* src = data)
                    System.Buffer.MemoryCopy(src, dst, bucketKey, data.Length);
            }
            if (bucketKey > (uint)data.Length)
                Unsafe.InitBlockUnaligned(dst + data.Length, 0, bucketKey - (uint)data.Length);
        }
        finally
        {
            _context.Unmap(cb, 0);
        }

        return new D3D11TransientUniformBinding(cb, 0, bucketKey / 16u, UsesOffset: false);
    }

    private static uint RoundUpPowerOfTwoOrAlign(uint bytes)
    {
        uint v = Math.Max(bytes, 64u);
        v--;
        v |= v >> 1;
        v |= v >> 2;
        v |= v >> 4;
        v |= v >> 8;
        v |= v >> 16;
        v++;
        return Math.Min(v, DynamicCbMaxSize);
    }

    // ─────────────────────── Cached Shaders & State Objects ───────────────────────

    internal D3D11ShaderResource GetOrCreateShader(ShaderVariant variant)
    {
        if (_shaders.TryGetValue(variant.Id, out D3D11ShaderResource? cached))
            return cached;

        CompiledShaderBytecode? bytecode = variant.Bytecode;
        if (bytecode == null || bytecode.Format != ShaderBytecodeFormat.Dxbc)
            throw new InvalidOperationException($"D3D11 requires a DXBC ShaderVariant (got {bytecode?.Format}).");

        var resource = new D3D11ShaderResource
        {
            VariantId = variant.Id,
            BindingLayout = bytecode.BindingLayout,
        };

        if (bytecode.VertexBytecode.Length > 0)
        {
            resource.VertexShader = _device!.CreateVertexShader(bytecode.VertexBytecode);
            resource.VertexBytecode = bytecode.VertexBytecode;
        }
        if (bytecode.FragmentBytecode.Length > 0)
            resource.PixelShader = _device!.CreatePixelShader(bytecode.FragmentBytecode);
        if (bytecode.ComputeBytecode.Length > 0)
            resource.ComputeShader = _device!.CreateComputeShader(bytecode.ComputeBytecode);

        resource.SamplerTargets = BuildSamplerTargets(bytecode.BindingLayout);
        _shaders[variant.Id] = resource;
        return resource;
    }

    private static D3D11SamplerBindingTarget[] BuildSamplerTargets(ShaderBindingLayout layout)
    {
        ShaderBindingSlot[] samplers = layout.Samplers;
        if (samplers.Length == 0)
            return Array.Empty<D3D11SamplerBindingTarget>();

        ShaderBindingSlot[] textures = layout.Textures;
        var targets = new D3D11SamplerBindingTarget[samplers.Length];
        for (int i = 0; i < samplers.Length; i++)
        {
            ShaderBindingSlot sampler = samplers[i];
            string? textureName = ResolveSamplerTextureName(sampler, textures);
            targets[i] = new D3D11SamplerBindingTarget((uint)sampler.Slot, sampler.Stages, textureName);
        }
        return targets;
    }

    private static string? ResolveSamplerTextureName(ShaderBindingSlot sampler, ShaderBindingSlot[] textures)
    {
        // GiProbes and ImageBasedLighting alias _BRDFLutSampler, _SpecCube0Sampler,
        // _SpecCube1Sampler, _GiIrradianceAtlasSampler, and _ScreenSpaceIrradianceTextureSampler
        // onto _LightCookieAtlasSampler to stay within SM 5.0's 16-sampler limit. Always bind a
        // linear-mipmap-linear clamp sampler here so IBL/BRDF LUT lookups never inherit Nearest/Repeat
        // from an unbound or dummy cookie texture.
        string sName = sampler.Name;
        if (sName == "_LightCookieAtlasSampler")
            return null;

        // 1. Direct name match after stripping trailing "Sampler" (handles shared/remapped D3D11
        //    samplers such as _Layer1Sampler at s5 -> _Layer1 at t6, _ShadowAtlasSampler at s12 -> _ShadowAtlas at t24).
        if (sName.EndsWith("Sampler", StringComparison.Ordinal) && sName.Length > 7)
        {
            ReadOnlySpan<char> stem = sName.AsSpan(0, sName.Length - 7);
            for (int i = 0; i < textures.Length; i++)
            {
                if (stem.SequenceEqual(textures[i].Name.AsSpan()))
                    return textures[i].Name;
            }
            // Common engine suffixes: _CameraDepthSampler -> _CameraDepthTexture, fontSampler -> fontTexture,
            // _MotionVectorsSampler -> _MotionVectorsTex, backdropSampler -> backdropTexture.
            for (int i = 0; i < textures.Length; i++)
            {
                string tName = textures[i].Name;
                if (tName.Length == stem.Length + 7 && tName.AsSpan().StartsWith(stem) && tName.EndsWith("Texture", StringComparison.Ordinal))
                    return tName;
                if (tName.Length == stem.Length + 3 && tName.AsSpan().StartsWith(stem) && tName.EndsWith("Tex", StringComparison.Ordinal))
                    return tName;
            }
        }

        // 2. Matching slot index fallback (tN <-> sN).
        for (int i = 0; i < textures.Length; i++)
        {
            if (textures[i].Slot == sampler.Slot)
                return textures[i].Name;
        }

        // 3. No matching texture (for example a shared linear-clamp sampler): bind default linear clamp.
        return null;
    }

    internal ID3D11InputLayout? GetOrCreateInputLayout(D3D11ShaderResource shader, D3D11VertexArrayResource? vao)
    {
        if (vao == null || shader.VertexBytecode.Length == 0)
            return null;

        int vertexLayoutId = vao.Format.LayoutId;
        int instanceLayoutId = vao.InstanceFormat?.LayoutId ?? 0;
        var key = new D3D11InputLayoutKey(shader.VariantId, vertexLayoutId, instanceLayoutId);
        if (_inputLayouts.TryGetValue(key, out ID3D11InputLayout? cached))
            return cached;

        VertexFormat.Element[] vertexElements = vao.Format.Elements;
        VertexFormat.Element[] instanceElements = vao.InstanceFormat?.Elements ?? [];
        var elements = new InputElementDescription[vertexElements.Length + instanceElements.Length];
        AddInputElements(elements, 0, vertexElements, 0, InputClassification.PerVertexData, vao.Format);
        AddInputElements(
            elements,
            vertexElements.Length,
            instanceElements,
            (uint)vao.Format.Streams.Length,
            InputClassification.PerInstanceData,
            vao.InstanceFormat);

        ID3D11InputLayout layout = _device!.CreateInputLayout(elements, shader.VertexBytecode);
        _inputLayouts[key] = layout;
        return layout;
    }

    private static void AddInputElements(
        InputElementDescription[] destination,
        int offset,
        VertexFormat.Element[] elements,
        uint inputSlot,
        InputClassification classification,
        VertexFormat? streamFormat)
    {
        for (int i = 0; i < elements.Length; i++)
        {
            VertexFormat.Element element = elements[i];
            bool perInstance = classification == InputClassification.PerInstanceData;
            D3D11Formats.GetVertexSemantic(element.Semantic, out string semanticName, out uint semanticIndex);
            destination[offset + i] = new InputElementDescription
            {
                SemanticName = semanticName,
                SemanticIndex = semanticIndex,
                Format = D3D11Formats.ToVertexFormat(element.Type, element.Count, element.Normalized),
                Slot = !perInstance && streamFormat != null
                    ? (uint)streamFormat.GetBindingIndex(element.Stream)
                    : inputSlot,
                AlignedByteOffset = (uint)element.Offset,
                Classification = classification,
                InstanceDataStepRate = perInstance ? (uint)element.Divisor : 0u,
            };
        }
    }

    internal ID3D11RasterizerState GetOrCreateRasterizerState(in RasterizerState raster, bool multisample)
    {
        var key = new D3D11RasterizerKey(
            D3D11Formats.ToCullMode(raster.CullFace),
            raster.FillMode == RasterizerState.FillModeKind.Wireframe ? FillMode.Wireframe : FillMode.Solid,
            raster.Winding == RasterizerState.WindingOrder.CCW,
            multisample);
        if (_rasterizerStates.TryGetValue(key, out ID3D11RasterizerState? cached))
            return cached;

        var desc = new RasterizerDescription
        {
            CullMode = key.Cull,
            FillMode = key.Fill,
            FrontCounterClockwise = key.FrontCounterClockwise,
            DepthClipEnable = true,
            ScissorEnable = true,
            MultisampleEnable = key.Multisample,
            AntialiasedLineEnable = false,
        };
        ID3D11RasterizerState state = _device!.CreateRasterizerState(desc);
        _rasterizerStates[key] = state;
        return state;
    }

    internal ID3D11DepthStencilState GetOrCreateDepthStencilState(in RasterizerState raster, bool hasDepthTarget)
    {
        bool effectiveDepth = hasDepthTarget && raster.DepthTest;
        bool effectiveWrite = hasDepthTarget && raster.DepthWrite;
        bool effectiveStencil = hasDepthTarget && raster.StencilEnabled;
        var key = new D3D11DepthStencilKey(
            effectiveDepth,
            effectiveWrite,
            D3D11Formats.ToComparison(raster.Depth),
            effectiveStencil,
            checked((byte)raster.StencilReadMask),
            checked((byte)raster.StencilWriteMask),
            D3D11Formats.ToStencilOperation(raster.StencilFailOp),
            D3D11Formats.ToStencilOperation(raster.StencilZFailOp),
            D3D11Formats.ToStencilOperation(raster.StencilPassOp),
            D3D11Formats.ToComparison(raster.StencilFunc));

        if (_depthStencilStates.TryGetValue(key, out ID3D11DepthStencilState? cached))
            return cached;

        var op = new DepthStencilOperationDescription
        {
            StencilFailOp = key.StencilFail,
            StencilDepthFailOp = key.StencilDepthFail,
            StencilPassOp = key.StencilPass,
            StencilFunc = key.StencilFunc,
        };
        var desc = new DepthStencilDescription
        {
            DepthEnable = key.DepthEnable,
            DepthWriteMask = key.DepthWrite ? DepthWriteMask.All : DepthWriteMask.Zero,
            DepthFunc = key.DepthFunc,
            StencilEnable = key.StencilEnable,
            StencilReadMask = key.StencilReadMask,
            StencilWriteMask = key.StencilWriteMask,
            FrontFace = op,
            BackFace = op,
        };
        ID3D11DepthStencilState state = _device!.CreateDepthStencilState(desc);
        _depthStencilStates[key] = state;
        return state;
    }

    internal ID3D11BlendState GetOrCreateBlendState(in RasterizerState raster)
    {
        var key = new D3D11BlendKey(
            raster.DoBlend,
            D3D11Formats.ToBlend(raster.BlendSrc),
            D3D11Formats.ToBlend(raster.BlendDst),
            D3D11Formats.ToBlendOp(raster.Blend),
            D3D11Formats.ToBlend(raster.BlendSrcAlpha),
            D3D11Formats.ToBlend(raster.BlendDstAlpha),
            D3D11Formats.ToBlendOp(raster.BlendAlpha),
            D3D11Formats.ToColorWriteEnable(raster.ColorMask));

        if (_blendStates.TryGetValue(key, out ID3D11BlendState? cached))
            return cached;

        var rtBlend = new RenderTargetBlendDescription
        {
            BlendEnable = key.BlendEnable,
            SourceBlend = key.SrcBlend,
            DestinationBlend = key.DstBlend,
            BlendOperation = key.BlendOp,
            SourceBlendAlpha = key.SrcBlendAlpha,
            DestinationBlendAlpha = key.DstBlendAlpha,
            BlendOperationAlpha = key.BlendOpAlpha,
            RenderTargetWriteMask = key.WriteMask,
        };
        var desc = new BlendDescription
        {
            AlphaToCoverageEnable = false,
            IndependentBlendEnable = false,
        };
        desc.RenderTarget[0] = rtBlend;
        ID3D11BlendState state = _device!.CreateBlendState(desc);
        _blendStates[key] = state;
        return state;
    }

    internal ID3D11SamplerState GetOrCreateSamplerState(D3D11SamplerKey key)
    {
        if (_samplerStates.TryGetValue(key, out ID3D11SamplerState? cached))
            return cached;

        uint aniso = Math.Clamp(key.AnisoLevel, 1u, 16u);
        bool useAniso = aniso > 1 && key.Mag == TextureMag.Linear
            && key.Min is TextureMin.LinearMipmapNearest or TextureMin.LinearMipmapLinear;
        float maxLod = key.MaxMipLevels > 1 ? float.MaxValue : 0f;
        var desc = new SamplerDescription
        {
            Filter = D3D11Formats.ToFilter(key.Min, key.Mag, useAniso),
            AddressU = D3D11Formats.ToAddressMode(key.WrapS),
            AddressV = D3D11Formats.ToAddressMode(key.WrapT),
            AddressW = D3D11Formats.ToAddressMode(key.WrapR),
            MipLODBias = key.MipBias,
            MaxAnisotropy = useAniso ? aniso : 1u,
            ComparisonFunc = ComparisonFunction.Always,
            MinLOD = 0f,
            MaxLOD = maxLod,
        };
        ID3D11SamplerState state = _device!.CreateSamplerState(desc);
        _samplerStates[key] = state;
        return state;
    }

    // ─────────────────────── Texture Readback ───────────────────────

    internal byte[] ReadTextureSubresource(D3D11TextureResource resource, uint mip, uint arraySlice)
    {
        uint mipW = Math.Max(1u, resource.Width >> (int)mip);
        uint mipH = Math.Max(1u, resource.Height >> (int)mip);
        int bpp = D3D11Formats.BytesPerPixel(resource.EngineFormat);
        uint rowBytes = checked(mipW * (uint)bpp);
        byte[] result = new byte[checked((int)(rowBytes * mipH))];

        using ID3D11Texture2D staging = _device!.CreateTexture2D(new Texture2DDescription
        {
            Width = mipW,
            Height = mipH,
            MipLevels = 1,
            ArraySize = 1,
            Format = resource.ResourceFormat,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging,
            BindFlags = BindFlags.None,
            CPUAccessFlags = CpuAccessFlags.Read,
        });

        uint srcSubresource = mip + arraySlice * resource.MipLevels;
        _context!.CopySubresourceRegion(staging, 0, 0, 0, 0, resource.Resource!, srcSubresource);

        MappedSubresource mapped = _context.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            byte* srcBase = (byte*)mapped.DataPointer;
            fixed (byte* dstBase = result)
            {
                for (uint y = 0; y < mipH; y++)
                {
                    System.Buffer.MemoryCopy(
                        srcBase + y * mapped.RowPitch,
                        dstBase + y * rowBytes,
                        rowBytes,
                        rowBytes);
                }
            }
        }
        finally
        {
            _context.Unmap(staging, 0);
        }

        return result;
    }

    internal byte[] ReadCurrentRenderTarget()
    {
        lock (_gate)
        {
            ID3D11Texture2D source = CurrentRenderTargetTexture;
            Texture2DDescription desc = source.Description;
            uint rowBytes = checked(desc.Width * 4u);
            byte[] result = new byte[checked((int)(rowBytes * desc.Height))];

            using ID3D11Texture2D staging = _device!.CreateTexture2D(new Texture2DDescription
            {
                Width = desc.Width,
                Height = desc.Height,
                MipLevels = 1,
                ArraySize = 1,
                Format = desc.Format,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Staging,
                BindFlags = BindFlags.None,
                CPUAccessFlags = CpuAccessFlags.Read,
            });

            _context!.CopySubresourceRegion(staging, 0, 0, 0, 0, source, 0);
            MappedSubresource mapped = _context.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
            try
            {
                byte* srcBase = (byte*)mapped.DataPointer;
                fixed (byte* dstBase = result)
                {
                    for (uint y = 0; y < desc.Height; y++)
                    {
                        System.Buffer.MemoryCopy(
                            srcBase + y * mapped.RowPitch,
                            dstBase + y * rowBytes,
                            rowBytes,
                            rowBytes);
                    }
                }
            }
            finally
            {
                _context.Unmap(staging, 0);
            }

            return result;
        }
    }

    // ─────────────────────── Capabilities & Queries ───────────────────────

    private void CreateTimestampQueries()
    {
        try
        {
            for (int i = 0; i < TimestampRingSize; i++)
            {
                _tsDisjoint[i] = _device!.CreateQuery(new QueryDescription(QueryType.TimestampDisjoint));
                _tsBegin[i] = _device.CreateQuery(new QueryDescription(QueryType.Timestamp));
                _tsEnd[i] = _device.CreateQuery(new QueryDescription(QueryType.Timestamp));
            }
        }
        catch
        {
            for (int i = 0; i < TimestampRingSize; i++)
            {
                _tsDisjoint[i]?.Dispose(); _tsDisjoint[i] = null;
                _tsBegin[i]?.Dispose(); _tsBegin[i] = null;
                _tsEnd[i]?.Dispose(); _tsEnd[i] = null;
                if (_tsCmdBegin != null && _tsCmdEnd != null)
                {
                    for (int s = 0; s < MaxGpuCommandTimingsPerFrame; s++)
                    {
                        _tsCmdBegin[i, s]?.Dispose(); _tsCmdBegin[i, s] = null;
                        _tsCmdEnd[i, s]?.Dispose(); _tsCmdEnd[i, s] = null;
                    }
                }
            }
            _tsCmdBegin = null;
            _tsCmdEnd = null;
        }
    }

    private void PollCompletedTimestampsLocked()
    {
        for (int i = 0; i < TimestampRingSize; i++)
        {
            if (!_tsSubmitted[i] || _tsDisjoint[i] == null)
                continue;
            if (!_context!.GetData(_tsDisjoint[i]!, AsyncGetDataFlags.DoNotFlush, out QueryDataTimestampDisjoint disjoint))
                continue;
            if (!_context.GetData(_tsBegin[i]!, AsyncGetDataFlags.DoNotFlush, out ulong start))
                continue;
            if (!_context.GetData(_tsEnd[i]!, AsyncGetDataFlags.DoNotFlush, out ulong end))
                continue;

            _tsSubmitted[i] = false;
            int cmdCount = _tsCmdCounts[i];
            _tsCmdCounts[i] = 0;
            if (!disjoint.Disjoint && disjoint.Frequency > 0 && end >= start)
            {
                double ms = (end - start) * 1000.0 / disjoint.Frequency;
                _lastGpuTimestampFrame = new GpuTimestampFrame(_tsFrameIds[i], (float)ms);
                _hasGpuTimestampFrame = true;

                if (cmdCount > 0 && _tsCmdBegin != null && _tsCmdEnd != null)
                {
                    for (int s = 0; s < cmdCount; s++)
                    {
                        string name = _tsCmdNames[i, s] ?? string.Empty;
                        _tsCmdNames[i, s] = null;
                        ID3D11Query? qBegin = _tsCmdBegin[i, s];
                        ID3D11Query? qEnd = _tsCmdEnd[i, s];
                        if (qBegin != null && qEnd != null
                            && _context.GetData(qBegin, AsyncGetDataFlags.DoNotFlush, out ulong cStart)
                            && _context.GetData(qEnd, AsyncGetDataFlags.DoNotFlush, out ulong cEnd)
                            && cEnd >= cStart)
                        {
                            float cms = (float)((cEnd - cStart) * 1000.0 / disjoint.Frequency);
                            _gpuCommandTimings.Publish(new GpuCommandTiming(_tsFrameIds[i], _tsCmdSurfaces[i], name, cms));
                        }
                        else
                        {
                            _gpuCommandTimings.RecordDropped(1);
                        }
                    }
                }
            }
            else if (cmdCount > 0)
            {
                for (int s = 0; s < cmdCount; s++)
                    _tsCmdNames[i, s] = null;
                _gpuCommandTimings.RecordDropped(cmdCount);
            }
        }
    }

    private void PollCompletedOcclusionsLocked()
    {
        if (_activeOcclusionQueries.Count == 0)
            return;
        _occlusionPollKeys.Clear();
        foreach (var kv in _activeOcclusionQueries)
        {
            if (_context!.GetData(kv.Value, AsyncGetDataFlags.DoNotFlush, out ulong samples))
            {
                _completedOcclusionResults[kv.Key] = samples > 0;
                _occlusionPollKeys.Add(kv.Key);
            }
        }
        for (int i = 0; i < _occlusionPollKeys.Count; i++)
        {
            ulong key = _occlusionPollKeys[i];
            if (_activeOcclusionQueries.Remove(key, out ID3D11Query? q))
                _freeOcclusionQueries.Push(q);
        }
    }

    private void QueryCapabilities()
    {
        int colorSamples = checked((int)QuerySupportedSampleMask(Format.R8G8B8A8_UNorm));
        int depthSamples = checked((int)QuerySupportedSampleMask(Format.D24_UNorm_S8_UInt));
        bool supportsFloatColor = (_device!.CheckFormatSupport(Format.R16G16B16A16_Float) & FormatSupport.RenderTarget) != 0;
        string rawAdapterName = _isWarp ? "WARP" : "Direct3D 11";
        uint vendorId = 0;
        uint deviceId = 0;
        long localMemory = 0;
        if (_adapter != null)
        {
            try
            {
                AdapterDescription1 ad = _adapter.Description1;
                localMemory = (long)(nuint)ad.DedicatedVideoMemory;
                string desc = ad.Description.TrimEnd('\0').Trim();
                if (!string.IsNullOrEmpty(desc))
                    rawAdapterName = desc;
                vendorId = ad.VendorId;
                deviceId = ad.DeviceId;
            }
            catch { }
        }
        string adapterName = $"Direct3D 11 ({rawAdapterName})";
        string featureLevelText = _featureLevel == FeatureLevel.Level_11_1 ? "11.1" : "11.0";

        _capabilities = new GraphicsDeviceCapabilities
        {
            LocalMemoryBytes = localMemory,
            BackendName = adapterName,
            MaxTextureSize = 16384,
            MaxCubeMapTextureSize = 16384,
            MaxArrayTextureLayers = 2048,
            MaxFramebufferColorAttachments = 8,
            MaxFramesInFlight = MaxFramesInFlight,
            SupportsCompute = true,
            SupportsGeometryShader = true,
            SupportsStorageTextures = true,
            RayTracing = new RayTracingCapabilities
            {
                Tier = RayTracingHardwareTier.ComputeFallback,
                SupportsComputeRayTracing = true,
            },
            SupportsWireframeRasterization = true,
            SupportedColorSampleCounts = colorSamples,
            SupportedDepthSampleCounts = depthSamples,
            SupportsEtc2 = false,
            SupportsAstc = false,
            SupportsFloatColorTargets = supportsFloatColor,
            SupportsTimestampQueries = _tsDisjoint[0] != null,
            HardwareSupportsTimestampQueries = _tsDisjoint[0] != null,
            Baseline = new GraphicsCapabilityBaseline
            {
                Backend = "Direct3D 11",
                DeviceName = rawAdapterName,
                DeviceType = _isWarp ? "software" : "hardware",
                VendorId = vendorId,
                DeviceId = deviceId,
                ApiVersionName = featureLevelText,
                CapabilityTier = "baseline",
                MaxTextureSize = 16384,
                SupportsSamplerAnisotropy = true,
                SupportsPipelineCache = false,
            },
        };
    }

    private uint QuerySupportedSampleMask(Format format)
    {
        uint mask = 1u;
        uint[] counts = [2u, 4u, 8u];
        for (int i = 0; i < counts.Length; i++)
        {
            try
            {
                if (_device!.CheckMultisampleQualityLevels(format, counts[i]) > 0)
                    mask |= counts[i];
            }
            catch { }
        }
        return mask;
    }

    internal bool SupportsAutoMipGen(Format format)
    {
        const FormatSupport required = FormatSupport.Texture2D | FormatSupport.RenderTarget | FormatSupport.ShaderSample | FormatSupport.MipAutogen;
        try { return (_device!.CheckFormatSupport(format) & required) == required; }
        catch { return false; }
    }

    internal bool SupportsRenderTarget(Format format)
    {
        try { return (_device!.CheckFormatSupport(format) & FormatSupport.RenderTarget) != 0; }
        catch { return false; }
    }

    private static IDXGIAdapter1? PickAdapter(IDXGIFactory2 factory, int preferredIndex)
    {
        if (preferredIndex >= 0 && factory.EnumAdapters1((uint)preferredIndex, out IDXGIAdapter1? chosen).Success && chosen != null)
            return chosen;

        IDXGIAdapter1? best = null;
        nuint bestDedicatedVram = 0;
        for (uint i = 0; factory.EnumAdapters1(i, out IDXGIAdapter1? candidate).Success && candidate != null; i++)
        {
            AdapterDescription1 desc = candidate.Description1;
            if ((desc.Flags & AdapterFlags.Software) != 0)
            {
                candidate.Dispose();
                continue;
            }
            nuint vram = desc.DedicatedVideoMemory;
            if (best == null || vram > bestDedicatedVram)
            {
                best?.Dispose();
                best = candidate;
                bestDedicatedVram = vram;
            }
            else
            {
                candidate.Dispose();
            }
        }
        return best;
    }

    private bool CheckDeviceRemovedLocked()
    {
        if (_deviceLost)
            return true;
        if (_device == null)
            return false;
        Result reason = _device.DeviceRemovedReason;
        if (reason.Failure)
        {
            MarkDeviceLostLocked("DeviceRemovedReason", reason);
            return true;
        }
        return false;
    }

    private void MarkDeviceLostLocked(string operation, Result hr)
    {
        if (_deviceLost)
            return;
        _deviceLost = true;
        Debug.LogError($"[D3D11] Device lost during {operation}: {hr} (reason={_device?.DeviceRemovedReason}).");
    }

    private void EnsureInitialized()
    {
        if (!_initialized || _shutdown)
            throw new InvalidOperationException("Direct3D 11 graphics device is not initialized.");
    }

    private void DisposeCore()
    {
        _context1?.Dispose();
        _context1 = null;
        _context?.Dispose();
        _context = null;
        _device?.Dispose();
        _device = null;
        _adapter?.Dispose();
        _adapter = null;
        _factory?.Dispose();
        _factory = null;
    }
}
