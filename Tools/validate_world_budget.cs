#!/usr/bin/env dotnet
#:project ../XEngine.Runtime/XEngine.Runtime.csproj
#:property AssemblyName=XEngine.Runtime.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_world_budget.cs [-- WebGPU|Vulkan]
using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Rendering.RayTracing;
using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;
using XEngine.Vector;

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

static void Sample(WorldRenderGovernor governor, double ms, int count, int side = 1080)
{
    for (int i = 0; i < count; i++) governor.Observe(ms, side);
}

const long MiB = 1024L * 1024L;
var desktop = new WorldDeviceProfile(false, false, true, true, 16384, 16384 * MiB, 32768 * MiB);
var browser = desktop with { IsBrowser = true, LocalMemoryBytes = 0, SystemMemoryBytes = 0 };
var phone = browser with { IsHandheld = true, MaxTextureSize = 8192, SystemMemoryBytes = 6144 * MiB };
var limited = phone with { SystemMemoryBytes = 1024 * MiB, MaxTextureSize = 4096, SupportsCompute = false };
Check(WorldRenderBudget.Resolve(desktop).ExpansionBuffers == 8, "Desktop expansion cache");
Check(WorldRenderBudget.Resolve(desktop).PreferSectionFiltering &&
    WorldRenderBudget.Resolve(desktop with { LocalMemoryBytes = 12L << 30 }).PreferSectionFiltering &&
    !WorldRenderBudget.Resolve(desktop with { LocalMemoryBytes = 8L << 30 }).PreferSectionFiltering &&
    !WorldRenderBudget.Resolve(desktop with { IsBrowser = true }).PreferSectionFiltering &&
    !WorldRenderBudget.Resolve(desktop with { SupportsCompute = false }).PreferSectionFiltering &&
    !WorldRenderBudget.Resolve(phone).PreferSectionFiltering,
    "Same-frame filtering must respect spare index memory and device capabilities.");
Check(WorldRenderBudget.Resolve(browser).ExpansionBuffers == 4, "Unknown browser expansion cache");
Check(WorldRenderBudget.Resolve(phone).ExpansionBuffers == 3, "Handheld expansion cache");
Check(WorldRenderBudget.Resolve(phone with { LocalMemoryBytes = 1L << 30 }).ExpansionBuffers == 1, "GPU-limited cache");
Check(WorldRenderBudget.Resolve(limited).ExpansionBuffers == 1, "Minimum expansion storage");
foreach (var profile in new[] { desktop, browser, browser with { SystemMemoryBytes = 2048 * MiB } })
{
    var governor = new WorldRenderGovernor(profile);
    var before = governor.Current;
    Sample(governor, 38, 550);
    var now = governor.Current;
    Check(now.RenderScale == 1 && now.PixelErrorScale == 1 && now.MaxGiUpdates == int.MaxValue, "Desktop downgrade");
    Check(now.UploadBytesPerFrame < before.UploadBytesPerFrame && now.ConcurrentReads < before.ConcurrentReads, "No IO pacing");
    Check(now.GeometryBytes == before.GeometryBytes && now.TextureBytes == before.TextureBytes, "Frame spike evicted assets");
}
var high = WorldRenderBudget.Resolve(desktop);
var low = WorldRenderBudget.Resolve(limited);
var smallGpu = WorldRenderBudget.Resolve(desktop with { LocalMemoryBytes = 1024 * MiB });
Check(low.GeometryBytes < high.GeometryBytes && low.TextureBytes < high.TextureBytes &&
    smallGpu.GeometryBytes + smallGpu.TextureBytes <= 1024 * MiB / 5, "Device limits missing");
Check(low.MaxGiQuality == GiQuality.Low && low.ConcurrentReads <= 2, "Small device budget");
var compact = phone with { IsBrowser = false, SystemMemoryBytes = 3919 * MiB };
var mid = WorldRenderBudget.Resolve(compact);
Check(mid.BatchGeometryBytes > mid.GeometryBytes && mid.GeometryCacheBytes >= 16 * MiB &&
    mid.BatchGeometryBytes + mid.GeometryCacheBytes == 2 * mid.GeometryBytes, "Handheld geometry memory was double counted");
Check(mid.ConcurrentReads > 2 && mid.UploadBytesPerFrame <= 2 * MiB && mid.StagingBytes <= 24 * MiB,
    "Local IO width changed staging or upload capacity");
var paired = new WorldRenderGovernor(compact);
long textureLimit = paired.Current.GpuTextureBytes;
Check(paired.ClaimAtlas(MiB), "Existing atlas");
Check(!paired.TryReserveMappedGeometry(long.MaxValue, 0) &&
    !paired.TryReserveMappedGeometry(1, long.MaxValue) &&
    !paired.TryReserveMappedGeometry(textureLimit, 0) &&
    !paired.TryReserveMappedGeometry(40 * MiB, textureLimit - 40 * MiB) &&
    paired.MappedGeometryExtraBytes == 0, "Overcommitted paired pools");
Check(paired.TryReserveMappedGeometry(40 * MiB, 46 * MiB) &&
    paired.TextureCapacityBytes + paired.MappedGeometryExtraBytes == textureLimit &&
    paired.TextureCapacityBytes == textureLimit - 40 * MiB &&
    !paired.TryReserveMappedGeometry(1, 0), "Primary batch reservation");
long free = paired.TextureCapacityBytes - MiB;
Check(!paired.ClaimAtlas(free + 1) && paired.ClaimAtlas(free) &&
    paired.DetailTextureBytes == paired.TextureCapacityBytes, "Secondary atlas overbooked the pool");
Sample(paired, 38, 550);
Check(paired.TextureCapacityBytes == paired.DetailTextureBytes && paired.Current.Pressure > 0,
    "Pressure reset live reservations");
paired.ResetPressure();
Check(!paired.ClaimAtlas(1) && paired.MappedGeometryExtraBytes == 40 * MiB, "Reset lost a live claim");
paired.ReleaseMappedGeometry();
Check(paired.TextureCapacityBytes == textureLimit && paired.ClaimAtlas(40 * MiB), "Reservation not returned");
paired.ReleaseAtlas(textureLimit);
Check(!new WorldRenderGovernor(desktop).TryReserveMappedGeometry(1, 0) &&
    !new WorldRenderGovernor(limited).TryReserveMappedGeometry(1, 0), "Unmapped devices must retain their normal budgets");
var constrained = WorldRenderBudget.Resolve(compact, 3);
Check(constrained.ConcurrentReads < mid.ConcurrentReads &&
    constrained.BatchGeometryBytes == mid.BatchGeometryBytes && constrained.GeometryCacheBytes == mid.GeometryCacheBytes,
    "Pressure must pace transfers without invalidating buffer sizes");
var tiny = mid with { GeometryBytes = MiB };
Check(tiny.BatchGeometryBytes == MiB && tiny.GeometryCacheBytes == MiB, "Cannot reassign space in a tiny cache");
Check(high.BatchGeometryBytes == high.GeometryBytes && high.GeometryCacheBytes == high.GeometryBytes &&
    low.BatchGeometryBytes == low.GeometryBytes && low.GeometryCacheBytes == low.GeometryBytes, "Unexpected pool transfer");
var browserFull = WorldRenderBudget.Resolve(browser);
var busy = WorldRenderBudget.Resolve(browser, 3);
Check(mid.GeometryBytes > 80 * MiB && mid.GeometryBytes + mid.TextureBytes <= compact.SystemMemoryBytes / 24,
    "Usable handheld RAM should support a stable geometry pool without crossing the memory cap");
Check(WorldRenderBudget.Resolve(compact with { SupportsCompute = false }).GeometryBytes <= 40 * MiB,
    "Weak adapter was assigned a large page pool");
var fastBrowser = WorldRenderBudget.Resolve(desktop with { IsBrowser = true });
var fastBusy = WorldRenderBudget.Resolve(desktop with { IsBrowser = true }, 3);
Check(fastBrowser.GeometrySliceMilliseconds > browserFull.GeometrySliceMilliseconds &&
    fastBusy.GeometrySliceMilliseconds < fastBrowser.GeometrySliceMilliseconds &&
    fastBusy.GeometryUpdateSegments == fastBrowser.GeometryUpdateSegments &&
    fastBusy.GeometryPixelError == high.GeometryPixelError, "Unexpected desktop browser pacing");
Check(browserFull.GeometryUpdateSegments == 2 && busy.GeometryUpdateSegments == 2 &&
    fastBrowser.GeometryUpdateSegments == 6 &&
    WorldRenderBudget.Resolve(desktop with { IsBrowser = true, LocalMemoryBytes = 14L << 30 }).GeometryUpdateSegments == 3 &&
    WorldRenderBudget.Resolve(browser with { SupportsCompute = false }).GeometryUpdateSegments == 1 &&
    high.GeometryUpdateSegments == 2 && WorldRenderBudget.Resolve(desktop, 3).GeometryUpdateSegments == 2 &&
    WorldRenderBudget.Resolve(desktop with { LocalMemoryBytes = 12L << 30 }).GeometryUpdateSegments == 2 &&
    WorldRenderBudget.Resolve(desktop with { LocalMemoryBytes = 10L << 30 }).GeometryUpdateSegments == 1 &&
    WorldRenderBudget.Resolve(desktop with { SupportsCompute = false }).GeometryUpdateSegments == 1 &&
    WorldRenderBudget.Resolve(phone).GeometryUpdateSegments == 1,
    "Geometry update sets do not match the expansion budget");
Check(fastBrowser.PreferReflectionFiltering && fastBusy.PreferReflectionFiltering &&
    high.PreferReflectionFiltering && !fastBrowser.PreferSectionFiltering &&
    !browserFull.PreferReflectionFiltering && !WorldRenderBudget.Resolve(phone).PreferReflectionFiltering &&
    !WorldRenderBudget.Resolve(desktop with { IsBrowser = true, SupportsCompute = false }).PreferReflectionFiltering,
    "Reflection filtering has a separate browser cost and must respect memory and compute limits");
Check(browserFull.GeometryPixelError == .36f && busy.GeometryPixelError == .36f && high.GeometryPixelError == .36f &&
    busy.GeometrySliceMilliseconds < browserFull.GeometrySliceMilliseconds, "Browser CPU pacing changed detail");
Check(low.GeometryPixelError > WorldRenderBudget.Resolve(phone).GeometryPixelError &&
    WorldRenderBudget.Resolve(phone, 3).GeometryPixelError > WorldRenderBudget.Resolve(phone).GeometryPixelError,
    "Handheld detail budget ignores hardware or sustained load");
var g = new WorldRenderGovernor(phone);
using var testOwner = new GameObject("Budget test");
var standalone = testOwner.AddComponent<VirtualGeometryRenderer>();
Check(standalone.PixelError == 0 && standalone.ThresholdFor(null) == high.GeometryPixelError &&
    standalone.ThresholdFor("ShadowCaster") == high.GeometryPixelError * standalone.ShadowPixelErrorScale,
    "A new renderer did not inherit the automatic target.");
standalone.PixelError = 1.125f;
Check(standalone.ThresholdFor("Opaque") == 1.125f &&
    VirtualGeometryRenderer.ResolvePixelError(float.NaN, g) == g.Current.GeometryPixelError,
    "Explicit or invalid renderer overrides changed automatic policy.");
Check(VirtualGeometryRenderer.ResolvePixelError(0, new WorldRenderGovernor(desktop)) == high.GeometryPixelError,
    "Standalone desktop and batch thresholds differ.");
Check(g.Current.GpuTextureBytes == 384 * MiB && low.GpuTextureBytes <= 128 * MiB &&
    WorldRenderBudget.Resolve(phone with { SystemMemoryBytes = 0 }).GpuTextureBytes == 256 * MiB,
    "Browser atlas budget should scale with known device capacity");
Sample(g, 16.67, 300);
Sample(g, 86, 1);
Sample(g, 16.67, 280);
Sample(g, 1100, 1);
Sample(g, double.NaN, 1);
Check(g.Current.Pressure == 0, "A single stall lowered quality");
Sample(g, 29, 540);
Check(VirtualGeometryRenderer.ResolvePixelError(0, g) == g.Current.GeometryPixelError &&
    VirtualGeometryRenderer.ResolvePixelError(1.125f, g) == 1.125f * g.Current.PixelErrorScale,
    "Handheld pressure was ignored or applied twice.");
Check(g.Current.RenderScale == .625f && g.Current.MaxGiUpdates < 24, "Overload failed to settle");
Sample(g, 16.67, 500);
Check(g.Current.RenderScale == .625f, "Recovery hysteresis failed");
Sample(g, 16.67, 2400);
Check(g.Current.RenderScale == 1, "Full resolution failed to recover");
Sample(g, 26, 1200, 720);
Check(g.Current.RenderScale == .75f, "Dropped below the handheld resolution floor");
g.Observe(20, 512);
Check(g.Current.RenderScale == 1, "Window resize left the short side below the floor");
// Sustained 20 fps, recovery and a high-refresh panel with rare stalls.
var hot = new WorldRenderGovernor(phone with { IsBrowser = false });
Sample(hot, 50, 400, 1216);
Check(hot.Current.Pressure == 4 && hot.Current.RenderScale == .5f &&
      hot.Current.GeometryPixelError == 3 && hot.Current.MaxGiUpdates > 0, "Sub-30 fps handheld did not adapt");
Sample(hot, 25, 480, 1216);
Check(hot.Current.Pressure == 4, "Unstable handheld recovery");
Sample(hot, 20, 600, 1216);
Check(hot.Current.Pressure == 3 && hot.Current.RenderScale == .625f, "Handheld did not leave the last step");
for (int k = 0; k < 80; k++)
{
    Sample(hot, 24, 9, 1216);
    Sample(hot, 145, 1, 1216);
}
Check(hot.Current.Pressure == 3, "Isolated stalls triggered emergency pressure");
Sample(hot, 50, 200, 800);
Check(hot.Current.Pressure == 4 && hot.Current.RenderScale == .75f, "Lost 540 pixel floor");
Sample(hot, 16, 4000, 800);
Check(hot.Current.Pressure == 0 && hot.Current.RenderScale == 1, "Long warm run failed to recover");
foreach (var pc in new[] { desktop, browser })
{
    var full = new WorldRenderGovernor(pc);
    Sample(full, 65, 500, 2160);
    Check(full.Current.Pressure == 3 && full.Current.RenderScale == 1 &&
        full.Current.GeometryPixelError == .36f, "Handheld pressure leaked to desktop");
}
var heldPages = g.Pages;
Check(g.ClaimAtlas(1024), "Atlas reservation failed");
g.AutomaticFrameSampling = false;
g.ResetPressure();
Check(g.Current.Pressure == 0 && g.Current.RenderScale == 1 && !g.AutomaticFrameSampling &&
    ReferenceEquals(heldPages, g.Pages) && g.DetailTextureBytes == 1024, "A pressure reset discarded the working set");
g.ReleaseAtlas(1024);
g.ReleasePages();
var frozen = new WorldRenderGovernor(phone) { AutomaticFrameSampling = false };
for (int i = 0; i < 500; i++) frozen.BeginFrame(i, 40, 1080);
Check(frozen.Current.Pressure == 0, "Offline capture caused a quality drop");
frozen.AutomaticFrameSampling = true;
for (int i = 500; i < 900; i++) frozen.BeginFrame(500, 40, 1080);
Check(frozen.Current.Pressure == 0, "Repeated view was counted many times");

var lighting = SurfaceCacheSettings.FromScene(new Scene.GiParams
{
    Enable = true, Method = GiMethod.SurfaceCache, Quality = GiQuality.Ultra, CacheUpdatesPerFrame = 80
});
var initial = WorldRenderBudget.Resolve(phone).Limit(in lighting);
var slower = WorldRenderBudget.Resolve(phone, 3, 1080).Limit(in lighting);
using var rays = new SurfaceCacheRayScene();
using var cache = new SurfaceCacheGiContext(in initial, rays);
cache.BeginFrame(Float3.Zero, Float3.UnitZ);
var key = new SurfaceCachePatchKey(1, 0, 0, 0, Float3.UnitY);
cache.RequestPatch(key, Float3.Zero, Float3.UnitY, out _).Confidence = .8f;
cache.Reconfigure(in slower);
Check(slower.UpdatesPerFrame < initial.UpdatesPerFrame && cache.Patches.TryGet(key, out var kept)
    && kept.Confidence == .8f, "Changing the update budget lost warm GI");
Console.WriteLine("PASS desktop fidelity, adaptive IO, device limits, frame windows, recovery, freeze and warm GI");

if (args.Length == 0) return;
GraphicsBackendSelection.Preferred = Enum.Parse<GraphicsBackend>(args[0], true);
Graphics.Initialize(debug: true);
try
{
    var actual = WorldDeviceProfile.Detect();
    var budget = WorldRenderBudget.Resolve(actual);
    Console.WriteLine($"{Graphics.BackendDevice?.Capabilities.BackendName} GPU={actual.LocalMemoryBytes / MiB} MiB RAM={actual.SystemMemoryBytes / MiB} MiB " +
        $"geometry={budget.GeometryBytes / MiB} MiB textures={budget.TextureBytes / MiB} MiB staging={budget.StagingBytes / MiB} MiB " +
        $"scale={budget.RenderScale} errorScale={budget.PixelErrorScale} geometryError={budget.GeometryPixelError}");
    Check(actual.MaxTextureSize > 0 && actual.SupportsCompute, "RHI device information unavailable");
}
finally
{
    Graphics.Dispose();
}
