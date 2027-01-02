using System;
using System.Diagnostics;
using System.IO;
using XEngine.Ecs;
using XEngine.Ecs.Editor;
using XEngine.Ecs.Graphics;
using XEngine.Ecs.Physics;
using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Dots.VoxelWorld;

/// <summary>Live full-stack DOTS large-world telemetry snapshot for HUD, JSON benchmarks, and MCP diagnostics.</summary>
public readonly record struct DotsVoxelTelemetrySnapshot(
    VoxelWorldTier Tier,
    int ViewDistance,
    int LoadedColumns,
    long ActiveVoxels,
    int VisibleColumns,
    int CulledColumns,
    long OpaqueTriangles,
    long WaterTriangles,
    int FloraEntities,
    int MobCount,
    int MobPartEntities,
    int ActiveFallingBlocks,
    int ActiveDebrisBodies,
    int DynamicVisibleInstances,
    int DynamicBatches,
    int TotalEcsEntities,
    int ActiveBlockSlabs,
    int ActiveLightSlabs,
    double SlabPoolMB,
    double SlabReuseRatio,
    double GenMs,
    double LightMs,
    double MeshMs,
    double UploadMs,
    double CullMs,
    double MobSimMs,
    double LtwMs,
    double BoundsMs,
    double DynExtractMs,
    double TotalCpuStepMs,
    long SteadyStateEcsAllocBytes,
    int RenderDrawCalls,
    long RenderTriangles,
    AllocatorTelemetrySnapshot Allocator,
    JobTelemetrySnapshot Jobs);

/// <summary>
/// Unified runtime host wiring together every DOTS voxel subsystem:
/// <see cref="VoxelSlabPool"/>, <see cref="VoxelWorldMap"/>, <see cref="ChunkStreamingSystem"/>,
/// <see cref="VoxelChunkRenderBridge"/>, <see cref="VoxelEcosystemSpawner"/>, <see cref="VoxelEcosystemSimulator"/>,
/// <see cref="VoxelEditController"/>, <see cref="PhysicsWorldBridge"/> (Jitter2), and
/// <see cref="EcsRenderWorld"/> + <see cref="XEngineRenderPipelineEcsSink"/>.
/// </summary>
public sealed class DotsVoxelWorldHost : IDisposable
{
    public VoxelSlabPool SlabPool { get; }
    public VoxelWorldMap WorldMap { get; }
    public VoxelMeshBufferPool MeshBufferPool { get; }
    public World EcsWorld { get; }
    public LocalToWorldSystem LocalToWorldSystem { get; }
    public ChunkStreamingSystem StreamingSystem { get; }
    public VoxelChunkRenderBridge ChunkRenderBridge { get; }
    public WaterFlowSystem WaterFlow { get; }
    public VoxelSkyAndHeldItemRenderer SkyAndHeldRenderer { get; }
    public VoxelGliderCharacterRenderer GliderRenderer { get; }
    public VoxelParticleRenderer ParticleRenderer { get; }
    public VoxelBlockHighlightRenderer BlockHighlightRenderer { get; }
    public VoxelInventory Inventory { get; } = new();
    public VoxelPlayerVitals Vitals { get; } = new();
    public VoxelFurnaceState ActiveFurnace { get; } = new();
    public VoxelWeatherSystem Weather { get; } = new();
    public VoxelWorldSaveSystem SaveSystem { get; } = new();
    public VoxelProceduralAudio Audio { get; } = new();
    public VoxelMiningTracker Mining { get; } = new();
    public VoxelEcosystemSpawner EcosystemSpawner { get; }
    public VoxelEcosystemSimulator EcosystemSimulator { get; }
    public VoxelEditController EditController { get; }
    public Jitter2EcsPhysicsBackend PhysicsBackend { get; }
    public PhysicsWorldBridge PhysicsBridge { get; }
    public XEngineRenderPipelineEcsSink DynamicRhiSink { get; }
    public XEngineRhiGraphicsBackend DynamicRhiBackend { get; }
    public EcsRenderWorld DynamicRenderWorld { get; }

    public Texture2DArray? VoxelAtlas { get; private set; }
    public Texture2D? MaterialLut { get; private set; }
    public Material? TerrainMaterial { get; private set; }
    public Material? CutoutMaterial { get; private set; }
    public Material? WaterMaterial { get; private set; }
    public VoxelDynamicAssets? DynamicAssets { get; private set; }

    public VoxelWorldTier ActiveTier { get; private set; }
    public VoxelGraphicsPreset GraphicsPreset { get; private set; } = VoxelGraphicsPreset.High;
    public float TimeOfDay { get; set; } = 0.24f; // 0.25 = crisp golden morning, 0.50 = dusk, 0.75 = starlight night
    public bool AutoDayCycle { get; set; }
    public bool EnableGpuRendering { get; }
    public bool EnableSurvivalLoop { get; set; }
    public bool TrackWorldDeltas { get; set; }
    public bool CraftingPanelOpen { get; set; }
    public Float3 SpawnPoint { get; set; } = new(0f, 70f, 0f);
    public string DefaultSavePath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "XEngine", "DotsVoxelWorld", "survival_world.xvw");
    public string StatusToast => _toastTimer > 0f ? _toastText : string.Empty;

    // Dynamic real-time handheld light (holding Torch / Lantern / Campfire illuminates caves & night terrain!)
    public bool HandLightEnabled { get; set; }
    public Float3 HandLightPosition { get; set; }
    public float HandLightRadius { get; set; } = 14.0f;
    public Float3 HandLightColor { get; set; } = new(1.30f, 0.84f, 0.40f);
    public float HandLightIntensity { get; set; } = 1.0f;

    private EntityQuery _columnQuery;
    private readonly int _worldSeed;
    private string _toastText = string.Empty;
    private float _toastTimer;
    private float _hostileSpawnTimer = 5.0f;
    private uint _hostileRng = 0x8F23C15Du;
    private Float3 _lastSunDir = new(0.48f, 0.78f, 0.40f);
    private float _lastDayFactor = 1.0f;
    private float _cachedAtmosTimeOfDay = float.NaN;
    private float _cachedAtmosRain = float.NaN;
    private float _cachedAtmosThunder = float.NaN;
    private float _cachedAtmosFlash = float.NaN;
    private int _cachedAtmosViewDist = -1;
    private DirectionalLight? _cachedSunLight;
    private Float3 _cachedSunActiveDir;
    private float _cachedSunIntensity = float.NaN;
    private float _cachedSunShadowStrength = float.NaN;
    private bool _cachedHandLightValid;
    private bool _cachedHandLightEnabled;
    private Float3 _cachedHandLightPos;
    private float _cachedHandLightRadius;
    private float _cachedHandLightIntensity;
    private int _lastDynamicVisible;
    private double _lastDynExtractMs;
    private double _lastTotalStepMs;
    private long _lastStepAllocBytes;
    private bool _gpuInitialized;
    private bool _disposed;

    public DotsVoxelWorldHost(
        VoxelWorldTier tier = VoxelWorldTier.PlayableDefault,
        VoxelWorldGenConfig? genConfig = null,
        bool enableGpuRendering = true)
    {
        ActiveTier = tier;
        EnableGpuRendering = enableGpuRendering;

        VoxelStreamingSettings settings = VoxelStreamingSettings.ForTier(tier);
        VoxelWorldGenConfig cfg = genConfig ?? VoxelWorldGenConfig.Default;
        _worldSeed = cfg.Seed;

        SlabPool = new VoxelSlabPool();
        WorldMap = new VoxelWorldMap(SlabPool, initialColumnCapacity: 4096);
        WorldMap.OnVoxelEdited = (wx, wy, wz, block) =>
        {
            if (TrackWorldDeltas) SaveSystem.RecordEdit(wx, wy, wz, block);
        };
        MeshBufferPool = new VoxelMeshBufferPool(initialCapacity: 2048);

        EcsWorld = new World("dots-voxel-world");
        LocalToWorldSystem = new LocalToWorldSystem();
        StreamingSystem = new ChunkStreamingSystem(WorldMap, cfg, settings);
        EcsWorld.AddSystem(StreamingSystem);
        EcsWorld.AddSystem(LocalToWorldSystem);

        ChunkRenderBridge = new VoxelChunkRenderBridge(WorldMap, MeshBufferPool);
        WaterFlow = new WaterFlowSystem(WorldMap);
        SkyAndHeldRenderer = new VoxelSkyAndHeldItemRenderer();
        GliderRenderer = new VoxelGliderCharacterRenderer();
        ParticleRenderer = new VoxelParticleRenderer();
        BlockHighlightRenderer = new VoxelBlockHighlightRenderer();
        EcosystemSpawner = new VoxelEcosystemSpawner(WorldMap);
        ApplyTierDensity(tier);
        EcosystemSimulator = new VoxelEcosystemSimulator(WorldMap, EcosystemSpawner, LocalToWorldSystem);
        EditController = new VoxelEditController(WorldMap, EcosystemSpawner, WaterFlow);
        EditController.OnBlockBroken = (pos, block) =>
        {
            if (_gpuInitialized) ParticleRenderer.EmitBlockBreakBurst(pos, block);
        };

        PhysicsBackend = new Jitter2EcsPhysicsBackend();
        PhysicsBridge = new PhysicsWorldBridge(EcsWorld.EntityManager, PhysicsBackend);

        DynamicRhiSink = new XEngineRenderPipelineEcsSink();
        DynamicRhiBackend = new XEngineRhiGraphicsBackend(DynamicRhiSink);
        DynamicRenderWorld = new EcsRenderWorld(EcsWorld.EntityManager, DynamicRhiBackend);

        // Hook streaming lifecycle directly to persisted delta replay, mesh slot & dynamic entity cleanup/spawning!
        StreamingSystem.OnColumnsGenerated = slots =>
        {
            unsafe
            {
                for (int i = 0; i < slots.Length; i++)
                {
                    VoxelColumnStorage* col = WorldMap.GetColumnPtr(slots[i]);
                    if (col != null && SaveSystem.ModifiedColumnCount > 0)
                        SaveSystem.ApplyColumnDeltas(WorldMap, col->ChunkX, col->ChunkZ);
                    EcosystemSpawner.PopulateColumn(EcsWorld.EntityManager, slots[i], cfg.Seed);
                }
            }
        };
        StreamingSystem.OnColumnUnloaded = (meshSlot, cx, cz) =>
        {
            if (meshSlot >= 0) ChunkRenderBridge.ReleaseColumnMesh(meshSlot);
            EcosystemSpawner.DespawnColumn(EcsWorld.EntityManager, cx, cz);
        };

        _columnQuery = EcsWorld.EntityManager.Query(new EntityQueryBuilder()
            .WithAll<VoxelColumnComponent>()
            .WithAll<RenderBounds>()
            .WithAll<ChunkWorldRenderBounds>()
            .Build()).Inner;
    }

    public void InitializeGpuResources()
    {
        if (_gpuInitialized || !EnableGpuRendering) return;
        _gpuInitialized = true;

        VoxelAtlas = VoxelProceduralAtlas.CreateTexture2DArray();
        MaterialLut = VoxelProceduralAtlas.CreateMaterialLutTexture();
        TerrainMaterial = DotsVoxelShaderLibrary.CreateTerrainMaterial(VoxelAtlas, MaterialLut);
        CutoutMaterial = DotsVoxelShaderLibrary.CreateCutoutMaterial(VoxelAtlas, MaterialLut);
        WaterMaterial = DotsVoxelShaderLibrary.CreateWaterMaterial(VoxelAtlas);
        ChunkRenderBridge.SetMaterials(TerrainMaterial, CutoutMaterial, WaterMaterial);
        ChunkRenderBridge.AttachToRenderPipeline();

        SkyAndHeldRenderer.InitializeGpuResources();
        SkyAndHeldRenderer.AttachToRenderPipeline();

        GliderRenderer.InitializeGpuResources();
        GliderRenderer.AttachToRenderPipeline();

        ParticleRenderer.InitializeGpuResources();
        ParticleRenderer.AttachToRenderPipeline();

        BlockHighlightRenderer.InitializeGpuResources();
        BlockHighlightRenderer.AttachToRenderPipeline();

        DynamicAssets = new VoxelDynamicAssets();
        DynamicAssets.RegisterAll(DynamicRhiSink, dynamicMobShadows: GraphicsPreset == VoxelGraphicsPreset.Ultra);
        DynamicRhiSink.AttachToRenderPipeline();
    }

    public VoxelGraphicsPreset CycleGraphicsPreset(Camera? camera, DirectionalLight? sun = null)
    {
        DirectionalLight? activeSun = sun ?? _cachedSunLight;
        GraphicsPreset = (VoxelGraphicsPreset)(((int)GraphicsPreset + 1) % 3);
        if (camera is not null && activeSun is not null)
            DotsVoxelShaderLibrary.ConfigureVibrantCameraAndSun(camera, activeSun, enableSoftShadows: true, preset: GraphicsPreset);
        DynamicAssets?.SetDynamicMobShadows(DynamicRhiSink, GraphicsPreset == VoxelGraphicsPreset.Ultra);
        _cachedAtmosTimeOfDay = float.NaN;
        ShowToast($"Graphics Quality: {GraphicsPreset} ([F7] to cycle High / Ultra / Performance)");
        return GraphicsPreset;
    }

    public void SetTier(VoxelWorldTier tier)
    {
        ActiveTier = tier;
        StreamingSystem.Settings = VoxelStreamingSettings.ForTier(tier);
        ApplyTierDensity(tier);
    }

    private void ApplyTierDensity(VoxelWorldTier tier)
    {
        switch (tier)
        {
            case VoxelWorldTier.PlayableDefault:
                EcosystemSpawner.MaxFloraPerColumn = 18;
                EcosystemSpawner.MaxMobsPerColumn = 2;
                break;
            case VoxelWorldTier.LargeWorldStress:
                EcosystemSpawner.MaxFloraPerColumn = 28;
                EcosystemSpawner.MaxMobsPerColumn = 2;
                break;
            case VoxelWorldTier.ExtremeFlythrough:
                EcosystemSpawner.MaxFloraPerColumn = 18;
                EcosystemSpawner.MaxMobsPerColumn = 1;
                break;
        }
    }

    /// <summary>Synchronously populates and meshes an entire world ring around <paramref name="centerWorld"/>.</summary>
    public void BootstrapWorldRing(Float3 centerWorld, int? radiusOverride = null, bool uploadToGpu = true)
    {
        ColumnCoord center = VoxelCoords.WorldToColumn(centerWorld);
        int radius = radiusOverride ?? StreamingSystem.Settings.ViewDistance;
        StreamingSystem.StreamRingImmediate(EcsWorld.EntityManager, center, radius, StreamingSystem.Settings.CircularRing);
        ChunkRenderBridge.ProcessDirtyColumns(
            EcsWorld.EntityManager,
            _columnQuery,
            center,
            StreamingSystem.Settings.Lod1StartDistance,
            maxMeshPerFrame: 10_000,
            maxUploadPerFrame: uploadToGpu ? 10_000 : 0,
            uploadToGpu: uploadToGpu);
    }

    public void ShowToast(string message, float durationSeconds = 2.8f)
    {
        _toastText = message ?? string.Empty;
        _toastTimer = durationSeconds;
    }

    public bool QuickSave(Float3 playerPos, float yaw, float pitch, string? filePath = null)
    {
        string path = filePath ?? DefaultSavePath;
        SaveSystem.SaveToFile(path, _worldSeed, TimeOfDay, Weather.TargetWeather, playerPos, yaw, pitch, Vitals, Inventory, ActiveFurnace);
        ShowToast($"Saved world ({SaveSystem.RecordedEditCount} block edits) -> {Path.GetFileName(path)}");
        return true;
    }

    public bool QuickLoad(out VoxelWorldSaveSystem.LoadedWorldState state, string? filePath = null)
    {
        string path = filePath ?? DefaultSavePath;
        if (!SaveSystem.LoadFromFile(path, WorldMap, Vitals, Inventory, ActiveFurnace, out state))
        {
            ShowToast("No saved world found yet (press F6 to save)");
            return false;
        }
        TimeOfDay = state.TimeOfDay;
        Weather.SetWeather(state.Weather, immediate: true);
        ShowToast($"Loaded world ({SaveSystem.RecordedEditCount} block edits restored)");
        return true;
    }

    /// <summary>Updates streaming, lighting/meshing/uploads, dynamic ECS simulation, culling, and day-night atmosphere.</summary>
    public void StepFrame(
        Float3 focusWorldPos,
        in RenderCullingVolume frustum,
        float dt,
        DirectionalLight? sunLight = null,
        Camera? camera = null,
        bool uploadToGpu = true)
    {
        long tStart = Stopwatch.GetTimestamp();
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();

        if (AutoDayCycle)
            TimeOfDay = (TimeOfDay + dt * 0.012f) % 1.0f;

        if (_toastTimer > 0f)
            _toastTimer = MathF.Max(0f, _toastTimer - dt);

        if (Weather.Update(dt))
            Audio.Play(VoxelSfxKind.ThunderClap, 0.85f, 0.92f);

        ActiveFurnace.Update(dt, WorldMap);

        if (EnableGpuRendering && _gpuInitialized)
        {
            UpdateAtmosphere(sunLight, camera);
            SkyAndHeldRenderer.Update(camera, _lastSunDir, _lastDayFactor, dt);
            Float3 particleAnchor = camera is not null ? camera.Transform.Position : focusWorldPos;
            ParticleRenderer.Update(WorldMap, particleAnchor, SampleBiomeAt(particleAnchor), _lastDayFactor, dt, Weather.RainStrength);
        }

        // 0. Bounded zero-alloc MC fluid flow propagation (WaterFlow1..7, WaterFalling, Lava)
        WaterFlow.Update(dt);

        // 1. Ring streaming & parallel AVX2 TerrainGenJob
        StreamingSystem.SetFocusWorldPosition(focusWorldPos);
        var streamState = new SystemState(EcsWorld);
        StreamingSystem.OnUpdate(ref streamState);

        // 2. Parallel lighting, greedy meshing & time-budgeted GPU upload (prevents chunk-border GC/upload hitches!)
        VoxelStreamingSettings s = StreamingSystem.Settings;
        ChunkRenderBridge.ProcessDirtyColumns(
            EcsWorld.EntityManager,
            _columnQuery,
            StreamingSystem.FocusColumn,
            s.Lod1StartDistance,
            s.MaxMeshColumnsPerFrame,
            uploadToGpu ? s.MaxUploadsPerFrame : 0,
            uploadToGpu,
            maxUploadMs: 1.25);

        // 3. Parallel Mob AI, hierarchical Parent->Child limbs, falling sand, Jitter2 debris, LTW, bounds
        bool survivalActive = EnableSurvivalLoop && !Inventory.CreativeMode;
        EcosystemSimulator.Step(EcsWorld, PhysicsBridge, dt, focusWorldPos, _lastDayFactor, pursuePlayer: survivalActive);

        if (EnableSurvivalLoop)
        {
            EcosystemSimulator.StepSurvivalInteractions(
                EcsWorld.EntityManager, focusWorldPos, Inventory, survivalActive, dt,
                out int pickedUp, out float hostileDmg);

            if (pickedUp > 0)
            {
                Vitals.AddXp(pickedUp * 0.05f);
                Audio.Play(VoxelSfxKind.ItemPickup, 0.65f, 1.05f);
            }
            if (hostileDmg > 0f && Vitals.ApplyDamage(hostileDmg))
                Audio.Play(VoxelSfxKind.PlayerHurt, 0.78f, 1.0f);

            // Spawn night hostile zombies & skeletons smoothly at perimeter during survival night!
            if (survivalActive && _lastDayFactor < 0.34f)
            {
                _hostileSpawnTimer -= dt;
                if (_hostileSpawnTimer <= 0f)
                {
                    _hostileSpawnTimer = 9.0f;
                    TrySpawnNightHostileNear(focusWorldPos);
                }
            }
        }

        // 4. 2-level AVX2 Frustum culling over terrain columns (+ quantized static shadow ring) & dynamic ECS entities
        Float3? shadowCamPos = camera is not null ? camera.Transform.Position : focusWorldPos;
        float shadowDist = (sunLight is not null && sunLight.CastShadows) ? sunLight.ShadowDistance : 0f;
        ChunkRenderBridge.CullVisibleColumns(EcsWorld.EntityManager, _columnQuery, in frustum, shadowCamPos, shadowDist);

        long tDyn = Stopwatch.GetTimestamp();
        _lastDynamicVisible = DynamicRenderWorld.ExtractAndSubmitShared(in frustum);
        _lastDynExtractMs = (Stopwatch.GetTimestamp() - tDyn) * 1000.0 / Stopwatch.Frequency;

        _lastStepAllocBytes = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
        _lastTotalStepMs = (Stopwatch.GetTimestamp() - tStart) * 1000.0 / Stopwatch.Frequency;
    }

    public void UpdateAtmosphere(DirectionalLight? sunLight, Camera? camera)
    {
        float rain = Weather.RainStrength;
        float thunder = Weather.ThunderStrength;
        float flash = Weather.LightningFlash;
        int viewDist = StreamingSystem.Settings.ViewDistance;

        bool atmosChanged =
            float.IsNaN(_cachedAtmosTimeOfDay)
            || MathF.Abs(TimeOfDay - _cachedAtmosTimeOfDay) > 1e-4f
            || MathF.Abs(rain - _cachedAtmosRain) > 1e-3f
            || MathF.Abs(thunder - _cachedAtmosThunder) > 1e-3f
            || MathF.Abs(flash - _cachedAtmosFlash) > 1e-3f
            || viewDist != _cachedAtmosViewDist
            || !ReferenceEquals(sunLight, _cachedSunLight);

        // Update dynamic handheld light ONLY when toggled or moved (> 0.05m) so material versions don't churn when idle!
        float handIntensity = HandLightEnabled ? HandLightIntensity : 0f;
        float handRadius = HandLightEnabled ? HandLightRadius : 0f;
        bool handChanged = !_cachedHandLightValid
            || HandLightEnabled != _cachedHandLightEnabled
            || (HandLightEnabled && (
                Float3.DistanceSquared(HandLightPosition, _cachedHandLightPos) > 0.0025f
                || MathF.Abs(handRadius - _cachedHandLightRadius) > 1e-3f
                || MathF.Abs(handIntensity - _cachedHandLightIntensity) > 1e-3f));

        if (!atmosChanged && !handChanged)
            return;

        if (handChanged)
        {
            _cachedHandLightValid = true;
            _cachedHandLightEnabled = HandLightEnabled;
            _cachedHandLightPos = HandLightPosition;
            _cachedHandLightRadius = handRadius;
            _cachedHandLightIntensity = handIntensity;

            if (TerrainMaterial is not null)
                DotsVoxelShaderLibrary.ApplyHandLightUniforms(TerrainMaterial, HandLightPosition, handRadius, HandLightColor, handIntensity);
            if (CutoutMaterial is not null)
                DotsVoxelShaderLibrary.ApplyHandLightUniforms(CutoutMaterial, HandLightPosition, handRadius, HandLightColor, handIntensity);
        }

        if (!atmosChanged)
            return;

        _cachedAtmosTimeOfDay = TimeOfDay;
        _cachedAtmosRain = rain;
        _cachedAtmosThunder = thunder;
        _cachedAtmosFlash = flash;
        _cachedAtmosViewDist = viewDist;
        _cachedSunLight = sunLight;

        // Sun arc across sky: TimeOfDay 0.20..0.38 = crisp 3/4 overhead Directional Sun, 0.42..0.56 = golden Sunset, 0.62..0.85 = starry Moonlit Night!
        float sunAngle = (TimeOfDay * MathF.PI * 2f) - MathF.PI * 0.1f;
        float sinY = MathF.Sin(sunAngle);
        float cosX = MathF.Cos(sunAngle);
        Float3 sunDir = Float3.Normalize(new Float3(cosX * 0.76f + 0.18f, MathF.Max(0.24f, sinY * 0.88f + 0.16f), -0.34f));
        float dayFactor = Math.Clamp((sinY + 0.22f) / 0.85f, 0.04f, 1.0f);
        float sunMask = SmoothStep(0.16f, 0.48f, dayFactor);
        float nightFactor = 1.0f - SmoothStep(0.24f, 0.58f, dayFactor);
        _lastSunDir = sunDir;
        _lastDayFactor = dayFactor;

        Float3 moonDir = Float3.Normalize(new Float3(-sunDir.X * 0.60f, MathF.Max(0.38f, 0.72f - sunDir.Y * 0.30f), MathF.Max(0.38f, sunDir.Z * 0.85f)));

        // Multi-stop Rayleigh/Mie sky dome & aerial horizon palette (no desaturated grey midpoint!)
        Color dayZenith = new(0.14f, 0.42f, 0.88f, 1f);
        Color goldenZenith = new(0.26f, 0.46f, 0.78f, 1f);
        Color sunsetZenith = new(0.18f, 0.22f, 0.48f, 1f);
        Color twilightZenith = new(0.06f, 0.09f, 0.24f, 1f);
        Color nightZenith = new(0.015f, 0.025f, 0.075f, 1f);

        Color dayHorizon = new(0.62f, 0.84f, 0.99f, 1f);
        Color goldenHorizon = new(0.92f, 0.78f, 0.58f, 1f);
        Color sunsetHorizon = new(1.05f, 0.50f, 0.24f, 1f);
        Color twilightHorizon = new(0.18f, 0.20f, 0.40f, 1f);
        Color nightHorizon = new(0.04f, 0.07f, 0.17f, 1f);

        Color zenithColor, horizonColor;
        if (dayFactor > 0.72f)
        {
            float t = (dayFactor - 0.72f) / 0.28f;
            zenithColor = LerpColor(goldenZenith, dayZenith, t);
            horizonColor = LerpColor(goldenHorizon, dayHorizon, t);
        }
        else if (dayFactor > 0.46f)
        {
            float t = (dayFactor - 0.46f) / 0.26f;
            zenithColor = LerpColor(sunsetZenith, goldenZenith, t);
            horizonColor = LerpColor(sunsetHorizon, goldenHorizon, t);
        }
        else if (dayFactor > 0.22f)
        {
            float t = (dayFactor - 0.22f) / 0.24f;
            zenithColor = LerpColor(twilightZenith, sunsetZenith, t);
            horizonColor = LerpColor(twilightHorizon, sunsetHorizon, t);
        }
        else
        {
            float t = Math.Clamp((dayFactor - 0.04f) / 0.18f, 0f, 1f);
            zenithColor = LerpColor(nightZenith, twilightZenith, t);
            horizonColor = LerpColor(nightHorizon, twilightHorizon, t);
        }

        // Dynamic Rain / Thunderstorm overcast & lightning flash sky modulation!
        if (rain > 0.01f || flash > 0.01f)
        {
            Color stormZenith = LerpColor(new Color(0.16f, 0.20f, 0.27f, 1f), new Color(0.05f, 0.07f, 0.12f, 1f), nightFactor);
            Color stormHorizon = LerpColor(new Color(0.38f, 0.44f, 0.52f, 1f), new Color(0.10f, 0.13f, 0.20f, 1f), nightFactor);
            float overcastT = Math.Clamp(rain * 0.68f + thunder * 0.22f, 0f, 0.88f);
            zenithColor = LerpColor(zenithColor, stormZenith, overcastT);
            horizonColor = LerpColor(horizonColor, stormHorizon, overcastT);
            if (flash > 0.01f)
            {
                Color bolt = new(0.88f, 0.94f, 1.0f, 1f);
                zenithColor = LerpColor(zenithColor, bolt, flash * 0.75f);
                horizonColor = LerpColor(horizonColor, bolt, flash * 0.65f);
            }
        }

        Color groundColor = new(horizonColor.R * 0.56f, horizonColor.G * 0.62f, horizonColor.B * 0.70f, 1f);
        // Linear HDR sun-inscatter & directional sunlight (calibrated so white snow stays < bloom threshold 1.32!)
        Color sunGlowColor = LerpColor(new Color(1.38f, 0.54f, 0.20f, 1f), new Color(1.08f, 0.88f, 0.58f, 1f), Math.Clamp((dayFactor - 0.30f) / 0.46f, 0f, 1f));

        Color middaySun = new(1.36f, 1.30f, 1.16f, 1f);
        Color sunsetSun = new(1.48f, 0.76f, 0.34f, 1f);
        float warmT = Math.Clamp((dayFactor - 0.32f) / 0.44f, 0f, 1f);
        Color activeSunColor = LerpColor(sunsetSun, middaySun, warmT);
        if (rain > 0.01f)
        {
            float sunDim = 1f - rain * 0.42f - thunder * 0.16f + flash * 0.65f;
            activeSunColor = new Color(activeSunColor.R * sunDim, activeSunColor.G * sunDim, activeSunColor.B * MathF.Min(1.25f, sunDim + 0.08f), 1f);
        }

        float viewMeters = viewDist * 16f;
        float fogStart = viewMeters * 0.52f;
        float fogEnd = viewMeters * 1.00f;

        // Keep SkyDome sun glow aligned with visual sun sky arc!
        Float3 sunSkyDir = Float3.Normalize(new Float3(sunDir.X * 0.75f + 0.28f, Math.Clamp(dayFactor * 0.42f + 0.06f, 0.12f, 0.48f), 0.78f));
        Float3 moonSkyDir = Float3.Normalize(new Float3(-sunDir.X * 0.45f + 0.18f, MathF.Max(0.28f, 0.50f - dayFactor * 0.20f), 0.82f));
        SkyAndHeldRenderer.UpdateSkyDomeColors(
            zenithColor, horizonColor, groundColor,
            sunSkyDir, dayFactor, sunGlowColor, moonSkyDir, nightFactor);

        if (TerrainMaterial is not null)
        {
            DotsVoxelShaderLibrary.ApplyDaylightUniforms(TerrainMaterial, sunDir, dayFactor, horizonColor, fogStart, fogEnd, sunGlowColor);
            TerrainMaterial.SetColor("_SunColor", activeSunColor);
        }
        if (CutoutMaterial is not null)
        {
            DotsVoxelShaderLibrary.ApplyDaylightUniforms(CutoutMaterial, sunDir, dayFactor, horizonColor, fogStart, fogEnd, sunGlowColor);
            CutoutMaterial.SetColor("_SunColor", activeSunColor);
        }
        if (WaterMaterial is not null)
        {
            DotsVoxelShaderLibrary.ApplyDaylightUniforms(WaterMaterial, sunDir, dayFactor, horizonColor, fogStart, fogEnd, sunGlowColor);
            WaterMaterial.SetColor("_SkyReflect", LerpColor(horizonColor, zenithColor, 0.35f));
        }

        if (camera is not null)
            camera.ClearColor = horizonColor;

        if (sunLight is not null)
        {
            // XEngine DirectionalLight convention: Transform.Forward points TOWARD the light (+activeDir),
            // and CSM shadow rendering looks along -Transform.Forward. Mutate Transform ONLY when sun direction
            // actually changes so Transform.Version stays invariant and XEngine's Static Shadow Atlas Cache hits!
            bool isNight = dayFactor < 0.32f;
            Float3 activeDir = isNight ? moonDir : sunDir;
            float targetIntensity = isNight ? 0.36f : (0.35f + 0.95f * dayFactor);
            float targetShadowStr = 0.58f * MathF.Max(sunMask, nightFactor * 0.42f);

            if (float.IsNaN(_cachedSunIntensity) || MathF.Abs(targetIntensity - _cachedSunIntensity) > 1e-4f)
            {
                _cachedSunIntensity = targetIntensity;
                sunLight.Intensity = targetIntensity;
                sunLight.Color = isNight
                    ? new Color(0.54f, 0.68f, 0.96f, 1f)
                    : (dayFactor > 0.45f ? new Color(1.0f, 0.97f, 0.90f, 1f) : new Color(0.98f, 0.64f, 0.36f, 1f));
            }
            if (float.IsNaN(_cachedSunShadowStrength) || MathF.Abs(targetShadowStr - _cachedSunShadowStrength) > 1e-4f)
            {
                _cachedSunShadowStrength = targetShadowStr;
                sunLight.ShadowStrength = targetShadowStr;
            }
            if (Float3.DistanceSquared(activeDir, _cachedSunActiveDir) > 1e-6f)
            {
                _cachedSunActiveDir = activeDir;
                sunLight.Transform.Position = Float3.Zero;
                sunLight.Transform.LookAt(activeDir, Float3.UnitY);
            }
        }
    }

    private static float SmoothStep(float e0, float e1, float x)
    {
        float t = Math.Clamp((x - e0) / (e1 - e0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private static Color LerpColor(Color a, Color b, float t)
        => new(a.R + (b.R - a.R) * t, a.G + (b.G - a.G) * t, a.B + (b.B - a.B) * t, 1f);

    public DotsVoxelTelemetrySnapshot CaptureTelemetry()
    {
        return new DotsVoxelTelemetrySnapshot(
            Tier: ActiveTier,
            ViewDistance: StreamingSystem.Settings.ViewDistance,
            LoadedColumns: WorldMap.LoadedColumnCount,
            ActiveVoxels: WorldMap.ActiveVoxelCount,
            VisibleColumns: ChunkRenderBridge.VisibleColumnCount,
            CulledColumns: ChunkRenderBridge.CulledColumnCount,
            OpaqueTriangles: ChunkRenderBridge.TotalOpaqueTriangles + ChunkRenderBridge.TotalCutoutTriangles,
            WaterTriangles: ChunkRenderBridge.TotalWaterTriangles,
            FloraEntities: EcosystemSpawner.TotalFloraEntities,
            MobCount: EcosystemSpawner.TotalMobCount,
            MobPartEntities: EcosystemSpawner.TotalMobPartEntities,
            ActiveFallingBlocks: EcosystemSpawner.ActiveFallingBlocks,
            ActiveDebrisBodies: EcosystemSpawner.ActiveDebrisBodies,
            DynamicVisibleInstances: _lastDynamicVisible,
            DynamicBatches: DynamicRhiSink.ActiveBatchCount,
            TotalEcsEntities: EcsWorld.EntityManager.EntityCount,
            ActiveBlockSlabs: SlabPool.ActiveBlockSlabs,
            ActiveLightSlabs: SlabPool.ActiveLightSlabs,
            SlabPoolMB: SlabPool.UnmanagedBytesAllocated / (1024.0 * 1024.0),
            SlabReuseRatio: SlabPool.ReuseRatio,
            GenMs: StreamingSystem.LastGenMs,
            LightMs: ChunkRenderBridge.LastLightMs,
            MeshMs: ChunkRenderBridge.LastMeshMs,
            UploadMs: ChunkRenderBridge.LastUploadMs,
            CullMs: ChunkRenderBridge.LastCullMs,
            MobSimMs: EcosystemSimulator.LastMobSimMs,
            LtwMs: EcosystemSimulator.LastLtwMs,
            BoundsMs: EcosystemSimulator.LastBoundsMs,
            DynExtractMs: _lastDynExtractMs,
            TotalCpuStepMs: _lastTotalStepMs,
            SteadyStateEcsAllocBytes: _lastStepAllocBytes,
            RenderDrawCalls: RenderStats.Last.DrawCalls,
            RenderTriangles: RenderStats.Last.Triangles,
            Allocator: WorldInspector.CaptureAllocatorTelemetry(),
            Jobs: WorldInspector.CaptureJobTelemetry());
    }

    private void TrySpawnNightHostileNear(Float3 playerPos)
    {
        _hostileRng = _hostileRng * 1664525u + 1013904223u;
        float angle = ((_hostileRng >> 8) & 1023) * (MathF.PI * 2f / 1024f);
        float dist = 16f + ((_hostileRng >> 20) & 15);
        int wx = (int)MathF.Floor(playerPos.X + MathF.Sin(angle) * dist);
        int wz = (int)MathF.Floor(playerPos.Z + MathF.Cos(angle) * dist);
        int sy = WorldMap.GetSurfaceHeight(wx, wz);
        if (sy <= VoxelCoords.SeaLevel || sy >= VoxelCoords.WorldHeight - 4) return;
        byte blkLight = (byte)(WorldMap.GetLight(wx, sy + 1, wz) & 0x0F);
        if (blkLight >= 7) return; // Torches & village lanterns safely block hostile spawns just like MC!
        byte species = ((_hostileRng & 1) == 0) ? (byte)4 : (byte)5;
        EcosystemSpawner.SpawnShowcaseMob(EcsWorld.EntityManager, new Float3(wx + 0.5f, sy + 1f, wz + 0.5f), species, _hostileRng);
    }

    public unsafe VoxelBiome SampleBiomeAt(Float3 worldPos)
    {
        int wx = (int)MathF.Floor(worldPos.X);
        int wz = (int)MathF.Floor(worldPos.Z);
        int cx = VoxelCoords.FloorDiv16(wx);
        int cz = VoxelCoords.FloorDiv16(wz);
        if (!WorldMap.TryGetColumnSlot(cx, cz, out int slot))
            return VoxelBiome.Plains;
        VoxelColumnStorage* col = WorldMap.GetColumnPtr(slot);
        int lx = wx - (cx << 4);
        int lz = wz - (cz << 4);
        return (VoxelBiome)col->BiomeMap[(lz << 4) | lx];
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        ChunkRenderBridge.Dispose();
        BlockHighlightRenderer.Dispose();
        ParticleRenderer.Dispose();
        Audio.Dispose();
        GliderRenderer.Dispose();
        SkyAndHeldRenderer.Dispose();
        WaterFlow.Dispose();
        DynamicRenderWorld.Dispose();
        DynamicRhiBackend.Dispose();
        DynamicRhiSink.Dispose();
        DynamicAssets?.Dispose();
        PhysicsBridge.Dispose();
        PhysicsBackend.Dispose();
        EcosystemSimulator.Dispose();
        EcosystemSpawner.Dispose();
        StreamingSystem.Dispose();
        EcsWorld.Dispose();
        MeshBufferPool.Dispose();
        WorldMap.Dispose();
        SlabPool.Dispose();

        if (Graphics.BackendDevice != null && Graphics.BackendDevice.IsInitialized)
        {
            TerrainMaterial?.Dispose();
            CutoutMaterial?.Dispose();
            WaterMaterial?.Dispose();
            MaterialLut?.Dispose();
            VoxelAtlas?.Dispose();
        }
        else
        {
            if (TerrainMaterial is not null) GC.SuppressFinalize(TerrainMaterial);
            if (CutoutMaterial is not null) GC.SuppressFinalize(CutoutMaterial);
            if (WaterMaterial is not null) GC.SuppressFinalize(WaterMaterial);
            if (MaterialLut is not null) GC.SuppressFinalize(MaterialLut);
            if (VoxelAtlas is not null) GC.SuppressFinalize(VoxelAtlas);
        }
    }
}
