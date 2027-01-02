// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.InteropServices;

using XEngine.Runtime.Jobs;
using XEngine.Runtime.RHI.Shaders;
using XEngine.Runtime.Rendering.Shaders;
using XEngine.Runtime.Rendering.VirtualGeometry;
using XEngine.Runtime.Resources;
using XEngine.Runtime.SceneManagement;
using XEngine.Vector;

namespace XEngine.Runtime.Rendering;

internal interface IRenderableDebugInfo
{
    string? DebugName { get; }
}

/// <summary>Editor scene-view draw mode: shaded, wireframe, shaded wireframe, or a diagnostic view.
/// Grid, gizmos, skybox and UI always draw outside the scene-geometry mode override.</summary>
public enum DebugViewMode
{
    Shaded = 0,
    Wireframe = 1,
    /// <summary>Every fragment layer adds one step of a heat ramp, so overdraw shows up as brightness.
    /// Drawn through the material override channel with additive blending and depth off.</summary>
    Overdraw = 2,

    /// <summary>
    /// Diagnostic mode that drops direct lights. Independent of the Scene lighting toggle.
    /// </summary>
    Unlit = 3,

    /// <summary>Shaded scene geometry with depth-tested wire edges overlaid (editor Scene view).</summary>
    ShadedWireframe = 4,
}

public struct RenderingData
{
    /// <summary>Whether to draw gizmos (editor scene view).</summary>
    public bool DisplayGizmos;

    /// <summary>Whether to draw the editor grid.</summary>
    public bool DisplayGrid;

    /// <summary>Grid spacing for this invocation; ignored when <see cref="DisplayGrid"/> is false.</summary>
    public EditorGridParameters EditorGrid;

    /// <summary>Whether the render is happening from the Scene View.</summary>
    public bool IsSceneView;

    /// <summary>
    /// When true (e.g. Editor Scene View with multiple open scenes), collects renderables, lights,
    /// and UI across all loaded managed scenes even when <see cref="Camera.RenderSceneOverride"/> is set.
    /// </summary>
    public bool RenderAllManagedScenes;

    // Viewport consumers opt in to the completed camera output's actual encoding. Legacy
    // preview/thumbnail callers retain their explicit display policy until migrated separately.
    internal bool PublishTargetColorEncoding;

    /// <summary>Scene-view draw mode (see <see cref="DebugViewMode"/>).</summary>
    public DebugViewMode DebugView;

    // Transient editor-view lighting. Game renders ignore these even if passed accidentally.
    internal IReadOnlyList<IRenderableLight>? SceneViewLights;
    internal Scene.AmbientLightParams? SceneViewAmbient;
    /// <summary>Secondary editor previews reuse the existing shadow atlas instead of thrashing SceneView's cache key.</summary>
    internal bool PreserveShadowCache;

    /// <summary>
    /// GameObjects to ring with the selection outline (editor scene view). Null or empty
    /// skips the outline passes entirely, so the player path costs nothing.
    /// </summary>
    public IReadOnlyList<GameObject>? SelectionOutlineTargets;

    /// <summary>Colour of that outline. Defaults to the editor selection orange.</summary>
    public Color SelectionOutlineColor;

    public bool SkipUI;
    /// <summary>Overlay camera in a stack: reuse the Base color target (do not wipe it).</summary>
    public bool StackShareColor;
    /// <summary>The owning Base camera whose <see cref="RTHandleSystem"/> this Overlay camera shares.</summary>
    public Camera? StackBaseCamera;
    /// <summary>More cameras in this stack will present; skip the backbuffer blit.</summary>
    public bool StackSkipFinalBlit;

    /// <summary>When true, disables post-processing, Volume effects, and camera image effects (e.g. Scene View FX toggle off).</summary>
    public bool DisablePostProcessing;

    /// <summary>When true, disables realtime global illumination (SSGI / SurfaceCache GI, e.g. Scene View Lighting or FX off).</summary>
    public bool DisableGlobalIllumination;

    /// <summary>Inverse convenience wrapper over <see cref="DisablePostProcessing"/> (defaults to true on <c>default(RenderingData)</c>).</summary>
    public bool AllowPostProcessing
    {
        readonly get => !DisablePostProcessing;
        set => DisablePostProcessing = !value;
    }

    /// <summary>Inverse convenience wrapper over <see cref="DisableGlobalIllumination"/> (defaults to true on <c>default(RenderingData)</c>).</summary>
    public bool AllowGlobalIllumination
    {
        readonly get => !DisableGlobalIllumination;
        set => DisableGlobalIllumination = !value;
    }
}

/// <summary>Per-renderer shadow casting policy.</summary>
public enum ShadowCastingMode
{
    /// <summary>Never cast shadows.</summary>
    Off = 0,
    /// <summary>Cast shadows using the material's cull mode.</summary>
    On = 1,
    /// <summary>Cast shadows from both front and back faces (disables culling in ShadowCaster passes).</summary>
    TwoSided = 2,
    /// <summary>Cast shadows only; hidden from color, prepass, and G-buffer passes.</summary>
    ShadowsOnly = 3,
}

/// <summary>
/// Interface for all renderable objects in the scene.
/// Supports both single-instance and GPU-instanced rendering through a unified API.
/// </summary>
public interface IRenderable
{
    public Material GetMaterial();
    public int GetLayer();

    /// <summary>
    /// Whether bone attributes on this mesh should be used for skinning. The default preserves
    /// the historical mesh-attribute inference for custom renderables; static renderers opt out.
    /// </summary>
    public bool UseMeshSkinning => true;

    /// <summary>Whether an instanced draw should evaluate mesh blend shapes. The default
    /// preserves the historical mesh-attribute inference for custom renderables.</summary>
    public bool UseMeshBlendShapes => true;

    /// <summary>Which rendering layers this renderer belongs to. Independent of <see cref="GetLayer"/>.</summary>
    public uint GetRenderingLayerMask() => RenderingLayerMask.Everything.Mask;

    /// <summary>Per-renderer shadow casting mode. Default <see cref="ShadowCastingMode.On"/>.</summary>
    public ShadowCastingMode ShadowCastingMode => ShadowCastingMode.On;

    /// <summary>When false, this renderable ignores real-time shadows cast onto it. Default true.</summary>
    public bool ReceiveShadows => true;

    /// <summary>
    /// The scene object this renderable was submitted for, when there is one. Renderers hand the
    /// pipeline lightweight proxies (one per submesh) rather than themselves, so editor-side features
    /// that work per object — the selection outline — need the way back. Null for renderables with no
    /// scene owner (procedural draws, UI items).
    /// </summary>
    public GameObject? GetOwner() => null;

    /// <summary>
    /// Gets the world-space position of this renderable (typically the transform position).
    /// Used for depth sorting (e.g., back-to-front sorting for transparent objects).
    /// </summary>
    public Float3 GetPosition();

    /// <summary>
    /// Gets the submesh index to draw. -1 means draw the entire index buffer (no submeshes).
    /// </summary>
    public int GetSubMeshIndex() => -1;

    /// <summary>
    /// Gets the rendering data for this renderable.
    /// </summary>
    /// <param name="viewer">Camera viewing data for culling/LOD</param>
    /// <param name="properties">Shader properties (per-object or shared for instances)</param>
    /// <param name="mesh">Mesh to render</param>
    /// <param name="model">Model matrix (only used for single-instance rendering)</param>
    /// <param name="instanceData">Instance data array for GPU instancing, or null for single-instance rendering</param>
    public void GetRenderingData(ViewerData viewer, out PropertyState properties, out Mesh mesh, out Float4x4 model, out InstanceData[]? instanceData);

    /// <summary>
    /// Optional active instance count when <c>instanceData</c> is a grow-only reusable scratch array
    /// (enables 0 B steady-state instanced batch submission even as visible counts fluctuate per frame).
    /// Return a negative value (default) to use <c>instanceData.Length</c>.
    /// </summary>
    public int GetInstanceCount() => -1;

    /// <summary>
    /// World-to-object matrix (the inverse of the model matrix), bound as <c>xengine_WorldToObject</c>
    /// for normal transforms. The default inverts on demand; renderables whose transform is fixed
    /// for the frame should cache the result so it isn't re-inverted once per render pass.
    /// </summary>
    public Float4x4 GetWorldToObjectMatrix(in Float4x4 model) => model.Invert();

    public void GetCullingData(out bool isRenderable, out AABB bounds);

    /// <summary>True only when this renderable's shadow-casting geometry is immutable.</summary>
    public bool IsStaticForShadows => false;

    /// <summary>Monotonic pose/material version used to invalidate cached shadow tiles.</summary>
    public ulong ShadowCasterVersion => 0;

    /// <summary>
    /// When non-null, <see cref="RenderPipeline.DrawRenderables"/> issues
    /// <see cref="CommandBuffer.DrawIndexedIndirect"/> instead of a CPU-counted draw.
    /// Used by GPU particle systems that write instance counts from compute.
    /// </summary>
    public GraphicsBuffer? GetIndirectDrawArgs() => null;

    /// <summary>Explicit 2D/transparent sorting metadata (SortingLayer, SortingOrder, SortingGroup, Mask bias).</summary>
    public RenderableSortKey GetSortKey() => default;

    /// <summary>Stencil mask interaction mode for 2D renderers (<see cref="SpriteMask"/>).</summary>
    public SpriteMaskInteraction MaskInteraction => SpriteMaskInteraction.None;

    /// <summary>True when this renderable overrides pass rasterizer state (e.g., <see cref="SpriteMask"/> stencil writers).</summary>
    public bool HasRasterStateOverride => false;

    /// <summary>Applies per-renderable rasterizer state modifications (only invoked when <see cref="HasRasterStateOverride"/> is true).</summary>
    public void ApplyRasterStateOverride(ref RasterizerState state) { }
}

public enum LightType
{
    Directional,
    Spot,
    Point,
    //Area
}

/// <summary>
/// Per-frame light parameters surfaced by every <see cref="IRenderableLight"/>. Consumed by
/// <see cref="SceneLightSystem"/>, packed into the BVH leaf textures, and (for the directional
/// light + closest-N shadow casters) uploaded as conventional uniforms.
/// </summary>
public struct ForwardLightData
{
    public LightType Type;
    public Float3 Position;
    public Float3 Direction;
    public Float3 Color;
    public float Intensity;
    public float Range;
    public float SpotAngle;       // degrees
    public float InnerSpotAngle;  // degrees

    // Shadow
    public bool ShadowEnabled;
    public float ShadowBias;
    public float ShadowNormalBias;
    public float ShadowStrength;
    public float ShadowQuality;   // 0 = Hard, 1 = Soft

    // Directional cascade data (only for LightType.Directional)
    public int CascadeCount;
    public Float4x4[] CascadeShadowMatrices; // [4]
    public Float4[] CascadeAtlasParams;      // [4]
    public float CascadeBlendWidth;
    public Float4 ShadowFadeParams;          // x=shadowDistance, y=fadeStart, z=invFadeRange, w=0

    // Point shadow data (6 faces)
    public Float4x4[] PointShadowMatrices; // [6]
    public Float4[] PointShadowFaceParams; // [6]

    // Spot shadow data (1 matrix)
    public Float4x4 SpotShadowMatrix;
    public Float4 SpotShadowAtlasParams;

    /// <summary>Eight lighting bits. Default <see cref="RenderingLayerMask.Everything"/>.</summary>
    public uint RenderingLayerMask;
}

public interface IRenderableLight
{
    public int GetLightID();
    public int GetLayer();
    public LightType GetLightType();
    public Float3 GetLightPosition();
    public Float3 GetLightDirection();
    public bool DoCastShadows();

    /// <summary>Which rendering layers this light illuminates. Independent of <see cref="GetLayer"/>.</summary>
    public uint GetRenderingLayerMask() => RenderingLayerMask.Everything.Mask;

    /// <summary>
    /// Returns the light's data for forward rendering (position, color, shadow data, etc.)
    /// </summary>
    public ForwardLightData GetForwardLightData();
}

public abstract class RenderPipeline : EngineObject
{
    /// <summary>Diagnostic A/B switch for compatible Standard skinned instance draws.</summary>
    public static bool EnableSkinnedInstancing { get; set; } = true;
    /// <summary>
    /// Packs eligible skinned palettes into one per-scene texture atlas and selects the row through
    /// the existing GPU-instancing custom-data channel. Kept opt-in until every backend's
    /// instanced skinned variant has passed visual acceptance.
    /// </summary>
    public static bool EnableSkinnedPaletteAtlas { get; set; } = true;
    private readonly SkinnedInstanceBatch _skinnedInstanceBatch = new();

    public override void OnDispose()
    {
        _skinnedInstanceBatch.Dispose();
        if (_dynamicInstanceBuffer != null)
        {
            Graphics.DeferDispose(_dynamicInstanceBuffer);
            _dynamicInstanceBuffer = null;
        }
        _dynamicInstanceDevice = null;
        _dynamicInstanceCapacity = 0;
        _dynamicInstanceCursor = 0;
        base.OnDispose();
    }
    private static Shader? s_blitShader;
    private static Material? s_blitMaterial;

    /// <summary>Default material used by <c>cmd.Blit</c> when no material is supplied.
    /// Lazy-loaded on first call.</summary>
    internal static Material GetBlitMaterial()
    {
        if (s_blitShader.IsNotValid())
            s_blitShader = Shader.LoadDefault(DefaultShader.Blit);
        if (s_blitMaterial.IsNotValid())
            s_blitMaterial = new Material(s_blitShader);
        s_blitMaterial!.SetFloat("_EncodeSrgb", 0f);
        s_blitMaterial!.SetFloat("_DecodeSrgb", 0f);
        s_blitMaterial!.SetFloat("_ForceOpaqueAlpha", 0f);
        return s_blitMaterial!;
    }

    internal static void DisposeSharedResources()
    {
        s_blitMaterial?.Dispose();
        s_blitMaterial = null;
        s_blitShader = null;
        SpriteMask.DisposeSharedResources();
    }

    public struct CameraSnapshot(Camera camera, Plane[]? frustumPlanes = null)
    {
        public Scene Scene = RenderPipeline.ResolveEnvironmentScene(camera);

        public Float3 CameraPosition = camera.Transform.Position;
        public Float3 CameraRight = camera.Transform.Right;
        public Float3 CameraUp = camera.Transform.Up;
        public Float3 CameraForward = camera.Transform.Forward;
        public bool IsOrthographic = camera.IsOrthographic;
        public Camera.TransparencySortMode TransparencySort = camera.TransparencySort;
        public Float3 TransparencySortAxis = camera.TransparencySortAxis;
        public LayerMask CullingMask = camera.CullingMask;
        public CameraClearFlags ClearFlags = camera.ClearFlags;
        public float NearClipPlane = camera.NearClipPlane;
        public float FarClipPlane = camera.FarClipPlane;
        public uint PixelWidth = camera.PixelWidth;
        public uint PixelHeight = camera.PixelHeight;
        public int ViewportX = camera.PixelRectX;
        public int ViewportY = camera.PixelRectY;
        public uint ViewportWidth = camera.PixelRectWidth;
        public uint ViewportHeight = camera.PixelRectHeight;
        public float Aspect = camera.Aspect;
        public Float4x4 View = camera.ViewMatrix;
        public Float4x4 ViewInverse = camera.ViewMatrix.Invert();
        public Float4x4 Projection = camera.ProjectionMatrix;
        public Float4x4 NonJitteredProjection = camera.NonJitteredProjectionMatrix;
        public bool ProjectionFlipsWinding;
        public Float4x4 PreviousViewProj = camera.PreviousViewProjectionMatrix;
        public bool HasPreviousViewProj = camera.HasPreviousViewProjectionMatrix;
        public Frustum WorldFrustum = frustumPlanes == null
            ? Frustum.FromMatrix(camera.ProjectionMatrix * camera.ViewMatrix)
            : CreateFrustum(camera.ProjectionMatrix * camera.ViewMatrix, frustumPlanes);

        internal static Frustum CreateFrustum(Float4x4 viewProjectionMatrix, Plane[] planes)
        {
            if (planes == null || planes.Length != 6)
                throw new ArgumentException("A reusable frustum requires exactly six planes.", nameof(planes));

            Float3 left = new(
                viewProjectionMatrix.c0.W + viewProjectionMatrix.c0.X,
                viewProjectionMatrix.c1.W + viewProjectionMatrix.c1.X,
                viewProjectionMatrix.c2.W + viewProjectionMatrix.c2.X);
            Float3 right = new(
                viewProjectionMatrix.c0.W - viewProjectionMatrix.c0.X,
                viewProjectionMatrix.c1.W - viewProjectionMatrix.c1.X,
                viewProjectionMatrix.c2.W - viewProjectionMatrix.c2.X);
            Float3 bottom = new(
                viewProjectionMatrix.c0.W + viewProjectionMatrix.c0.Y,
                viewProjectionMatrix.c1.W + viewProjectionMatrix.c1.Y,
                viewProjectionMatrix.c2.W + viewProjectionMatrix.c2.Y);
            Float3 top = new(
                viewProjectionMatrix.c0.W - viewProjectionMatrix.c0.Y,
                viewProjectionMatrix.c1.W - viewProjectionMatrix.c1.Y,
                viewProjectionMatrix.c2.W - viewProjectionMatrix.c2.Y);
            Float3 near = new(viewProjectionMatrix.c0.Z, viewProjectionMatrix.c1.Z, viewProjectionMatrix.c2.Z);
            Float3 far = new(
                viewProjectionMatrix.c0.W - viewProjectionMatrix.c0.Z,
                viewProjectionMatrix.c1.W - viewProjectionMatrix.c1.Z,
                viewProjectionMatrix.c2.W - viewProjectionMatrix.c2.Z);

            planes[0] = new Plane(near, -viewProjectionMatrix.c3.Z);
            planes[1] = new Plane(far, -(viewProjectionMatrix.c3.W - viewProjectionMatrix.c3.Z));
            planes[2] = new Plane(left, -(viewProjectionMatrix.c3.W + viewProjectionMatrix.c3.X));
            planes[3] = new Plane(right, -(viewProjectionMatrix.c3.W - viewProjectionMatrix.c3.X));
            planes[4] = new Plane(top, -(viewProjectionMatrix.c3.W - viewProjectionMatrix.c3.Y));
            planes[5] = new Plane(bottom, -(viewProjectionMatrix.c3.W + viewProjectionMatrix.c3.Y));

            return new Frustum { Planes = planes };
        }
    }

    internal HashSet<int> ActiveObjectIds { get => s_activeObjectIds; set => s_activeObjectIds = value; }

    private Dictionary<int, Float4x4> s_prevModelMatrices = [];
    private HashSet<int> s_activeObjectIds = [];
    private readonly List<int> _unusedModelMatrixKeys = new();
    private const int CLEANUP_INTERVAL_FRAMES = 120; // Clean up every 120 frames
    private int s_framesSinceLastCleanup = 0;

    private void CleanupUnusedModelMatrices()
    {
        // Increment frame counter
        s_framesSinceLastCleanup++;

        // Only perform cleanup at specified interval
        if (s_framesSinceLastCleanup < CLEANUP_INTERVAL_FRAMES)
            return;

        s_framesSinceLastCleanup = 0;

        // Remove all matrices that weren't used in this frame (no LINQ — PR0001).
        // Collect first because we can't mutate the dict while iterating its keys.
        List<int> unusedKeys = _unusedModelMatrixKeys;
        unusedKeys.Clear();
        foreach (int key in s_prevModelMatrices.Keys)
            if (!ActiveObjectIds.Contains(key))
                unusedKeys.Add(key);

        foreach (int key in unusedKeys)
            s_prevModelMatrices.Remove(key);

        // Clear the active IDs set for next frame
        ActiveObjectIds.Clear();
    }

    /// <summary>
    /// Tracks an object's model matrix for motion vector computation.
    /// Returns the previous frame's model matrix (or current if first frame).
    /// </summary>
    private Float4x4 TrackModelMatrix(int objectId, Float4x4 currentModel)
    {
        // Mark this object ID as active this frame
        ActiveObjectIds.Add(objectId);

        Float4x4 prevModel;
        if (!s_prevModelMatrices.TryGetValue(objectId, out prevModel))
            prevModel = currentModel; // First frame, use current matrix

        s_prevModelMatrices[objectId] = currentModel;
        return prevModel;
    }

    /// <summary>
    /// Optional extension hook allowing installed packages (such as <c>com.xengine.ecs.graphics</c>)
    /// to append instanced <see cref="IRenderable"/> batches during scene collection.
    /// Zero overhead (single null check) when no subscriber is registered.
    /// </summary>
    public static event Action<Scene, Camera, List<IRenderable>>? OnCollectAdditionalRenderables;

    [ThreadStatic] private static Stack<List<Scene>>? s_multiSceneCollectScratch;

    [OnAssemblyUnload]
    internal static void ClearRenderPipelineStaticCaches()
    {
        OnCollectAdditionalRenderables = null;
        s_multiSceneCollectScratch = null;
    }

    /// <summary>
    /// Resolves which scene supplies global environment settings (Skybox, Fog, HeightFog, Ambient,
    /// GI, SubtractiveShadowColor) for <paramref name="camera"/>. Managed game cameras always read
    /// global environment from <see cref="SceneManager.GetActiveScene"/>; override/preview cameras
    /// read from their target scene.
    /// </summary>
    internal static Scene ResolveEnvironmentScene(Camera camera, Scene? fallbackScene = null)
    {
        Scene? baseScene = fallbackScene ?? camera.RenderScene;
        if (camera.RenderSceneOverride == null && baseScene is { IsManagedBySceneManager: true })
            return SceneManager.GetActiveScene() ?? baseScene;
        return baseScene!;
    }

    /// <summary>
    /// True when <paramref name="camera"/> should gather renderables, lights, and UI across all
    /// loaded active managed scenes (including DontDestroyOnLoad) rather than a single scene.
    /// </summary>
    internal static bool ShouldCollectMultiScene(Camera camera, Scene? scene, in RenderingData data)
    {
        if (data.RenderAllManagedScenes && SceneManager.HasAnyManagedScenes())
            return true;
        return camera.RenderSceneOverride == null
            && scene is { IsManagedBySceneManager: true }
            && SceneManager.HasAnyManagedScenes();
    }

    /// <summary>
    /// Collects renderables and lights from the scene for the given camera.
    /// Components receive camera info for LOD/culling decisions.
    /// </summary>
    internal static (List<IRenderable> renderables, List<IRenderableLight> lights) CollectRenderables(Scene scene, Camera camera)
    {
        var renderables = new List<IRenderable>();
        var lights = new List<IRenderableLight>();
        var defaultData = default(RenderingData);
        CollectRenderables(scene, camera, renderables, lights, in defaultData);
        return (renderables, lights);
    }

    protected static void CollectRenderables(
        Scene scene,
        Camera camera,
        List<IRenderable> renderables,
        List<IRenderableLight> lights)
    {
        var defaultData = default(RenderingData);
        CollectRenderables(scene, camera, renderables, lights, in defaultData);
    }

    protected static void CollectRenderables(
        Scene scene,
        Camera camera,
        List<IRenderable> renderables,
        List<IRenderableLight> lights,
        in RenderingData data)
    {
        renderables.Clear();
        lights.Clear();

        if (ShouldCollectMultiScene(camera, scene, in data))
        {
            var pool = s_multiSceneCollectScratch ??= new();
            var scenes = pool.TryPop(out var previous) ? previous : new List<Scene>(8);
            try
            {
                SceneManager.CopyTickableScenes(scenes);
                CollectManagedScenes(scenes, camera, renderables, lights);
            }
            finally
            {
                scenes.Clear();
                pool.Push(scenes);
            }
            return;
        }

        scene.CollectRenderables(camera, renderables, lights);
        OnCollectAdditionalRenderables?.Invoke(scene, camera, renderables);
    }

    // A later scene can insert a sprite or mask between two items from an earlier scene.
    // Gather the whole camera list before merging any transparent sprite runs.
    private static void CollectManagedScenes(List<Scene> scenes, Camera camera,
        List<IRenderable> renderables, List<IRenderableLight> lights)
    {
        RenderStats.BeginRenderCollect();
        try
        {
            using var sprites = new SpriteRendererRegistry.CollectionScope();
            for (int i = 0; i < scenes.Count; ++i)
            {
                Scene scene = scenes[i];
                if (scene.IsDisposed) continue;
                scene.CollectRenderablesCore(camera, renderables, lights, includeOffscreen: false);
                OnCollectAdditionalRenderables?.Invoke(scene, camera, renderables);
            }
            SpriteRendererRegistry.EndCollect(renderables);
        }
        finally
        {
            RenderStats.EndRenderCollect();
        }
    }

    /// <summary>Render a scene through a camera without changing scene membership.
    /// Synchronous scope supports nesting and restores context even if rendering fails.</summary>
    internal void RenderScene(Camera camera, Scene scene, in RenderingData data)
    {
        ArgumentNullException.ThrowIfNull(scene);
        Scene? previous = camera.RenderSceneOverride;
        camera.RenderSceneOverride = scene;
        try { Render(camera, data); }
        finally { camera.RenderSceneOverride = previous; }
    }

    /// <summary>Retire resources owned by a camera when it is explicitly destroyed.</summary>
    internal virtual void ReleaseCameraResources(Camera camera) { }

    /// <summary>Retire an auxiliary view without releasing its source camera's primary targets.</summary>
    internal virtual void ReleaseCameraViewResources(CameraRenderView view) { }

    internal virtual void Render(Camera camera, in RenderingData data)
    {
        _skinnedInstanceBatch.ReleaseRetiredPalettes();
        // Clean up unused matrices after rendering
        CleanupUnusedModelMatrices();
    }

    private bool[] _scratchCulledRenderableIndices = System.Array.Empty<bool>();

    /// <summary>
    /// Returns a per-index "culled" mask (true == culled, skip this renderable) aligned to
    /// <paramref name="renderables"/>. A bool[] keyed by index is cheaper to allocate than a
    /// HashSet and turns the per-object membership test in every pass into an O(1) array read
    /// instead of a hash lookup.
    /// </summary>
    internal bool[] CullRenderables(IReadOnlyList<IRenderable> renderables, Frustum? worldFrustum, LayerMask cullingMask)
        => CullRenderables(renderables, worldFrustum, cullingMask, ref _scratchCulledRenderableIndices);

    protected bool[] CullRenderables(
        IReadOnlyList<IRenderable> renderables,
        Frustum? worldFrustum,
        LayerMask cullingMask,
        ref bool[] culledRenderableIndices)
    {
        EnsureWorldBounds(renderables);

        int renderableCount = renderables.Count;
        if (culledRenderableIndices.Length < renderableCount)
            culledRenderableIndices = new bool[renderableCount];
        else
            System.Array.Clear(culledRenderableIndices, 0, renderableCount);

        int culled = CullRange(culledRenderableIndices, renderableCount, worldFrustum, cullingMask);

        int collected = renderableCount;
        RenderStats.AddRenderables(collected, culled, collected - culled);

        return culledRenderableIndices;
    }

    /// <summary>
    /// Renderables per job chunk. Sized so a chunk is worth a few microseconds of plane tests:
    /// smaller chunks lose more to the interlocked claim than they win, and scenes below the
    /// threshold never leave the serial path at all.
    /// </summary>
    internal const int CullChunkSize = 256;

    /// <summary>Below this renderable count the parallel split costs more than it saves.</summary>
    internal const int ParallelCullThreshold = 512;

    // Parallel-cull scratch: the body reads these instead of capturing, so the delegate is
    // allocated once per pipeline instead of once per cull (up to 17 culls per camera per frame).
    private bool[]? _cullMask;
    private Frustum _cullFrustum;
    private bool _cullHasFrustum;
    private LayerMask _cullMaskLayers;
    private int[]? _cullChunkCounts;
    private Action<int, int>? _cullBody;

    /// <summary>
    /// Writes the culled mask for <c>[0, count)</c> and returns how many were culled. Splits
    /// across <see cref="JobSystem"/> workers once the scene is big enough to pay for it; each
    /// chunk writes only its own slice of the mask and its own counter slot, so the parallel and
    /// serial results are bit-identical by construction (the test suite pins that).
    /// </summary>
    private int CullRange(bool[] mask, int count, Frustum? worldFrustum, LayerMask cullingMask)
    {
        if (count < ParallelCullThreshold || !JobSystem.Enabled)
            return CullSerial(mask, 0, count, worldFrustum, cullingMask, _boundsRenderable, _worldBounds, _boundsLayer);

        int chunkCount = (count + CullChunkSize - 1) / CullChunkSize;
        if (_cullChunkCounts == null || _cullChunkCounts.Length < chunkCount)
            _cullChunkCounts = new int[chunkCount];
        else
            System.Array.Clear(_cullChunkCounts, 0, chunkCount);

        _cullMask = mask;
        _cullHasFrustum = worldFrustum != null;
        _cullFrustum = worldFrustum ?? default;
        _cullMaskLayers = cullingMask;
        _cullBody ??= CullChunk;

        JobSystem.ParallelFor(count, CullChunkSize, _cullBody).Complete();

        int culled = 0;
        for (int i = 0; i < chunkCount; i++)
            culled += _cullChunkCounts[i];
        return culled;
    }

    private void CullChunk(int start, int end)
    {
        Frustum? frustum = _cullHasFrustum ? _cullFrustum : null;
        _cullChunkCounts![start / CullChunkSize] = CullSerial(
            _cullMask!, start, end, frustum, _cullMaskLayers, _boundsRenderable, _worldBounds, _boundsLayer);
    }

    private static int CullSerial(
        bool[] mask,
        int start,
        int end,
        Frustum? worldFrustum,
        LayerMask cullingMask,
        bool[] boundsRenderable,
        AABB[] worldBounds,
        int[] layers)
    {
        int culled = 0;
        for (int i = start; i < end; i++)
        {
            bool frustumCull = worldFrustum != null
                && (!boundsRenderable[i] || !FrustumIntersectsAabb(worldFrustum.Value, worldBounds[i]));

            if (frustumCull || cullingMask.HasLayer(layers[i]) == false)
            {
                mask[i] = true;
                culled++;
            }
        }
        return culled;
    }

    internal static bool FrustumIntersectsAabb(in Frustum frustum, in AABB bounds)
    {
        Plane[] planes = frustum.Planes;
        for (int i = 0; i < 6; i++)
        {
            Plane plane = planes[i];
            Float3 point = bounds.Min;
            if (plane.Normal.X >= 0f) point.X = bounds.Max.X;
            if (plane.Normal.Y >= 0f) point.Y = bounds.Max.Y;
            if (plane.Normal.Z >= 0f) point.Z = bounds.Max.Z;
            if (Float3.Dot(plane.Normal, point) - plane.D < -0.00001f)
                return false;
        }
        return true;
    }

    internal bool CullRenderable(IRenderable renderable, Frustum cameraFrustum)
    {
        renderable.GetCullingData(out bool isRenderable, out AABB bounds);

        return !isRenderable || !cameraFrustum.Intersects(bounds);
    }

    internal enum SortMode
    {
        FrontToBack,
        BackToFront
    }

    /// <summary>
    /// Sorts renderables by distance from camera and returns a new sorted list.
    /// FrontToBack: Nearest objects first (optimal for opaque objects - early Z rejection)
    /// BackToFront: Farthest objects first (required for transparent objects - correct alpha blending)
    /// </summary>
    private readonly struct SortEntry(
        IRenderable renderable,
        RenderableSortKey sortKey,
        float primaryKey,
        float localPrimaryKey,
        float secondaryKey,
        int originalIndex)
    {
        public readonly IRenderable Renderable = renderable;
        public readonly RenderableSortKey SortKey = sortKey;
        public readonly float PrimaryKey = primaryKey;
        public readonly float LocalPrimaryKey = localPrimaryKey;
        public readonly float SecondaryKey = secondaryKey;
        public readonly int OriginalIndex = originalIndex;
    }

    // Cached comparators so the per-comparison branch and the per-sort delegate allocation are
    // paid once at startup instead of every SortRenderables call.
    private static readonly Comparison<SortEntry> s_frontToBack =
        static (a, b) =>
        {
            int cmp = a.PrimaryKey.CompareTo(b.PrimaryKey);
            if (cmp != 0) return cmp;
            cmp = a.SecondaryKey.CompareTo(b.SecondaryKey);
            return cmp != 0 ? cmp : a.OriginalIndex.CompareTo(b.OriginalIndex);
        };
    private static readonly Comparison<SortEntry> s_backToFront =
        static (a, b) =>
        {
            // 1. Sorting layer order (ascending: lower layer behind, higher layer in front)
            int cmp = a.SortKey.SortingLayerOrder.CompareTo(b.SortKey.SortingLayerOrder);
            if (cmp != 0) return cmp;
            // 2. Sorting order (ascending: lower order behind, higher order in front)
            cmp = a.SortKey.SortingOrder.CompareTo(b.SortKey.SortingOrder);
            if (cmp != 0) return cmp;
            // 3. Stencil mask boundary bias (-1 global enter < 0 normal < +1 custom enter < +2 custom exit)
            cmp = a.SortKey.MaskSortBias.CompareTo(b.SortKey.MaskSortBias);
            if (cmp != 0) return cmp;
            // 4. Camera-axis / distance depth (descending: farthest first for painter's order)
            cmp = b.PrimaryKey.CompareTo(a.PrimaryKey);
            if (cmp != 0) return cmp;
            // 5. Keep members of the same SortingGroup contiguous
            cmp = a.SortKey.SortingGroupId.CompareTo(b.SortKey.SortingGroupId);
            if (cmp != 0) return cmp;
            if (a.SortKey.SortingGroupId != 0)
            {
                // 6. Preserve relative child layer/order/depth inside a SortingGroup
                cmp = a.SortKey.LocalSortingLayerOrder.CompareTo(b.SortKey.LocalSortingLayerOrder);
                if (cmp != 0) return cmp;
                cmp = a.SortKey.LocalSortingOrder.CompareTo(b.SortKey.LocalSortingOrder);
                if (cmp != 0) return cmp;
                cmp = b.LocalPrimaryKey.CompareTo(a.LocalPrimaryKey);
                if (cmp != 0) return cmp;
            }
            cmp = b.SecondaryKey.CompareTo(a.SecondaryKey);
            return cmp != 0 ? cmp : a.OriginalIndex.CompareTo(b.OriginalIndex);
        };

    // Reused across frames; only one sort is in flight at a time (sequential encode).
    private readonly List<SortEntry> _sortPairs = new();
    private readonly List<IRenderable> _sortResult = new();

    // DrawRenderables scratch, reused across passes (encode is sequential, never re-entrant).
    private readonly List<RenderBatch> _batches = new();
    private readonly Dictionary<(ulong MaterialHash, ulong PropertyHash, int Pass, Mesh Mesh, int SubMesh, bool Skinned), int> _batchLookup = new();
    private readonly List<InstancedMeshRenderable> _pooledInstancedRenderables = new(64);
    private int _pooledInstancedCursor;

    private InstancedMeshRenderable RentDynamicInstancedRenderable(
        Mesh mesh, Material material, InstanceData[] instanceData, Float3 sortPosition, int layerIndex,
        PropertyState sharedProperties, int subMeshIndex, uint renderingLayerMask, int instanceCount,
        ShadowCastingMode shadowCastingMode, bool receiveShadows, bool useMeshBlendShapes)
    {
        InstancedMeshRenderable instanced;
        if (_pooledInstancedCursor < _pooledInstancedRenderables.Count)
            instanced = _pooledInstancedRenderables[_pooledInstancedCursor++];
        else
        {
            instanced = new InstancedMeshRenderable();
            _pooledInstancedRenderables.Add(instanced);
            _pooledInstancedCursor++;
        }
        instanced.ResetForDynamicBatch(mesh, material, instanceData, sortPosition, layerIndex,
            sharedProperties, subMeshIndex, renderingLayerMask, instanceCount,
            shadowCastingMode, receiveShadows, useMeshBlendShapes);
        return instanced;
    }

    // Pre-pass dynamic instance ring buffer: all non-static instanced batches in a pass pack their
    // InstanceData here and emit AT MOST ONE cmd.UpdateBuffer BEFORE Phase 2 draw calls begin,
    // eliminating mid-pass RenderPass splits and per-draw resource barriers.
    private struct PrepackedInstanceRun
    {
        public uint FirstInstance;
        public uint Count;
        public bool ModelFlipped;
    }

    private GraphicsBuffer? _dynamicInstanceBuffer;
    private RHI.IGraphicsDevice? _dynamicInstanceDevice;
    private int _dynamicInstanceCapacity;
    private int _dynamicInstanceCursor;
    private long _dynamicInstanceFrameIndex = -1;
    private InstanceData[] _dynamicInstanceScratch = Array.Empty<InstanceData>();
    private readonly List<PrepackedInstanceRun> _prepackedRuns = new();

    /// <summary>Virtual-geometry batches collected alongside <see cref="_batches"/>; drawn
    /// after the regular batches within the same pass (depth-tested, order-insensitive).</summary>
    private struct VgBatch
    {
        public Material Material;
        public int PassIndex;
        public int SortKey;
        public int RenderIndex;
        public bool ForceTwoSidedCull;
    }

    private readonly List<VgBatch> _vgBatches = new();
    private readonly VirtualGeometryGpuCulling.ViewDispatch _vgDispatch = new();
    private readonly List<List<int>> _indexListPool = new();
    private int _indexListRented;

    // Per-frame world-space AABB cache shared by the main cull and every shadow cascade cull, so each
    // renderable's bounds are transformed once per frame instead of once per frustum (main + 4 cascades).
    private AABB[] _worldBounds = System.Array.Empty<AABB>();
    private bool[] _boundsRenderable = System.Array.Empty<bool>();
    // Layers are snapshotted alongside the bounds so the parallel cull body never calls back into
    // IRenderable (an interface dispatch into component state) from a worker thread.
    private int[] _boundsLayer = System.Array.Empty<int>();
    private IReadOnlyList<IRenderable> _boundsFrameList;
    private int _boundsCount;

    protected void InvalidateWorldBounds()
    {
        _boundsFrameList = null!;
        _boundsCount = 0;
    }

    /// <summary>
    /// Computes (or returns the cached) per-renderable world-space bounds for this frame's list. Keyed
    /// on list identity + count: the first cull of the frame builds it, later culls reuse it. Renderables
    /// don't move between collection and drawing, so caching for the frame is safe.
    /// </summary>
    internal void EnsureWorldBounds(IReadOnlyList<IRenderable> renderables)
    {
        int count = renderables.Count;
        if (ReferenceEquals(_boundsFrameList, renderables) && _boundsCount == count)
            return;

        if (_worldBounds.Length < count)
        {
            _worldBounds = new AABB[count];
            _boundsRenderable = new bool[count];
            _boundsLayer = new int[count];
        }
        for (int i = 0; i < count; i++)
        {
            IRenderable renderable = renderables[i];
            renderable.GetCullingData(out bool isRenderable, out AABB bounds);
            _boundsRenderable[i] = isRenderable;
            _worldBounds[i] = bounds;
            _boundsLayer[i] = renderable.GetLayer();
        }
        _boundsFrameList = renderables;
        _boundsCount = count;
    }

    // Rent a cleared per-batch index list from the pool, growing it only when a frame needs
    // more distinct batches than any previous frame.
    private List<int> RentIndexList()
    {
        List<int> list;
        if (_indexListRented < _indexListPool.Count)
        {
            list = _indexListPool[_indexListRented];
            list.Clear();
        }
        else
        {
            list = new List<int>();
            _indexListPool.Add(list);
        }
        _indexListRented++;
        return list;
    }

    /// <summary>Masks out culled-in renderables that are not part of the requested caster set
    /// (in place; the mask is per-cull scratch). Used by the layered shadow cache.</summary>
    internal static void FilterCulledByCasterSet(bool[] culledRenderableIndices,
        IReadOnlyList<IRenderable> renderables, ShadowCasterSet casterSet)
    {
        if (casterSet == ShadowCasterSet.All)
            return;
        bool wantStatic = casterSet == ShadowCasterSet.StaticOnly;
        int count = renderables.Count;
        for (int i = 0; i < count; i++)
        {
            // CullRenderables uses true == culled. Shadow subset filtering must therefore hide
            // the opposite caster set; the old condition accidentally un-culled mismatched
            // objects and made every cascade submit most of the scene again.
            if (!culledRenderableIndices[i] && renderables[i].IsStaticForShadows != wantStatic)
                culledRenderableIndices[i] = true;
        }
    }

    internal List<IRenderable> SortRenderables(IReadOnlyList<IRenderable> renderables, bool[] culledRenderableIndices, Float3 cameraPosition, SortMode mode)
        => SortRenderables(renderables, culledRenderableIndices, cameraPosition, Float3.UnitZ, isOrthographic: false, Camera.TransparencySortMode.Perspective, Float3.UnitZ, mode);

    internal List<IRenderable> SortRenderables(IReadOnlyList<IRenderable> renderables, bool[] culledRenderableIndices, in CameraSnapshot css, SortMode mode)
        => SortRenderables(renderables, culledRenderableIndices, css.CameraPosition, css.CameraForward, css.IsOrthographic, css.TransparencySort, css.TransparencySortAxis, mode);

    internal List<IRenderable> SortRenderables(
        IReadOnlyList<IRenderable> renderables,
        bool[] culledRenderableIndices,
        Float3 cameraPosition,
        Float3 cameraForward,
        bool isOrthographic,
        Camera.TransparencySortMode sortMode,
        Float3 customSortAxis,
        SortMode mode)
    {
        _sortResult.Clear();
        int count = renderables?.Count ?? 0;
        if (count == 0)
            return _sortResult;

        _sortPairs.Clear();

        Camera.TransparencySortMode effectiveMode = sortMode == Camera.TransparencySortMode.Default
            ? (isOrthographic ? Camera.TransparencySortMode.Orthographic : Camera.TransparencySortMode.Perspective)
            : sortMode;

        // Collect only non-culled renderables.
        // Perspective 3D cameras sort purely by 3D distance squared so arbitrary 360-degree camera
        // orientations always sort near/far accurately. Orthographic and CustomAxis modes project
        // onto the view/layer axis with 3D distance squared as a deterministic tie-breaker.
        for (int i = 0; i < count; i++)
        {
            if (culledRenderableIndices != null && culledRenderableIndices[i])
                continue;

            var renderable = renderables[i];
            RenderableSortKey sortKey = renderable.GetSortKey();
            Float3 ownPos = renderable.GetPosition();
            Float3 sortPos = sortKey.UseGroupSortPosition ? sortKey.GroupSortPosition : ownPos;
            float distSq = Float3.DistanceSquared(sortPos, cameraPosition);
            float primary;
            float localPrimary;
            float secondary;
            switch (effectiveMode)
            {
                case Camera.TransparencySortMode.Orthographic:
                    float orthoDepth = Float3.Dot(sortPos - cameraPosition, cameraForward);
                    primary = orthoDepth + sortKey.SortingFudge;
                    localPrimary = (sortKey.UseGroupSortPosition ? Float3.Dot(ownPos - cameraPosition, cameraForward) : orthoDepth) + sortKey.SortingFudge;
                    secondary = distSq;
                    break;
                case Camera.TransparencySortMode.CustomAxis:
                    float axisDepth = Float3.Dot(sortPos, customSortAxis);
                    primary = axisDepth + sortKey.SortingFudge;
                    localPrimary = (sortKey.UseGroupSortPosition ? Float3.Dot(ownPos, customSortAxis) : axisDepth) + sortKey.SortingFudge;
                    secondary = distSq;
                    break;
                default:
                    if (mode == SortMode.BackToFront)
                    {
                        float dist = MathF.Sqrt(distSq);
                        primary = dist + sortKey.SortingFudge;
                        localPrimary = (sortKey.UseGroupSortPosition ? MathF.Sqrt(Float3.DistanceSquared(ownPos, cameraPosition)) : dist) + sortKey.SortingFudge;
                    }
                    else
                    {
                        primary = distSq;
                        localPrimary = sortKey.UseGroupSortPosition ? Float3.DistanceSquared(ownPos, cameraPosition) : primary;
                    }
                    secondary = 0f;
                    break;
            }
            _sortPairs.Add(new SortEntry(renderable, sortKey, primary, localPrimary, secondary, i));
        }

        // Sort by layer/order/mask-bias + primary key + group-local keys + tie-breaker (avoid sqrt).
        _sortPairs.Sort(mode == SortMode.BackToFront ? s_backToFront : s_frontToBack);

        for (int i = 0; i < _sortPairs.Count; i++)
            _sortResult.Add(_sortPairs[i].Renderable);

        return _sortResult;
    }

    internal void SetupGlobalUniforms(CameraSnapshot css)
    {
        // Previous-frame VP for motion vectors (jitter-free). Fall back to the current
        // non-jittered VP on the first frame so motion reads zero instead of garbage.
        GlobalUniforms.SetPrevViewProj(css.HasPreviousViewProj
            ? css.PreviousViewProj
            : css.NonJitteredProjection * css.View);

        // Current-frame VP without TAA jitter, so the prepass can compute motion vectors
        // jitter-free while still rasterizing with the jittered projection.
        GlobalUniforms.SetMatrixVPNonJittered(css.NonJitteredProjection * css.View);

        // Setup Default Uniforms for this frame
        // Camera
        GlobalUniforms.SetWorldSpaceCameraPos(css.CameraPosition);
        GlobalUniforms.SetProjectionParams(new Float4(1.0f, css.NearClipPlane, css.FarClipPlane, 1.0f / css.FarClipPlane));
        GlobalUniforms.SetScreenParams(new Float4(css.PixelWidth, css.PixelHeight, 1.0f + 1.0f / css.PixelWidth, 1.0f + 1.0f / css.PixelHeight));

        // Time
        GlobalUniforms.SetTime(new Float4(Time.TimeSinceStartup * 0.5f, Time.TimeSinceStartup, Time.TimeSinceStartup * 2, Time.FrameCount));
        GlobalUniforms.SetSinTime(new Float4(Maths.Sin(Time.TimeSinceStartup / 8), Maths.Sin(Time.TimeSinceStartup / 4), Maths.Sin(Time.TimeSinceStartup / 2), Maths.Sin(Time.TimeSinceStartup)));
        GlobalUniforms.SetCosTime(new Float4(Maths.Cos(Time.TimeSinceStartup / 8), Maths.Cos(Time.TimeSinceStartup / 4), Maths.Cos(Time.TimeSinceStartup / 2), Maths.Cos(Time.TimeSinceStartup)));
        GlobalUniforms.SetDeltaTime(new Float4(Time.DeltaTime, 1.0f / Time.DeltaTime, Time.SmoothDeltaTime, 1.0f / Time.SmoothDeltaTime));
        GlobalUniforms.SetColorSpace(QualitySettings.ColorSpace);
        if (css.Scene != null)
            GlobalUniforms.SetFog(in css.Scene.Fog);

        // Upload the global uniform buffer
        GlobalUniforms.Upload();
    }

    internal void AssignCameraMatrices(Float4x4 view, Float4x4 projection)
    {
        Float4x4 viewProj = projection * view;

        GlobalUniforms.SetMatrixV(view);
        GlobalUniforms.SetMatrixIV(view.Invert());
        GlobalUniforms.SetMatrixP(projection);
        GlobalUniforms.SetMatrixVP(viewProj);

        // Precompute the inverse projection / view-projection so fragment shaders that
        // reconstruct view/world position from depth (GTAO, SSR, fog, shadow reprojection)
        // read them from the UBO instead of running a 4x4 inverse() per fragment.
        GlobalUniforms.SetMatrixIP(projection.Invert());
        GlobalUniforms.SetMatrixIVP(viewProj.Invert());

        // Upload the global uniform buffer
        GlobalUniforms.Upload();
    }

    // DrawMeshNow and the static Blit overloads were removed in the CommandBuffer
    // migration. Use cmd.DrawMesh / cmd.Blit on a rented CommandBuffer instead.

    /// <summary>
    /// Represents a render batch: a group of objects sharing the same material, mesh, and shader pass.
    /// Batching reduces GPU state changes by binding material uniforms once for all objects in the batch.
    /// </summary>
    private struct RenderBatch
    {
        public Material Material;      // Shared material for all objects in this batch
        public Mesh Mesh;              // Shared mesh for all objects in this batch
        public int ShaderId;           // Material.Shader.InstanceID for coherent state sorting
        public int PassIndex;          // Shader pass index
        public ulong MaterialHash;     // Hash of material uniforms (for sorting/grouping)
        public int SortKey;            // Sort order based on tag value + offset
        public int Order;              // Original order for stable transparent pass sorting
        public int DepthBucket;        // Quantized front-to-back distance bucket for opaque early-Z sorting
        public float MinDistanceSq;    // Nearest renderable distance^2 from viewer (for opaque bucket update)
        public List<int> RenderableIndices;  // Indices of objects in this batch
        public bool IsInstanced;       // True if this batch uses GPU instancing
        public bool IsIndirect;        // True if this batch uses DrawIndexedIndirect
        public bool IsSkinned;         // Shader skinning mode shared by this batch
        public int InstancedRenderableIndex;  // Index of the instanced/indirect renderable
        public InstancedMeshRenderable? InstancedRenderable;
        public bool IsStaticBatch;
        public bool IsDynamicBatch;
        public bool OwnsRentedInstanceData;
        public bool ForceTwoSidedCull;
        public SpriteMaskInteraction MaskInteraction;
        public bool HasRasterStateOverride;
        public int PrepackedRunStart;
        public int PrepackedRunCount;
    }

    internal static void ApplySpriteMaskInteraction(SpriteMaskInteraction interaction, ref RasterizerState state)
    {
        if (interaction == SpriteMaskInteraction.None)
            return;

        state.StencilEnabled = true;
        state.StencilReadMask = byte.MaxValue;
        state.StencilWriteMask = 0;
        state.StencilRef = 0;
        state.StencilFunc = interaction == SpriteMaskInteraction.VisibleInsideMask
            ? RasterizerState.StencilFunction.Notequal
            : RasterizerState.StencilFunction.Equal;
        state.StencilPassOp = RasterizerState.StencilOp.Keep;
        state.StencilFailOp = RasterizerState.StencilOp.Keep;
        state.StencilZFailOp = RasterizerState.StencilOp.Keep;
    }

    internal static int ComputeOpaqueDepthBucket(float distanceSq)
    {
        if (distanceSq <= 0f || !float.IsFinite(distanceSq))
            return 0;
        // 4 coarse distance bands (<8m / <32m / <128m / >=128m): preserves near-to-far Early-Z
        // rejection while keeping identical materials contiguous within each band (branchless, no sqrt).
        if (distanceSq < 64f) return 0;
        if (distanceSq < 1024f) return 1;
        if (distanceSq < 16384f) return 2;
        return 3;
    }

    private static bool IsCommutativeAdditivePass(ShaderPass pass, Material material)
    {
        if (!pass.SupportsGpuInstancing)
            return false;
        RasterizerState state = pass.ResolveState(material);
        return state.DoBlend
            && !state.DepthWrite
            && state.Blend == RasterizerState.BlendMode.Add
            && state.BlendDst == RasterizerState.Blending.One
            && (state.BlendSrc == RasterizerState.Blending.One || state.BlendSrc == RasterizerState.Blending.SrcAlpha);
    }

    internal static int ComputeBatchSortKey(
        Material material,
        ShaderPass pass,
        string shaderTag,
        string tagValue,
        bool hasRenderOrder,
        Material? overrideMaterial)
    {
        if (overrideMaterial != null || !hasRenderOrder)
            return 0;

        int key = pass.GetTagSortOffset(shaderTag);
        if (shaderTag == "RenderOrder")
        {
            int customQueue = material.RenderQueue;
            if (customQueue >= 0)
            {
                int bucketDefaultQueue = tagValue == "Transparent" ? 3000 : 2000;
                key += customQueue - bucketDefaultQueue;
            }
        }
        return key;
    }

    internal static bool IsModelWindingFlipped(in Float4x4 model)
    {
        Float3 c0 = new(model.c0.X, model.c0.Y, model.c0.Z);
        Float3 c1 = new(model.c1.X, model.c1.Y, model.c1.Z);
        Float3 c2 = new(model.c2.X, model.c2.Y, model.c2.Z);
        return Float3.Dot(Float3.Cross(c0, c1), c2) < 0f;
    }

    internal static RasterizerState ResolveRasterStateForWinding(
        in RasterizerState state, bool projectionFlipsWinding, bool modelFlipsWinding)
    {
        if (state.CullFace is RasterizerState.PolyFace.None or RasterizerState.PolyFace.FrontAndBack ||
            projectionFlipsWinding == modelFlipsWinding)
            return state;

        RasterizerState resolved = state;
        resolved.Winding = state.Winding == RasterizerState.WindingOrder.CW
            ? RasterizerState.WindingOrder.CCW
            : RasterizerState.WindingOrder.CW;
        return resolved;
    }

    internal static RasterizerState ResolveRasterStateForModel(
        in RasterizerState state, bool projectionFlipsWinding, in Float4x4 model) =>
        ResolveRasterStateForWinding(state, projectionFlipsWinding, IsModelWindingFlipped(model));

    /// <summary>
    /// Renders all given objects with optimized batching. Objects are grouped by (material, mesh, pass, skinning mode)
    /// to minimize GPU state changes. This achieves:
    /// - Material uniforms bound once per batch (instead of per object)
    /// - Mesh data uploaded once per batch
    /// - Shader variant selected once per batch
    /// - Per-object uniforms still bound individually
    ///
    /// Performance: 100 objects with same material = 1 material bind (vs 100 without batching)
    /// </summary>
    /// <param name="cmd">CommandBuffer the batches encode into. The caller is responsible
    /// for binding the target framebuffer + viewport before calling this method, and
    /// for submitting the buffer after.</param>
    /// <param name="currentRT">Currently bound color render target, used for the
    /// GrabTexture handshake (read FB for the blit-into-grab-RT). Pass null if no
    /// pass in this batch will request a grab texture.</param>
    /// <param name="skipGBufferMaterials">When true, skip shaders that already wrote a GBuffer pass
    /// (Deferred hybrid: Lit deferred, Unlit/Terrain stay Forward).</param>
    internal void DrawRenderables(CommandBuffer cmd, IReadOnlyList<IRenderable> renderables, string shaderTag, string tagValue, ViewerData viewer, bool[] culledRenderableIndices, bool updatePreviousMatrices, RenderTexture? currentRT = null, bool skipGBufferMaterials = false, Material? overrideMaterial = null, bool depthPriming = false,
        VirtualGeometryBatch? visibilityOwner = null, LightTargets2D? lightGroups = null)
    {
        bool hasRenderOrder = !string.IsNullOrWhiteSpace(shaderTag);
        bool hasSortOffsets = false;

        // The depth-only shadow-caster pass never samples the inverse model matrix, so skip inverting
        // and encoding xengine_WorldToObject per object per cascade.
        bool isShadowCasterPass = tagValue == "ShadowCaster";
        bool needsWorldToObject = !isShadowCasterPass;

        // Material override channel. When set, every renderable draws with this one material
        // (Overdraw accumulation, flat/unlit debug views, a selection mask) instead of its own: the
        // per-object material lookup and the GBuffer skip are bypassed, and the batch key degenerates
        // to (override hash, pass, mesh) so batching still merges everything sharing a mesh.
        int overridePassIndex = -1;
        if (overrideMaterial != null)
        {
            if (overrideMaterial.Shader.IsNotValid()) return;   // shader still streaming in
            overridePassIndex = ResolveOverridePass(overrideMaterial, shaderTag, tagValue, hasRenderOrder);
            if (overridePassIndex < 0) return;                  // nothing drawable on the override
        }

        // ========== PHASE 1: Build Batches ==========
        // Group renderables by (material hash, shader pass, mesh, skinning mode). These two containers plus the
        // per-batch index lists are reused across calls (encode is sequential, never re-entrant)
        // so a multi-pass frame doesn't allocate a fresh dictionary + lists for every pass.
        List<RenderBatch> batches = _batches;
        Dictionary<(ulong MaterialHash, ulong PropertyHash, int Pass, Mesh Mesh, int SubMesh, bool Skinned), int> batchLookup = _batchLookup;
        batches.Clear();
        batchLookup.Clear();
        _vgBatches.Clear();
        _indexListRented = 0;
        _pooledInstancedCursor = 0;

        for (int renderIndex = 0; renderIndex < renderables.Count; renderIndex++)
        {
            // Skip culled objects
            if (culledRenderableIndices != null && culledRenderableIndices[renderIndex])
                continue;

            IRenderable renderable = renderables[renderIndex];

            ShadowCastingMode shadowMode = renderable.ShadowCastingMode;
            if (isShadowCasterPass)
            {
                if (shadowMode == ShadowCastingMode.Off) continue;
            }
            else if (shadowMode == ShadowCastingMode.ShadowsOnly)
            {
                continue;
            }
            bool twoSidedShadow = isShadowCasterPass && shadowMode == ShadowCastingMode.TwoSided;

            Material material = overrideMaterial ?? renderable.GetMaterial();
            if (material.IsNotValid() || !material.PrepareRenderAssets()) continue;
            // A material can turn its own shadow casting off (the "Cast Shadows" surface option).
            if (isShadowCasterPass && !material.CastShadows) continue;
            // The GBuffer split is a property of the object's own shader; an override draws everything.
            if (overrideMaterial == null && skipGBufferMaterials && material.Shader.HasGBufferPass)
                continue;

            // Virtual geometry renderables carry no Mesh — they draw through the dedicated
            // branch with per-view cluster selection. One batch per matching shader pass.
            if (renderable is VirtualGeometryRenderable or VirtualGeometryBatch.BatchDraw)
            {
                int vgPassIndex = -1;
                foreach (ShaderPass pass in material.Shader.PassArray)
                {
                    vgPassIndex++;
                    if (pass.HasCompute && !pass.HasHlslGraphics)
                        continue;
                    if (overrideMaterial != null)
                    {
                        if (vgPassIndex != overridePassIndex) continue;
                    }
                    else if (!pass.IsDrawnFor(material, shaderTag, tagValue, hasRenderOrder))
                        continue;

                    int sortKey = ComputeBatchSortKey(material, pass, shaderTag, tagValue, hasRenderOrder, overrideMaterial);
                    hasSortOffsets |= sortKey != 0;
                    _vgBatches.Add(new VgBatch
                    {
                        Material = material,
                        PassIndex = vgPassIndex,
                        SortKey = sortKey,
                        RenderIndex = renderIndex,
                        ForceTwoSidedCull = twoSidedShadow,
                    });
                }
                continue;
            }

            // Get rendering data to determine if this is instanced or single-instance rendering
            renderable.GetRenderingData(viewer, out PropertyState renderProperties, out Mesh mesh, out Float4x4 model, out InstanceData[]? instanceData);
            if (mesh == null || mesh.VertexCount <= 0 || !renderProperties.PrepareTextures()) continue;
            bool isSkinned = renderable.UseMeshSkinning && mesh.HasBoneIndices && mesh.HasBoneWeights;
            GameObject? owner = renderable.GetOwner();
            bool baseBatchCandidate = !isSkinned && instanceData == null
                && owner != null && !renderable.HasRasterStateOverride
                && renderable.MaskInteraction == SpriteMaskInteraction.None;
            bool meshBatchCandidate = tagValue != "Transparent" && baseBatchCandidate;
            bool staticCandidate = meshBatchCandidate && owner!.IsStatic;
            bool dynamicCandidate = meshBatchCandidate && !staticCandidate;
            ulong propertyHash = baseBatchCandidate ? renderProperties.ComputeBatchHash() : 0UL;
            // Never promote objects from different 2D light targets to one instanced draw.
            if (lightGroups != null && baseBatchCandidate) propertyHash ^= renderable.GetRenderingLayerMask();
            if (twoSidedShadow) propertyHash ^= 0x9E3779B97F4A7C15UL;
            if (!renderable.ReceiveShadows) propertyHash ^= 0x517CC1B727220A95UL;

            GraphicsBuffer? indirectArgs = renderable.GetIndirectDrawArgs();
            if (indirectArgs != null)
            {
                ulong indirectMaterialHash = material.GetStateHash();
                int indirectPassIndex = -1;
                foreach (ShaderPass pass in material.Shader.PassArray)
                {
                    indirectPassIndex++;

                    if (pass.HasCompute && !pass.HasHlslGraphics)
                        continue;

                    if (overrideMaterial != null)
                    {
                        if (indirectPassIndex != overridePassIndex) continue;
                    }
                    else if (!pass.IsDrawnFor(material, shaderTag, tagValue, hasRenderOrder))
                        continue;

                    int sortKey = ComputeBatchSortKey(material, pass, shaderTag, tagValue, hasRenderOrder, overrideMaterial);
                    hasSortOffsets |= sortKey != 0;

                    batches.Add(new RenderBatch
                    {
                        Material = material,
                        Mesh = mesh,
                        PassIndex = indirectPassIndex,
                        MaterialHash = indirectMaterialHash,
                        SortKey = sortKey,
                        Order = batches.Count,
                        IsIndirect = true,
                        InstancedRenderableIndex = renderIndex,
                        RenderableIndices = null,
                        ForceTwoSidedCull = twoSidedShadow
                    });
                }
                continue;
            }

            // Handle instanced renderables - add to batches with proper sorting (instanceData != null)
            if (instanceData != null && instanceData.Length > 0)
            {
                // Get material hash for batching
                ulong instancedMaterialHash = material.GetStateHash();
                if (StaticBatchRegistry.IsRegistryBatch(renderable))
                    RenderStats.AddStaticBatch(instanceData.Length);

                // Find ALL shader passes matching the requested tag and add to batches
                int instancedPassIndex = -1;
                foreach (ShaderPass pass in material.Shader.PassArray)
                {
                    instancedPassIndex++;

                    if (overrideMaterial != null)
                    {
                        if (instancedPassIndex != overridePassIndex) continue;
                    }
                    else if (!pass.IsDrawnFor(material, shaderTag, tagValue, hasRenderOrder))
                        continue;

                    // Compute sort key from render queue + tag sort offset (never passIndex, so multi-pass
                    // transparent objects keep per-object back-to-front ordering via Order).
                    int sortKey = ComputeBatchSortKey(material, pass, shaderTag, tagValue, hasRenderOrder, overrideMaterial);
                    hasSortOffsets |= sortKey != 0;

                    // Create batch for instanced renderable
                    // Each instanced renderable gets its own batch since it draws all instances in one call
                    bool wantsDepthBucket = tagValue == "Opaque" || tagValue == "Prepass";
                    float instDistSq = wantsDepthBucket
                        ? Float3.LengthSquared(renderable.GetPosition() - viewer.Position)
                        : 0f;
                    RenderBatch newBatch = new()
                    {
                        Material = material,
                        Mesh = mesh,
                        ShaderId = material.Shader.InstanceID,
                        PassIndex = instancedPassIndex,
                        MaterialHash = instancedMaterialHash,
                        SortKey = sortKey,
                        Order = batches.Count,
                        DepthBucket = wantsDepthBucket ? ComputeOpaqueDepthBucket(instDistSq) : 0,
                        MinDistanceSq = instDistSq,
                        IsInstanced = true,
                        InstancedRenderableIndex = renderIndex,
                        RenderableIndices = null,  // Not used for instanced batches
                        ForceTwoSidedCull = twoSidedShadow
                    };
                    batches.Add(newBatch);
                }
                continue;
            }

            // Get material hash for batching - materials with identical uniforms will batch together
            ulong materialHash = material.GetStateHash();

            // Find ALL shader passes matching the requested tag (e.g., "Opaque", "Transparent", "ShadowCaster")
            // Multi-pass rendering: materials can have multiple passes with the same tag (e.g., terrain with many texture layers)
            int passIndex = -1;
            foreach (ShaderPass pass in material.Shader.PassArray)
            {
                passIndex++;

                if (overrideMaterial != null)
                {
                    if (passIndex != overridePassIndex) continue;
                }
                else if (!pass.IsDrawnFor(material, shaderTag, tagValue, hasRenderOrder))
                    continue;


                // Found matching pass - add to appropriate batch
                // Each pass, submesh, and skinning mode gets its own batch.
                int subMeshIndex = renderable.GetSubMeshIndex();
                var batchKey = (materialHash, propertyHash, passIndex, mesh, subMeshIndex, isSkinned);
                bool passSupportsInstancing = pass.SupportsGpuInstancing;
                // Transparent renderables are already depth-sorted; only adjacent compatible
                // batches may merge unless the pass is strictly commutative additive (SrcAlpha/One + One,
                // ZWrite Off, GPU_INSTANCING-capable), which is order-independent and safely batches.
                bool transparent = tagValue == "Transparent";
                bool commutativeAdditive = transparent && overrideMaterial == null && baseBatchCandidate
                    && IsCommutativeAdditivePass(pass, material);
                int batchIndex = -1;
                bool found;
                if (transparent && !commutativeAdditive)
                {
                    batchIndex = batches.Count - 1;
                    found = batchIndex >= 0 && !batches[batchIndex].IsInstanced && !batches[batchIndex].IsIndirect
                        && batches[batchIndex].MaterialHash == materialHash && batches[batchIndex].PassIndex == passIndex
                        && ReferenceEquals(batches[batchIndex].Mesh, mesh) && batches[batchIndex].IsSkinned == isSkinned
                        && !batches[batchIndex].HasRasterStateOverride && !renderable.HasRasterStateOverride
                        && batches[batchIndex].MaskInteraction == renderable.MaskInteraction;
                }
                else found = !renderable.HasRasterStateOverride
                    && renderable.MaskInteraction == SpriteMaskInteraction.None
                    && batchLookup.TryGetValue(batchKey, out batchIndex);
                if (found)
                {
                    // Batch already exists - add this object to it and tighten opaque/prepass front-to-back bucket
                    RenderBatch existing = batches[batchIndex];
                    existing.RenderableIndices.Add(renderIndex);
                    if (tagValue == "Opaque" || tagValue == "Prepass")
                    {
                        float dSq = Float3.LengthSquared(renderable.GetPosition() - viewer.Position);
                        if (dSq < existing.MinDistanceSq)
                        {
                            existing.MinDistanceSq = dSq;
                            existing.DepthBucket = ComputeOpaqueDepthBucket(dSq);
                            batches[batchIndex] = existing;
                        }
                    }
                }
                else
                {
                    // Compute sort key from render queue + tag sort offset (never passIndex, so multi-pass
                    // transparent objects preserve per-object back-to-front Order with Pass 1 -> Pass 2 per object).
                    int sortKey = ComputeBatchSortKey(material, pass, shaderTag, tagValue, hasRenderOrder, overrideMaterial);
                    hasSortOffsets |= sortKey != 0;
                    bool wantsDepthBucket = tagValue == "Opaque" || tagValue == "Prepass";
                    float distSq = wantsDepthBucket
                        ? Float3.LengthSquared(renderable.GetPosition() - viewer.Position)
                        : 0f;

                    // Create new batch for this unique material+pass+mesh combination
                    List<int> indices = RentIndexList();
                    indices.Add(renderIndex);
                    RenderBatch newBatch = new()
                    {
                        Material = material,
                        Mesh = mesh,
                        ShaderId = material.Shader.InstanceID,
                        PassIndex = passIndex,
                        MaterialHash = materialHash,
                        SortKey = sortKey,
                        Order = batches.Count,
                        DepthBucket = wantsDepthBucket ? ComputeOpaqueDepthBucket(distSq) : 0,
                        MinDistanceSq = distSq,
                        IsSkinned = isSkinned,
                        RenderableIndices = indices,
                        IsStaticBatch = (staticCandidate && passSupportsInstancing) || (commutativeAdditive && owner!.IsStatic),
                        IsDynamicBatch = (dynamicCandidate && passSupportsInstancing) || (commutativeAdditive && !owner!.IsStatic),
                        ForceTwoSidedCull = twoSidedShadow,
                        MaskInteraction = overrideMaterial == null ? renderable.MaskInteraction : SpriteMaskInteraction.None,
                        HasRasterStateOverride = overrideMaterial == null && renderable.HasRasterStateOverride
                    };
                    if ((!transparent || commutativeAdditive) && !renderable.HasRasterStateOverride && renderable.MaskInteraction == SpriteMaskInteraction.None)
                        batchLookup[batchKey] = batches.Count;
                    batches.Add(newBatch);
                }

                // Continue to next pass - materials can have multiple passes with the same tag
                // They will execute in order they appear in the shader file (Pass 0 → Pass 1 → Pass 2, etc.)
            }
        }

        // Promote compatible static renderables to one GPU instance draw. This is deliberately
        // done after culling and material grouping, so the instance list contains only objects
        // visible to this camera/pass and every instance shares the same shader property state.
        for (int batchIndex = 0; batchIndex < batches.Count; batchIndex++)
        {
            RenderBatch batch = batches[batchIndex];
            if ((!batch.IsStaticBatch && !batch.IsDynamicBatch)
                || batch.RenderableIndices == null || batch.RenderableIndices.Count < 2)
                continue;

            int firstIndex = batch.RenderableIndices[0];
            IRenderable first = renderables[firstIndex];
            first.GetRenderingData(viewer, out PropertyState sharedProperties, out Mesh mesh,
                out _, out _);
            int count = batch.RenderableIndices.Count;
            InstanceData[] instances = ArrayPool<InstanceData>.Shared.Rent(count);
            for (int instanceIndex = 0; instanceIndex < count; instanceIndex++)
            {
                IRenderable source = renderables[batch.RenderableIndices[instanceIndex]];
                source.GetRenderingData(viewer, out PropertyState sourceProperties, out _,
                    out Float4x4 instanceModel, out _);
                // Lightmap ST varies per renderer even when the lightmap page and material
                // state are shared. Carry it in the instance stream so dynamic batching keeps
                // the baked result instead of forcing a separate draw for every object.
                Float4 lightmapScaleOffset = sourceProperties.GetInt("_GIMode") == 1
                    ? sourceProperties.GetVector4("_LightmapScaleOffset")
                    : Float4.Zero;
                instances[instanceIndex] = new InstanceData(instanceModel, Color.White,
                    lightmapScaleOffset);
            }

            InstancedMeshRenderable instanced = RentDynamicInstancedRenderable(
                mesh,
                batch.Material,
                instances,
                first.GetPosition(),
                first.GetLayer(),
                sharedProperties,
                subMeshIndex: first.GetSubMeshIndex(),
                renderingLayerMask: first.GetRenderingLayerMask(),
                instanceCount: count,
                shadowCastingMode: first.ShadowCastingMode,
                receiveShadows: first.ReceiveShadows,
                useMeshBlendShapes: first.UseMeshBlendShapes);

            batch.IsInstanced = true;
            batch.InstancedRenderable = instanced;
            batch.OwnsRentedInstanceData = true;
            batch.RenderableIndices = null;
            batches[batchIndex] = batch;
            if (batch.IsStaticBatch) RenderStats.AddStaticBatch(count);
            else RenderStats.AddDynamicBatch(count);
        }

        // Sort batches for minimum GPU state churn:
        // - Opaque with DepthPriming (depth already populated by Prepass) & ShadowCaster: sort purely
        //   by (SortKey, ShaderId, PassIndex, MaterialHash) so every matching material is contiguous.
        // - Opaque without DepthPriming & Prepass: sort by (SortKey, Coarse4DepthBucket, ShaderId,
        //   PassIndex, MaterialHash) for Early-Z rejection with minimal state switches inside each band.
        // - Transparent: preserve strict back-to-front Order within SortKey.
        if (batches.Count > 1)
        {
            if ((tagValue == "Opaque" && depthPriming) || tagValue == "ShadowCaster")
            {
                batches.Sort(static (a, b) =>
                {
                    int cmp = a.SortKey.CompareTo(b.SortKey);
                    if (cmp != 0) return cmp;
                    cmp = a.ShaderId.CompareTo(b.ShaderId);
                    if (cmp != 0) return cmp;
                    cmp = a.PassIndex.CompareTo(b.PassIndex);
                    if (cmp != 0) return cmp;
                    cmp = a.MaterialHash.CompareTo(b.MaterialHash);
                    return cmp != 0 ? cmp : a.Order.CompareTo(b.Order);
                });
            }
            else if (tagValue == "Opaque" || tagValue == "Prepass")
            {
                batches.Sort(static (a, b) =>
                {
                    int cmp = a.SortKey.CompareTo(b.SortKey);
                    if (cmp != 0) return cmp;
                    cmp = a.DepthBucket.CompareTo(b.DepthBucket);
                    if (cmp != 0) return cmp;
                    cmp = a.ShaderId.CompareTo(b.ShaderId);
                    if (cmp != 0) return cmp;
                    cmp = a.PassIndex.CompareTo(b.PassIndex);
                    if (cmp != 0) return cmp;
                    cmp = a.MaterialHash.CompareTo(b.MaterialHash);
                    return cmp != 0 ? cmp : a.Order.CompareTo(b.Order);
                });
            }
            else if (hasSortOffsets)
            {
                batches.Sort(static (a, b) => a.SortKey != b.SortKey
                    ? a.SortKey.CompareTo(b.SortKey) : a.Order.CompareTo(b.Order));
            }
        }

        for (int i = 0; i < batches.Count; i++)
            RenderStats.AddBatch();

        // Pre-pass: encode all pending skinned bone-palette and morph-weight texture updates AND
        // pack all dynamic (non-static-resident) instanced batch payloads into a single contiguous
        // ring-buffer UpdateBuffer BEFORE any DrawIndexed begins. Static batches already live in
        // StaticBatchRegistry's persistent VRAM buffer (zero per-frame uploads). On Vulkan/D3D12
        // this keeps every DMA copy outside the render pass (zero render-pass splits, zero
        // per-draw resource barriers).
        bool preserveTransparentOrder = tagValue == "Transparent";
        bool isOverrideMat = overrideMaterial != null;
        _prepackedRuns.Clear();
        int totalDynamicInstances = 0;
        RHI.IGraphicsDevice? activeDevice = Graphics.Device;
        // WebGL2 core (GLES 3.0) lacks glDrawElementsInstancedBaseVertexBaseInstance, so
        // multi-batch dynamic/resident slicing with non-zero firstInstance is unsupported.
        bool supportsBaseInstance = activeDevice != null && activeDevice.Backend != RHI.GraphicsBackend.WebGL2;
        Span<RenderBatch> batchSpan = CollectionsMarshal.AsSpan(batches);

        for (int batchIndex = 0; batchIndex < batchSpan.Length; batchIndex++)
        {
            ref RenderBatch batch = ref batchSpan[batchIndex];
            batch.PrepackedRunStart = 0;
            batch.PrepackedRunCount = 0;
            if (batch.IsInstanced)
            {
                IRenderable instancedRenderable = batch.InstancedRenderable ?? renderables[batch.InstancedRenderableIndex];
                if (instancedRenderable is SkinnedMeshRenderable skinned)
                    skinned.EncodePaletteUpload(cmd);
                else if (instancedRenderable is InstancedMeshRenderable instMesh)
                    instMesh.EncodePreDrawUpload(cmd);

                if (activeDevice == null || !supportsBaseInstance)
                    continue;

                // Resident static batches already live in persistent VRAM; skip CPU packing & UpdateBuffer.
                if (TryGetResidentInstanceSlices(instancedRenderable, activeDevice, preserveTransparentOrder,
                        out _, out _, out _, out _, out _))
                    continue;

                instancedRenderable.GetRenderingData(viewer, out _, out _, out _, out InstanceData[]? instanceData);
                int customInstCount = instancedRenderable.GetInstanceCount();
                int instanceCount = customInstCount >= 0
                    ? customInstCount
                    : instancedRenderable is InstancedMeshRenderable instanced
                        ? instanced.InstanceCount
                        : instancedRenderable is SpriteBatchRenderable spriteBatch
                            ? spriteBatch.InstanceCount
                            : instanceData?.Length ?? 0;
                int instanceDataOffset = instancedRenderable is InstancedMeshRenderable offsetInstanced
                    ? offsetInstanced.InstanceDataOffset
                    : 0;
                if (instanceData == null || instanceCount <= 0 || instanceDataOffset < 0
                    || instanceDataOffset > instanceData.Length - instanceCount)
                    continue;

                Shaders.ShaderPass pass = batch.Material.Shader.GetPass(batch.PassIndex);
                RasterizerState passState = pass.ResolveState(batch.Material);
                if (batch.ForceTwoSidedCull)
                    passState.CullFace = RasterizerState.PolyFace.None;
                if (!isOverrideMat)
                {
                    ApplySpriteMaskInteraction(instancedRenderable.MaskInteraction, ref passState);
                    if (instancedRenderable.HasRasterStateOverride)
                        instancedRenderable.ApplyRasterStateOverride(ref passState);
                }

                bool needsWindingSplit = passState.CullFace is not RasterizerState.PolyFace.None
                    and not RasterizerState.PolyFace.FrontAndBack;

                if (_dynamicInstanceScratch.Length < totalDynamicInstances + instanceCount)
                {
                    int newLen = Math.Max(Math.Max(_dynamicInstanceScratch.Length * 2, 256), totalDynamicInstances + instanceCount);
                    Array.Resize(ref _dynamicInstanceScratch, newLen);
                }

                int runStartIdx = _prepackedRuns.Count;
                bool firstFlipped = false;
                bool mixedWinding = false;
                if (needsWindingSplit)
                {
                    firstFlipped = IsInstanceWindingFlipped(in instanceData[instanceDataOffset]);
                    for (int k = 1; k < instanceCount; k++)
                    {
                        if (IsInstanceWindingFlipped(in instanceData[instanceDataOffset + k]) != firstFlipped)
                        {
                            mixedWinding = true;
                            break;
                        }
                    }
                }

                if (!mixedWinding)
                {
                    Array.Copy(instanceData, instanceDataOffset, _dynamicInstanceScratch, totalDynamicInstances, instanceCount);
                    _prepackedRuns.Add(new PrepackedInstanceRun
                    {
                        FirstInstance = (uint)totalDynamicInstances,
                        Count = (uint)instanceCount,
                        ModelFlipped = firstFlipped,
                    });
                    totalDynamicInstances += instanceCount;
                }
                else if (preserveTransparentOrder)
                {
                    int runStart = 0;
                    bool runFlipped = firstFlipped;
                    for (int k = 1; k <= instanceCount; k++)
                    {
                        bool ended = k == instanceCount
                            || IsInstanceWindingFlipped(in instanceData[instanceDataOffset + k]) != runFlipped;
                        if (!ended) continue;
                        int runLen = k - runStart;
                        Array.Copy(instanceData, instanceDataOffset + runStart, _dynamicInstanceScratch, totalDynamicInstances, runLen);
                        _prepackedRuns.Add(new PrepackedInstanceRun
                        {
                            FirstInstance = (uint)totalDynamicInstances,
                            Count = (uint)runLen,
                            ModelFlipped = runFlipped,
                        });
                        totalDynamicInstances += runLen;
                        if (k < instanceCount)
                        {
                            runStart = k;
                            runFlipped = IsInstanceWindingFlipped(in instanceData[instanceDataOffset + k]);
                        }
                    }
                }
                else
                {
                    int normStart = totalDynamicInstances;
                    int normCount = 0;
                    for (int k = 0; k < instanceCount; k++)
                    {
                        if (!IsInstanceWindingFlipped(in instanceData[instanceDataOffset + k]))
                        {
                            _dynamicInstanceScratch[totalDynamicInstances++] = instanceData[instanceDataOffset + k];
                            normCount++;
                        }
                    }
                    if (normCount > 0)
                    {
                        _prepackedRuns.Add(new PrepackedInstanceRun
                        {
                            FirstInstance = (uint)normStart,
                            Count = (uint)normCount,
                            ModelFlipped = false,
                        });
                    }
                    int flipStart = totalDynamicInstances;
                    int flipCount = 0;
                    for (int k = 0; k < instanceCount; k++)
                    {
                        if (IsInstanceWindingFlipped(in instanceData[instanceDataOffset + k]))
                        {
                            _dynamicInstanceScratch[totalDynamicInstances++] = instanceData[instanceDataOffset + k];
                            flipCount++;
                        }
                    }
                    if (flipCount > 0)
                    {
                        _prepackedRuns.Add(new PrepackedInstanceRun
                        {
                            FirstInstance = (uint)flipStart,
                            Count = (uint)flipCount,
                            ModelFlipped = true,
                        });
                    }
                }

                batch.PrepackedRunStart = runStartIdx;
                batch.PrepackedRunCount = _prepackedRuns.Count - runStartIdx;
            }
            else if (batch.RenderableIndices != null)
            {
                List<int> indices = batch.RenderableIndices;
                for (int k = 0; k < indices.Count; k++)
                {
                    if (renderables[indices[k]] is SkinnedMeshRenderable skinned)
                        skinned.EncodePaletteUpload(cmd);
                }
            }
        }

        if (totalDynamicInstances > 0 && activeDevice != null)
        {
            long frameIndex = RenderStats.FrameIndex;
            if (!ReferenceEquals(_dynamicInstanceDevice, activeDevice))
            {
                if (_dynamicInstanceBuffer != null) Graphics.DeferDispose(_dynamicInstanceBuffer);
                _dynamicInstanceBuffer = null;
                _dynamicInstanceCapacity = 0;
                _dynamicInstanceCursor = 0;
                _dynamicInstanceDevice = activeDevice;
                _dynamicInstanceFrameIndex = frameIndex;
            }
            else if (_dynamicInstanceFrameIndex != frameIndex)
            {
                _dynamicInstanceCursor = 0;
                _dynamicInstanceFrameIndex = frameIndex;
            }

            if (_dynamicInstanceBuffer == null || _dynamicInstanceCursor + totalDynamicInstances > _dynamicInstanceCapacity)
            {
                int newCap = Math.Max(Math.Max(_dynamicInstanceCapacity * 2, 4096), totalDynamicInstances * 2);
                if (_dynamicInstanceBuffer != null) Graphics.DeferDispose(_dynamicInstanceBuffer);
                var placeholder = new InstanceData[newCap];
                _dynamicInstanceBuffer = Graphics.CreateBuffer(BufferType.VertexBuffer, placeholder, dynamic: true);
                _dynamicInstanceCapacity = newCap;
                _dynamicInstanceCursor = 0;
            }

            uint sliceBase = (uint)_dynamicInstanceCursor;
            _dynamicInstanceCursor += totalDynamicInstances;
            Span<PrepackedInstanceRun> runSpan = CollectionsMarshal.AsSpan(_prepackedRuns);
            for (int r = 0; r < runSpan.Length; r++)
                runSpan[r].FirstInstance += sliceBase;

            cmd.UpdateBuffer<InstanceData>(
                _dynamicInstanceBuffer,
                _dynamicInstanceScratch.AsSpan(0, totalDynamicInstances),
                sliceBase * (uint)InstanceData.SizeInBytes);
        }

        // ========== PHASE 2: Draw Batches ==========
        // Track last bound shader variant & material across consecutive batches to avoid emitting
        // redundant SetShader / SetMaterialProperties opcodes when material-sorted batches match.
        ShaderVariant? lastBoundVariant = null;
        Material? lastBoundMaterial = null;
        long lastBoundMaterialVersion = -1;
        bool fdCapturing = FrameDebugger.IsCapturing;
        RenderBatch? prevFdBatch = null;
        bool isTransparentTag = tagValue == "Transparent";

        foreach (RenderBatch batch in batches)
        {
            if (batch.IsIndirect)
            {
                IRenderable indirectRenderable = renderables[batch.InstancedRenderableIndex];
                lightGroups?.Bind(cmd, indirectRenderable.GetRenderingLayerMask());
                DrawIndirectRenderablePass(cmd, indirectRenderable, batch.Material, batch.Mesh, batch.PassIndex, viewer, currentRT, batch.ForceTwoSidedCull);
                lastBoundVariant = null;
                lastBoundMaterial = null;
                if (fdCapturing) prevFdBatch = batch;
                continue;
            }

            // Handle instanced batches separately
            if (batch.IsInstanced)
            {
                IRenderable instancedRenderable = batch.InstancedRenderable ?? renderables[batch.InstancedRenderableIndex];
                if (instancedRenderable is SkinnedMeshRenderable skinned)
                    skinned.EncodePaletteUpload(cmd);
                else if (instancedRenderable is InstancedMeshRenderable instMesh)
                    instMesh.EncodePreDrawUpload(cmd);
                lightGroups?.Bind(cmd, instancedRenderable.GetRenderingLayerMask());
                DrawInstancedRenderablePass(cmd, instancedRenderable, batch.Material, batch.Mesh, batch.PassIndex,
                    viewer, currentRT, isTransparentTag, batch.ForceTwoSidedCull, overrideMaterial != null,
                    batch.PrepackedRunStart, batch.PrepackedRunCount, depthPriming,
                    ref lastBoundVariant, ref lastBoundMaterial, ref lastBoundMaterialVersion);
                if (batch.OwnsRentedInstanceData && instancedRenderable is InstancedMeshRenderable owned)
                {
                    ArrayPool<InstanceData>.Shared.Return(owned.InstanceDataBuffer);
                    owned.ReleasePooledReferences();
                }
                if (fdCapturing) prevFdBatch = batch;
                continue;
            }

            Material material = batch.Material;
            Mesh mesh = batch.Mesh;
            int passIndex = batch.PassIndex;
            // Visibility has already been resolved for this camera or shadow cascade.
            // Never merge transparent, motion-vector or override/picking passes.
            if (EnableSkinnedInstancing && overrideMaterial == null &&
                (tagValue == "Opaque" || tagValue == "ShadowCaster") &&
                _skinnedInstanceBatch.TryPrepare(cmd, renderables, batch.RenderableIndices, material, mesh, viewer))
            {
                DrawInstancedRenderablePass(cmd, _skinnedInstanceBatch.Renderable, material, mesh, passIndex,
                    viewer, currentRT, tagValue == "Transparent", batch.ForceTwoSidedCull, false, 0, 0, depthPriming,
                    ref lastBoundVariant, ref lastBoundMaterial, ref lastBoundMaterialVersion);
                _skinnedInstanceBatch.ReleaseDrawReferences();
                if (updatePreviousMatrices)
                    foreach (int index in batch.RenderableIndices)
                    {
                        renderables[index].GetRenderingData(viewer, out var props, out _, out var model, out _);
                        int id = props.GetInt("_ObjectID");
                        if (id != 0) TrackModelMatrix(id, model);
                    }
                continue;
            }
            RenderTexture grabRT = null;

            // Configure shader keywords based on mesh attributes via bitmask-cached fast path.
            material.ApplyMeshKeywords(mesh, batch.IsSkinned, mesh.HasBlendShapes, gpuInstancing: false);

            ShaderPass pass = material.Shader.GetPass(passIndex);
            if (!pass.TryGetMaterialVariant(material, out ShaderVariant? variantNullable) || variantNullable == null)
                continue;

            ShaderVariant variant = variantNullable;
            // Render-state keys bound to material properties resolve once per batch, like the uniforms.
            RasterizerState passState = pass.ResolveState(material);
            if (batch.ForceTwoSidedCull)
                passState.CullFace = RasterizerState.PolyFace.None;
            if (overrideMaterial == null)
            {
                if (batch.MaskInteraction != SpriteMaskInteraction.None)
                    ApplySpriteMaskInteraction(batch.MaskInteraction, ref passState);
                if (batch.HasRasterStateOverride && batch.RenderableIndices.Count > 0)
                    renderables[batch.RenderableIndices[0]].ApplyRasterStateOverride(ref passState);
                if (depthPriming)
                    ApplyDepthPriming(material, ref passState);
            }

            // Ensure GPU buffers exist before touching grab textures or encoding draws. Upload no longer
            // throws on invalid geometry (it leaves the VAO null), so skip the batch when that happens
            // rather than encoding a draw against a null VAO (which would fault on the render thread).
            mesh.Upload();
            if (mesh.VertexArrayObject == null)
                continue;

            grabRT = BeginGrabTexture(cmd, pass, currentRT);
            if (grabRT != null)
            {
                lastBoundVariant = null;
                lastBoundMaterial = null;
            }

            // Bind state for the batch, skipping redundant opcodes when consecutive batches match.
            if (!ReferenceEquals(lastBoundVariant, variant))
            {
                cmd.SetShader(variant);
                lastBoundVariant = variant;
            }

            long matVersion = material.PropertyMutationVersion;
            if (!ReferenceEquals(lastBoundMaterial, material) || lastBoundMaterialVersion != matVersion)
            {
                cmd.SetMaterialProperties(material);
                lastBoundMaterial = material;
                lastBoundMaterialVersion = matVersion;
            }

            // ========== PHASE 3: Draw Objects in Batch ==========
            bool hasRasterState = false;
            RasterizerState previousRasterState = default;
            foreach (int renderIndex in batch.RenderableIndices)
            {
                IRenderable renderable = renderables[renderIndex];

                renderable.GetRenderingData(viewer, out PropertyState properties, out Mesh _, out Float4x4 model, out InstanceData[]? _);

                RasterizerState rasterState = ResolveRasterStateForModel(
                    passState, viewer.ProjectionFlipsWinding, in model);
                if (!hasRasterState || previousRasterState.Winding != rasterState.Winding)
                {
                    cmd.SetRasterState(in rasterState);
                    previousRasterState = rasterState;
                    hasRasterState = true;
                }

                lightGroups?.Bind(cmd, renderable.GetRenderingLayerMask());
                properties.SetInt("_RenderingLayerMask", unchecked((int)renderable.GetRenderingLayerMask()));
                properties.SetFloat("_ReceiveShadows", renderable.ReceiveShadows ? 1.0f : 0.0f);

                int instanceId = properties.GetInt("_ObjectID");
                Float4x4 prevModel = model;
                if (updatePreviousMatrices && instanceId != 0)
                    prevModel = TrackModelMatrix(instanceId, model);

                cmd.SetInstanceProperties(properties);

                // Per-object transform uniforms. Encoded after SetInstanceProperties so
                // they apply last and can't be clobbered by an instance property of the
                // same name (matches today's order).
                cmd.SetMatrix("xengine_ObjectToWorld", in model);
                if (needsWorldToObject)
                {
                    Float4x4 inv = renderable.GetWorldToObjectMatrix(in model);
                    cmd.SetMatrix("xengine_WorldToObject", in inv);
                }
                if (updatePreviousMatrices)
                    cmd.SetMatrix("xengine_PrevObjectToWorld", in prevModel);

                int subIdx = renderable.GetSubMeshIndex();
                if (fdCapturing)
                {
                    string reason = ComputeBatchBreakReason(prevFdBatch, batch, pass, isTransparentTag, out string kind);
                    Guid goId = renderable.GetOwner()?.Identifier ?? Guid.Empty;
                    FrameDebugger.RecordDrawAnnotation(cmd, mesh, material, passIndex,
                        DescribeRenderableForDebug(renderable), kind, reason, subIdx, goId);
                }

                bool i32 = mesh.IndexFormat == IndexFormat.UInt32;
                if (subIdx >= 0 && subIdx < mesh.SubMeshCount)
                {
                    var sub = mesh.GetSubMesh(subIdx);
                    cmd.DrawIndexed(mesh.VertexArrayObject, sub.Topology, (uint)sub.IndexCount, (uint)sub.IndexStart, 0, i32);
                }
                else
                {
                    cmd.DrawIndexed(mesh.VertexArrayObject, mesh.MeshTopology, (uint)mesh.IndexCount, 0, 0, i32);
                }
            }

            if (fdCapturing) prevFdBatch = batch;
            EndGrabTexture(cmd, pass, grabRT);
        }

        // ========== PHASE 2b: Virtual Geometry Batches ==========
        // Prepare indirect arguments before drawing any material. CPU
        // scratch updates stay ordered immediately before their draws.
        if (_vgBatches.Count > 0)
        {
            if (hasSortOffsets)
                _vgBatches.Sort(static (a, b) => a.SortKey.CompareTo(b.SortKey));

            try
            {
                for (int i = 0; i < _vgBatches.Count; i++)
                    if (renderables[_vgBatches[i].RenderIndex] is VirtualGeometryRenderable vgItem)
                        _vgDispatch.Prepare(cmd, vgItem, in viewer, tagValue);
            }
            finally { _vgDispatch.Clear(); }

            for (int i = 0; i < _vgBatches.Count; i++)
            {
                VgBatch batch = _vgBatches[i];
                DrawVirtualGeometryBatch(cmd, renderables[batch.RenderIndex], batch.Material, batch.PassIndex,
                    viewer, needsWorldToObject, updatePreviousMatrices, tagValue, batch.ForceTwoSidedCull,
                    depthPriming && overrideMaterial == null, visibilityOwner);
            }
        }
    }

    // Every graphics draw path must bind captures before encoding its draw. Keeping
    // this in one helper prevents instanced/indirect batches bypassing the grab handshake.
    private static RenderTexture? BeginGrabTexture(CommandBuffer cmd, ShaderPass pass, RenderTexture? currentRT)
    {
        RenderTexture? grabRT = null;
        // GrabTexture: blit current framebuffer into a temporary RT and expose it
        // as a global texture for the shader to sample. Uses the CB's read/draw
        // FB split so the blit happens in the correct order relative to the draws.
        if (pass.HasGrabTexture && currentRT != null && currentRT.IsValid())
        {
            int fbWidth = currentRT.Width;
            int fbHeight = currentRT.Height;
            // A multisample source cannot be blitted from, and its depth cannot be resolved at
            // all, so an MSAA grab takes the color-only resolve path.
            bool multisampledSource = currentRT.IsMultisampled;
            bool wantDepth = pass.HasGrabDepth && !multisampledSource;
            // Preserve the camera format for both copies and MSAA resolves. Converting an
            // HDR grab to RGBA8 quantizes dark linear colors and clips values above one
            // before distortion/refraction can sample the scene.
            TextureImageFormat[] grabFormats = currentRT.ColorFormats.Length > 0
                ? [currentRT.ColorFormats[0]]
                : [TextureImageFormat.Color4b];
            TextureImageFormat depthFormat = currentRT.InternalDepth?.ImageFormat ?? TextureImageFormat.Depth24f;
            grabRT = RenderTexture.GetTemporaryRT(fbWidth, fbHeight, wantDepth, grabFormats, depthFormat);

            if (multisampledSource)
            {
                cmd.ResolveTexture(currentRT, grabRT);
            }
            else
            {
                cmd.SetRenderTargets(grabRT.frameBuffer, currentRT.frameBuffer);
                cmd.BlitFramebuffer(0, 0, fbWidth, fbHeight, 0, 0, fbWidth, fbHeight, ClearFlags.Color, BlitFilter.Nearest);
                if (wantDepth)
                    cmd.BlitFramebuffer(0, 0, fbWidth, fbHeight, 0, 0, fbWidth, fbHeight, ClearFlags.Depth, BlitFilter.Nearest);
            }

            // Restore both targets back to the original RT.
            cmd.SetRenderTarget(currentRT.frameBuffer);

            cmd.GenerateMipmap(grabRT.MainTexture);
            // Filter is a sticky texture property; setting it directly is fine and
            // doesn't need to go through the CB (no ordering constraint vs draws).
            grabRT.MainTexture.SetTextureFilters(TextureMin.LinearMipmapLinear, TextureMag.Linear);

            // Encode the global set as a CB opcode so it's ordered against the
            // draws below at EXECUTE time. Writing PropertyState.SetGlobalTexture
            // directly here would set the static at encode time, but by the time
            // mainCmd actually runs we've already encoded the matching clear
            // below and the executor would see an empty global slot.
            cmd.SetGlobalTexture(pass.GrabTextureName, grabRT.MainTexture);
            if (wantDepth && grabRT.InternalDepth != null)
                cmd.SetGlobalTexture(pass.GrabDepthTextureName, grabRT.InternalDepth);
        }
        return grabRT;
    }

    private static void EndGrabTexture(CommandBuffer cmd, ShaderPass pass, RenderTexture? grabRT)
    {
        if (grabRT == null)
            return;
        cmd.ClearGlobalTexture(pass.GrabTextureName);
        if (pass.HasGrabDepth)
            cmd.ClearGlobalTexture(pass.GrabDepthTextureName);
        RenderTexture.ReleaseTemporaryRT(grabRT);
    }

    /// <summary>
    /// Picks the single pass an override material draws with. Prefers the pass carrying the
    /// requested tag; when none does (an Unlit override asked for the Transparent queue, say) it
    /// falls back to the material's first graphics pass so the override still renders. Returns -1
    /// when the shader has no graphics pass at all.
    /// </summary>
    internal static int ResolveOverridePass(Material material, string shaderTag, string tagValue, bool hasRenderOrder)
    {
        int index = -1;
        int firstGraphics = -1;
        foreach (ShaderPass pass in material.Shader.PassArray)
        {
            index++;
            if (pass.HasCompute && !pass.HasHlslGraphics)
                continue;
            if (firstGraphics < 0)
                firstGraphics = index;
            if (!hasRenderOrder || pass.HasTag(shaderTag, tagValue))
                return index;
        }
        return firstGraphics;
    }

    /// <summary>
    /// Encodes one virtual-geometry submesh draw: per-view cluster selection (cached by the
    /// renderer until the view/pose/threshold changes), a partial scratch index-buffer
    /// update for the submesh's slice, then a single indexed draw over the packed vertex
    /// buffer. Existing materials and shaders render unchanged.
    /// </summary>
    private void DrawVirtualGeometryBatch(CommandBuffer cmd, IRenderable renderable, Material material, int passIndex,
        ViewerData viewer, bool needsWorldToObject, bool updatePreviousMatrices, string? tagValue,
        bool forceTwoSidedCull, bool depthPriming, VirtualGeometryBatch? visibilityOwner)
    {
        if (renderable is VirtualGeometryBatch.BatchDraw draw)
        {
            if (draw.Count == 0) return;
            bool coverage = tagValue == "Prepass" && draw.Batch.CapturesSections(visibilityOwner);
            if (coverage) passIndex = material.Shader.GetPassIndex("VisibleSections");
            bool compacted = depthPriming && draw.Batch.CanDrawVisible(visibilityOwner);
            ShaderPass batchPass = material.Shader.GetPass(passIndex);
            if (!batchPass.TryGetMaterialVariant(material, out ShaderVariant? shader) || shader == null) return;
            if (!compacted) draw.Batch.Expand(cmd);
            draw.GetRenderingData(viewer, out var state, out _, out var identity, out _);
            cmd.SetShader(shader);
            RasterizerState raster = ResolveRasterStateForModel(batchPass.ResolveState(material), viewer.ProjectionFlipsWinding, in identity);
            if (forceTwoSidedCull)
                raster.CullFace = RasterizerState.PolyFace.None;
            // The prepass and opaque draw use the same published ranges. Keep
            // depth testing but avoid rewriting the primed depth attachment.
            if (depthPriming)
                ApplyDepthPriming(material, ref raster);
            cmd.SetRasterState(in raster);
            cmd.SetMaterialProperties(material);
            cmd.SetInstanceProperties(state);
            cmd.SetMatrix("xengine_ObjectToWorld", in identity);
            draw.Batch.Bind(cmd);
            if (coverage) draw.Batch.BindVisibility(cmd);
            if (FrameDebugger.IsCapturing)
                FrameDebugger.RecordDrawAnnotation(cmd, null, material, passIndex, DescribeRenderableForDebug(renderable));
            if (compacted) draw.Batch.DrawVisible(cmd, draw);
            else cmd.DrawIndexed(draw.VertexArray, Topology.Triangles, (uint)draw.Count, (uint)draw.First, 0, true);
            RenderStats.RecordVirtualGeometryDraw(0);
            if (draw.First == 0)
                RenderStats.RecordVirtualGeometry(draw.Batch.PublishedClusters, draw.Batch.PublishedIndices / 3);
            return;
        }
        var vg = (VirtualGeometryRenderable)renderable;
        VirtualGeometryRenderer owner = vg.Owner;
        var resources = owner.Resources;
        if (resources == null) return;

        material.SetKeyword("HAS_NORMALS", resources.HasNormals);
        material.SetKeyword("HAS_TANGENTS", resources.HasTangents);
        material.SetKeyword("HAS_UV", resources.HasUV);
        material.SetKeyword("HAS_UV2", resources.HasUV2);
        material.SetKeyword("HAS_UV3", false);
        material.SetKeyword("HAS_UV4", false);
        material.SetKeyword("HAS_COLORS", resources.HasColors);
        material.SetKeyword("HAS_BONEINDICES", false);
        material.SetKeyword("HAS_BONEWEIGHTS", false);
        material.SetKeyword("SKINNED", false);
        material.SetKeyword("BLENDSHAPES", false);
        material.SetKeyword("GPU_INSTANCING", false);

        ShaderPass pass = material.Shader.GetPass(passIndex);
        if (!pass.TryGetMaterialVariant(material, out ShaderVariant? variantNullable) || variantNullable == null)
            return;

        renderable.GetRenderingData(viewer, out PropertyState properties, out Mesh _, out Float4x4 model, out InstanceData[]? _);
        properties.SetInt("_RenderingLayerMask", unchecked((int)renderable.GetRenderingLayerMask()));
        properties.SetFloat("_ReceiveShadows", renderable.ReceiveShadows ? 1.0f : 0.0f);

        bool gpuCull = owner.GpuCullingActive;
        if (!gpuCull)
        {
            // Selection before binding: staging must hold this view's clusters when the
            // UpdateBuffer below encodes.
            owner.EnsureSelection(viewer, owner.ThresholdFor(tagValue));
            owner.UploadVisiblePages(cmd);
        }

        cmd.SetShader(variantNullable);
        RasterizerState vgPassState = pass.ResolveState(material);
        if (forceTwoSidedCull)
            vgPassState.CullFace = RasterizerState.PolyFace.None;
        if (depthPriming)
            ApplyDepthPriming(material, ref vgPassState);
        RasterizerState rasterState = ResolveRasterStateForModel(
            vgPassState, viewer.ProjectionFlipsWinding, in model);
        cmd.SetRasterState(in rasterState);
        cmd.SetMaterialProperties(material);

        int instanceId = properties.GetInt("_ObjectID");
        Float4x4 prevModel = model;
        if (updatePreviousMatrices && instanceId != 0)
            prevModel = TrackModelMatrix(instanceId, model);

        cmd.SetInstanceProperties(properties);
        cmd.SetMatrix("xengine_ObjectToWorld", in model);
        if (needsWorldToObject)
        {
            Float4x4 inv = renderable.GetWorldToObjectMatrix(in model);
            cmd.SetMatrix("xengine_WorldToObject", in inv);
        }
        if (updatePreviousMatrices)
            cmd.SetMatrix("xengine_PrevObjectToWorld", in prevModel);

        if (gpuCull)
        {
            if (FrameDebugger.IsCapturing)
                FrameDebugger.RecordDrawAnnotation(cmd, null, material, passIndex, DescribeRenderableForDebug(renderable));
            // Args: 5 uints per submesh; index count comes from the compute pass.
            cmd.DrawIndexedIndirect(owner.GpuVao!, Topology.Triangles, owner.GpuArgs!, (uint)(vg.SubMesh * 5 * sizeof(uint)), true);
            RenderStats.RecordVirtualGeometryDraw(0); // count is GPU-side; record the call only
            return;
        }

        if (owner.ScratchVao is not { } vao || owner.ScratchIndex is not { } scratch) return;
        var range = owner.Ranges[vg.SubMesh];
        if (range.Count <= 0) return;

        cmd.UpdateBuffer(scratch, owner.Staging.AsSpan(range.Start, range.Count), (uint)(range.Start * sizeof(uint)));
        if (FrameDebugger.IsCapturing)
            FrameDebugger.RecordDrawAnnotation(cmd, null, material, passIndex, DescribeRenderableForDebug(renderable));
        cmd.DrawIndexed(vao, Topology.Triangles, (uint)range.Count, (uint)range.Start, 0, true);
        RenderStats.RecordVirtualGeometryDraw((uint)range.Count);
    }

    /// <summary>
    /// Draws a specific pass of an instanced renderable with GPU instancing.
    /// Uses DrawIndexedInstanced to draw multiple instances in a single draw call.
    /// The mesh's cached VAO system is used for optimal performance.
    /// </summary>
    private static bool TryGetResidentInstanceSlices(
        IRenderable renderable,
        RHI.IGraphicsDevice? activeDevice,
        bool preserveInstanceOrder,
        out GraphicsBuffer buffer,
        out int normalFirst,
        out int normalCount,
        out int flippedFirst,
        out int flippedCount)
    {
        InstancedMeshRenderable? inst = StaticBatchRegistry.TryUnwrapInstanced(renderable);
        if (inst != null
            && inst.ResidentInstanceBuffer != null
            && activeDevice != null
            && activeDevice.Backend != RHI.GraphicsBackend.WebGL2
            && ReferenceEquals(inst.ResidentInstanceDevice, activeDevice)
            && inst.ResidentPrePartitioned
            && (!preserveInstanceOrder || inst.ResidentNormalInstanceCount == 0 || inst.ResidentFlippedInstanceCount == 0))
        {
            buffer = inst.ResidentInstanceBuffer;
            normalFirst = inst.ResidentNormalFirstInstance;
            normalCount = inst.ResidentNormalInstanceCount;
            flippedFirst = inst.ResidentFlippedFirstInstance;
            flippedCount = inst.ResidentFlippedInstanceCount;
            return (normalCount + flippedCount) > 0;
        }

        buffer = null!;
        normalFirst = 0;
        normalCount = 0;
        flippedFirst = 0;
        flippedCount = 0;
        return false;
    }

    private static void ApplyDepthPriming(Material material, ref RasterizerState state)
    {
        if (material.Shader.IsValid()
            && material.Shader.HasPrepassPass
            && state.DepthTest
            && state.DepthWrite
            && (state.Depth == RasterizerState.DepthMode.Less || state.Depth == RasterizerState.DepthMode.Lequal))
        {
            // Keep Lequal while disabling DepthWrite: prepass depth is already populated at the
            // frontmost surface, so Lequal preserves hardware Early-Z rejection of occluded
            // fragments and eliminates depth-write bandwidth while remaining immune to 1-ULP
            // clip-Z differences between Prepass and Forward vertex shaders on OpenGL.
            state.Depth = RasterizerState.DepthMode.Lequal;
            state.DepthWrite = false;
        }
    }

    private void DrawInstancedRenderablePass(CommandBuffer cmd, IRenderable renderable, Material material,
        Mesh mesh, int passIndex, ViewerData viewer, RenderTexture? currentRT, bool preserveInstanceOrder,
        bool forceTwoSidedCull, bool isOverrideMaterial,
        int prepackedRunStart, int prepackedRunCount, bool depthPriming,
        ref ShaderVariant? lastBoundVariant, ref Material? lastBoundMaterial, ref long lastBoundMaterialVersion)
    {
        renderable.GetRenderingData(viewer, out PropertyState sharedProperties, out Mesh _, out Float4x4 __, out InstanceData[]? instanceData);

        int customInstCount = renderable.GetInstanceCount();
        int instanceCount = customInstCount >= 0
            ? customInstCount
            : renderable is InstancedMeshRenderable instanced
                ? instanced.InstanceCount
                : renderable is SpriteBatchRenderable spriteBatch
                    ? spriteBatch.InstanceCount
                    : instanceData?.Length ?? 0;
        int instanceDataOffset = renderable is InstancedMeshRenderable offsetInstanced
            ? offsetInstanced.InstanceDataOffset
            : 0;
        if (instanceData == null || instanceCount <= 0 || instanceDataOffset < 0
            || instanceDataOffset > instanceData.Length - instanceCount)
            return;

        sharedProperties.SetInt("_RenderingLayerMask", unchecked((int)renderable.GetRenderingLayerMask()));
        sharedProperties.SetFloat("_ReceiveShadows", renderable.ReceiveShadows ? 1.0f : 0.0f);

        RHI.IGraphicsDevice? activeDevice = Graphics.Device;
        bool supportsBaseInstance = activeDevice != null && activeDevice.Backend != RHI.GraphicsBackend.WebGL2;
        bool useResidentStatic = TryGetResidentInstanceSlices(
            renderable, activeDevice, preserveInstanceOrder,
            out GraphicsBuffer residentBuf,
            out int residentNormFirst, out int residentNormCount,
            out int residentFlipFirst, out int residentFlipCount);
        bool usePrepackedDynamic = supportsBaseInstance
            && !useResidentStatic
            && prepackedRunCount > 0
            && _dynamicInstanceBuffer != null
            && ReferenceEquals(_dynamicInstanceDevice, activeDevice);

        GraphicsVertexArray? vao;
        GraphicsBuffer? fallbackInstanceBuf = null;
        if (useResidentStatic)
            vao = mesh.EnsureInstanceVAOForBuffer(residentBuf);
        else if (usePrepackedDynamic)
            vao = mesh.EnsureInstanceVAOForBuffer(_dynamicInstanceBuffer!);
        else
            vao = mesh.EnsureInstanceVAO(instanceCount, out fallbackInstanceBuf);
        if (vao == null) return;

        bool useIndex32 = mesh.IndexFormat == IndexFormat.UInt32;

        material.ApplyMeshKeywords(
            mesh,
            isSkinned: renderable.UseMeshSkinning && mesh.HasBoneIndices && mesh.HasBoneWeights,
            hasBlendShapes: renderable.UseMeshBlendShapes && mesh.HasBlendShapes,
            gpuInstancing: true);

        Shaders.ShaderPass pass = material.Shader.GetPass(passIndex);
        if (!pass.TryGetMaterialVariant(material, out ShaderVariant? variantNullable) || variantNullable == null)
        {
            material.SetKeyword("GPU_INSTANCING", false);
            return;
        }

        ShaderVariant variant = variantNullable;

        RenderTexture? grabRT = BeginGrabTexture(cmd, pass, currentRT);
        if (grabRT != null)
        {
            lastBoundVariant = null;
            lastBoundMaterial = null;
        }
        if (!ReferenceEquals(lastBoundVariant, variant))
        {
            cmd.SetShader(variant);
            lastBoundVariant = variant;
        }

        // GlobalUniforms UBO bound by PrepareDraw automatically.
        long matVersion = material.PropertyMutationVersion;
        if (!ReferenceEquals(lastBoundMaterial, material) || lastBoundMaterialVersion != matVersion)
        {
            cmd.SetMaterialProperties(material);
            lastBoundMaterial = material;
            lastBoundMaterialVersion = matVersion;
        }

        if (sharedProperties != null)
            cmd.SetInstanceProperties(sharedProperties);

        int subIdx = renderable.GetSubMeshIndex();
        RasterizerState passState = pass.ResolveState(material);
        if (forceTwoSidedCull)
            passState.CullFace = RasterizerState.PolyFace.None;
        if (!isOverrideMaterial)
        {
            ApplySpriteMaskInteraction(renderable.MaskInteraction, ref passState);
            if (renderable.HasRasterStateOverride)
                renderable.ApplyRasterStateOverride(ref passState);
            if (depthPriming)
                ApplyDepthPriming(material, ref passState);
        }
        bool needsWindingSplit = passState.CullFace is not RasterizerState.PolyFace.None and not RasterizerState.PolyFace.FrontAndBack;

        if (useResidentStatic)
        {
            if (!needsWindingSplit)
            {
                DrawInstancedRange(cmd, vao, mesh, material, subIdx, useIndex32, in passState,
                    viewer.ProjectionFlipsWinding, modelFlipsWinding: false,
                    (uint)residentNormFirst, (uint)(residentNormCount + residentFlipCount), renderable, passIndex);
            }
            else
            {
                if (residentNormCount > 0)
                {
                    DrawInstancedRange(cmd, vao, mesh, material, subIdx, useIndex32, in passState,
                        viewer.ProjectionFlipsWinding, modelFlipsWinding: false,
                        (uint)residentNormFirst, (uint)residentNormCount, renderable, passIndex);
                }
                if (residentFlipCount > 0)
                {
                    DrawInstancedRange(cmd, vao, mesh, material, subIdx, useIndex32, in passState,
                        viewer.ProjectionFlipsWinding, modelFlipsWinding: true,
                        (uint)residentFlipFirst, (uint)residentFlipCount, renderable, passIndex);
                }
            }
        }
        else if (usePrepackedDynamic)
        {
            for (int r = 0; r < prepackedRunCount; r++)
            {
                PrepackedInstanceRun run = _prepackedRuns[prepackedRunStart + r];
                DrawInstancedRange(cmd, vao, mesh, material, subIdx, useIndex32, in passState,
                    viewer.ProjectionFlipsWinding, run.ModelFlipped,
                    run.FirstInstance, run.Count, renderable, passIndex);
            }
        }
        else
        {
            bool firstModelFlipped = false;
            bool mixedModelWinding = false;
            if (needsWindingSplit)
            {
                firstModelFlipped = IsInstanceWindingFlipped(in instanceData[instanceDataOffset]);
                for (int i = 1; i < instanceCount; i++)
                {
                    if (IsInstanceWindingFlipped(in instanceData[instanceDataOffset + i]) == firstModelFlipped)
                        continue;
                    mixedModelWinding = true;
                    break;
                }
            }

            if (!mixedModelWinding)
            {
                DrawInstancedSubset(cmd, vao, fallbackInstanceBuf!, mesh, material, subIdx, useIndex32, passState,
                    viewer.ProjectionFlipsWinding, firstModelFlipped,
                    new ReadOnlySpan<InstanceData>(instanceData, instanceDataOffset, instanceCount), renderable, passIndex);
            }
            else if (preserveInstanceOrder)
            {
                int runStart = 0;
                bool runModelFlipped = firstModelFlipped;
                for (int i = 1; i <= instanceCount; i++)
                {
                    bool runEnded = i == instanceCount ||
                        IsInstanceWindingFlipped(in instanceData[instanceDataOffset + i]) != runModelFlipped;
                    if (!runEnded)
                        continue;

                    DrawInstancedSubset(cmd, vao, fallbackInstanceBuf!, mesh, material, subIdx, useIndex32, passState,
                        viewer.ProjectionFlipsWinding, runModelFlipped,
                        instanceData.AsSpan(instanceDataOffset + runStart, i - runStart), renderable, passIndex);
                    if (i < instanceCount)
                    {
                        runStart = i;
                        runModelFlipped = IsInstanceWindingFlipped(in instanceData[instanceDataOffset + i]);
                    }
                }
            }
            else
            {
                InstanceData[] scratch = ArrayPool<InstanceData>.Shared.Rent(instanceCount);
                try
                {
                    for (int windingGroup = 0; windingGroup < 2; windingGroup++)
                    {
                        bool modelFlipped = windingGroup != 0;
                        int count = 0;
                        for (int i = 0; i < instanceCount; i++)
                        {
                            if (IsInstanceWindingFlipped(in instanceData[instanceDataOffset + i]) == modelFlipped)
                                scratch[count++] = instanceData[instanceDataOffset + i];
                        }
                        if (count == 0)
                            continue;

                        DrawInstancedSubset(cmd, vao, fallbackInstanceBuf!, mesh, material, subIdx, useIndex32, passState,
                            viewer.ProjectionFlipsWinding, modelFlipped,
                            scratch.AsSpan(0, count), renderable, passIndex);
                    }
                }
                finally
                {
                    ArrayPool<InstanceData>.Shared.Return(scratch);
                }
            }
        }

        EndGrabTexture(cmd, pass, grabRT);
        if (grabRT != null)
            lastBoundMaterial = null;
        material.SetGpuInstancingKeyword(false);
    }

    private static void DrawInstancedRange(CommandBuffer cmd, GraphicsVertexArray vao,
        Mesh mesh, Material material, int subMeshIndex, bool useIndex32,
        in RasterizerState passState, bool projectionFlipsWinding, bool modelFlipsWinding,
        uint firstInstance, uint instanceCount, IRenderable renderable, int passIndex)
    {
        if (instanceCount == 0)
            return;

        RasterizerState rasterState = ResolveRasterStateForWinding(
            passState, projectionFlipsWinding, modelFlipsWinding);
        cmd.SetRasterState(in rasterState);

        if (FrameDebugger.IsCapturing)
            FrameDebugger.RecordDrawAnnotation(cmd, mesh, material, passIndex,
                DescribeRenderableForDebug(renderable),
                batchKind: StaticBatchRegistry.IsRegistryBatch(renderable) ? "Static GPU Instancing" : "Dynamic GPU Instancing",
                batchBreakReason: $"Batched {instanceCount} instances into one draw call",
                subMeshIndex: subMeshIndex,
                gameObjectId: renderable.GetOwner()?.Identifier ?? Guid.Empty);

        if (subMeshIndex >= 0 && subMeshIndex < mesh.SubMeshCount)
        {
            var sub = mesh.GetSubMesh(subMeshIndex);
            cmd.DrawIndexedInstanced(vao, sub.Topology, (uint)sub.IndexCount, instanceCount,
                (uint)sub.IndexStart, 0, useIndex32, firstInstance);
        }
        else
        {
            cmd.DrawIndexedInstanced(vao, Topology.Triangles, (uint)mesh.IndexCount,
                instanceCount, 0, 0, useIndex32, firstInstance);
        }
        if (renderable is SpriteBatchRenderable sprite)
            RenderStats.RecordSpriteDraw(sprite.AtlasId, instanceCount);
    }

    private static bool IsInstanceWindingFlipped(in InstanceData instance)
    {
        Float4x4 model = instance.GetMatrix();
        return IsModelWindingFlipped(in model);
    }

    private static void DrawInstancedSubset(CommandBuffer cmd, GraphicsVertexArray vao,
        GraphicsBuffer instanceBuffer, Mesh mesh, Material material, int subMeshIndex, bool useIndex32,
        in RasterizerState passState, bool projectionFlipsWinding, bool modelFlipsWinding,
        ReadOnlySpan<InstanceData> instances, IRenderable renderable, int passIndex)
    {
        if (instances.IsEmpty)
            return;

        RasterizerState rasterState = ResolveRasterStateForWinding(
            passState, projectionFlipsWinding, modelFlipsWinding);
        cmd.SetRasterState(in rasterState);

        // The command buffer copies the span into its transient store while encoding, so pooled
        // winding-partition scratch can be reused immediately after this call.
        cmd.UpdateBuffer(instanceBuffer, instances);

        if (FrameDebugger.IsCapturing)
            FrameDebugger.RecordDrawAnnotation(cmd, mesh, material, passIndex,
                DescribeRenderableForDebug(renderable),
                batchKind: StaticBatchRegistry.IsRegistryBatch(renderable) ? "Static GPU Instancing" : "Dynamic GPU Instancing",
                batchBreakReason: $"Batched {instances.Length} instances into one draw call",
                subMeshIndex: subMeshIndex,
                gameObjectId: renderable.GetOwner()?.Identifier ?? Guid.Empty);

        if (subMeshIndex >= 0 && subMeshIndex < mesh.SubMeshCount)
        {
            var sub = mesh.GetSubMesh(subMeshIndex);
            cmd.DrawIndexedInstanced(vao, sub.Topology, (uint)sub.IndexCount, (uint)instances.Length,
                (uint)sub.IndexStart, 0, useIndex32);
        }
        else
        {
            cmd.DrawIndexedInstanced(vao, Topology.Triangles, (uint)mesh.IndexCount,
                (uint)instances.Length, 0, 0, useIndex32);
        }
        if (renderable is SpriteBatchRenderable sprite)
            RenderStats.RecordSpriteDraw(sprite.AtlasId, (uint)instances.Length);
    }

    /// <summary>
    /// Draws a GPU-driven mesh using <see cref="CommandBuffer.DrawIndexedIndirect"/>.
    /// Particle SoA / live-list buffers are bound from the renderable's property state.
    /// </summary>
    private void DrawIndirectRenderablePass(CommandBuffer cmd, IRenderable renderable, Material material, Mesh mesh, int passIndex, ViewerData viewer, RenderTexture? currentRT, bool forceTwoSidedCull = false)
    {
        GraphicsBuffer? args = renderable.GetIndirectDrawArgs();
        if (args == null)
            return;

        renderable.GetRenderingData(viewer, out PropertyState properties, out Mesh _, out Float4x4 model, out InstanceData[]? _);

        properties.SetInt("_RenderingLayerMask", unchecked((int)renderable.GetRenderingLayerMask()));
        properties.SetFloat("_ReceiveShadows", renderable.ReceiveShadows ? 1.0f : 0.0f);

        material.SetKeyword("HAS_NORMALS", mesh.HasNormals);
        material.SetKeyword("HAS_TANGENTS", mesh.HasTangents);
        material.SetKeyword("HAS_UV", mesh.HasUV);
        material.SetKeyword("HAS_UV2", mesh.HasUV2);
        material.SetKeyword("HAS_UV3", mesh.HasUV3);
        material.SetKeyword("HAS_UV4", mesh.HasUV4);
        material.SetKeyword("HAS_COLORS", mesh.HasColors || mesh.HasColors32);
        material.SetKeyword("HAS_BONEINDICES", mesh.HasBoneIndices);
        material.SetKeyword("HAS_BONEWEIGHTS", mesh.HasBoneWeights);
        material.SetKeyword("SKINNED", false);
        material.SetKeyword("BLENDSHAPES", false);
        material.SetKeyword("GPU_INSTANCING", false);

        Shaders.ShaderPass pass = material.Shader.GetPass(passIndex);
        if (!pass.TryGetMaterialVariant(material, out ShaderVariant? variantNullable) || variantNullable == null)
            return;

        mesh.Upload();
        if (mesh.VertexArrayObject == null)
            return;

        RenderTexture? grabRT = BeginGrabTexture(cmd, pass, currentRT);
        cmd.SetShader(variantNullable);
        RasterizerState indirectPassState = pass.ResolveState(material);
        if (forceTwoSidedCull)
            indirectPassState.CullFace = RasterizerState.PolyFace.None;
        RasterizerState rasterState = ResolveRasterStateForModel(
            indirectPassState, viewer.ProjectionFlipsWinding, in model);
        cmd.SetRasterState(in rasterState);
        cmd.SetMaterialProperties(material);
        cmd.SetInstanceProperties(properties);
        cmd.SetMatrix("xengine_ObjectToWorld", in model);
        Float4x4 inv = renderable.GetWorldToObjectMatrix(in model);
        cmd.SetMatrix("xengine_WorldToObject", in inv);

        foreach (KeyValuePair<string, GraphicsBuffer> entry in properties._buffers)
        {
            uint binding = 0;
            properties._bufferBindings.TryGetValue(entry.Key, out binding);
            cmd.SetBuffer(entry.Key, entry.Value, binding);
        }

        if (FrameDebugger.IsCapturing)
            FrameDebugger.RecordDrawAnnotation(cmd, mesh, material, passIndex,
                DescribeRenderableForDebug(renderable),
                batchKind: "Indirect Draw",
                batchBreakReason: "GPU-driven DrawIndexedIndirect batch",
                subMeshIndex: -1,
                gameObjectId: renderable.GetOwner()?.Identifier ?? Guid.Empty);

        bool index32 = mesh.IndexFormat == IndexFormat.UInt32;
        cmd.DrawIndexedIndirect(mesh.VertexArrayObject, mesh.MeshTopology, args, 0, index32);
        EndGrabTexture(cmd, pass, grabRT);
    }

    private static string ComputeBatchBreakReason(
        RenderBatch? prev, RenderBatch cur, ShaderPass pass, bool transparent, out string batchKind)
    {
        batchKind = cur.IsIndirect ? "Indirect Draw"
            : cur.IsInstanced ? (cur.IsStaticBatch ? "Static GPU Instancing" : "Dynamic GPU Instancing")
            : "Single Draw";

        if (!prev.HasValue)
            return "First draw call in this pass";

        RenderBatch p = prev.Value;
        if (p.ShaderId != cur.ShaderId)
            return "Different Shader";
        if (p.PassIndex != cur.PassIndex)
            return $"Different Shader Pass (#{p.PassIndex} -> #{cur.PassIndex})";
        if (p.MaterialHash != cur.MaterialHash)
            return "Different Material or material property state";
        if (!ReferenceEquals(p.Mesh, cur.Mesh))
            return "Different Mesh geometry";
        if (p.IsSkinned != cur.IsSkinned)
            return "Skinning mode mismatch";
        if (p.HasRasterStateOverride || cur.HasRasterStateOverride)
            return "Per-renderer custom RasterizerState override";
        if (p.MaskInteraction != cur.MaskInteraction)
            return "Sprite MaskInteraction mismatch";
        if (transparent)
            return "Non-commutative transparent back-to-front ordering";
        if (!pass.SupportsGpuInstancing)
            return "Shader pass does not declare GPU_INSTANCING support";
        if (p.IsIndirect || p.IsInstanced)
            return "Previous draw was a separate instanced/indirect batch";
        return "Different per-instance PropertyState or winding parity";
    }

    /// <summary>Owning GameObject name for Frame Debugger draw annotations (capture frame only).</summary>
    private static string? DescribeRenderableForDebug(IRenderable renderable) =>
        renderable is IRenderableDebugInfo debugInfo && !string.IsNullOrEmpty(debugInfo.DebugName)
            ? debugInfo.DebugName
            : renderable is MonoBehaviour mb && mb.GameObject != null ? mb.GameObject.Name : null;
}
