// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Linq;

using XEngine.Echo;
using XEngine.PaperUI;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Build;
using XEngine.Runtime.SceneManagement;
using XEngine.Vector;

namespace XEngine.Runtime.Resources;

[CreateAssetMenu("Scene", Extension = ".scene", Order = 0)]
public class Scene : EngineObject, ISerializationCallbackReceiver
{
    private enum StartupOverlay { None, Layout, Geometry, DeferredGeometry }
    [SerializeIgnore] private StartupOverlay _startupOverlay;
    private static readonly Profiling.ProfilerMarker s_initialLayout = new("Initial overlay layout");
    private static readonly Profiling.ProfilerMarker s_initialCanvas = new("Initial overlay geometry");

    // The scene owns the lighting buffers shared by its cameras. A weak global cache would
    // leave their GPU resources awaiting GC after short-lived preview scenes are destroyed.
    [SerializeIgnore] private SceneLightSystem? _renderLightSystem;
#if !XENGINE_NO_VIDEO
    [SerializeIgnore] private List<Video.VideoPlayer>? _primedPlayers;

    private void ReleaseUnclaimedPlayers()
    {
        // An unactivated component never receives OnDisable/OnDispose on scene cancellation.
        if (_primedPlayers == null) return;
        foreach (var player in _primedPlayers)
            if (!player.HasBeenEnabled) player.ReleasePreparedResources();
        _primedPlayers = null;
    }
#endif
    [SerializeIgnore] private SurfaceCacheRayScene? _surfaceCacheRayScene;
    [SerializeIgnore] private Rendering.RayTracing.RayTracingSceneManager? _rayTracingSceneManager;

    internal SceneLightSystem GetOrCreateLightSystem()
    {
        EnsureNotDisposed();
        return _renderLightSystem ??= new SceneLightSystem();
    }

    /// <summary>Scene-owned world-space geometry source shared by all Surface Cache cameras.</summary>
    public SurfaceCacheRayScene GetOrCreateSurfaceCacheRayScene()
    {
        EnsureNotDisposed();
        return _surfaceCacheRayScene ??= new SurfaceCacheRayScene();
    }

    /// <summary>Scene-owned unified ray tracing scene manager (null when ray tracing has not been activated on this scene).</summary>
    public Rendering.RayTracing.RayTracingSceneManager? RayTracingSceneManager => _rayTracingSceneManager;

    /// <summary>Gets or creates the scene-owned unified ray tracing scene manager.</summary>
    public Rendering.RayTracing.RayTracingSceneManager GetOrCreateRayTracingSceneManager(
        Rendering.RayTracing.RayTracingBackend backend = Rendering.RayTracing.RayTracingBackend.Auto,
        RHI.IGraphicsDevice? device = null)
    {
        EnsureNotDisposed();
        if (_rayTracingSceneManager != null && !_rayTracingSceneManager.IsDisposed)
        {
            if (device == null || ReferenceEquals(_rayTracingSceneManager.Device, device))
                return _rayTracingSceneManager;
            _rayTracingSceneManager.Dispose();
            _rayTracingSceneManager = null;
        }
        return _rayTracingSceneManager ??= new Rendering.RayTracing.RayTracingSceneManager(backend, device);
    }

    #region Scene Manager

    /// <summary>
    /// The currently active scene managed by <see cref="SceneManager"/>.
    /// Kept in sync with <see cref="SceneManager.GetActiveScene"/> for full backward compatibility.
    /// </summary>
    public static Scene? Current
    {
        get => SceneManager.GetActiveScene();
        private set => SceneManager.SetCurrentSceneRaw(value);
    }

    /// <summary>Fires after a scene is loaded via Load() / LoadScene(Single).</summary>
    public static event Action? OnSceneLoaded;

    /// <summary>
    /// Optional editor filter for <see cref="CollectRenderables"/>. Return false to skip
    /// this GameObject's OnRenderCollect. Null means allow all. Must be allocation-free.
    /// </summary>
    public static Func<GameObject, Camera, bool>? RenderCollectFilter;

    [OnAssemblyUnload]
    internal static void ClearSceneEvents()
    {
        SceneLoadOperation.CancelPending();
        AsyncInstantiateOperation.CancelAll();
        OnSceneLoaded = null;
        RenderCollectFilter = null;
    }

    internal static void InvokeLegacyOnSceneLoaded()
    {
        OnSceneLoaded?.Invoke();
    }

    /// <summary>
    /// Moves a root GameObject into the persistent <c>DontDestroyOnLoad</c> scene so it survives
    /// <see cref="Load(Scene)"/> and <see cref="LoadSceneMode.Single"/> transitions.
    /// Marked objects are disposed when <see cref="Unload"/> / <see cref="SceneManager.UnloadAll"/> runs.
    /// </summary>
    public static void DontDestroyOnLoad(GameObject gameObject)
        => SceneManager.DontDestroyOnLoad(gameObject);

    /// <summary>Start loading a replacement scene by asset GUID on the game thread.
    /// The current scene keeps running until activation. A new request cancels the previous Single load.</summary>
    public static SceneLoadOperation LoadSceneAsync(Guid sceneGuid)
        => SceneManager.LoadSceneAsync(sceneGuid, new LoadSceneParameters(LoadSceneMode.Single));

    /// <summary>Load a scene reference without first resolving a synchronous scene instance.</summary>
    public static SceneLoadOperation LoadSceneAsync(AssetRef<Scene> scene) => LoadSceneAsync(scene.AssetID);

    /// <summary>
    /// Loads a scene as the current active scene, replacing any previously loaded scenes
    /// (preserving the persistent <c>DontDestroyOnLoad</c> scene).
    /// </summary>
    public static void Load(Scene scene)
        => SceneManager.LoadScene(scene, LoadSceneMode.Single);

    /// <summary>
    /// Loads a scene as Current without calling Enable().
    /// Kept for backward compatibility now just calls Load() since lifecycle gating
    /// is handled per-component via ShouldExecuteGameplay.
    /// </summary>
    [Obsolete("Use Scene.Load() instead. Lifecycle gating is now per-component via [ExecuteAlways].")]
    public static void LoadWithoutEnable(Scene scene) => Load(scene);

    /// <summary>
    /// Unloads all loaded scenes and the persistent <c>DontDestroyOnLoad</c> scene.
    /// After calling this, <see cref="Current"/> will be null.
    /// </summary>
    public static void Unload() => SceneManager.UnloadAll();

    internal static void DispatchApplicationPause(bool pauseStatus)
        => SceneManager.DispatchApplicationPause(pauseStatus);

    internal static void DispatchApplicationFocus(bool hasFocus)
        => SceneManager.DispatchApplicationFocus(hasFocus);

    internal static void DispatchApplicationQuit()
        => SceneManager.DispatchApplicationQuit();

    internal static void DispatchLowMemory()
        => SceneManager.DispatchLowMemory();

    #endregion

    #region Multi-Scene Metadata

    /// <summary>Project-relative asset path (e.g. "Assets/Scenes/Main.scene"), or empty for runtime scenes.</summary>
    [field: SerializeIgnore]
    public string Path { get; internal set; } = string.Empty;

    /// <summary>Index in Build Settings enabled scenes list, or -1 if not registered in Build Settings.</summary>
    [field: SerializeIgnore]
    public int BuildIndex { get; internal set; } = -1;

    /// <summary>True when this scene's object graph is currently loaded in memory.</summary>
    [field: SerializeIgnore]
    public bool IsLoaded { get; internal set; } = true;

    /// <summary>True for the persistent DontDestroyOnLoad scene owned by <see cref="SceneManager"/>.</summary>
    [field: SerializeIgnore]
    public bool IsDontDestroyOnLoadScene { get; internal set; }

    /// <summary>Physics isolation mode configured when this scene was loaded or created.</summary>
    [field: SerializeIgnore]
    public LocalPhysicsMode LocalPhysicsMode { get; internal set; } = LocalPhysicsMode.None;

    /// <summary>True while this scene is registered in <see cref="SceneManager"/>.</summary>
    [field: SerializeIgnore]
    internal bool IsManagedBySceneManager { get; set; }

    internal bool UsesSharedPhysics3D => IsManagedBySceneManager
        && (LocalPhysicsMode & LocalPhysicsMode.Physics3D) == 0
        && _physics == null;

    internal bool UsesSharedPhysics2D => IsManagedBySceneManager
        && (LocalPhysicsMode & LocalPhysicsMode.Physics2D) == 0
        && _physics2D == null;

    #endregion

    [SerializeField]
    private GameObject[] serializeObj = null;

    /// <summary>
    /// Parallel to serializeObj stores the original identifier for each GO.
    /// </summary>
    [SerializeField]
    private Guid[] _goIdentifiers = null;

    /// <summary>
    /// Flat array of component identifiers. _compIdOffsets[i] is the index into this
    /// array for GO i's first component. Component count = offset[i+1] - offset[i].
    /// </summary>
    [SerializeField]
    private Guid[] _compIdentifiers = null;

    [SerializeField]
    private int[] _compIdOffsets = null;

    [SerializeIgnore]
    private List<GameObject> _allObj = new();
    [SerializeIgnore]
    private HashSet<GameObject> _allObjSet = new(ReferenceEqualityComparer.Instance);
    [SerializeIgnore]
    private Dictionary<Guid, GameObject> _goByIdentifier = new();

    internal void OnGameObjectIdentifierChanged(GameObject obj, Guid oldId, Guid newId)
    {
        if (oldId == newId || !_allObjSet.Contains(obj)) return;
        if (oldId != Guid.Empty && _goByIdentifier.TryGetValue(oldId, out var existing) && ReferenceEquals(existing, obj))
            _goByIdentifier.Remove(oldId);
        if (newId != Guid.Empty)
            _goByIdentifier[newId] = obj;
    }

    internal GameObject? FindGameObjectByIdentifierFast(Guid identifier)
    {
        if (IsDisposed || identifier == Guid.Empty) return null;
        if (_goByIdentifier.TryGetValue(identifier, out var go) && !go.IsDisposed && go.Identifier == identifier)
            return go;
        // Defensive fallback if an identifier was mutated outside SetIdentifier.
        for (int i = 0; i < _allObj.Count; i++)
        {
            GameObject candidate = _allObj[i];
            if (!candidate.IsDisposed && candidate.Identifier == identifier)
            {
                _goByIdentifier[identifier] = candidate;
                return candidate;
            }
        }
        return null;
    }

    // Lazily constructed: a scene with no physics users (editor preview scenes, UI-only scenes,
    // asset thumbnails) should not pay for a Jitter2 world (4 unmanaged partitioned buffers +
    // dynamic tree) plus a Box2D world, nor step them every FixedUpdate. First touch of the
    // Physics/Physics2D property creates the world; an untouched world skips stepping entirely.
    // Stored as object? and gated by RuntimeFeatureSwitches.EnablePhysics3D / EnablePhysics2D
    // so ILLink can trim Jitter2 (3D) or Box2D.NET (2D) completely when unused.
    private object? _physics;
    private object? _physics2D;

    [SerializeIgnore]
    private ScenePhysicsSettings? _physicsSettings;

    internal void ConfigurePhysics(ScenePhysicsSettings settings)
    {
        EnsureNotDisposed();
        _physicsSettings = settings;
        if (UsesSharedPhysics3D || UsesSharedPhysics2D)
            SceneManager.ConfigureDefaultPhysics(settings);
        if (RuntimeFeatureSwitches.IsPhysics3DEnabled && _physics is PhysicsWorld world3D)
            settings.Apply(world3D);
        if (RuntimeFeatureSwitches.IsPhysics2DEnabled && _physics2D is PhysicsWorld2D world2D)
            settings.Apply(world2D);
    }

    internal void ConfigurePhysicsLocalOnly(ScenePhysicsSettings settings)
    {
        EnsureNotDisposed();
        _physicsSettings = settings;
        if (RuntimeFeatureSwitches.IsPhysics3DEnabled && _physics is PhysicsWorld world3D)
            settings.Apply(world3D);
        if (RuntimeFeatureSwitches.IsPhysics2DEnabled && _physics2D is PhysicsWorld2D world2D)
            settings.Apply(world2D);
    }

    public PhysicsWorld Physics
    {
        get
        {
            EnsureNotDisposed();
            if (!RuntimeFeatureSwitches.IsPhysics3DEnabled)
                throw new NotSupportedException("3D physics was stripped by XEngine.Features.EnablePhysics3D=false.");
            if (UsesSharedPhysics3D)
                return SceneManager.GetOrCreateDefaultPhysics();
            if (_physics == null)
            {
                var world = new PhysicsWorld();
                _physicsSettings?.Apply(world);
                _physics = world;
            }
            return (PhysicsWorld)_physics;
        }
    }

    // Debug overlays must not activate physics in an otherwise empty scene.
    internal PhysicsWorld2D? ExistingPhysics2D => !RuntimeFeatureSwitches.IsPhysics2DEnabled
        ? null
        : UsesSharedPhysics2D ? SceneManager.DefaultPhysics2D : _physics2D as PhysicsWorld2D;

    /// <summary>Per-scene or shared default Box2D world. Independent of <see cref="Physics"/> (Jitter3D).</summary>
    public PhysicsWorld2D Physics2D
    {
        get
        {
            EnsureNotDisposed();
            if (!RuntimeFeatureSwitches.IsPhysics2DEnabled)
                throw new NotSupportedException("2D physics was stripped by XEngine.Features.EnablePhysics2D=false.");
            if (UsesSharedPhysics2D)
                return SceneManager.GetOrCreateDefaultPhysics2D();
            if (_physics2D == null)
            {
                var world = new PhysicsWorld2D();
                _physicsSettings?.Apply(world);
                _physics2D = world;
            }
            return (PhysicsWorld2D)_physics2D;
        }
    }

    [SerializeIgnore]
    private readonly SceneComponentRegistry _componentRegistry = new();

    /// <summary>Per-scene registry of components that implement per-frame callbacks. Drives Update.</summary>
    internal SceneComponentRegistry ComponentRegistry => _componentRegistry;

    /// <summary>Appends the cameras currently enabled in this scene (object and component enabled) to
    /// <paramref name="output"/>. Maintained on enable/disable, so this costs O(cameras), not a walk
    /// over every GameObject; use it for per-frame "which cameras exist" queries.</summary>
    public void CollectEnabledCameras(List<Camera> output)
    {
        EnsureNotDisposed();
        _componentRegistry.CollectEnabledCameras(output);
    }

    [SerializeIgnore]
    private readonly List<Camera> _collectedCameras = new();
    [SerializeIgnore]
    private readonly HashSet<Camera> _seenCameras = new();
    [SerializeIgnore]
    private readonly List<Camera> _baseCameras = new();
    [SerializeIgnore]
    private readonly List<Camera> _orderedCameras = new();
    [SerializeIgnore]
    private readonly HashSet<Camera> _usedOverlays = new();

    [SerializeIgnore]
    private bool _isActive = false;

    [SerializeIgnore]
    private long _structureVersion;
    [SerializeIgnore]
    private long _renderStateVersion;
    private long _lodVersion;
    internal long LodVersion => _lodVersion;
    internal long RenderStateVersion => _renderStateVersion;
    internal void BumpRenderStateVersion() => _renderStateVersion++;

    [SerializeIgnore]
    private StaticBatchRegistry? _staticBatchRegistry;
    [SerializeIgnore]
    private SkinnedPaletteAtlas? _skinnedPaletteAtlas;
    [SerializeIgnore]
    private bool _staticBatchingActive;

    internal bool IsStaticBatchingActive => _staticBatchingActive;

    /// <summary>
    /// The static registry has a complete proxy for every enabled static MeshRenderer. When this
    /// is true the component registry can skip its per-renderer static collection channel; an
    /// incomplete/streaming build deliberately keeps that channel as the correctness fallback.
    /// </summary>
    internal bool IsStaticBatchingComplete => _staticBatchingActive && _staticBatchRegistry?.IsComplete == true;

    internal bool IsStaticRendererBatched(MeshRenderer renderer)
        => _staticBatchRegistry?.Contains(renderer) == true;


    /// <summary>
    /// Monotonic version bumped whenever this scene's topology changes: a GameObject is added or
    /// removed, reparented, or its sibling/root order changes. Editor tree views and other cached
    /// hierarchy consumers key their caches on this instead of walking the whole scene per frame.
    /// </summary>
    public long StructureVersion { get { EnsureNotDisposed(); return _structureVersion; } }

    /// <summary>Advances <see cref="StructureVersion"/>. Called by topology mutation paths only.</summary>
    internal void BumpStructureVersion(GameObject? staticObject = null)
    {
        _structureVersion++;
        _renderStateVersion++;
        if (staticObject != null && staticObject.IsStatic)
            _staticBatchRegistry?.MarkDirty(staticObject);
        else
            _staticBatchRegistry?.Invalidate();
    }

    /// <summary>
    /// Invalidates only the renderers owned by a LOD group. LOD selection changes are expected
    /// during camera movement and must not discard every static batch in the scene or bump
    /// <see cref="StructureVersion"/> (which tracks hierarchy topology, not per-camera LOD state).
    /// </summary>
    internal void MarkStaticLodChanged(LODGroup group, Camera? camera = null)
    {
        _renderStateVersion++;
        _lodVersion++;
        _staticBatchRegistry?.MarkDirty(group, camera);
    }

    /// <summary>Invalidates all cached static batches (e.g. after visibility filter or shader changes).</summary>
    public void InvalidateStaticBatches()
        => _staticBatchRegistry?.Invalidate();

    /// <summary>Marks a single static GameObject's batch dirty for incremental partial rebuild.</summary>
    public void MarkStaticDirty(GameObject gameObject)
    {
        if (gameObject != null)
            _staticBatchRegistry?.MarkDirty(gameObject);
    }

    public struct FogParams
    {
        public enum FogMode
        {
            Off,
            Linear,
            Exponential,
            ExponentialSquared
        }
        public FogMode Mode = FogMode.ExponentialSquared;
        public Color Color = new(0.5f, 0.5f, 0.5f, 1.0f);
        public float Start = 20;
        public float End = 100;
        public float Density = 0.01f;

        public bool IsFogLinear => Mode == FogMode.Linear;

        public FogParams()
        {
        }
    }

    public FogParams Fog = new();

    /// <summary>
    /// Unreal / jws2-style two-layer exponential height fog. Applied on top of (after) the
    /// classic distance <see cref="Fog"/> by Standard, terrain and any shader that includes
    /// <c>ShaderLibrary/HeightFog</c>. Densities and falloffs use the jws2 (exp2) convention, so
    /// exported <c>HeightFogData</c> values can be copied verbatim.
    /// </summary>
    public struct HeightFogParams
    {
        public bool Enabled;
        public Color FogColor = new(0.6f, 0.65f, 0.75f, 1f);
        public float FogDensity = 0.02f;
        public float FogHeightFalloff = 0.2f;
        public float FogHeight;
        public float FogDensity2;
        public float FogHeightFalloff2 = 0.2f;
        public float FogHeightOffset2;
        /// <summary>Fog starts accumulating this far from the camera.</summary>
        public float StartDistance;
        /// <summary>Receivers closer than this stay fog-free (jws2 cutoff); 0 disables.</summary>
        public float FogCutoffDistance;
        /// <summary>Maximum fog opacity (0..1). 1 lets distant geometry fully fade into fog.</summary>
        public float FogMaxOpacity = 1f;
        public bool DirectionalInscattering;
        public Color DirectionalInscatteringColor = new(1f, 0.8f, 0.55f, 1f);
        public float DirectionalInscatteringExponent = 4f;
        public float DirectionalInscatteringStartDistance;
        public float DirectionalInscatteringLuminance = 1f;

        public HeightFogParams()
        {
        }
    }

    public HeightFogParams HeightFog = new();

    public struct AmbientLightParams
    {
        public enum AmbientMode
        {
            Uniform,
            Hemisphere
        }

        public AmbientMode Mode = AmbientMode.Uniform;

        public float Strength = 1f;

        // Uniform ambient
        public Float4 Color = new(0.43f, 0.55f, 0.65f, 1.0f);

        // Hemisphere ambient
        public Float4 SkyColor = new(0.3f, 0.3f, 0.4f, 1.0f);
        public Float4 GroundColor = new(0.2f, 0.2f, 0.2f, 1.0f);

        public bool UseHemisphere => Mode == AmbientMode.Hemisphere;

        public AmbientLightParams()
        {
        }
    }

    public AmbientLightParams Ambient = new();

    /// <summary>
    /// Per-scene realtime global illumination settings (Surface Cache GI, screen-space tier).
    /// These are the scene-level baseline; an active <see cref="Volume"/> with a
    /// <c>GlobalIlluminationVolumeComponent</c> overrides them spatially for blendable control.
    /// </summary>
    public struct GiParams
    {
        public bool Enable;

        /// <summary>GI implementation used when <see cref="Enable"/> is true.</summary>
        public GiMethod Method = GiMethod.ScreenSpace;

        /// <summary>Ray tracing implementation for Surface Cache GI.</summary>
        public GiTraceMode TraceMode = GiTraceMode.Auto;

        /// <summary>Surface Cache quality preset. Higher values spend more update budget.</summary>
        public GiQuality Quality = GiQuality.Medium;

        /// <summary>World-space extent of the highest-resolution cache cascade.</summary>
        public float CacheSize = 32f;

        /// <summary>Number of cascades used by the surface cache.</summary>
        public int CascadeCount = 3;

        /// <summary>Maximum resident surface patches. The cache never grows beyond this value.</summary>
        public int CacheCapacity = 65536;

        /// <summary>Maximum patches updated in one frame.</summary>
        public int CacheUpdatesPerFrame = 1024;

        /// <summary>Allows a second bounce to read the previous cache generation.</summary>
        public bool MultiBounce;

        /// <summary>Optional near-field, screen-space bounce correction for Surface Cache (0..1).
        /// Zero skips both the quarter-resolution gather and the edge-aware resolve.</summary>
        [Range(0f, 1f)] public float ScreenDetail;

        public float Intensity = 1f;

        /// <summary>Maximum bounce distance in world units. Larger = wider light spread, more leaks.</summary>
        public float Radius = 2.5f;

        /// <summary>0 = Full, 1 = Half, 2 = Quarter (gather resolution; composited at full res).</summary>
        public int Resolution = 1;

        public bool UseTemporal = true;
        public float TemporalResponse = 0.9f;
        public float BlurRadius = 1.0f;

        /// <summary>Dynamic irradiance probe grid cell size in world units (probe tier).</summary>
        public float ProbeSpacing = 2f;

        /// <summary>Probe tiles refreshed per frame (round-robin; capped by
        /// <see cref="Rendering.ShaderConfig.MaxGiProbeUpdatesPerFrame"/>).</summary>
        public int ProbesPerFrame = 16;

        /// <summary>Debug overlay: 0 = off, 1 = irradiance, 2 = albedo capture, 3 = AO + hit rate.</summary>
        public int DebugView;

        public GiParams()
        {
        }
    }

    public GiParams Gi = new();

    /// <summary>
    /// ★ Layer 0 (A1) — Provenance carried on the scene itself: who last edited it, why, when, and
    /// via what tool. This is the scene-level twin of prefab override <c>Reason</c>. Previously a
    /// .scene file recorded only final state; an AI could read "the fog is orange"
    /// but never "it was set to dusk for cutscene X by the level designer". Empty fields deserialize
    /// to defaults for backward compatibility (Echo has no schema), so old scenes load unchanged.
    /// </summary>
    public SceneProvenance Provenance = new();

    /// <summary>
    /// Provenance metadata stored alongside a scene's serialized state. Plain struct so it
    /// serializes as a nested compound on the scene with zero ceremony.
    /// </summary>
    [Serializable]
    public struct SceneProvenance
    {
        /// <summary>Who last meaningfully edited the scene: a username, "editor", or an AI tool.</summary>
        public string Author;
        /// <summary>Natural-language intent for the last change ("dusk lighting for the intro cutscene").</summary>
        public string Intent;
        /// <summary>What produced the change: "editor", "xengine-cli.scene-object-patch", ...</summary>
        public string Source;
        /// <summary>UTC ticks of the last edit, or 0 when pre-provenance.</summary>
        public long LastEditAtUtcTicks;
        /// <summary>Optional stable id of the parent change this scene state builds on (delta-chain link).</summary>
        public string ParentDeltaId;
    }

    public enum SkyboxMode
    {
        Procedural,
        SolidColor,
        Gradient,
        Material
    }

    public struct SkyboxParams
    {
        public SkyboxMode Mode = SkyboxMode.Procedural;
        public Color SolidColor = new(0.2f, 0.3f, 0.5f, 1f);
        public Color GradientTop = new(0.4f, 0.6f, 0.9f, 1f);
        public Color GradientBottom = new(0.8f, 0.8f, 0.7f, 1f);
        public float GradientExponent = 1f;
        public AssetRef<Resources.Material> CustomMaterial;

        public SkyboxParams() { }
    }

    public SkyboxParams Skybox = new();

    /// <summary>Mixed lighting mode controlling how baked lightmaps/shadowmasks combine with realtime directional shadows.</summary>
    public enum MixedLightingMode
    {
        /// <summary>Baked indirect GI only; all shadows are realtime.</summary>
        BakedIndirect = 0,
        /// <summary>Baked static shadows in ShadowMask combined with realtime dynamic shadows.</summary>
        Shadowmask = 1,
        /// <summary>Realtime directional shadows up to ShadowDistance, crossfading smoothly into baked ShadowMask beyond ShadowDistance.</summary>
        DistanceShadowmask = 2,
        /// <summary>Direct light baked into lightmap; realtime dynamic shadows darken the lightmap toward SubtractiveShadowColor.</summary>
        Subtractive = 3,
    }

    /// <summary>Baked lightmaps + light-probe data for this scene, produced by the editor lightmap bake.</summary>
    public sealed class BakedLightingData
    {
        /// <summary>Baked lightmap atlas pages (RGBM-encoded or linear HDR EXR). A renderer's <c>LightmapIndex</c> selects one.</summary>
        public List<AssetRef<Texture2D>> Lightmaps = new();
        /// <summary>Baked directional lightmap pages (dominant indirect direction XYZ in [0,1] + directionality in A).</summary>
        public List<AssetRef<Texture2D>> DirectionalLightmaps = new();
        /// <summary>Baked shadowmask pages (R = main directional light occlusion [0=shadowed, 1=lit], G/B/A = additional mixed lights).</summary>
        public List<AssetRef<Texture2D>> ShadowMasks = new();
        /// <summary>Controls how baked lightmaps and shadowmasks blend with realtime directional shadows.</summary>
        public MixedLightingMode MixedLightingMode = MixedLightingMode.BakedIndirect;
        /// <summary>Shadow tint used when <see cref="MixedLightingMode"/> is <see cref="MixedLightingMode.Subtractive"/>.</summary>
        public Color SubtractiveShadowColor = new(0.42f, 0.48f, 0.63f, 1.0f);
        /// <summary>World-space light-probe positions.</summary>
        public Float3[] ProbePositions = [];
        /// <summary>Baked SH per probe, indexed with <see cref="ProbePositions"/>.</summary>
        public SphericalHarmonicsL2[] ProbeSH = [];
        /// <summary>Tetrahedralization of the probes: 4 probe indices per tetrahedron.</summary>
        public int[] ProbeTetrahedra = [];
        /// <summary>Per-tetra neighbour links: 4 per tetra (across the face opposite vertex i), -1 = hull.</summary>
        public int[] ProbeTetNeighbours = [];

        public bool HasLightmaps => Lightmaps.Count > 0;
        public bool HasDirectionalLightmaps => DirectionalLightmaps.Count > 0;
        public bool HasShadowMasks => ShadowMasks.Count > 0;
        public bool HasProbes => ProbeSH.Length > 0;
    }

    public BakedLightingData BakedLighting = new();

    /// <summary>
    /// Per-scene lightmapper configuration, edited in the editor's Environment panel and consumed by
    /// the bake. Persisted with the scene (it's a public field) so a bake's settings survive editor
    /// reloads.
    /// </summary>
    /// <summary>Selects the lightmap baking execution backend (RT-6b).</summary>
    public enum LightmapBakeBackend : byte
    {
        /// <summary>Prefer GPU Unified Ray Tracing when supported; fall back to CPU Photonic otherwise.</summary>
        Auto = 0,
        /// <summary>GPU Unified Ray Tracing baker (Hardware RayQuery or GPU Compute SAH BVH).</summary>
        GpuRayTracing = 1,
        /// <summary>Legacy CPU multi-threaded Photonic baker.</summary>
        CpuPhotonic = 2,
    }

    public sealed class LightmapBakeSettings
    {
        // Execution backend (RT-6b)
        public LightmapBakeBackend Backend = LightmapBakeBackend.Auto;

        // Atlas / resolution
        public int AtlasSize = 1024;
        public float TexelsPerUnit = 20f;
        public int DilatePixels = 2;          // edge dilation to stop bilinear bleed at seams

        // Quality
        public int Bounces = 2;
        public int Samples = 64;              // progressive indirect iterations before finalize
        public int ProbeSamples = 256;
        public bool DoBackfaceCull = false;   // cull back faces on all bake rays (matches XEngine's backface-culled rendering)
        public float RussianRoulette = 0f;    // 0 = off

        // Edge-avoiding denoiser (runs once at finalize); geometry-guided only.
        public bool Denoise = false;
        public int DenoiseRadius = 5;         // a-trous pass count; each step ~doubles the smoothing reach (~2^N texels)

        // Feed the scene's ambient colour in as ray-miss (sky) radiance.
        public bool BakeSkyLighting = false;

        // Debug: bake every surface as a white Lambertian (isolates light/GI from albedo).
        public bool IgnoreAlbedo = false;
    }

    public LightmapBakeSettings LightmapBake = new();

    [NonSerialized] private LightProbeVolume? _probeVolume;

    /// <summary>Runtime probe sampler built from <see cref="BakedLighting"/> (lazy). Null when there are no baked probes.</summary>
    public LightProbeVolume? ProbeVolume
    {
        get
        {
            EnsureNotDisposed();
            if (_probeVolume == null && BakedLighting.HasProbes)
                _probeVolume = new LightProbeVolume(BakedLighting.ProbePositions, BakedLighting.ProbeSH,
                                                    BakedLighting.ProbeTetrahedra, BakedLighting.ProbeTetNeighbours);
            return _probeVolume;
        }
    }

    /// <summary>Drop the cached probe volume so the next access rebuilds it (call after a rebake).</summary>
    public void InvalidateProbeVolume() { EnsureNotDisposed(); _probeVolume = null; }

    /// <summary> The number of registered, non-disposed objects. </summary>
    public int Count
    {
        get
        {
            EnsureNotDisposed();
            return _allObj.Count(static obj => !obj.IsDisposed);
        }
    }

    /// <summary> Enumerates all registered objects. </summary>
    public IEnumerable<GameObject> AllObjects
    {
        get
        {
            EnsureNotDisposed();
            foreach (GameObject obj in _allObj)
                if (!obj.IsDisposed)
                    yield return obj;
        }
    }

    /// <summary> Enumerates all registered objects that are currently active and saveable. </summary>
    public IEnumerable<GameObject> SaveableObjects
    {
        get
        {
            EnsureNotDisposed();
            foreach (GameObject obj in _allObj)
                if (!obj.IsDisposed && !obj.HideFlags.HasFlag(HideFlags.DontSave) && !obj.HideFlags.HasFlag(HideFlags.HideAndDontSave))
                    yield return obj;
        }
    }

    /// <summary> Enumerates all registered objects that are currently active. </summary>
    public IEnumerable<GameObject> ActiveObjects
    {
        get
        {
            EnsureNotDisposed();
            foreach (GameObject obj in _allObj)
                if (!obj.IsDisposed && obj.EnabledInHierarchy)
                    yield return obj;
        }
    }

    /// <summary> Enumerates all root GameObjects, i.e. all GameObjects without a parent object. </summary>
    public IEnumerable<GameObject> RootObjects
    {
        get
        {
            EnsureNotDisposed();
            foreach (GameObject obj in _allObj)
                if (!obj.IsDisposed && obj.Transform.Parent == null)
                    yield return obj;
        }
    }

    /// <summary> Enumerates all <see cref="RootObjects"/> that are currently active. </summary>
    public IEnumerable<GameObject> ActiveRootObjects
    {
        get
        {
            EnsureNotDisposed();
            foreach (GameObject obj in _allObj)
                if (!obj.IsDisposed && obj.Transform.Parent == null && obj.EnabledInHierarchy)
                    yield return obj;
        }
    }

    /// <summary> Returns whether this Scene is completely empty. </summary>
    public bool IsEmpty
    {
        get
        {
            EnsureNotDisposed();
            foreach (GameObject obj in _allObj)
                if (!obj.IsDisposed)
                    return false;
            return true;
        }
    }

    /// <summary> Returns whether this scene is currently active. </summary>
    public bool IsActive { get { EnsureNotDisposed(); return _isActive; } }

    /// <summary>
    /// Creates a new, empty scene which does not contain any <see cref="GameObject">GameObjects</see>.
    /// </summary>
    public Scene()
    {
    }

    /// <summary>
    /// Enables this scene, triggering OnEnable callbacks for its components.
    /// For most use cases, prefer using Scene.Load() instead of calling Enable() directly.
    /// </summary>
    public void Enable()
    {
        EnsureNotDisposed();
        if (_isActive) throw new Exception("Scene is already enabled!");

        _isActive = true;

        // Create a copy to avoid collection modification during enumeration
        List<GameObject> allObjectsCopy = [.. AllObjects];

        // Trigger OnEnable for all enabled components in the scene. Slow components (>200ms)
        // are logged with their type + object name — a play-start wall of these is a startup
        // regression signal (play entered via EditorApplication.EnterPlayMode).
        var enableSw = System.Diagnostics.Stopwatch.StartNew();
        foreach (GameObject go in allObjectsCopy)
        {
            if (go.IsDisposed) continue;

            if (go.EnabledInHierarchy)
            {
                // Create a copy of components to avoid modification during enumeration
                MonoBehaviour[] components = go._components.ToArray();
                foreach (MonoBehaviour component in components)
                {
                    if (component.IsDisposed) continue;
                    if (component.Enabled && component.EnabledInHierarchy)
                    {
                        var componentSw = System.Diagnostics.Stopwatch.StartNew();
                        component.InternalOnEnable();
                        if (componentSw.ElapsedMilliseconds > 200)
                            Debug.LogWarning($"[PlayInit] slow OnEnable: {component.GetType().Name} on '{go.Name}' took {componentSw.ElapsedMilliseconds}ms");
                    }
                }
            }
        }
#if !XENGINE_NO_VIDEO
        ReleaseUnclaimedPlayers();
#endif
        enableSw.Stop();
        Debug.Log($"[PlayInit] Scene.Enable: {allObjectsCopy.Count} objects in {enableSw.ElapsedMilliseconds}ms");
    }

    /// <summary>
    /// Disables this scene, triggering OnDisable callbacks for its components.
    /// For most use cases, prefer using Scene.Unload() or Scene.Load() instead of calling Disable() directly.
    /// </summary>
    public void Disable()
    {
        EnsureNotDisposed();
        if (!_isActive) throw new Exception("Scene is not enabled!");

        // Create a copy to avoid collection modification during enumeration
        List<GameObject> allObjectsCopy = [.. AllObjects];

        // Trigger OnDisable for all enabled components in the scene
        foreach (GameObject go in allObjectsCopy)
        {
            if (go.IsDisposed) continue;

            if (go.EnabledInHierarchy)
            {
                // Create a copy of components to avoid modification during enumeration
                MonoBehaviour[] components = go._components.ToArray();
                foreach (MonoBehaviour component in components)
                {
                    if (component.IsDisposed) continue;
                    if (component.Enabled && component.EnabledInHierarchy)
                        component.InternalOnDisable();
                }
            }
        }

        _isActive = false;
    }


    /// <summary>
    /// Registers a GameObject and all of its children.
    /// </summary>
    public void Add(GameObject obj)
    {
        EnsureNotDisposed();
        if (obj.Scene.IsValid() && obj.Scene != this) obj.Scene.Remove(obj);
        AddObject(obj);
    }

    /// <summary>
    /// Move a root-level GameObject to a specific index within the root object list.
    /// Only works for root objects (no parent). Index is clamped to valid range.
    /// </summary>
    public void SetRootIndex(GameObject obj, int index)
    {
        EnsureNotDisposed();
        if (obj.Scene != this || obj.Parent.IsValid()) return;
        int current = _allObj.IndexOf(obj);
        if (current < 0) return;
        _allObj.RemoveAt(current);
        // Collect root indices to map root-order index to list index
        var rootIndices = new List<int>();
        for (int i = 0; i < _allObj.Count; i++)
            if (!_allObj[i].IsDisposed && _allObj[i].Transform.Parent == null)
                rootIndices.Add(i);
        index = Math.Max(0, Math.Min(index, rootIndices.Count));
        int insertAt = index < rootIndices.Count ? rootIndices[index] : _allObj.Count;
        _allObj.Insert(insertAt, obj);
        BumpStructureVersion();
    }

    /// <summary>
    /// Get the index of a root-level GameObject among other root objects.
    /// Returns -1 if not a root or not in this scene.
    /// </summary>
    public int GetRootIndex(GameObject obj)
    {
        EnsureNotDisposed();
        if (obj.Scene != this || obj.Parent.IsValid()) return -1;
        int rootIdx = 0;
        foreach (var go in _allObj)
        {
            if (go.IsDisposed || go.Transform.Parent != null) continue;
            if (go == obj) return rootIdx;
            rootIdx++;
        }
        return -1;
    }

    /// <summary>
    /// Unregisters a GameObject and all of its children
    /// </summary>
    public void Remove(GameObject obj)
    {
        EnsureNotDisposed();
        if (obj.Scene != this) return;
        if (obj.Parent.IsValid() && obj.Parent.Scene == this)
        {
            obj.SetParent(null);
        }
        RemoveObject(obj);
    }

    private void AddObject(GameObject obj, bool recurse = true)
    {
        if (_allObjSet.Add(obj))
        {
            _allObj.Add(obj);
            if (obj.Identifier != Guid.Empty)
                _goByIdentifier[obj.Identifier] = obj;
            obj.Scene = this;
            BumpStructureVersion();

            // Create a copy of components to avoid modification during enumeration
            MonoBehaviour[] components = obj._components.ToArray();

            // Call OnAddedToScene for all components
            foreach (MonoBehaviour component in components)
            {
                if (component.IsDisposed) continue;
                try { component.OnAddedToScene(); }
                catch (Exception ex) { Debug.LogError($"[{obj.Name}/{component.GetType().Name}] OnAddedToScene() threw: {ex.Message}\n{ex.StackTrace}"); }
            }

            // Call OnEnable for enabled components, but only if the scene is active
            if (IsActive && obj.EnabledInHierarchy)
            {
                foreach (MonoBehaviour component in components)
                {
                    if (component.IsDisposed) continue;
                    if (component.Enabled && component.EnabledInHierarchy)
                        component.InternalOnEnable();
                }
            }
        }

        if (!recurse) return;
        // Create a copy to avoid modification during enumeration
        List<GameObject> children = [.. obj.Children];
        foreach (GameObject child in children)
            AddObject(child);
    }

    /// <summary>
    /// Moves a root GameObject and its entire descendant subtree to <paramref name="destination"/>
    /// without firing <c>OnDisable</c>/<c>OnEnable</c> or rebuilding shared physics bodies.
    /// Caller must ensure both scenes are active and share the same 3D and 2D physics worlds.
    /// </summary>
    internal void TransferSubtreePreservingLifecycle(GameObject root, Scene destination)
    {
        EnsureNotDisposed();
        destination.EnsureNotDisposed();

        TransferNodePreservingLifecycle(root, destination);
        BumpStructureVersion();
        destination.BumpStructureVersion();
    }

    private void TransferNodePreservingLifecycle(GameObject obj, Scene destination)
    {
        if (obj.IsDisposed) return;

        if (_allObjSet.Remove(obj))
        {
            _allObj.Remove(obj);
            if (obj.Identifier != Guid.Empty && _goByIdentifier.TryGetValue(obj.Identifier, out var mapped) && ReferenceEquals(mapped, obj))
                _goByIdentifier.Remove(obj.Identifier);
        }

        List<MonoBehaviour> components = obj._components;
        for (int i = 0; i < components.Count; i++)
        {
            MonoBehaviour component = components[i];
            if (component.IsDisposed) continue;
            if (component.Enabled && component.EnabledInHierarchy)
                _componentRegistry.Unregister(component);
            if (component is GameCanvas canvas)
                UI.CanvasRegistry.Unregister(canvas);
            else if (component is LODGroup lod)
                LodGroupRegistry.Unregister(lod);
        }

        obj.Scene = destination;
        if (destination._allObjSet.Add(obj))
        {
            destination._allObj.Add(obj);
            if (obj.Identifier != Guid.Empty)
                destination._goByIdentifier[obj.Identifier] = obj;
        }

        for (int i = 0; i < components.Count; i++)
        {
            MonoBehaviour component = components[i];
            if (component.IsDisposed) continue;
            if (component is GameCanvas canvas)
                UI.CanvasRegistry.Register(canvas);
            else if (component is LODGroup lod)
                LodGroupRegistry.Register(lod);
            if (component.Enabled && component.EnabledInHierarchy)
                destination._componentRegistry.Register(component);
        }

        IReadOnlyList<GameObject> children = obj.Children;
        for (int i = 0; i < children.Count; i++)
            TransferNodePreservingLifecycle(children[i], destination);
    }

    private void RemoveObject(GameObject obj)
    {
        // Create a copy to avoid modification during enumeration
        List<GameObject> children = [.. obj.Children];
        foreach (GameObject child in children)
            RemoveObject(child);

        if (_allObjSet.Remove(obj))
        {
            _allObj.Remove(obj);
            if (obj.Identifier != Guid.Empty && _goByIdentifier.TryGetValue(obj.Identifier, out var mapped) && ReferenceEquals(mapped, obj))
                _goByIdentifier.Remove(obj.Identifier);
            BumpStructureVersion();
            // Create a copy of components to avoid modification during enumeration
            MonoBehaviour[] components = obj._components.ToArray();

            // Call OnDisable for currently enabled components (only if scene is active)
            if (IsActive && obj.EnabledInHierarchy)
            {
                foreach (MonoBehaviour component in components)
                {
                    if (component.IsDisposed) continue;
                    if (component.Enabled && component.EnabledInHierarchy)
                        component.InternalOnDisable();
                }
            }

            // Call OnRemovedFromScene for all components
            foreach (MonoBehaviour component in components)
            {
                if (component.IsDisposed) continue;
                try { component.OnRemovedFromScene(); }
                catch (Exception ex) { Debug.LogError($"[{component.Name}/{component.GetType().Name}] OnRemovedFromScene() threw: {ex.Message}\n{ex.StackTrace}"); }
            }

            obj.Scene = null;
        }
    }

    public T?[] FindObjectsOfType<T>() where T : EngineObject
    {
        EnsureNotDisposed();
        List<T> objects = [];
        foreach (GameObject go in AllObjects)
        {
            if (go is T t)
                objects.Add(t);

            foreach (MonoBehaviour comp in go.GetComponents<MonoBehaviour>())
                if (comp is T t2)
                    objects.Add(t2);
        }
        return [.. objects];
    }

    public T? FindObjectByID<T>(int id) where T : EngineObject
    {
        EnsureNotDisposed();
        foreach (GameObject go in AllObjects)
        {
            if (go.InstanceID == id)
                return go as T;
            foreach (MonoBehaviour comp in go.GetComponents<MonoBehaviour>())
                if (comp.InstanceID == id)
                    return comp as T;
        }
        return null;
    }

    public T? FindObjectByIdentifier<T>(Guid identifier) where T : EngineObject
    {
        EnsureNotDisposed();
        if (typeof(T) == typeof(GameObject))
            return FindGameObjectByIdentifierFast(identifier) as T;
        if (FindGameObjectByIdentifierFast(identifier) is T matchedGo)
            return matchedGo;
        foreach (GameObject go in AllObjects)
        {
            if (go.Identifier == identifier)
                return go as T;
            foreach (MonoBehaviour comp in go.GetComponents<MonoBehaviour>())
                if (comp.Identifier == identifier)
                    return comp as T;
        }
        return null;
    }

    /// <summary> Unregisters all GameObjects. </summary>
    public void Clear()
    {
        EnsureNotDisposed();
        // Create a copy to iterate over since RemoveObject modifies the collection
        List<GameObject> rootObjects = [.. RootObjects];
        foreach (GameObject obj in rootObjects)
        {
            Remove(obj);
        }
    }

    /// <summary> Unregisters all dead / disposed GameObjects </summary>
    public void Flush()
    {
        EnsureNotDisposed();
        for (int i = _allObj.Count - 1; i >= 0; i--)
        {
            GameObject obj = _allObj[i];
            if (!obj.IsDisposed)
                continue;

            _allObj.RemoveAt(i);
            _allObjSet.Remove(obj);
            if (obj.Identifier != Guid.Empty && _goByIdentifier.TryGetValue(obj.Identifier, out var mapped) && ReferenceEquals(mapped, obj))
                _goByIdentifier.Remove(obj.Identifier);
            obj.Scene = null;
            BumpStructureVersion();
        }
    }

    public override void OnDispose()
    {
        base.OnDispose();

        // Scene-scoped locks auto-expire with the scene rather than leaking forever.
        AssetDatabase.ReleaseSceneLocks(this);
#if !XENGINE_NO_VIDEO
        ReleaseUnclaimedPlayers();
#endif

        // Clear private physics worlds owned exclusively by this scene (never touches SceneManager's shared world).
        if (RuntimeFeatureSwitches.IsPhysics3DEnabled && _physics is PhysicsWorld localWorld3D)
            localWorld3D.Clear();
        if (RuntimeFeatureSwitches.IsPhysics2DEnabled && _physics2D is PhysicsWorld2D localWorld2D)
            localWorld2D.Clear();
        _physics = null;
        _physics2D = null;
        _physicsSettings = null;

        // Dispose all GameObjects which will also remove them from the scene. Dispose() (not the raw
        // OnDispose() body) sets IsDisposed and is idempotent, so the flat list's double-hits on
        // already-disposed children are no-ops.
        List<GameObject> allObjects = [];
        foreach (GameObject obj in _allObj)
            if (!obj.IsDisposed)
                allObjects.Add(obj);
        foreach (GameObject g in allObjects)
            g.Dispose();

        SceneManager.OnSceneDisposed(this);

        _renderLightSystem?.Dispose();
        _renderLightSystem = null;
        _surfaceCacheRayScene?.Dispose();
        _surfaceCacheRayScene = null;
        _rayTracingSceneManager?.Dispose();
        _rayTracingSceneManager = null;
        _staticBatchRegistry?.Invalidate();
        _staticBatchRegistry = null;
        _skinnedPaletteAtlas?.Dispose();
        _skinnedPaletteAtlas = null;
        _staticBatchingActive = false;

        // Clear any remaining references
        _allObj.Clear();
        _allObjSet.Clear();
        _goByIdentifier.Clear();
        // Disposing the objects unregistered them, but the registry keeps its sorted snapshots until
        // the next iteration - which never comes for a disposed scene. Drop them so a panel or Paper
        // closure that still points at this Scene cannot pin user-script components (hot-reload).
        _componentRegistry.Clear();

        // Remove all identifiers and reference to any possible gameobject that could hold a
        // user-defined script as it might leave the ALC alive
        serializeObj = null;
        _goIdentifiers = null;
        _compIdentifiers = null;
        _compIdOffsets = null;
    }

    public void OnBeforeSerialize()
    {
        serializeObj = [.. AllObjects];

        // Capture identifiers so they can be restored after deserialization
        _goIdentifiers = new Guid[serializeObj.Length];
        var compIds = new List<Guid>();
        _compIdOffsets = new int[serializeObj.Length + 1];

        for (int i = 0; i < serializeObj.Length; i++)
        {
            _goIdentifiers[i] = serializeObj[i].Identifier;
            _compIdOffsets[i] = compIds.Count;
            foreach (var comp in serializeObj[i].GetComponents<MonoBehaviour>())
                compIds.Add(comp.Identifier);
        }
        _compIdOffsets[serializeObj.Length] = compIds.Count;
        _compIdentifiers = compIds.ToArray();
    }

    public void OnAfterDeserialize()
    {
        BakedLighting ??= new();
        LightmapBake ??= new();
        if (serializeObj == null) return;
        foreach (var _ in RestoreObjects(serializeObj)) { }
    }

    // Both loading paths use the same three passes. Give incremental callers a yield point
    // between objects, including children of a large single UI root.
    internal IEnumerable<int> RestoreObjects(GameObject[] objects, bool preload = false)
    {
        serializeObj = objects;

        // Restore identifiers GOs and components got fresh IDs during deserialization
        if (_goIdentifiers != null && _goIdentifiers.Length == serializeObj.Length)
        {
            for (int i = 0; i < serializeObj.Length; i++)
            {
                yield return i;
                // A flat scene list can contain a reference stub for a GameObject which is already
                // represented in a parent's Children array. If the referenced object could not be
                // resolved during deserialization, Echo supplies a null slot. Preserve the other
                // objects and their parallel identifier offsets instead of failing the whole scene.
                GameObject? obj = serializeObj[i];
                if (obj == null)
                    continue;

                obj.SetIdentifier(_goIdentifiers[i]);

                if (_compIdentifiers != null && _compIdOffsets != null)
                {
                    int start = _compIdOffsets[i];
                    int end = _compIdOffsets[i + 1];
                    foreach (MonoBehaviour component in obj._components)
                    {
                        if (start >= end) break;
                        component.Identifier = _compIdentifiers[start++];
                    }
                }
            }
        }

        // Identity uniqueness pass: live objects must own unique GO and component identifiers —
        // hierarchy rows, undo lookups and identifier search all key on them. Scenes saved while
        // clone paths still shared source identities carry exact
        // duplicates; the first object keeps its id and later twins get fresh ones, so the fix
        // persists on the next save.
        HashSet<Guid> seenIds = new(objects.Length + (_compIdentifiers?.Length ?? 0));
        for (int i = 0; i < objects.Length; i++)
        {
            yield return i;
            GameObject? obj = objects[i];
            if (obj == null) continue;
            if (!seenIds.Add(obj.Identifier))
                obj.SetIdentifier(Guid.NewGuid());

            foreach (MonoBehaviour component in obj._components)
                if (!seenIds.Add(component.Identifier))
                    component.Identifier = Guid.NewGuid();
        }

        // Clear temp data
        _goIdentifiers = null;
        _compIdentifiers = null;
        _compIdOffsets = null;

        _allObj.EnsureCapacity(objects.Length);
        _allObjSet.EnsureCapacity(objects.Length);
        Stack<GameObject> pending = new();
        for (int i = 0; i < objects.Length; i++)
        {
            if (objects[i] == null) continue;
            pending.Push(objects[i]);
            while (pending.TryPop(out GameObject? obj))
            {
                yield return i;
                if (_allObjSet.Contains(obj)) continue;
                AddObject(obj, recurse: false);
                if (preload && !Graphics.IsHeadless)
                {
#if !XENGINE_NO_VIDEO
                    if (Application.IsPlaying && AssetLoadingConfig.PredecodeSceneVideos && obj.EnabledInHierarchy &&
                        obj.GetComponent<Video.VideoPlayer>() is { PlayOnAwake: true, Enabled: true } player)
                    {
                        (_primedPlayers ??= new()).Add(player);
                        player.Predecode().Forget();
                    }
#endif
                    if (AssetLoadingConfig.WarmupSceneShaders) ShaderWarmup.Collect(obj, this);
                }
                for (int c = obj.Children.Count - 1; c >= 0; c--)
                    pending.Push(obj.Children[c]);
            }
        }
    }

    /// <summary>
    /// Runs Start, then Update, then LateUpdate for the scene's registered components (those that
    /// implement those callbacks and are enabled in an active scene), in execution order. Each call
    /// is still gated per-component by ShouldExecuteGameplay.
    /// </summary>
    public void Update()
    {
        EnsureNotDisposed();
        _componentRegistry.RunStart();

        // A component callback can synchronously load another scene (UI click -> gate ->
        // Scene.Load), which disposes THIS scene while its own Update is still on the stack.
        // Bail out instead of running the remaining phases against a disposed scene.
        if (IsDisposed) return;
        _componentRegistry.RunUpdate();
        if (IsDisposed) return;
        _componentRegistry.RunLateUpdate();
        if (IsDisposed) return;

        Flush();
    }

    /// <summary>
    /// Executes physics update on all active GameObjects and their components.
    /// FixedUpdate is gated internally by each component's ShouldExecuteGameplay.
    /// </summary>
    public void FixedUpdate()
    {
        EnsureNotDisposed();
        // Start must run before a component's first FixedUpdate. The loop runs FixedUpdate before
        // Update, so drive Start here too (RunStart is idempotent - it only starts un-started ones).
        _componentRegistry.RunStart();
        if (IsDisposed) return;

        // A solver blow up (NaN or Inf transforms, degenerate collider) must not crash the frame.
        // Worlds that were never touched (no bodies, colliders or queries) do not step at all.
        if (RuntimeFeatureSwitches.IsPhysics3DEnabled)
        {
            PhysicsWorld? world3D = UsesSharedPhysics3D ? SceneManager.DefaultPhysics : _physics as PhysicsWorld;
            if (world3D != null)
                try { world3D.Update(); }
                catch (Exception ex) { Debug.LogError($"[Physics] Step threw and was skipped this frame: {ex.Message}\n{ex.StackTrace}"); }
        }

        if (RuntimeFeatureSwitches.IsPhysics2DEnabled)
        {
            PhysicsWorld2D? world2D = ExistingPhysics2D;
            if (world2D != null)
                try { world2D.Update(); }
                catch (Exception ex) { Debug.LogError($"[Physics2D] Step threw and was skipped this frame: {ex.Message}\n{ex.StackTrace}"); }
        }

        // Same mid-step disposal hazard as Update: a fixed-step callback can load a scene.
        if (IsDisposed) return;
        _componentRegistry.RunFixedUpdate();
        if (IsDisposed) return;

        Flush();
    }

    internal void StepLocalPhysicsOnly()
    {
        if (IsDisposed) return;
        if (RuntimeFeatureSwitches.IsPhysics3DEnabled && _physics is PhysicsWorld localWorld3D)
            try { localWorld3D.Update(); }
            catch (Exception ex) { Debug.LogError($"[Physics] Local step threw and was skipped this frame: {ex.Message}\n{ex.StackTrace}"); }

        if (RuntimeFeatureSwitches.IsPhysics2DEnabled && _physics2D is PhysicsWorld2D localWorld2D)
            try { localWorld2D.Update(); }
            catch (Exception ex) { Debug.LogError($"[Physics2D] Local step threw and was skipped this frame: {ex.Message}\n{ex.StackTrace}"); }
    }

    internal void RunStartCallbacks()
    {
        if (!IsDisposed) _componentRegistry.RunStart();
    }

    internal void RunUpdateCallbacks()
    {
        if (!IsDisposed) _componentRegistry.RunUpdate();
    }

    internal void RunLateUpdateCallbacks()
    {
        if (!IsDisposed) _componentRegistry.RunLateUpdate();
    }

    internal void RunFixedUpdateCallbacks()
    {
        if (!IsDisposed) _componentRegistry.RunFixedUpdate();
    }

    /// <summary>
    /// Collects render data from all active components for the given camera.
    /// Components add their renderables and lights to the provided lists. When
    /// <paramref name="includeOffscreen"/> is true, component frustum culling is bypassed so
    /// world-space systems such as Surface Cache GI can retain screen-external contributors.
    /// </summary>
    public void CollectRenderables(Camera camera, List<IRenderable> renderables, List<IRenderableLight> lights,
        bool includeOffscreen = false)
    {
        EnsureNotDisposed();
        RenderStats.BeginRenderCollect();
        try
        {
            using var sprites = new SpriteRendererRegistry.CollectionScope();
            CollectRenderablesCore(camera, renderables, lights, includeOffscreen);
            SpriteRendererRegistry.EndCollect(renderables);
        }
        finally
        {
            RenderStats.EndRenderCollect();
        }
    }

    // The caller owns the sprite scope. Additive scenes share one camera-wide sort and batch pass.
    internal void CollectRenderablesCore(Camera camera, List<IRenderable> renderables,
        List<IRenderableLight> lights, bool includeOffscreen)
    {
        // LOD groups choose their levels before renderables are collected. World-space offscreen
        // collection (SurfaceCache GI) uses each group's stable GlobalIlluminationLOD and restores
        // the camera's active LOD state afterwards without dirtying static batches.
        RenderStats.BeginLodUpdate();
        try
        {
            if (includeOffscreen)
                LodGroupRegistry.UpdateForGlobalIllumination(this);
            else
                LodGroupRegistry.UpdateForCamera(camera);
        }
        finally
        {
            RenderStats.EndLodUpdate();
        }
        // The registry evaluates RenderCollectFilter per camera, so it is safe and effective in
        // both Play Mode and Edit Mode SceneView (collapsing thousands of static scene props into
        // spatial instanced batches).
        bool useStaticRegistry = !includeOffscreen;
        _staticBatchingActive = false;
        if (useStaticRegistry)
        {
            _staticBatchRegistry ??= new StaticBatchRegistry(this);
            _staticBatchRegistry.Collect(camera, renderables);
            _staticBatchingActive = _staticBatchRegistry.HasBatches;
        }
        try
        {
            RenderStats.BeginComponentCollect();
            _componentRegistry.RunRenderCollect(camera, renderables, lights, includeOffscreen);
            RenderStats.EndComponentCollect();
            if (RenderPipeline.EnableSkinnedPaletteAtlas)
                (_skinnedPaletteAtlas ??= new SkinnedPaletteAtlas()).Prepare(renderables);
        }
        finally
        {
            RenderStats.EndComponentCollect();
            _staticBatchingActive = false;
            if (includeOffscreen)
                LodGroupRegistry.RestoreForCameraSilently(camera);
        }
    }

    /// <summary>
    /// Draws gizmos for all active GameObjects and their components.
    /// </summary>
    public void DrawGizmos()
    {
        EnsureNotDisposed();
        _componentRegistry.RunDrawGizmos();
        if (IsDisposed) return;

        Flush();
    }

    /// <summary>True when this scene contains at least one active component overriding <see cref="MonoBehaviour.OnGui"/>.</summary>
    internal bool HasOnGuiComponents => !IsDisposed && _componentRegistry.HasOnGuiComponents;

    /// <summary>
    /// Executes GUI update on all active GameObjects and their components.
    /// Calls OnGUI.
    /// </summary>
    public void OnGui(Paper paper)
    {
        EnsureNotDisposed();
        _componentRegistry.RunOnGui(paper);
        if (IsDisposed) return;

        Flush();
    }

    // Only the initial player scene uses the startup clear while building its UI.
    // Explicit off-screen renders and transitions with a previous scene are never deferred.
    internal void PrepareInitialRender() => _startupOverlay = StartupOverlay.Layout;

    internal bool PrepareOverlayIfNeeded()
        => _startupOverlay == StartupOverlay.None || PrepareOverlay();

    private bool PrepareOverlay()
    {
        bool BudgetSpent() => Game.SimulationStartTicks != 0 &&
            System.Diagnostics.Stopwatch.GetElapsedTime(Game.SimulationStartTicks).TotalMilliseconds >=
            AssetLoadingConfig.SceneLoadBudgetMilliseconds;

        // Start, Update and text shaping can already have consumed this frame. Defer
        // geometry at most once, even if the game is over budget on every frame.
        if (_startupOverlay == StartupOverlay.Geometry && BudgetSpent())
        {
            _startupOverlay = StartupOverlay.DeferredGeometry;
            return false;
        }

        var canvases = UI.CanvasRegistry.GetCanvases(this).ToArray();
        while (_startupOverlay != StartupOverlay.None)
        {
            bool layoutOnly = _startupOverlay == StartupOverlay.Layout;
            _startupOverlay = layoutOnly ? StartupOverlay.Geometry : StartupOverlay.None;
            using var scope = (layoutOnly ? s_initialLayout : s_initialCanvas).Auto();
            foreach (var canvas in canvases)
            {
                if (canvas.IsDisposed || !canvas.EnabledInHierarchy || canvas.RenderMode != UI.RenderMode.ScreenSpaceOverlay)
                    continue;
                canvas.RebuildIfDirty(layoutOnly);
                if (BudgetSpent()) return false;
            }
        }
        return true;
    }

    /// <summary>
    /// Renders cameras in this scene: Base cameras by depth, each followed by its overlay stack.
    /// Overlay cameras share the Base color target and blit once after the last camera in the stack.
    /// </summary>
    /// <param name="target">Optional render target to render into</param>
    /// <returns>True if any cameras were rendered, false otherwise</returns>
    public bool Render(RenderTexture? target = null)
    {
        if (target is null && _captureTarget is { } capture)
        {
            if (!_captured)
                _captured = RenderCameras(capture, publishTargetColorEncoding: true);
            return _captured;
        }
        return RenderCameras(target, publishTargetColorEncoding: false);
    }

    [NonSerialized] private RenderTexture? _captureTarget;
    [NonSerialized] private bool _captured;

    // Route the player's ordinary camera draw to the capture target. A second
    // render of the same simulation tick would advance TAA twice and replace
    // the last frame's view-projection with the current one before readback.
    internal bool RenderCapture(RenderTexture target, Action<Scene?> render)
    {
        if (IsManagedBySceneManager)
            return SceneManager.RenderCapture(target, render);
        if (_captureTarget is not null)
            throw new InvalidOperationException("Nested camera capture is not supported.");
        try
        {
            _captureTarget = target;
            _captured = false;
            render(this);
            // Custom render hooks need not call Scene.Render themselves.
            return _captured || Render();
        }
        finally
        {
            _captureTarget = null;
            _captured = false;
        }
    }

    internal bool RenderCameras(RenderTexture? target, bool publishTargetColorEncoding)
    {
        EnsureNotDisposed();

        _collectedCameras.Clear();
        _seenCameras.Clear();
        if (_isActive)
        {
            // Active scenes already maintain an allocation-free, O(cameras) registry of enabled
            // cameras updated on register/unregister, avoiding an O(all objects * components) scan
            // every frame in large commercial scenes.
            _componentRegistry.CollectEnabledCameras(_collectedCameras);
        }
        else
        {
            // Inactive offscreen/preview scenes haven't registered components with _componentRegistry yet.
            foreach (GameObject obj in _allObj)
            {
                if (obj.IsDisposed || !obj.EnabledInHierarchy)
                    continue;
                List<MonoBehaviour> components = obj._components;
                for (int i = 0; i < components.Count; i++)
                {
                    if (components[i] is Camera camera && _seenCameras.Add(camera))
                        _collectedCameras.Add(camera);
                }
            }
        }

        Camera.BuildRenderOrder(_collectedCameras, _baseCameras, _orderedCameras, _usedOverlays);

        if (_orderedCameras.Count == 0)
            return false;

        if (target == null && _startupOverlay != StartupOverlay.None && !PrepareOverlay()) return false;

        bool ownsRenderStatsFrame = !RenderStats.IsFrameActive;
        if (ownsRenderStatsFrame)
            RenderStats.BeginFrame();

        try
        {
            Camera? currentBaseCamera = null;
            for (int i = 0; i < _orderedCameras.Count; i++)
            {
                Camera cam = _orderedCameras[i];
                bool shareColor = cam.RenderType == CameraRenderType.Overlay;
                if (!shareColor)
                    currentBaseCamera = cam;
                bool skipBlit = i + 1 < _orderedCameras.Count
                    && _orderedCameras[i + 1].RenderType == CameraRenderType.Overlay;

                try
                {
                    RenderPipeline pipeline = cam.Pipeline ?? StandardRenderPipeline.Default;
                    var data = new RenderingData
                    {
                        StackShareColor = shareColor,
                        StackBaseCamera = shareColor ? currentBaseCamera : null,
                        StackSkipFinalBlit = skipBlit,
                    };

                    RenderTexture? inheritedTarget = null;
                    if (cam.Target.IsNotValid())
                    {
                        if (shareColor && currentBaseCamera != null && currentBaseCamera.Target.IsValid())
                            inheritedTarget = currentBaseCamera.Target;
                        else if (target.IsValid())
                            inheritedTarget = target;
                    }

                    if (inheritedTarget != null)
                    {
                        data.PublishTargetColorEncoding = publishTargetColorEncoding && ReferenceEquals(inheritedTarget, target);
                        try { cam.Target = inheritedTarget; pipeline.Render(cam, data); }
                        finally { cam.Target = null; }
                    }
                    else
                    {
                        pipeline.Render(cam, data);
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogError($"[Render] Camera '{cam.GameObject?.Name}' render threw and was skipped: {ex.Message}\n{ex.StackTrace}");
                }
            }
        }
        finally
        {
            if (ownsRenderStatsFrame)
                RenderStats.EndFrame();
        }

        return true;
    }

}
