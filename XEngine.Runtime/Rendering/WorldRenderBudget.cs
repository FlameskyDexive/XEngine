// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Runtime.AssetStreaming;
using XEngine.Runtime.RHI;
using XEngine.Runtime.Resources;

namespace XEngine.Runtime.Rendering;

/// <summary>One snapshot at device creation. Zero denotes an unknown memory capacity.
/// SystemMemoryBytes is the process limit seen by the runtime or a coarse browser hint.</summary>
public readonly record struct WorldDeviceProfile(
    bool IsHandheld, bool IsBrowser, bool SupportsCompute, bool SupportsFloatTargets,
    int MaxTextureSize, long LocalMemoryBytes, long SystemMemoryBytes)
{
    public static WorldDeviceProfile Detect(bool? handheld = null)
    {
        var device = Graphics.BackendDevice;
        bool web = OperatingSystem.IsBrowser();
        bool portable = web
            ? Environment.GetEnvironmentVariable("XENGINE_WEB_DEVICE_CLASS") != "desktop"
            : OperatingSystem.IsAndroid() || OperatingSystem.IsIOS() || OperatingSystem.IsTvOS();
#if XENGINE_HARMONYOS
        portable = true;
#endif
        long memory = 0;
        if (web)
        {
            if (int.TryParse(Environment.GetEnvironmentVariable("XENGINE_WEB_MEMORY_MIB"), out int hint)
                && hint > 0 && hint <= 1048576)
                memory = (long)hint << 20;
        }
        else
        {
            try { memory = Math.Max(0L, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes); }
            catch (PlatformNotSupportedException) { }
        }
        return FromCapabilities(device?.Capabilities, handheld ?? portable, web, memory);
    }

    public static WorldDeviceProfile FromCapabilities(GraphicsDeviceCapabilities? caps, bool handheld,
        bool browser, long systemMemoryBytes)
        => new(handheld, browser, caps?.SupportsCompute == true, caps?.SupportsFloatColorTargets == true,
            caps?.MaxTextureSize ?? 0, Math.Max(0, caps?.LocalMemoryBytes ?? 0), Math.Max(0, systemMemoryBytes));
}

/// <summary>Limits shared by all consumers of one camera. Budgets cover streamed detail,
/// excluding mandatory coarse fallbacks, render targets and the rest of the game.</summary>
public readonly record struct WorldRenderBudget(
    long GeometryBytes, long TextureBytes, long StagingBytes, int UploadBytesPerFrame,
    int ConcurrentReads, int MaxGiUpdates, GiQuality MaxGiQuality,
    float RenderScale, float PixelErrorScale, int Pressure)
{
    private const int MiB = 1024 * 1024;

    /// <summary>Separate GPU pool for complete material maps. TextureBytes is the
    /// CPU page cache. A browser may have a much smaller WASM heap than GPU memory.</summary>
    public long GpuTextureBytes { get; init; }

    /// <summary>Per-view cache for expanded draw indices. Each buffer grows
    /// on demand up to 128 MiB. Excess partitions recompute into the last one.
    /// Zero on a custom budget lets the batch detect the hardware profile.</summary>
    public int ExpansionBuffers { get; init; }

    /// <summary>Recommendation for large opaque batches with an ID prepass.
    /// Opt in through Storage.FilterVisibleSections only with a compatible
    /// shader. The cut and projected error are independent of this choice.</summary>
    public bool PreferSectionFiltering { get; init; }
    /// <summary>Use depth and normals from the current frame to prune planar
    /// reflections. This does not require the extra main-pass ID target.</summary>
    public bool PreferReflectionFiltering { get; init; }

    internal static int ExpansionLimit(in WorldDeviceProfile device)
    {
        long local = device.LocalMemoryBytes, system = device.SystemMemoryBytes;
        long available = local > 0 && system > 0 ? Math.Min(local, system) : Math.Max(local, system);
        if (available <= 0) return device.IsHandheld ? 1 : 4;
        // Up to 1/16 of declared memory per camera. Main and reflected
        // views may all be live. Small devices still need one scratch slot.
        return (int)Math.Clamp(available / (2048L * MiB), 1, device.IsHandheld ? 3 : 8);
    }

    // Mobile compute batches keep a GPU copy after upload. Leave room for
    // at least one maximum-size page in the read cache and transfer only
    // its surplus to the fixed buffers. GeometryBytes stays the nominal
    // per-pool size for custom budgets and traditional streamed renderers.
    internal bool PreferMappedGeometry { get; init; }
    private long TransferBytes => PreferMappedGeometry && GeometryBytes > WorldPageArchive.MaxPageBytes &&
        GeometryBytes <= long.MaxValue / 2 ? GeometryBytes - Math.Max(WorldPageArchive.MaxPageBytes, GeometryBytes / 4) : 0;
    public long GeometryCacheBytes => GeometryBytes - TransferBytes;
    public long BatchGeometryBytes => GeometryBytes + TransferBytes;

    /// <summary>Fixed subpixel detail target on desktop and desktop browsers.</summary>
    public const float DesktopGeometryPixelError = .36f;

    public const int MaxGeometrySegments = 6;
    /// <summary>
    /// Number of disjoint sets per staged selection. A worker can process
    /// a whole set between submissions. Browsers may subdivide the CPU work
    /// further. Use only with stable instance ordering and pinned source
    /// pages for the entire update. One requests whole-view publication.
    /// </summary>
    public int GeometryUpdateSegments { get; init; } = 1;

    /// <summary>Main-view error for a projected cluster in output pixels. A
    /// secondary raster can scale this by the ratio of the raster heights.</summary>
    public float GeometryPixelError { get; init; } = DesktopGeometryPixelError;

    /// <summary>CPU slice for incremental selection on single-threaded players.
    /// A background worker can evaluate the whole cut without time slicing.</summary>
    public double GeometrySliceMilliseconds { get; init; } = 3.25;

    public static WorldRenderBudget Resolve(in WorldDeviceProfile device, int pressure = 0, int shortSide = 0)
    {
        bool mobile = device.IsHandheld;
        bool web = device.IsBrowser;
        pressure = Math.Clamp(pressure, 0, mobile ? 4 : 3);
        long gpuMiB = device.LocalMemoryBytes / MiB;
        long systemMiB = device.SystemMemoryBytes / MiB;
        bool limited = !device.SupportsCompute || !device.SupportsFloatTargets
            || device.MaxTextureSize is > 0 and <= 4096 || systemMiB is > 0 and < 4096
            || gpuMiB is > 0 and < 1024;

        // Never add GPU and system memory. UMA drivers can report the same bytes twice.
        // Android returns usable memory, so a nominal 4 GiB device can
        // report appreciably less. Avoid the cliff between 96 and 320 MiB.
        // Keep the small pool for unknown or feature-limited adapters.
        bool mapped = mobile && device.SupportsCompute && device.SupportsFloatTargets &&
            device.MaxTextureSize >= 8192 && systemMiB >= 3072 && (gpuMiB == 0 || gpuMiB >= 1024);
        long poolMiB = mobile ? (mapped ? Math.Min(320, systemMiB / 24) : limited ? 96 : 320)
            : (web ? 768 : 2048);
        if (gpuMiB > 0) poolMiB = Math.Min(poolMiB, gpuMiB / 5);
        if (systemMiB > 0) poolMiB = Math.Min(poolMiB, systemMiB / (mobile ? 16 : 8));
        if (web && mobile) poolMiB = Math.Min(poolMiB, 160);
        poolMiB = Math.Max(16, poolMiB);
        // The material atlas has its own GPU pool. Preserve a larger
        // portion of the page pool for geometry on compute handhelds to
        // keep visible child groups resident across turns.
        long geometryMiB = poolMiB * (mapped ? 3 : 2) / 5;
        int stagingMiB = (int)Math.Clamp(poolMiB / 4, 4, mobile ? 24 : web ? 64 : 256);
        // Native handheld pages are small and normally come from local
        // storage. Keep the same upload and staging caps for a wider queue.
        int maxReads = mapped && !web ? 6 : mobile ? (limited ? 2 : 4) : (web ? 6 : 8);
        int uploadMiB = Math.Min(stagingMiB, mobile ? (limited ? 2 : 4) : web ? 8 : 16);

        // On desktop a slow frame may pace future reads and uploads, never lower image quality.
        long imagesMiB = mobile ? (limited ? 128 : 512) : 4096;
        if (gpuMiB > 0) imagesMiB = Math.Min(imagesMiB, gpuMiB / (mobile ? 5 : 3));
        if (mobile && systemMiB > 0) imagesMiB = Math.Min(imagesMiB, systemMiB / 8);
        // A browser RAM hint is not a dedicated GPU heap. Keep a conservative
        // cap when capacity is unknown, increase it only on capable handhelds.
        if (web && mobile) imagesMiB = Math.Min(imagesMiB, systemMiB >= 6144 ? 384 : 256);

        int slots = ExpansionLimit(in device);
        int scaleSteps = mobile ? pressure : 0;
        while (scaleSteps > 0 && (8 - scaleSteps) * (long)shortSide < 540 * 8)
            scaleSteps--;
        int updates = mobile ? Math.Max(6, (limited ? 16 : 32) >> Math.Min(pressure, 2)) : int.MaxValue;
        return new WorldRenderBudget(
            geometryMiB * MiB, (poolMiB - geometryMiB) * MiB, stagingMiB * MiB,
            Math.Max(1, uploadMiB >> Math.Min(pressure, 2)) * MiB, Math.Max(1, maxReads - Math.Min(pressure, 3)),
            updates, mobile ? (limited ? GiQuality.Low : GiQuality.High) : GiQuality.Custom,
            1f - scaleSteps * .125f, mobile ? 1f + pressure * .25f : 1f, pressure)
        {
            PreferMappedGeometry = mapped,
            ExpansionBuffers = slots,
            // Indirect validation and the extra compute dispatches can cost
            // more than regular indexed draws in a browser. Keep the same
            // geometry, with a separate policy for color pass scheduling.
            PreferSectionFiltering = !mobile && !web && !limited && slots >= 6,
            PreferReflectionFiltering = !mobile && !limited && slots >= (web ? 8 : 6),
            // A large desktop browser can publish six smaller sets, keeping
            // two slots for overflow. On smaller pools, keep a second buffer
            // per set since their final slot is shared across passes.
            // Wide worker views can use three buffers per set. Keep the
            // last one free of spill to reuse it between raster passes.
            GeometryUpdateSegments = mobile || limited ? 1 :
                web ? (slots >= 8 ? MaxGeometrySegments : Math.Max(1, slots / 2)) : slots >= 6 ? 2 : 1,
            GpuTextureBytes = Math.Max(16L, imagesMiB) * MiB,
            GeometryPixelError = mobile ? (limited ? 2.75f : 1.5f) * (1f + pressure * .25f) : DesktopGeometryPixelError,
            GeometrySliceMilliseconds = (mobile ? 2.25 : web && !limited && slots >= 8 ? 4.65 : 3.25) - .2 * pressure
        };
    }

    internal SurfaceCacheSettings Limit(in SurfaceCacheSettings settings)
    {
        if (!settings.Enabled || MaxGiUpdates == int.MaxValue) return settings;
        return new SurfaceCacheSettings(settings.Enabled, settings.TraceMode,
            settings.Quality > MaxGiQuality ? MaxGiQuality : settings.Quality,
            settings.Intensity, settings.CacheSize, settings.CascadeCount, settings.CacheCapacity,
            Math.Min(settings.UpdatesPerFrame, MaxGiUpdates), settings.MultiBounce);
    }
}

/// <summary>Two-second frame windows filter isolated hitches. An increase in quality
/// requires five good windows following a cooldown. Sampling is once per camera frame.</summary>
public sealed class WorldRenderGovernor
{
    private double _elapsed;
    private int _count, _slow, _overThirty, _stable, _pressure, _hold;
    private long _lastFrame = -1;
    private double _warmup;
    private int _shortSide;

    private WorldPageCache? _pages;
    private WorldTextureCache? _textures;
    private long _atlasBytes;
    public long DetailTextureBytes => (_textures?.ResidentBytes ?? 0) + _atlasBytes;

    // A mapped world can need more space for its compressed index/vertex
    // pool than for the full atlas. Permit a single primary batch to take
    // that slack, leaving all existing claims and the entire atlas intact.
    // Keep it separate from pressure, which never resizes live buffers.
    private long _mappedExtra;
    public long MappedGeometryExtraBytes => _mappedExtra;
    public long TextureCapacityBytes => Current.GpuTextureBytes - _mappedExtra;

    internal bool TryReserveMappedGeometry(long bytes, long atlasBytes)
    {
        if (!Current.PreferMappedGeometry || _mappedExtra != 0 || bytes <= 0 || atlasBytes < 0) return false;
        long available = TextureCapacityBytes - DetailTextureBytes;
        if (bytes > available || atlasBytes > available - bytes) return false;
        _mappedExtra = bytes;
        return true;
    }

    internal void ReleaseMappedGeometry() => _mappedExtra = 0;

    internal bool ClaimAtlas(long bytes)
    {
        if (bytes <= 0 || bytes > TextureCapacityBytes - DetailTextureBytes) return false;
        _atlasBytes += bytes;
        return true;
    }

    internal void ReleaseAtlas(long bytes)
    {
        if (bytes < 0 || bytes > _atlasBytes) throw new ArgumentOutOfRangeException(nameof(bytes));
        _atlasBytes -= bytes;
    }
    public long UploadedTextureBytes => _textures?.UploadedBytes ?? 0;

    /// <summary>Obtain a complete, ready-to-sample view. A request can only change the
    /// selected texture at the next frame boundary. Custom renderers can use this too.</summary>
    public Texture2D ResolveTexture(Texture2D source, float projectedPixels)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.WorldPages == null) return source;
        return (_textures ??= new WorldTextureCache()).Resolve(source, projectedPixels, Device.MaxTextureSize);
    }
    public WorldPageCache Pages => _pages ??= new WorldPageCache(Current);
    internal void ReleasePages()
    {
        _textures?.Dispose();
        _textures = null;
        _pages?.Dispose();
        _pages = null;
    }

    public WorldDeviceProfile Device { get; }
    public WorldRenderBudget Current { get; private set; }
    /// <summary>Disable during deterministic captures and when supplying Observe manually.</summary>
    public bool AutomaticFrameSampling { get; set; } = true;

    public WorldRenderGovernor(WorldDeviceProfile device)
    {
        Device = device;
        Current = WorldRenderBudget.Resolve(in device);
    }

    /// <summary>Restore the device's starting quality and restart frame sampling
    /// after a manual mode change. Preserves the page cache, in-flight transfers,
    /// and texture claims. Does not change AutomaticFrameSampling.</summary>
    public void ResetPressure()
    {
        _warmup = _elapsed = 0;
        _count = _slow = _overThirty = _stable = _pressure = _hold = _shortSide = 0;
        Current = WorldRenderBudget.Resolve(Device);
    }

    internal void BeginFrame(long frame, double milliseconds, int shortSide)
    {
        if (frame == _lastFrame) return;
        _lastFrame = frame;
        // Fixed-step captures still need IO completions and texture/geometry uploads.
        _pages?.BeginFrame(Current);
        _textures?.BeginFrame(Pages, Current with { GpuTextureBytes = TextureCapacityBytes - _atlasBytes });
        if (!AutomaticFrameSampling) return;
        if (_warmup < 4000)
        {
            if (milliseconds is > 0 and <= 250) _warmup += milliseconds;
            return;
        }
        Observe(milliseconds, shortSide);
    }

    public bool Observe(double milliseconds, int nativeShortSide)
    {
        if (!(milliseconds > 0 && milliseconds <= 250) || nativeShortSide <= 0)
        {
            _elapsed = _count = _slow = _overThirty = _stable = 0;
            return false;
        }

        if (nativeShortSide != _shortSide)
        {
            _shortSide = nativeShortSide;
            if (Current.RenderScale < 1f && Current.RenderScale * nativeShortSide < 540)
            {
                _elapsed = _count = _slow = _overThirty = _stable = 0;
                _hold = 1;
                Current = WorldRenderBudget.Resolve(Device, _pressure, nativeShortSide);
                return true;
            }
        }

        _elapsed += milliseconds;
        _count++;
        if (milliseconds > 19) _slow++;
        if (milliseconds > 1000.0 / 30) _overThirty++;
        if (_elapsed < 2000) return false;
        double mean = _elapsed / _count;
        bool constrained = mean > 19.25 && _slow * 5 > _count;
        // Reserve the final handheld step for sustained sub-30 fps. A few
        // long page uploads should not lower resolution on a healthy GPU.
        bool severe = Device.IsHandheld && mean > 1000.0 / 30 && _overThirty * 5 > _count;
        bool spare = _pressure == 4 ? mean < 21.5 : mean < 17.4 && _slow * 12 < _count;
        _elapsed = _count = _slow = _overThirty = 0;
        if (_hold > 0) { _hold--; return false; }

        int prior = _pressure;
        if ((constrained && _pressure < 3) || severe)
        {
            _stable = 0;
            _pressure = Math.Min(4, _pressure + 1);
        }
        else
        {
            _stable = spare && _pressure > 0 ? _stable + 1 : 0;
            if (_stable >= 5) _pressure--;
        }
        if (_pressure == prior) return false;
        _hold = 1;
        _stable = 0;
        Current = WorldRenderBudget.Resolve(Device, _pressure, nativeShortSide);
        return true;
    }
}