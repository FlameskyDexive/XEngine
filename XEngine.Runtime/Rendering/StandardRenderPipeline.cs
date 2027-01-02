// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;
using XEngine.Runtime.UI;
using XEngine.Runtime.Rendering.VirtualGeometry;
using XEngine.Vector;

using Material = XEngine.Runtime.Resources.Material;
using Mesh = XEngine.Runtime.Resources.Mesh;
using Shader = XEngine.Runtime.Resources.Shader;

namespace XEngine.Runtime.Rendering;

public struct ViewerData
{
    public Float3 Position;
    public Float3 Forward;
    public Float3 Up;
    public Float3 Right;

    // Camera projection data, used by screen-space and world-space UI canvases.
    public uint PixelWidth;
    public uint PixelHeight;
    public Float4x4 ViewMatrix;
    public Float4x4 ProjectionMatrix;
    public bool ProjectionFlipsWinding;

    public ViewerData(StandardRenderPipeline.CameraSnapshot css) : this()
    {
        Position = css.CameraPosition;
        Forward = css.CameraForward;
        Up = css.CameraUp;
        Right = css.CameraRight;
        PixelWidth = css.PixelWidth;
        PixelHeight = css.PixelHeight;
        ViewMatrix = css.View;
        ProjectionMatrix = css.Projection;
        ProjectionFlipsWinding = css.ProjectionFlipsWinding;
    }

    public ViewerData(Float3 position, Float3 forward, Float3 right, Float3 up) : this()
    {
        Position = position;
        Forward = forward;
        Right = right;
        Up = up;
    }
}

/// <summary>
/// The engine's single render pipeline: standard forward rendering,
/// optional Deferred GBuffer lighting, post-processing effects, shadows, and debug visualization,
/// configured by a <see cref="StandardRenderPipelineAsset"/>. Internal —
/// assignment flows through Graphics/Quality settings, never user code.
/// </summary>
internal sealed class StandardRenderPipeline : RenderPipeline
{
    #region Static Resources

    private static Mesh s_skyDome;
    private static Material s_skybox;
    private static Material s_gradientSkybox;
    private static Material s_gizmo;
    private static Material? s_iconMaterial;
    private static Material? s_overdrawMaterial;
    private static Material? s_shadedWireframeMaterial;
    private static Material? s_selectionMaskMaterial;
    private static Material? s_selectionOutlineMaterial;
    private readonly List<IRenderable> _selectionRenderables = new();
    private readonly HashSet<GameObject> _selectionTargetSet = new();
    private readonly HashSet<GameObject> _selectionMatchedOwners = new();

    /// <summary>Diagnostic: blit the raw selection mask instead of the outline composite.</summary>
    internal static bool DebugShowSelectionMask;

    private static Mesh? s_iconQuad;
    private static Mesh s_gridMesh;
    private static Material s_gridMaterial;
    // One lazily allocated scratch per pipeline, snapshotted by DrawMesh at encode time.
    private PropertyState? _gridProperties;
    private static Material? s_deferredLighting;
    private static Material? s_cameraMotion;
    private static readonly TextureImageFormat[] s_cameraMotionFormats = [TextureImageFormat.Short4];
    private static readonly TextureImageFormat[] s_ldrColorFormat = [TextureImageFormat.Color4b];
    private static readonly TextureImageFormat[] s_ldrSrgbColorFormat = [TextureImageFormat.Color4bSrgb];
    private static readonly TextureImageFormat[] s_hdrColorFormat = [TextureImageFormat.Short4];
    private static readonly TextureImageFormat[] s_prepassFormats =
    [
        TextureImageFormat.Color4b,
        TextureImageFormat.Short4,
    ];
    private static readonly TextureImageFormat[] s_visibilityFormats =
    [
        TextureImageFormat.Color4b,
        TextureImageFormat.Short4,
        TextureImageFormat.Color4b,
    ];
    private static readonly TextureImageFormat[] s_prepassNormalsOnlyFormats =
    [
        TextureImageFormat.Color4b,
    ];
    private Material? _uberPostMaterial;
    private Texture2D? _uberFallbackBlack;
    private readonly List<ImageEffect> _postFxScratch = new(8);
    private static readonly TextureImageFormat[] s_gbufferFormats =
    [
        TextureImageFormat.Color4b,
        TextureImageFormat.Short4,
        TextureImageFormat.Short4,
        TextureImageFormat.Color4b,
    ];
    private static readonly TextureImageFormat[] s_giAlbedoFormats = [TextureImageFormat.Color4b];
    // Editor grid/gizmo depth copy target: zero color attachments, depth-only (Depth24f via
    // RenderTexture's hasDepthAttachment path). Supported by the GL/D3D12/Vulkan depth blits.
    private static readonly TextureImageFormat[] s_editorDepthFormats = [];

    internal static StandardRenderPipeline Default { get; } = new();

    private readonly List<ImageEffect> _afterOpaqueEffects = new();
    private readonly List<ImageEffect> _postProcessEffects = new();
    private readonly List<ImageEffect> _allEffects = new();
    private readonly List<ImageEffect> _sourcedEffects = new();
    private readonly List<MonoBehaviour> _cameraBehaviours = new();
    private RenderFeatureRequirements _requiredFeatures;
    private bool _realtimeGiActive;
    private bool _giCaptureActive;
    private SurfaceCacheGlobalIlluminationEffect? _activeSurfaceCacheEffect;
    private RenderTexture? _giAlbedoRT;
    // Depth-only copy of the camera color RT depth, used by editor grid/gizmo shaders when no
    // prepass exists. Keeps sampled depth separate from the bound colorRT depth attachment,
    // which avoids a read/write feedback loop (undefined behavior on GL/D3D12/Vulkan).
    private RenderTexture? _editorDepthRT;
    private readonly List<IRenderable> _frameRenderables = new();
    private readonly List<IRenderable> _surfaceCacheGeometryRenderables = new();
    private readonly List<IRenderableLight> _surfaceCacheGeometryLights = new();
    private readonly List<IRenderableLight> _frameLights = new();
    private readonly RenderContext _afterOpaqueContext = new();
    private readonly RenderContext _postProcessContext = new();
    private FXAAEffect? _qualityFxaa;
    private SMAAEffect? _qualitySmaa;
    private TAAEffect? _pipelineTaa;
    private int _pipelineTaaCameraId;
    private BloomEffect? _volumeBloom;
    private TonemapperEffect? _volumeTonemap;
    private BokehDepthOfFieldEffect? _volumeDof;
    private MotionBlurEffect? _volumeMotionBlur;
    private CinematicEffects? _volumeCinematic;
    private ColorGradingLutEffect? _volumeColorLut;
    private ScreenEffectsEffect? _volumeScreenEffects;
    private ScreenSpaceGlobalIlluminationEffect? _volumeSsgi;
    private SurfaceCacheGlobalIlluminationEffect? _volumeSurfaceCache;
    private bool[] _mainCulledRenderableIndices = Array.Empty<bool>();
    private readonly Plane[] _cameraFrustumPlanes = new Plane[6];
    private readonly ScriptableRenderer _renderer = new();
    private readonly ScriptableRenderContext _frameContext = new();
    private readonly BuiltinForwardPass[] _builtInPasses;
    private readonly BuiltinForwardPass _gbufferPass;
    private readonly BuiltinForwardPass _deferredLightingPass;
    private readonly BuiltinForwardPass _copyColorPass;
    private readonly BuiltinForwardPass _copyDepthPass;
    private readonly List<RendererFeature> _rendererFeatures = new();
    private bool _rendererFeaturesCreated;
    // Per-camera RT handle systems. A single shared system meant every camera rendering at a
    // different resolution in the same frame (editor Scene View + Game View + previews) forced
    // a full release + reallocate of the camera color/prepass/opaque targets on every switch —
    // 2-4 RT create/destroy cycles per editor frame. Camera disposal must release the values:
    // weak keys alone cannot release GPU owners retained by RTHandle's shutdown registry.
    // The primary key is the camera; auxiliary views use an explicitly disposed view owner.
    private readonly ConditionalWeakTable<object, RTHandleSystem> _cameraRtHandles = new();
    private readonly RTHandleSystem _fallbackRtHandles = new();
    private RTHandleSystem _rtHandles; // current camera's system, or fallback outside its lifetime
    private readonly ConditionalWeakTable<object, CameraHistory> _cameraHistories = new();

    private StandardRenderPipelineAsset? _asset;

    internal StandardRenderPipelineAsset? Asset
    {
        get => _asset;
        set
        {
            _asset = value;
            if (_asset != null) _asset.Renderer.EnsureLoaded();
        }
    }

    private RenderingPath? _renderingPathOverride;
    private RendererKind? _rendererKindOverride;
    private PipelineAntialiasingMode? _antialiasingOverride;
    private int? _msaaSamplesOverride;
    private PipelineUpscalingFilter? _upscalingFilterOverride;

    /// <summary>
    /// Forward (default), Deferred, ForwardPlus, or DeferredPlus. Reads
    /// <see cref="StandardRenderData.RenderingPath"/> when an asset is assigned; tests may set this to
    /// override without Echo. Plus paths still use LightBVH.
    /// </summary>
    internal RenderingPath RenderingPath
    {
        get
        {
            if (_renderingPathOverride.HasValue)
                return _renderingPathOverride.Value;
            StandardRenderData? renderer = Asset != null ? Asset.Renderer.Res : null;
            return renderer != null ? renderer.RenderingPath : RenderingPath.Forward;
        }
        set => _renderingPathOverride = value;
    }

    /// <summary>
    /// True for Deferred and DeferredPlus on Standard 3D. Overlay stacking is disabled.
    /// Restricted backends without enough GBuffer attachments use forward lighting.
    /// </summary>
    internal bool UsesDeferredShading
        => RendererKind != RendererKind.Renderer2D
            && Graphics.MaxFramebufferColorAttachments >= s_gbufferFormats.Length
            && (RenderingPath == RenderingPath.Deferred || RenderingPath == RenderingPath.DeferredPlus);

    /// <summary>
    /// True on every Standard 3D path: LightBVH is the clustered additional-light loop.
    /// Renderer2D uses Light2D instead.
    /// </summary>
    internal bool UsesClusteredLighting => RendererKind != RendererKind.Renderer2D;

    /// <summary>
    /// Standard 3D (default) or Renderer2D. Reads <see cref="StandardRenderData.Kind"/> when an asset is
    /// assigned; tests may set this to override without Echo.
    /// </summary>
    internal RendererKind RendererKind
    {
        get
        {
            if (_rendererKindOverride.HasValue)
                return _rendererKindOverride.Value;
            StandardRenderData? renderer = Asset != null ? Asset.Renderer.Res : null;
            return renderer != null ? renderer.Kind : RendererKind.Standard;
        }
        set => _rendererKindOverride = value;
    }

    /// <summary>
    /// None / MSAA / TAA. Reads <see cref="StandardRenderPipelineAsset.Antialiasing"/> when an asset is assigned;
    /// tests may set this to override without Echo. Default None keeps the pixel floor unchanged.
    /// </summary>
    internal PipelineAntialiasingMode AntialiasingMode
    {
        get
        {
            if (_antialiasingOverride.HasValue)
                return _antialiasingOverride.Value;
            return Asset != null ? Asset.Antialiasing : PipelineAntialiasingMode.None;
        }
        set => _antialiasingOverride = value;
    }

    /// <summary>
    /// MSAA sample count when <see cref="AntialiasingMode"/> is MSAA; otherwise 1.
    /// </summary>
    internal int MsaaSampleCount
    {
        get
        {
            if (AntialiasingMode != PipelineAntialiasingMode.MSAA)
                return 1;
            int samples = _msaaSamplesOverride ?? (Asset != null ? Asset.MsaaSamples : 4);
            return StandardRenderPipelineAsset.SnapMsaaSamples(samples);
        }
        set => _msaaSamplesOverride = value;
    }

    /// <summary>
    /// Auto / Linear / Point / FSR / STP. Reads <see cref="StandardRenderPipelineAsset.UpscalingFilter"/> when an
    /// asset is assigned. STP injects the existing TAA history path.
    /// </summary>
    internal PipelineUpscalingFilter UpscalingFilter
    {
        get
        {
            if (_upscalingFilterOverride.HasValue)
                return _upscalingFilterOverride.Value;
            return Asset != null ? Asset.UpscalingFilter : PipelineUpscalingFilter.Auto;
        }
        set => _upscalingFilterOverride = value;
    }

    /// <summary>Keep destination alpha through post when HDR is on. Reads the pipeline asset.</summary>
    internal bool AllowPostProcessAlphaOutput => Asset != null && Asset.AllowPostProcessAlphaOutput;

    /// <summary>TAA mode or STP filter — both consume camera history.</summary>
    internal bool UsesTemporalUpscale
        => AntialiasingMode == PipelineAntialiasingMode.TAA
            || UpscalingFilter == PipelineUpscalingFilter.STP;

    /// <summary>Resolved filter: Auto becomes STP when temporal, otherwise Linear.</summary>
    internal PipelineUpscalingFilter GetEffectiveUpscalingFilter()
    {
        PipelineUpscalingFilter filter = UpscalingFilter;
        if (filter == PipelineUpscalingFilter.Auto)
            return UsesTemporalUpscale ? PipelineUpscalingFilter.STP : PipelineUpscalingFilter.Linear;
        return filter;
    }

    /// <summary>
    /// Always 1. MSAA used to be faked with a 2× internal scale (2× SSAA = 4× pixel-shading cost)
    /// that a downsampling blit resolved. The RHI now has real multisample render targets, so the
    /// camera renders at native resolution into a multisample target and resolves it — the sample
    /// buffers scale with the sample count, the shading cost does not. Kept as a method so callers
    /// and tests that asked for the stand-in scale keep compiling and observe the removal.
    /// </summary>
    internal float GetMsaaInternalScale() => 1f;

    /// <summary>
    /// Sample count actually used for this camera's color target, after clamping to what the
    /// device supports and excluding the configurations whose single-sample interop the RHI cannot
    /// serve. Returns 1 when MSAA is off or unusable, in which case the pipeline renders exactly as
    /// it did before.
    /// <para>
    /// MSAA is skipped when: the device reports no support for the requested count; the renderer is
    /// 2D or Deferred (both blit single-sample depth into the camera color target, which no API
    /// allows against a multisample attachment, and deferred MSAA additionally needs per-sample
    /// lighting); the clear flags are Depth/Nothing (they blit the previous camera's single-sample
    /// color in); the frame needs the editor depth copy (grid/gizmos without a prepass blit depth
    /// <em>out of</em> the camera target, equally illegal while multisampled); or an
    /// after-opaques image effect is active (SSAO/SSR/SSGI and friends sample SceneColor while the
    /// camera target is still the multisample one — the resolve only happens after transparents,
    /// so there is no single-sample copy for them to read).
    /// </para>
    /// </summary>
    internal int GetEffectiveMsaaSampleCount(CameraClearFlags clearFlags, bool needsEditorDepthCopy)
    {
        if (AntialiasingMode != PipelineAntialiasingMode.MSAA)
            return 1;
        if (RendererKind == RendererKind.Renderer2D || UsesDeferredShading)
            return 1;
        if (clearFlags is CameraClearFlags.Depth or CameraClearFlags.Nothing)
            return 1;
        if (needsEditorDepthCopy)
            return 1;
        if (_afterOpaqueEffects.Count > 0)
            return 1;

        int requested = MsaaSampleCount;
        if (requested <= 1)
            return 1;
        RHI.GraphicsDeviceCapabilities? caps = Graphics.Device?.Capabilities;
        return caps == null ? 1 : caps.ClampSampleCount(requested);
    }

    /// <summary>
    /// Project AA shader used when a camera has no explicit FXAA/SMAA/TAA effect.
    /// MSAA has no post shader. TAA uses <see cref="DefaultShader.TAA"/>.
    /// </summary>
    internal static DefaultShader? ResolveFallbackAntiAliasingShader(
        PipelineAntialiasingMode pipelineMode,
        QualitySettings.AntiAliasingMode quality,
        bool hasCameraAntiAliasing)
    {
        if (hasCameraAntiAliasing)
            return null;
        if (pipelineMode == PipelineAntialiasingMode.TAA)
            return DefaultShader.TAA;
        if (pipelineMode == PipelineAntialiasingMode.MSAA)
            return null;
        return quality switch
        {
            QualitySettings.AntiAliasingMode.FXAA => DefaultShader.FXAA,
            QualitySettings.AntiAliasingMode.SMAA => DefaultShader.SMAA,
            _ => null,
        };
    }

    /// <summary>Kind of the pipeline currently collecting / drawing. SpriteRenderer reads this.</summary>
    internal static RendererKind ActiveRendererKind { get; set; }

    /// <summary>Camera color / prepass handles. Tests inspect reuse without running a scene.
    /// Returns the most recently rendered camera's system.</summary>
    internal RTHandleSystem RTHandles => _rtHandles;

    // One allocation per camera/view lifetime (amortized warm-up); kept outside the [HotPath]
    // Internal_Render so PR0007 doesn't flag the factory.
    private RTHandleSystem ResolveRtHandles(Camera camera)
    {
        return _cameraRtHandles.GetValue(ResolveResourceOwner(camera), static _ => new RTHandleSystem());
    }

    private object ResolveResourceOwner(Camera camera)
    {
        if (camera.RenderViewOverride is { } view)
        {
            view.RegisterRenderResourceOwner(this);
            return view;
        }
        camera.RegisterRenderResourceOwner(this);
        return camera;
    }

    internal override void ReleaseCameraResources(Camera camera) => ReleaseViewResources(camera);

    internal override void ReleaseCameraViewResources(CameraRenderView view) => ReleaseViewResources(view);

    private void ReleaseViewResources(object owner)
    {
        if (_cameraRtHandles.TryGetValue(owner, out RTHandleSystem? handles))
        {
            _cameraRtHandles.Remove(owner);
            if (ReferenceEquals(_rtHandles, handles))
                _rtHandles = _fallbackRtHandles;
            handles.Dispose();
        }
        if (_cameraHistories.TryGetValue(owner, out CameraHistory? history))
        {
            _cameraHistories.Remove(owner);
            history.Dispose();
        }
    }

    /// <summary>Releases every per-camera RT handle system plus the pre-render fallback.</summary>
    internal void ReleaseAllRtHandles()
    {
        _fallbackRtHandles.ReleaseAll();
        foreach (KeyValuePair<object, RTHandleSystem> pair in _cameraRtHandles)
            pair.Value.ReleaseAll();
    }

    /// <summary>
    /// Persistent history textures for one camera/view, retired with that owner.
    /// </summary>
    internal CameraHistory GetHistory(Camera camera)
    {
        if (camera == null)
            throw new ArgumentNullException(nameof(camera));
        return _cameraHistories.GetValue(ResolveResourceOwner(camera), static _ => new CameraHistory());
    }

    /// <summary>
    /// Camera scale multiplied by <see cref="StandardRenderPipelineAsset.RenderScale"/> when an asset is assigned.
    /// With no asset this is exactly <see cref="Camera.RenderScale"/> (default pixels never change).
    /// </summary>
    internal float GetEffectiveRenderScale(Camera camera)
    {
        float cameraScale = camera != null ? camera.RenderScale : 1f;
        float scale = Asset == null
            ? cameraScale
            : Math.Clamp(Asset.RenderScale * cameraScale, 0.1f, 2f);
        // MSAA no longer inflates the render scale: the camera renders at native resolution into a
        // real multisample target (see GetEffectiveMsaaSampleCount) instead of the old 2x SSAA.
        return scale;
    }

    internal StandardRenderPipeline()
    {
        _rtHandles = _fallbackRtHandles;
        _builtInPasses =
        [
            new BuiltinForwardPass(RenderPassEvent.BeforeRendering, ExecuteSetup, "Setup"),
            new BuiltinForwardPass(RenderPassEvent.BeforeRenderingShadows, ExecuteShadows, "Shadows"),
            new BuiltinForwardPass(RenderPassEvent.BeforeRenderingOpaques, ExecuteColor, "ColorPass"),
            new BuiltinForwardPass(RenderPassEvent.AfterRenderingOpaques, ExecuteAfterOpaques, "AfterOpaques"),
            new BuiltinForwardPass(RenderPassEvent.BeforeRenderingTransparents, ExecuteTransparents, "Transparents"),
            new BuiltinForwardPass(RenderPassEvent.BeforeRenderingPostProcessing, ExecutePostProcess, "PostProcess"),
            new BuiltinForwardPass(RenderPassEvent.AfterRendering, ExecuteFinal, "Final"),
        ];
        _copyColorPass = new BuiltinForwardPass(RenderPassEvent.AfterRenderingOpaques, ExecuteCopyColor, "CopyColor");
        _copyDepthPass = new BuiltinForwardPass(RenderPassEvent.AfterRenderingOpaques, ExecuteCopyDepth, "CopyDepth");
        _gbufferPass = new BuiltinForwardPass(RenderPassEvent.BeforeRenderingOpaques, ExecuteGBuffer, "GBufferPass");
        _deferredLightingPass = new BuiltinForwardPass(RenderPassEvent.AfterRenderingGbuffer, ExecuteDeferredLighting, "DeferredLighting");
        _frameContext.Renderables = _frameRenderables;
        _frameContext.Lights = _frameLights;
    }

    /// <summary>
    /// Registers a game/package-owned feature that enqueues extra passes for every camera.
    /// Adding the same instance twice is a no-op.
    /// </summary>
    public void AddRendererFeature(RendererFeature feature)
    {
        if (feature == null)
            throw new System.ArgumentNullException(nameof(feature));
        if (_rendererFeatures.Contains(feature))
            return;
        _rendererFeatures.Add(feature);
        if (_rendererFeaturesCreated)
            feature.Create();
    }

    /// <summary>Unregisters a feature added with <see cref="AddRendererFeature"/>.</summary>
    public bool RemoveRendererFeature(RendererFeature feature)
    {
        if (feature == null)
            return false;
        _adoptedSerializedFeatures.Remove(feature);
        return _rendererFeatures.Remove(feature);
    }

    /// <summary>Returns the first registered feature of type <typeparamref name="T"/>, or null.</summary>
    public T? GetRendererFeature<T>() where T : RendererFeature
    {
        for (int i = 0; i < _rendererFeatures.Count; i++)
            if (_rendererFeatures[i] is T typed)
                return typed;
        return null;
    }

    public int RendererFeatureCount => _rendererFeatures.Count;

    /// <summary>Enabled and disabled Features (code-registered + adopted from
    /// <see cref="StandardRenderData.RendererFeatures"/>); the variant stripper reads this too.</summary>
    public IReadOnlyList<RendererFeature> RendererFeatures => _rendererFeatures;

    // Features adopted from the serialized renderer asset; re-synced when the asset list changes.
    private readonly List<RendererFeature> _adoptedSerializedFeatures = new();

    private void SyncSerializedRendererFeatures()
    {
        StandardRenderData? data = Asset != null ? Asset.Renderer.Res : null;
        List<RendererFeature>? serialized = data?.RendererFeatures;
        // Drop adopted features the asset no longer lists.
        for (int i = _adoptedSerializedFeatures.Count - 1; i >= 0; i--)
        {
            RendererFeature adopted = _adoptedSerializedFeatures[i];
            if (serialized == null || !serialized.Contains(adopted))
            {
                _adoptedSerializedFeatures.RemoveAt(i);
                _rendererFeatures.Remove(adopted);
            }
        }
        if (serialized == null)
            return;
        for (int i = 0; i < serialized.Count; i++)
        {
            RendererFeature? feature = serialized[i];
            if (feature == null || _rendererFeatures.Contains(feature))
                continue;
            AddRendererFeature(feature);
            _adoptedSerializedFeatures.Add(feature);
        }
    }

    /// <summary>Built-in pass events in enqueue order for the current renderer.</summary>
    internal RenderPassEvent[] GetBuiltInPassEvents()
    {
        if (RendererKind == RendererKind.Renderer2D)
        {
            var twoD = new RenderPassEvent[_builtInPasses.Length];
            for (int i = 0; i < _builtInPasses.Length; i++)
                twoD[i] = _builtInPasses[i].Event;
            return twoD;
        }

        if (UsesDeferredShading)
        {
            return
            [
                RenderPassEvent.BeforeRendering,
                RenderPassEvent.BeforeRenderingShadows,
                RenderPassEvent.BeforeRenderingOpaques,
                RenderPassEvent.AfterRenderingGbuffer,
                RenderPassEvent.AfterRenderingOpaques,
                RenderPassEvent.BeforeRenderingTransparents,
                RenderPassEvent.BeforeRenderingPostProcessing,
                RenderPassEvent.AfterRendering,
            ];
        }

        var events = new RenderPassEvent[_builtInPasses.Length];
        for (int i = 0; i < _builtInPasses.Length; i++)
            events[i] = _builtInPasses[i].Event;
        return events;
    }

    /// <summary>Overlay cameras are skipped on Deferred and DeferredPlus (camera stacking disabled).</summary>
    internal bool ShouldRenderCamera(Camera camera)
        => camera.RenderType != CameraRenderType.Overlay || !UsesDeferredShading;

    /// <summary>Get (or create) the light system bound to a scene. Creating one is cheap (no
    /// GPU allocation until the first <see cref="SceneLightSystem.Reconcile"/>).</summary>
    internal static SceneLightSystem GetOrCreateLightSystem(Scene scene)
    {
        if (scene == null) throw new ArgumentNullException(nameof(scene));
        return scene.GetOrCreateLightSystem();
    }


    /// <summary>Flat white Unlit, used to stamp the selected objects' silhouette into the outline mask.</summary>
    private static Material SelectionMaskMaterial
    {
        get
        {
            if (s_selectionMaskMaterial != null) return s_selectionMaskMaterial;
            var material = new Material(Shader.LoadDefault(DefaultShader.Unlit)) { Name = "Selection Mask (Debug)" };
            material.SetColor("_MainColor", Color.White);
            s_selectionMaskMaterial = material;
            return material;
        }
    }

    /// <summary>Screen-space composite that turns the silhouette mask into an outline ring.</summary>
    private static Material SelectionOutlineMaterial
    {
        get
        {
            if (s_selectionOutlineMaterial != null) return s_selectionOutlineMaterial;
            s_selectionOutlineMaterial = new Material(Shader.LoadDefault(DefaultShader.SelectionOutline))
            {
                Name = "Selection Outline (Debug)",
            };
            return s_selectionOutlineMaterial;
        }
    }

    /// <summary>
    /// Rings the selected objects (and their children) with the orange selection outline:
    /// their silhouette is stamped into a temporary mask through the material override channel, then a
    /// full-screen composite draws the mask's edge over the scene color. Costs nothing when nothing is
    /// selected, so the player path never pays for it.
    /// </summary>
    private void RenderSelectionOutline(ScriptableRenderContext ctx)
    {
        if (!ctx.RenderingData.DisplayGizmos)
            return;
        var targets = ctx.RenderingData.SelectionOutlineTargets;
        RenderTexture? colorRT = ctx.ColorRT;
        if (targets == null || targets.Count == 0 || colorRT == null || !colorRT.IsValid())
            return;

        _selectionRenderables.Clear();
        _selectionMatchedOwners.Clear();
        List<IRenderable> all = ctx.Renderables;
        if (targets.Count == 1)
        {
            GameObject singleTarget = targets[0];
            for (int i = 0; i < all.Count; i++)
            {
                GameObject? owner = all[i].GetOwner();
                if (IsSelectedSingle(singleTarget, owner))
                {
                    _selectionRenderables.Add(all[i]);
                    if (owner != null) _selectionMatchedOwners.Add(owner);
                }
            }
        }
        else
        {
            _selectionTargetSet.Clear();
            for (int i = 0; i < targets.Count; i++)
                _selectionTargetSet.Add(targets[i]);
            for (int i = 0; i < all.Count; i++)
            {
                GameObject? owner = all[i].GetOwner();
                if (IsSelectedSet(_selectionTargetSet, owner))
                {
                    _selectionRenderables.Add(all[i]);
                    if (owner != null) _selectionMatchedOwners.Add(owner);
                }
            }
        }
        // Static objects merged into multi-instance StaticBatch proxies have GetOwner() == null;
        // collect their individual cached static proxies directly for selection outlining.
        Scene? outlineScene = ctx.Camera.RenderScene;
        if (outlineScene != null)
        {
            for (int i = 0; i < targets.Count; i++)
                CollectBatchedOutlineRenderers(outlineScene, targets[i]);
        }
        if (_selectionRenderables.Count == 0)
            return;

        // SelectionMaskMaterial uses Unlit (ZTest LEqual / ZWrite On), so D3D12 PSO validation
        // requires a depth attachment on the temporary mask RT.
        var mask = RenderTexture.GetTemporaryRT(colorRT.Width, colorRT.Height, true, [TextureImageFormat.Color4b]);
        var cmd = Graphics.GetCommandBuffer("SelectionOutline");

        cmd.SetRenderTarget(mask.frameBuffer);
        cmd.SetViewport(0, 0, (uint)mask.Width, (uint)mask.Height);
        cmd.ClearRenderTarget(ClearFlags.Color | ClearFlags.Depth, Color.Black);
        DrawRenderables(cmd, _selectionRenderables, "RenderOrder", "Opaque",
            new ViewerData(ctx.Snapshot), null, false, null, overrideMaterial: SelectionMaskMaterial);

        Material composite = SelectionOutlineMaterial;

        cmd.SetRenderTarget(colorRT.frameBuffer);
        cmd.SetViewport(0, 0, (uint)colorRT.Width, (uint)colorRT.Height);
        if (DebugShowSelectionMask)
            cmd.Blit(mask, colorRT);           // bisect: raw mask straight to screen
        else
            cmd.Blit(mask, colorRT, composite, 0);

        Graphics.Submit(cmd);
        RenderTexture.ReleaseTemporaryRT(mask);
    }

    /// <summary>True when <paramref name="go"/> is <paramref name="target"/> or a descendant of it.</summary>
    private static bool IsSelectedSingle(GameObject target, GameObject? go)
    {
        for (GameObject? cursor = go; cursor != null; cursor = cursor.Parent)
        {
            if (ReferenceEquals(target, cursor))
                return true;
        }
        return false;
    }

    /// <summary>True when <paramref name="go"/> is in <paramref name="targets"/> or a descendant of one.</summary>
    private static bool IsSelectedSet(HashSet<GameObject> targets, GameObject? go)
    {
        for (GameObject? cursor = go; cursor != null; cursor = cursor.Parent)
        {
            if (targets.Contains(cursor))
                return true;
        }
        return false;
    }

    private void CollectBatchedOutlineRenderers(Scene scene, GameObject go)
    {
        if (go == null || go.IsDisposed || !go.EnabledInHierarchy)
            return;
        if (go.IsStatic && !_selectionMatchedOwners.Contains(go))
        {
            MeshRenderer? mr = go.GetComponent<MeshRenderer>();
            if (mr != null && !mr._lodHidden && mr.EnabledInHierarchy && scene.IsStaticRendererBatched(mr))
            {
                mr.TryCollectStatic(_selectionRenderables);
                _selectionMatchedOwners.Add(go);
            }
        }
        var children = go.Children;
        for (int i = 0; i < children.Count; i++)
            CollectBatchedOutlineRenderers(scene, children[i]);
    }

    /// <summary>
    /// The material every renderable draws with in the Overdraw view: an Unlit constant color,
    /// one step of the ramp per fragment layer once <see cref="CommandBuffer.ForceAdditiveNoDepth"/>
    /// makes the blending additive. Built on the built-in Unlit shader, which ships both GLSL and
    /// Slang programs, so the view works on every backend that can rasterize.
    /// </summary>
    private static Material OverdrawMaterial
    {
        get
        {
            if (s_overdrawMaterial != null) return s_overdrawMaterial;
            var shader = Shader.LoadDefault(DefaultShader.Unlit);
            var material = new Material(shader) { Name = "Overdraw (Debug)" };
            // ~8 layers to saturate: dark enough to read a single layer, bright where geometry stacks.
            material.SetColor("_MainColor", new Color(0.14f, 0.06f, 0.03f, 1f));
            s_overdrawMaterial = material;
            return material;
        }
    }

    /// <summary>Dark, translucent wire edges for the editor's shaded-wireframe overlay.</summary>
    private static Material ShadedWireframeMaterial
    {
        get
        {
            if (s_shadedWireframeMaterial != null) return s_shadedWireframeMaterial;
            var material = new Material(Shader.LoadDefault(DefaultShader.Unlit))
                { Name = "Shaded Wireframe (Editor)" };
            material.SetColor("_MainColor", new Color(0.08f, 0.08f, 0.08f, 0.82f));
            s_shadedWireframeMaterial = material;
            return material;
        }
    }

    #endregion

    #region Resource Management

    private static void ValidateDefaults()
    {
        using var scope = s_defaultsMarker.Auto();
        // Pre-compute and upload BRDF integration LUT for PBR
        BRDFLutGenerator.UploadGlobal();
        ReflectionProbeManager.Instance.PrepareAndUpload(Float3.Zero);
        LightCookieManager.Instance.UploadDefaults();
    }

    internal static void DisposeDefaultResources()
    {
        Default.DisposeQualityEffects();
        Default.ReleaseAllRtHandles();
        if (s_skyDome != null)
            s_skyDome.Dispose();
        if (s_skybox != null)
            s_skybox.Dispose();
        if (s_gradientSkybox != null)
            s_gradientSkybox.Dispose();
        if (s_gizmo != null)
            s_gizmo.Dispose();
        if (s_iconMaterial != null)
            s_iconMaterial.Dispose();
        if (s_overdrawMaterial != null)
            s_overdrawMaterial.Dispose();
        if (s_shadedWireframeMaterial != null)
            s_shadedWireframeMaterial.Dispose();
        if (s_selectionMaskMaterial != null)
            s_selectionMaskMaterial.Dispose();
        if (s_selectionOutlineMaterial != null)
            s_selectionOutlineMaterial.Dispose();
        if (s_iconQuad != null)
            s_iconQuad.Dispose();
        if (s_gridMesh != null)
            s_gridMesh.Dispose();
        if (s_gridMaterial != null)
            s_gridMaterial.Dispose();

        s_skyDome = null!;
        s_skybox = null!;
        s_gradientSkybox = null!;
        s_gizmo = null!;
        s_iconMaterial = null;
        s_overdrawMaterial = null;
        s_shadedWireframeMaterial = null;
        s_selectionMaskMaterial = null;
        s_selectionOutlineMaterial = null;
        s_iconQuad = null;
        s_gridMesh = null!;
        s_gridMaterial = null!;
        if (s_deferredLighting != null)
            s_deferredLighting.Dispose();
        s_deferredLighting = null;
        s_cameraMotion?.Dispose();
        s_cameraMotion = null;
        Renderer2D.DisposeResources();
        GiProbeVolume.Reset();
        ReflectionProbeManager.Instance.ResetForTests();
        LightCookieManager.Instance.ResetForTests();
        DecalSystem.Instance.ResetForTests();
        Light2DSystem.Instance.ResetForTests();
        ShadowCaster2DSystem.Instance.ResetForTests();
        ScreenSpaceDecalPass.DisposeResources();
        ScreenSpaceShadowsRendererFeature.DisposeResources();
    }

    #endregion

    #region Main Rendering

    private static readonly Profiling.ProfilerMarker s_defaultsMarker = new(Profiling.ProfilerCategory.Render, "Camera defaults");
    private static readonly Profiling.ProfilerMarker s_overlayMarker = new(Profiling.ProfilerCategory.Gui, "Overlay canvas rebuild");
    private static readonly Profiling.ProfilerMarker s_renderCameraMarker = new(Profiling.ProfilerCategory.Render, "Render Camera");
    private static readonly Profiling.ProfilerMarker s_shadowsMarker = new(Profiling.ProfilerCategory.Lighting, "Shadows");
    private static readonly Profiling.ProfilerMarker s_colorPassMarker = new(Profiling.ProfilerCategory.Render, "Opaque + Color");
    private static readonly Profiling.ProfilerMarker s_transparentsMarker = new(Profiling.ProfilerCategory.Render, "Transparents");
    private static string? s_lastWireframeUnsupportedBackendWarning;

    internal override void Render(Camera camera, in RenderingData data)
    {
        if (!ShouldRenderCamera(camera))
            return;

        RenderingData effectiveData = data;
        effectiveData.DisableGlobalIllumination |= !StandardAdditionalCameraData.ShouldRenderGlobalIllumination(camera);
        bool requestsWireframe = effectiveData.DebugView is DebugViewMode.Wireframe or DebugViewMode.ShadedWireframe;
        if (requestsWireframe && Graphics.Device?.Capabilities.SupportsWireframeRasterization != true)
        {
            string backend = Graphics.Device?.Capabilities.BackendName ?? "No graphics device";
            if (!string.Equals(s_lastWireframeUnsupportedBackendWarning, backend, StringComparison.Ordinal))
            {
                string capability = backend.StartsWith("Vulkan", StringComparison.Ordinal)
                    ? "Vulkan fillModeNonSolid is unavailable."
                    : $"{backend} does not support wireframe rasterization.";
                Debug.LogWarning($"[SceneView] Wireframe draw mode is unavailable: {capability} Rendering Shaded instead.");
                s_lastWireframeUnsupportedBackendWarning = backend;
            }
            // Unsupported polygon mode must never masquerade as a working wireframe view.
            effectiveData.DebugView = DebugViewMode.Shaded;
        }
        else
        {
            s_lastWireframeUnsupportedBackendWarning = null;
        }

        using var renderScope = s_renderCameraMarker.Auto();
        ValidateDefaults();

        // Main rendering with correct order of operations. The OpenGL command executor
        // keeps its own GL state mirror and skips redundant binds, so we no
        // longer need a per-render "reset to defaults" call here the first state
        // change in the pipeline's CBs picks up wherever GL is.
        Internal_Render(camera, effectiveData);

        PropertyState.ClearGlobals();

        base.Render(camera, in effectiveData);
    }

    /// <summary>
    /// Classifies expensive screen-space / realtime-GI passes that are skipped in
    /// <see cref="QualitySettings.QualityTier.Preview"/> while lightweight color-pipeline effects
    /// (Tonemapping, ColorGrading LUT, Bloom, ScreenEffects, AA) continue to run.
    /// </summary>
    internal static bool IsHeavyScreenSpaceEffect(ImageEffect effect)
        => effect is GTAOEffect
            or ScreenSpaceReflectionEffect
            or ScreenSpaceGlobalIlluminationEffect
            or SurfaceCacheGlobalIlluminationEffect
            or BokehDepthOfFieldEffect
            or MotionBlurEffect;

    private void GatherImageEffects(Camera camera, in RenderingData data = default)
    {
        _afterOpaqueEffects.Clear();
        _postProcessEffects.Clear();
        _allEffects.Clear();
        _requiredFeatures = RenderFeatureRequirements.None;
        _realtimeGiActive = false;
        _giCaptureActive = false;
        _activeSurfaceCacheEffect = null;

        StandardAdditionalCameraData? cameraData = StandardAdditionalCameraData.Find(camera);
        if (cameraData != null && cameraData.RequiresDepthTexture)
            _requiredFeatures |= RenderFeatureRequirements.Depth;

        if (!QualitySettings.ImageEffectsEnabled)
        {
            int skipped = 0;
            foreach (ImageEffect effect in camera.Effects)
            {
                if (effect != null && effect.Enabled)
                    skipped++;
            }
            RenderStats.RecordImageEffectsSkipped(skipped);
            return;
        }

        bool allowHeavyEffects = QualitySettings.HeavyImageEffectsEnabled;
        bool allowPost = !data.DisablePostProcessing;
        bool allowGi = allowHeavyEffects && !data.DisableGlobalIllumination;
        bool renderPost = allowPost && StandardAdditionalCameraData.ShouldRenderPostProcessing(camera);
        int skippedHeavy = 0;
        bool hasCameraAntiAliasing = false;
        bool hasBloom = false;
        bool hasTonemap = false;
        bool hasDof = false;
        bool hasMotionBlur = false;
        bool hasCinematic = false;
        bool hasSsgi = false;
        bool featureGtao = TryGetEnabledFeature(out GTAORendererFeature gtaoFeature) && allowHeavyEffects && allowPost;
        bool featureSsr = TryGetEnabledFeature(out ScreenSpaceReflectionRendererFeature ssrFeature) && allowHeavyEffects && allowPost;
        bool featureSsgi = TryGetEnabledFeature(out ScreenSpaceGlobalIlluminationRendererFeature ssgiFeature) && allowHeavyEffects && allowGi;
        GlobalIlluminationVolumeComponent giVolume = VolumeManager.Instance.Get<GlobalIlluminationVolumeComponent>();
        bool wantsSceneSurfaceCache = allowGi
            && camera.RenderScene?.Gi.Enable == true
            && camera.RenderScene.Gi.Method == GiMethod.SurfaceCache;
        bool wantsSurfaceCache = allowGi && (wantsSceneSurfaceCache || giVolume.WantsSurfaceCacheEffect);
        foreach (ImageEffect effect in camera.Effects)
        {
            if (effect == null || !effect.Enabled) continue;
            if (!allowHeavyEffects && IsHeavyScreenSpaceEffect(effect))
            {
                skippedHeavy++;
                continue;
            }
            bool isGiEffect = effect is ScreenSpaceGlobalIlluminationEffect or SurfaceCacheGlobalIlluminationEffect;
            if (isGiEffect && !allowGi) continue;
            if (!isGiEffect && effect.Stage == RenderStage.AfterOpaques && !allowPost) continue;
            // Feature owns the same ImageEffect type — skip the camera copy so it is not applied twice.
            if (featureGtao && effect is GTAOEffect) continue;
            if (featureSsr && effect is ScreenSpaceReflectionEffect) continue;
            if (featureSsgi && !wantsSurfaceCache && effect is ScreenSpaceGlobalIlluminationEffect) continue;
            if (effect.Stage == RenderStage.PostProcess && !renderPost)
                continue;
            if (effect is FXAAEffect or SMAAEffect or TAAEffect)
                hasCameraAntiAliasing = true;
            if (effect is BloomEffect) hasBloom = true;
            if (effect is TonemapperEffect) hasTonemap = true;
            if (effect is BokehDepthOfFieldEffect) hasDof = true;
            if (effect is MotionBlurEffect) hasMotionBlur = true;
            if (effect is CinematicEffects) hasCinematic = true;
            if (effect is ScreenSpaceGlobalIlluminationEffect) hasSsgi = true;
            switch (effect.Stage)
            {
                case RenderStage.AfterOpaques:
                    _afterOpaqueEffects.Add(effect);
                    _allEffects.Add(effect);
                    break;
                case RenderStage.PostProcess:
                    _postProcessEffects.Add(effect);
                    _allEffects.Add(effect);
                    break;
            }
        }

        CollectSourcedImageEffects(camera, _sourcedEffects);
        for (int i = 0; i < _sourcedEffects.Count; i++)
        {
            ImageEffect effect = _sourcedEffects[i];
            if (effect == null || !effect.Enabled) continue;
            if (!allowHeavyEffects && IsHeavyScreenSpaceEffect(effect))
            {
                skippedHeavy++;
                continue;
            }
            bool isGiEffect = effect is ScreenSpaceGlobalIlluminationEffect or SurfaceCacheGlobalIlluminationEffect;
            if (isGiEffect && !allowGi) continue;
            if (!isGiEffect && effect.Stage == RenderStage.AfterOpaques && !allowPost) continue;
            if (featureGtao && effect is GTAOEffect) continue;
            if (featureSsr && effect is ScreenSpaceReflectionEffect) continue;
            if (featureSsgi && !wantsSurfaceCache && effect is ScreenSpaceGlobalIlluminationEffect) continue;
            if (effect.Stage == RenderStage.PostProcess && !renderPost)
                continue;
            if (effect is FXAAEffect or SMAAEffect or TAAEffect)
            {
                if (hasCameraAntiAliasing) continue;
                hasCameraAntiAliasing = true;
            }
            if (effect is BloomEffect)
            {
                if (hasBloom) continue;
                hasBloom = true;
            }
            if (effect is TonemapperEffect)
            {
                if (hasTonemap) continue;
                hasTonemap = true;
            }
            if (effect is BokehDepthOfFieldEffect)
            {
                if (hasDof) continue;
                hasDof = true;
            }
            if (effect is MotionBlurEffect)
            {
                if (hasMotionBlur) continue;
                hasMotionBlur = true;
            }
            if (effect is CinematicEffects)
            {
                if (hasCinematic) continue;
                hasCinematic = true;
            }
            if (effect is ScreenSpaceGlobalIlluminationEffect) hasSsgi = true;
            switch (effect.Stage)
            {
                case RenderStage.AfterOpaques:
                    _afterOpaqueEffects.Add(effect);
                    _allEffects.Add(effect);
                    break;
                case RenderStage.PostProcess:
                    _postProcessEffects.Add(effect);
                    _allEffects.Add(effect);
                    break;
            }
        }

        if (renderPost && !hasCameraAntiAliasing && cameraData != null
            && cameraData.Antialiasing != CameraAntialiasing.None)
        {
            hasCameraAntiAliasing = true;
            switch (cameraData.Antialiasing)
            {
                case CameraAntialiasing.FXAA:
                    _qualityFxaa ??= new FXAAEffect();
                    _postProcessEffects.Add(_qualityFxaa);
                    _allEffects.Add(_qualityFxaa);
                    break;
                case CameraAntialiasing.SMAA:
                    _qualitySmaa ??= new SMAAEffect();
                    _postProcessEffects.Add(_qualitySmaa);
                    _allEffects.Add(_qualitySmaa);
                    break;
                case CameraAntialiasing.TAA:
                    if (camera.RenderType == CameraRenderType.Base)
                    {
                        TAAEffect taa = GetPipelineTaa(camera);
                        _postProcessEffects.Add(taa);
                        _allEffects.Add(taa);
                    }
                    break;
            }
        }

        if (featureGtao)
        {
            _afterOpaqueEffects.Add(gtaoFeature.Effect);
            _allEffects.Add(gtaoFeature.Effect);
        }

        if (featureSsr)
        {
            _afterOpaqueEffects.Add(ssrFeature.Effect);
            _allEffects.Add(ssrFeature.Effect);
        }

        if (featureSsgi && !wantsSurfaceCache)
        {
            _afterOpaqueEffects.Add(ssgiFeature.Effect);
            _allEffects.Add(ssgiFeature.Effect);
        }

        // Volume-driven realtime GI: a global/blendable Volume OR the scene-level Gi params
        // (EnvironmentPanel) enables SSGI without a camera effect or renderer feature
        // (Bloom's EnqueueVolumeDrivenEffect pattern, AfterOpaques).
        bool wantsSceneGi = allowGi
            && camera.RenderScene?.Gi.Enable == true
            && camera.RenderScene.Gi.Method == GiMethod.ScreenSpace;
        EnqueueVolumeDrivenEffect(hasSsgi || (featureSsgi && !wantsSurfaceCache),
            allowGi && (wantsSceneGi || giVolume.WantsEffect),
            ref _volumeSsgi, RenderStage.AfterOpaques);
        bool hasSurfaceCacheEffect = false;
        for (int i = 0; i < _afterOpaqueEffects.Count; i++)
        {
            if (_afterOpaqueEffects[i] is SurfaceCacheGlobalIlluminationEffect)
            {
                hasSurfaceCacheEffect = true;
                break;
            }
        }
        EnqueueVolumeDrivenEffect(hasSurfaceCacheEffect, wantsSurfaceCache,
            ref _volumeSurfaceCache, RenderStage.AfterOpaques);

        if (renderPost)
        {
            EnqueueVolumeDrivenEffect(hasBloom, VolumeManager.Instance.Get<BloomVolumeComponent>().WantsEffect,
                ref _volumeBloom, RenderStage.PostProcess);
            EnqueueVolumeDrivenEffect(hasTonemap, VolumeManager.Instance.Get<TonemapVolumeComponent>().WantsEffect,
                ref _volumeTonemap, RenderStage.PostProcess);
            EnqueueVolumeDrivenEffect(hasDof, allowHeavyEffects && VolumeManager.Instance.Get<DepthOfFieldVolumeComponent>().WantsEffect,
                ref _volumeDof, RenderStage.PostProcess);
            EnqueueVolumeDrivenEffect(hasMotionBlur, allowHeavyEffects && VolumeManager.Instance.Get<MotionBlurVolumeComponent>().WantsEffect,
                ref _volumeMotionBlur, RenderStage.PostProcess);
            bool wantsCinematic = VolumeManager.Instance.Get<VignetteVolumeComponent>().WantsEffect
                || VolumeManager.Instance.Get<ColorAdjustmentsVolumeComponent>().WantsEffect;
            EnqueueVolumeDrivenEffect(hasCinematic, wantsCinematic, ref _volumeCinematic, RenderStage.PostProcess);

            // E1.7: LUT grading runs after the tonemapper (jws2 CalculateColorGrading order), then
            // the combat screen effects (radial blur / flash / dark / gray / letterbox).
            bool hasColorLut = false;
            bool hasScreenEffects = false;
            for (int i = 0; i < _postProcessEffects.Count; i++)
            {
                if (_postProcessEffects[i] is ColorGradingLutEffect) hasColorLut = true;
                else if (_postProcessEffects[i] is ScreenEffectsEffect) hasScreenEffects = true;
            }
            EnqueueVolumeDrivenEffect(hasColorLut, VolumeManager.Instance.Get<ColorGradingLutVolumeComponent>().WantsEffect,
                ref _volumeColorLut, RenderStage.PostProcess);
            bool wantsScreenEffects = VolumeManager.Instance.Get<RadialBlurVolumeComponent>().WantsEffect
                || VolumeManager.Instance.Get<ScreenFadeVolumeComponent>().WantsEffect
                || VolumeManager.Instance.Get<CameraFilterVolumeComponent>().WantsEffect;
            EnqueueVolumeDrivenEffect(hasScreenEffects, wantsScreenEffects, ref _volumeScreenEffects, RenderStage.PostProcess);
        }

        // Pipeline AA / STP fills cameras that did not opt into a camera-specific effect.
        // TAA and STP are per-camera (history must not be shared). Overlay cameras skip both.
        if (renderPost && !hasCameraAntiAliasing)
        {
            if (UsesTemporalUpscale
                && camera.RenderType == CameraRenderType.Base)
            {
                TAAEffect taa = GetPipelineTaa(camera);
                _postProcessEffects.Add(taa);
                _allEffects.Add(taa);
            }
            else if (AntialiasingMode == PipelineAntialiasingMode.None)
            {
                switch (QualitySettings.AntiAliasing)
                {
                    case QualitySettings.AntiAliasingMode.FXAA:
                        _qualityFxaa ??= new FXAAEffect();
                        _postProcessEffects.Add(_qualityFxaa);
                        _allEffects.Add(_qualityFxaa);
                        break;
                    case QualitySettings.AntiAliasingMode.SMAA:
                        _qualitySmaa ??= new SMAAEffect();
                        _postProcessEffects.Add(_qualitySmaa);
                        _allEffects.Add(_qualitySmaa);
                        break;
                }
            }
        }

        if (skippedHeavy > 0)
            RenderStats.RecordImageEffectsSkipped(skippedHeavy);

        for (int i = 0; i < _allEffects.Count; i++)
            _requiredFeatures |= _allEffects[i].Requirements;

        // Realtime GI active this camera:
        // - _realtimeGiActive tells GiProbeVolume / LightmapBinding that realtime GI is active.
        // - _giCaptureActive controls the full-scene GiAlbedo geometry pass: only needed for SSGI
        //   or SurfaceCache debug views (DebugView != 0). Normal Forward SurfaceCache resolves
        //   1/4-res irradiance pre-opaque and modulates inline in lit shaders.
        for (int i = 0; i < _afterOpaqueEffects.Count; i++)
        {
            ImageEffect effect = _afterOpaqueEffects[i];
            if (effect is ScreenSpaceGlobalIlluminationEffect)
            {
                _realtimeGiActive = true;
                _giCaptureActive = true;
            }
            else if (effect is SurfaceCacheGlobalIlluminationEffect surfaceCacheEffect)
            {
                _realtimeGiActive = true;
                _activeSurfaceCacheEffect = surfaceCacheEffect;
                if (SurfaceCacheGlobalIlluminationEffect.ResolveDebugView(camera) != 0)
                    _giCaptureActive = true;
            }
        }
    }

    private void CollectSourcedImageEffects(Camera camera, List<ImageEffect> destination)
    {
        destination.Clear();
        if (camera.GameObject == null)
            return;

        camera.GameObject.GetComponents(_cameraBehaviours);
        for (int i = 0; i < _cameraBehaviours.Count; i++)
        {
            MonoBehaviour behaviour = _cameraBehaviours[i];
            if (behaviour == null || !behaviour.Enabled)
                continue;
            if (behaviour is not ICameraImageEffectSource source)
                continue;
            source.Prepare(camera);
            source.CollectImageEffects(destination);
        }
        // Scratch only: retaining the last camera's components pinned scene objects (and, for a
        // user-script camera behaviour, the collectible script context) on the pipeline singleton.
        _cameraBehaviours.Clear();
    }

    private void EnqueueVolumeDrivenEffect<T>(bool cameraAlreadyHas, bool wants, ref T? instance, RenderStage stage)
        where T : ImageEffect, new()
    {
        if (cameraAlreadyHas || !wants)
            return;
        instance ??= new T();
        if (stage == RenderStage.AfterOpaques)
            _afterOpaqueEffects.Add(instance);
        else
            _postProcessEffects.Add(instance);
        _allEffects.Add(instance);
    }

    private TAAEffect GetPipelineTaa(Camera camera)
    {
        int id = camera.InstanceID;
        if (_pipelineTaa != null && _pipelineTaaCameraId != id)
        {
            _pipelineTaa.OnDisable();
            _pipelineTaa = null;
        }

        _pipelineTaa ??= new TAAEffect();
        _pipelineTaaCameraId = id;
        return _pipelineTaa;
    }

    private void ConfigurePipelineTaaUpscale(Camera camera)
    {
        if (_pipelineTaa == null)
            return;
        _pipelineTaa.UpscaleWidth = (int)camera.PixelRectWidth;
        _pipelineTaa.UpscaleHeight = (int)camera.PixelRectHeight;
    }

    private void DisposeQualityEffects()
    {
        _qualityFxaa?.OnDisable();
        _qualitySmaa?.OnDisable();
        _pipelineTaa?.OnDisable();
        _volumeBloom?.OnDisable();
        _volumeTonemap?.OnDisable();
        _volumeDof?.OnDisable();
        _volumeMotionBlur?.OnDisable();
        _volumeCinematic?.OnDisable();
        _volumeColorLut?.OnDisable();
        _volumeScreenEffects?.OnDisable();
        _volumeSsgi?.OnDisable();
        _volumeSurfaceCache?.OnDisable();
        _qualityFxaa = null;
        _qualitySmaa = null;
        _pipelineTaa = null;
        _pipelineTaaCameraId = 0;
        _volumeBloom = null;
        _volumeTonemap = null;
        _volumeDof = null;
        _volumeMotionBlur = null;
        _volumeCinematic = null;
        _volumeColorLut = null;
        _volumeScreenEffects = null;
        _volumeSsgi = null;
        _volumeSurfaceCache = null;
        DisposeRendererFeatureEffects();
    }

    private void DisposeRendererFeatureEffects()
    {
        for (int i = 0; i < _rendererFeatures.Count; i++)
        {
            if (_rendererFeatures[i] is GTAORendererFeature gtao)
                gtao.Effect.OnDisable();
            else if (_rendererFeatures[i] is ScreenSpaceReflectionRendererFeature ssr)
                ssr.Effect.OnDisable();
            else if (_rendererFeatures[i] is ScreenSpaceGlobalIlluminationRendererFeature ssgi)
                ssgi.Effect.OnDisable();
            else if (_rendererFeatures[i] is ScreenSpaceShadowsRendererFeature ssShadows)
                ssShadows.ReleaseTransient();
        }
    }

    private bool TryGetEnabledFeature<T>(out T feature) where T : RendererFeature
    {
        for (int i = 0; i < _rendererFeatures.Count; i++)
        {
            if (_rendererFeatures[i] is T typed && typed.Enabled)
            {
                feature = typed;
                return true;
            }
        }

        feature = null!;
        return false;
    }

    private void ExecuteImageEffects(RenderContext context, List<ImageEffect> effects)
    {
        if (effects == null || effects.Count == 0)
            return;

        foreach (var effect in effects)
        {
            try { effect.OnRenderEffect(context); }
            catch (Exception ex) { LogEffectSkipped(effect, "OnRenderEffect", ex); }
            RenderStats.AddImageEffect();
        }
    }

    // A broken image effect (bad shader or variant, disposed RT, divide by zero on a zero size viewport,
    // or a bug in a user ImageEffect) must never take down the whole frame. Skip it and log it.
    private static void LogEffectSkipped(ImageEffect effect, string stage, Exception ex)
        => Debug.LogError($"[ImageEffect] {effect.GetType().Name}.{stage} threw and was skipped: {ex}");

    #endregion

    #region Scene Rendering

    [HotPath]
    private void Internal_Render(Camera camera, in RenderingData data)
    {
        // Pass list follows existing CommandBuffer submit boundaries so pixels stay identical.
        // Stacked Overlay cameras share their Base camera's RTHandleSystem so Base color is preserved.
        Camera rtOwnerCamera = data.StackShareColor && data.StackBaseCamera != null
            ? data.StackBaseCamera
            : camera;
        _rtHandles = ResolveRtHandles(rtOwnerCamera);
        ActiveRendererKind = RendererKind;
        rtOwnerCamera.BeginWorldFrame();
        VirtualGeometrySystem.FrameTick(rtOwnerCamera.ActiveWorldBudget?.Current.GeometryBytes ?? long.MaxValue);
        _frameContext.Camera = camera;
        _frameContext.RenderingData = data;
        _renderer.Clear();
        bool capturing = FrameDebugger.IsCapturing;
        if (capturing)
            FrameDebugger.BeginCameraGroup(camera, this);
        EnqueueBuiltinPasses();
        EnqueueRendererFeatures();
        StandardAdditionalCameraData? cameraData = StandardAdditionalCameraData.Find(camera);
        bool explicitOpaqueRequest = (_renderer.RequestedInputs & ScriptableRenderPassInput.Color) != 0
            || (cameraData != null && cameraData.RequiresOpaqueTexture);
        _frameContext.OpaqueCopyConditionalOnShader = !explicitOpaqueRequest && Shader.HasAnyOpaqueTextureShader;
        if (explicitOpaqueRequest || Shader.HasAnyOpaqueTextureShader)
            _renderer.AddRequestedInputs(ScriptableRenderPassInput.Color);
        if ((_renderer.RequestedInputs & ScriptableRenderPassInput.Color) == 0)
            _rtHandles.ReleaseOpaque();
        try { _renderer.Execute(_frameContext, _copyColorPass, _copyDepthPass); }
        finally
        {
            // A custom pass can abort the camera before ExecuteFinal. The
            // next camera must never inherit that temporary velocity target.
            if (_frameContext.CameraMotion != null)
                RenderTexture.ReleaseTemporaryRT(_frameContext.CameraMotion);
            _frameContext.ClearFrameTargets();
            if (capturing)
                FrameDebugger.EndGroup();
        }
    }

    [HotPath]
    private void EnqueueBuiltinPasses()
    {
        if (RendererKind == RendererKind.Renderer2D)
        {
            for (int i = 0; i < _builtInPasses.Length; i++)
                _renderer.EnqueuePass(_builtInPasses[i]);
            return;
        }

        _renderer.EnqueuePass(_builtInPasses[0]);
        _renderer.EnqueuePass(_builtInPasses[1]);
        if (UsesDeferredShading)
        {
            _renderer.EnqueuePass(_gbufferPass);
            _renderer.EnqueuePass(_deferredLightingPass);
        }
        else
            _renderer.EnqueuePass(_builtInPasses[2]);
        for (int i = 3; i < _builtInPasses.Length; i++)
            _renderer.EnqueuePass(_builtInPasses[i]);
    }

    private void EnqueueRendererFeatures()
    {
        SyncSerializedRendererFeatures();
        if (!_rendererFeaturesCreated)
        {
            for (int i = 0; i < _rendererFeatures.Count; i++)
                _rendererFeatures[i].Create();
            _rendererFeaturesCreated = true;
        }

        for (int i = 0; i < _rendererFeatures.Count; i++)
        {
            RendererFeature feature = _rendererFeatures[i];
            if (!feature.Enabled)
                continue;
            feature.AddRenderPasses(_renderer, _frameContext);
            if (feature.InputRequirements != ScriptableRenderPassInput.None)
                _renderer.AddRequestedInputs(feature.InputRequirements);
        }
    }

    /// <summary>Enqueue built-in + feature passes without executing (unit tests, no GPU).</summary>
    internal int EnqueueBuiltInAndFeaturesForTest()
    {
        _renderer.Clear();
        EnqueueBuiltinPasses();
        EnqueueRendererFeatures();
        EnqueueCopyPasses();
        return _renderer.EnqueuedCount;
    }

    /// <summary>Record + compile the execute-path DAG (copies are graph nodes, not queue entries).</summary>
    internal void CompileRenderGraphForTest(out int culled, out int executed)
    {
        _renderer.Clear();
        EnqueueBuiltinPasses();
        EnqueueRendererFeatures();
        _renderer.CompileGraph(_copyColorPass, _copyDepthPass);
        culled = _renderer.GraphCulledCount;
        executed = _renderer.GraphExecutedCount;
    }

    internal ScriptableRenderPassInput RequestedInputsForTest => _renderer.RequestedInputs;

    private void EnqueueCopyPasses()
    {
        ScriptableRenderPassInput inputs = _renderer.RequestedInputs;
        if ((inputs & ScriptableRenderPassInput.Color) != 0)
            _renderer.EnqueuePass(_copyColorPass);
        else
            _rtHandles.ReleaseOpaque();

        if ((inputs & ScriptableRenderPassInput.Depth) != 0)
            _renderer.EnqueuePass(_copyDepthPass);
    }

    internal static RenderFeatureRequirements MapPassInputs(ScriptableRenderPassInput inputs)
    {
        RenderFeatureRequirements requirements = RenderFeatureRequirements.None;
        if ((inputs & ScriptableRenderPassInput.Depth) != 0)
            requirements |= RenderFeatureRequirements.Depth;
        if ((inputs & ScriptableRenderPassInput.Normal) != 0)
            requirements |= RenderFeatureRequirements.Normals;
        if ((inputs & ScriptableRenderPassInput.Motion) != 0)
            requirements |= RenderFeatureRequirements.MotionVectors;
        return requirements;
    }

    internal int GatherEffectsForTest(Camera camera, in RenderingData data = default)
    {
        VolumeManager.Instance.Update(camera.Transform.Position);
        GatherImageEffects(camera, in data);
        return _allEffects.Count;
    }

    internal int CountEffectsForTest<T>() where T : ImageEffect
    {
        int count = 0;
        for (int i = 0; i < _allEffects.Count; i++)
        {
            if (_allEffects[i] is T)
                count++;
        }

        return count;
    }

    internal bool HasEffectForTest<T>() where T : ImageEffect
        => CountEffectsForTest<T>() > 0;

    internal int CopyEnqueuedEventsForTest(System.Span<RenderPassEvent> destination)
        => _renderer.CopyEnqueuedEvents(destination);

    internal int CopyLastPassEvents(System.Span<RenderPassEvent> destination)
        => _renderer.CopyLastPassEvents(destination);

    private void ExecuteSetup(ScriptableRenderContext ctx)
    {
        Camera camera = ctx.Camera;
        RenderingData data = ctx.RenderingData;

        VolumeManager.Instance.Update(camera.Transform.Position);
        Asset?.ApplyQuality();
        Scene envScene = ResolveEnvironmentScene(camera);
        Scene.AmbientLightParams ambient = envScene.Ambient;
        ReflectionProbeManager.Instance.PrepareAndUpload(
            camera.Transform.Position,
            new Float3(ambient.SkyColor.X, ambient.SkyColor.Y, ambient.SkyColor.Z),
            new Float3(ambient.GroundColor.X, ambient.GroundColor.Y, ambient.GroundColor.Z),
            ambient.Strength);
        GatherImageEffects(camera, in data);
        // Realtime GI probe volume state must be settled before CollectRenderables so per-object
        // GI mode binding (LightmapBinding) observes it for this camera frame.
        GiProbeVolume.PrepareFrame(envScene, camera, _realtimeGiActive);
        // Surface Cache owns per-camera patch history. Keep it separate from the legacy probe
        // volume even before its GPU tracing pass is enabled on this backend.
        // When GI is gated off (e.g. Scene View FX or Lighting toggle off), skip preparation
        // without resetting so toggling back on reuses the warm patch cache.
        if (!data.DisableGlobalIllumination && !SurfaceCacheGiRuntime.TryPrepare(camera, envScene, out _))
            SurfaceCacheGiRuntime.Reset(camera);
        camera.UpdateImageEffectLifecycle(_allEffects);
        ctx.RequiredFeatures = _requiredFeatures | MapPassInputs(_renderer.RequestedInputs);

        float previousScale = camera.RenderScale;
        Camera scaleOwner = data.StackShareColor && data.StackBaseCamera != null ? data.StackBaseCamera : camera;
        float scale = GetEffectiveRenderScale(camera) * scaleOwner.WorldRenderScale;
        ctx.IsHdr = camera.HDR || (Asset != null && Asset.Hdr);
        ctx.UseSrgbLdrTarget = !ctx.IsHdr && QualitySettings.ColorSpace == ColorSpace.Linear &&
            StandardAdditionalCameraData.Find(camera)?.UseSrgbLdrTarget == true;
        try
        {
            PixelPerfectCamera.TryApply(camera);
            if (PixelPerfectCamera.TryGetUpscaleRenderScale(camera, out float upscale))
                scale = Math.Clamp(scale * upscale, 0.1f, 2f);
            camera.RenderScale = scale;
            ctx.Target = camera.UpdateRenderData();
            ConfigurePipelineTaaUpscale(camera);
        }
        finally
        {
            camera.RenderScale = previousScale;
        }

        foreach (ImageEffect effect in _allEffects)
            try { effect.OnPreCull(camera); }
            catch (Exception ex) { LogEffectSkipped(effect, "OnPreCull", ex); }

        ctx.Snapshot = new CameraSnapshot(camera, _cameraFrustumPlanes);
        CameraSnapshot css = ctx.Snapshot;
        if (Graphics.BackendDevice?.Backend == GraphicsBackend.Metal)
        {
            // Metal's presentation path uses a Y-reflected camera projection. Apply the same
            // projection to RenderTexture cameras so front-face winding/culling is independent
            // of whether the camera renders to the drawable or an offscreen target. The final
            // target blit restores the RenderTexture's established display orientation below.
            Float4x4 presentationY = Float4x4.CreateScale(1f, -1f, 1f);
            css.Projection = presentationY * css.Projection;
            css.NonJitteredProjection = presentationY * css.NonJitteredProjection;
            css.ProjectionFlipsWinding = true;
            if (css.HasPreviousViewProj)
                css.PreviousViewProj = presentationY * css.PreviousViewProj;
            ctx.Snapshot = css;
        }
        SetupGlobalUniforms(css);

        CollectRenderables(camera.RenderScene, camera, _frameRenderables, _frameLights, in data);
        if (!data.DisableGlobalIllumination
            && SurfaceCacheGiRuntime.TryGetContext(camera, out SurfaceCacheGiContext? surfaceCacheContext)
            && envScene?.Gi.Method == GiMethod.SurfaceCache)
        {
            // Surface Cache tracing is world-space and must retain contributors that are outside
            // the main camera frustum. SyncSceneIfNeeded skips the offscreen collect & sync pass
            // whenever scene topology, LODs, transforms, and materials have not changed.
            SurfaceCacheGeometrySynchronizer.SyncSceneIfNeeded(
                envScene, camera, _surfaceCacheGeometryRenderables, _surfaceCacheGeometryLights);
            surfaceCacheContext.BeginFrame(camera.Transform.Position, camera.Transform.Forward);
        }

        ctx.SkyboxSunDirection = ApplyViewLightOverrides(in data, _frameLights);

        InvalidateWorldBounds();

        // Editor grid is no longer injected as an opaque renderable: it forced a full-scene
        // prepass just to feed _CameraDepthTexture. ExecuteColor draws it after the opaque
        // pass instead, sampling a depth-only copy of the color RT depth (see ExecuteColor).

        ctx.CulledRenderableIndices = CullRenderables(
            ctx.Renderables, css.WorldFrustum, css.CullingMask, ref _mainCulledRenderableIndices);

        ctx.AnyVisibleRequiresOpaqueTexture = false;
        if (ctx.OpaqueCopyConditionalOnShader)
        {
            List<IRenderable> visible = ctx.Renderables;
            bool[] culled = ctx.CulledRenderableIndices;
            for (int i = 0; i < visible.Count; i++)
            {
                if (culled[i]) continue;
                Material? mat = visible[i].GetMaterial();
                if (mat != null && mat.Shader.IsValid() && mat.Shader.RequiresOpaqueTexture)
                {
                    ctx.AnyVisibleRequiresOpaqueTexture = true;
                    break;
                }
            }
        }

        RenderStats.AddCamera();

        int dirCount = 0, pointCount = 0, spotCount = 0, shadowCount = 0;
        List<IRenderableLight> lights = ctx.Lights;
        for (int i = 0; i < lights.Count; i++)
        {
            IRenderableLight l = lights[i];
            switch (l.GetLightType())
            {
                case LightType.Directional: dirCount++; break;
                case LightType.Point: pointCount++; break;
                case LightType.Spot: spotCount++; break;
            }
            if (l.DoCastShadows()) shadowCount++;
        }
        RenderStats.AddLightCounts(lights.Count, dirCount, pointCount, spotCount, shadowCount);

        foreach (ImageEffect effect in _allEffects)
            try { effect.OnPreRender(camera); }
            catch (Exception ex) { LogEffectSkipped(effect, "OnPreRender", ex); }
    }

    private void ExecuteShadows(ScriptableRenderContext ctx)
    {
        using var shadowScope = s_shadowsMarker.Auto();
        if (RendererKind == RendererKind.Renderer2D)
        {
            ExecuteShadows2D(ctx);
            return;
        }

        CameraSnapshot css = ctx.Snapshot;
        List<IRenderable> renderables = ctx.Renderables;
        List<IRenderableLight> lights = ctx.Lights;

        SceneLightSystem lightSystem = GetOrCreateLightSystem(css.Scene);
        ctx.LightSystem = lightSystem;
        // WebGL2 currently keeps StandardShadows zeroed (_ShadowParams0.x = 0 -> shadowFactor = 1.0)
        // until GL [-1,1] shadow depth sampling is unified with Slang [0,1]. Skip allocating and
        // rendering the 4096^2 depth atlas on WebGL2 so mobile mini-games do not waste VRAM and frame time.
        bool allowShadowMaps = StandardAdditionalCameraData.ShouldRenderShadows(ctx.Camera)
            && Graphics.BackendDevice?.Backend != GraphicsBackend.WebGL2;
        bool preserveAtlas = ctx.RenderingData.PreserveShadowCache && ShadowAtlas.IsInitialized;
        lightSystem.ReconcileView(lights, css.CameraPosition, css.CullingMask, allowShadowMaps,
            preserveAtlas ? null : renderables);
        bool needsShadowAtlas = lightSystem.NeedsShadowAtlas;
        ulong shadowCacheKey = 0;
        bool shadowCacheHit = false;
        if (needsShadowAtlas && preserveAtlas)
        {
            shadowCacheHit = true;
        }
        else if (needsShadowAtlas)
        {
            ShadowAtlas.TryInitialize();
            shadowCacheKey = ComputeShadowCacheKey(lightSystem, css.CameraPosition, renderables);
            shadowCacheHit = ShadowAtlas.IsShadowCacheValid(shadowCacheKey);
        }

        if (needsShadowAtlas && !shadowCacheHit)
        {
            // Layered path: when whole-atlas caching is not eligible (Play Mode with dynamic casters),
            // a scene with BOTH static and dynamic casters renders the static layer once per static key,
            // then per frame restores it with one depth blit and re-draws only the dynamic casters.
            // When shadowCacheKey != 0 (all-static in Play Mode, or all versioned casters in Edit Mode),
            // render once and populate the whole-atlas cache for zero shadow work on subsequent frames.
            bool hasStaticCaster = false;
            bool hasDynamicCaster = false;
            bool hasInRangeDynamicCaster = false;
            if (shadowCacheKey == 0)
            {
                float dirShadowDist = lightSystem.Directional is DirectionalLight dirLight
                    ? Maths.Min(Maths.Max(0f, dirLight.ShadowDistance), QualitySettings.ShadowDistance)
                    : 150f;
                bool filterByDirRange = lightSystem.ShadowCasters.Count == 0 && dirShadowDist > 0f;
                float dirDistSq = dirShadowDist * dirShadowDist;
                for (int i = 0; i < renderables.Count; i++)
                {
                    IRenderable r = renderables[i];
                    if (r.ShadowCastingMode == ShadowCastingMode.Off) continue;
                    if (r.IsStaticForShadows)
                    {
                        hasStaticCaster = true;
                    }
                    else
                    {
                        hasDynamicCaster = true;
                        if (!hasInRangeDynamicCaster)
                        {
                            if (!filterByDirRange)
                            {
                                hasInRangeDynamicCaster = true;
                            }
                            else
                            {
                                r.GetCullingData(out bool isRend, out AABB bounds);
                                if (!isRend || DistanceSqPointToAabb(css.CameraPosition, bounds) <= dirDistSq)
                                    hasInRangeDynamicCaster = true;
                            }
                        }
                    }
                    if (hasStaticCaster && hasInRangeDynamicCaster) break;
                }
            }

            if (shadowCacheKey == 0 && hasStaticCaster && hasDynamicCaster)
            {
                ulong staticKey = ComputeShadowCacheKey(lightSystem, css.CameraPosition, renderables, staticSubsetOnly: true);
                if (!hasInRangeDynamicCaster)
                {
                    // Zero dynamic shadow casters intersect the active shadow range: keep or restore
                    // the clean static layer in the main atlas with zero per-frame depth blits.
                    if (ShadowAtlas.IsStaticLayerCleanInAtlas(staticKey))
                    {
                        RenderStats.RecordShadowPassCached();
                    }
                    else if (ShadowAtlas.IsStaticCacheValid(staticKey))
                    {
                        RenderStats.BeginShadowPass();
                        BlitShadowAtlasDepth(ShadowAtlas.GetStaticCacheAtlas()!, ShadowAtlas.GetAtlas()!, "ShadowStaticCacheRestore");
                        ShadowAtlas.MarkStaticLayerCleanInAtlas(staticKey);
                        RenderStats.EndShadowPass();
                    }
                    else
                    {
                        ShadowAtlas.Clear();
                        ShadowAtlas.TryInitialize();
                        RenderStats.RecordShadowAtlasClear(ShadowAtlas.GetSize());
                        {
                            using var shadowSetup = Graphics.GetCommandBuffer("ShadowAtlasClear");
                            shadowSetup.SetRenderTarget(ShadowAtlas.GetAtlas()!.frameBuffer);
                            shadowSetup.ClearRenderTarget(ClearFlags.Depth | ClearFlags.Stencil, new Color(0, 0, 0, 1));
                            Graphics.Submit(shadowSetup);
                        }
                        RenderStats.BeginShadowPass();
                        lightSystem.RenderShadows(this, css.CameraPosition, renderables, ShadowCasterSet.StaticOnly);
                        ShadowAtlas.MarkStaticLayerCleanInAtlas(staticKey);
                        RenderStats.EndShadowPass();
                    }
                }
                else
                {
                    RenderStats.BeginShadowPass();
                    if (!ShadowAtlas.IsStaticCacheValid(staticKey))
                    {
                        if (ShadowAtlas.IsStaticLayerCleanInAtlas(staticKey))
                        {
                            BlitShadowAtlasDepth(ShadowAtlas.GetAtlas()!, ShadowAtlas.EnsureStaticCache(), "ShadowStaticCacheStore");
                            ShadowAtlas.MarkStaticCacheValid(staticKey);
                        }
                        else
                        {
                            ShadowAtlas.Clear();
                            ShadowAtlas.TryInitialize();
                            RenderStats.RecordShadowAtlasClear(ShadowAtlas.GetSize());

                            {
                                using var shadowSetup = Graphics.GetCommandBuffer("ShadowAtlasClear");
                                shadowSetup.SetRenderTarget(ShadowAtlas.GetAtlas()!.frameBuffer);
                                shadowSetup.ClearRenderTarget(ClearFlags.Depth | ClearFlags.Stencil, new Color(0, 0, 0, 1));
                                Graphics.Submit(shadowSetup);
                            }

                            lightSystem.RenderShadows(this, css.CameraPosition, renderables, ShadowCasterSet.StaticOnly);
                            BlitShadowAtlasDepth(ShadowAtlas.GetAtlas()!, ShadowAtlas.EnsureStaticCache(), "ShadowStaticCacheStore");
                            ShadowAtlas.MarkStaticCacheValid(staticKey);
                        }
                    }
                    else if (!ShadowAtlas.IsStaticLayerCleanInAtlas(staticKey))
                    {
                        BlitShadowAtlasDepth(ShadowAtlas.GetStaticCacheAtlas()!, ShadowAtlas.GetAtlas()!, "ShadowStaticCacheRestore");
                    }

                    ShadowAtlas.MarkAtlasDirtyByDynamicCasters();
                    lightSystem.RenderShadows(this, css.CameraPosition, renderables, ShadowCasterSet.DynamicOnly, reuseTiles: true);
                    RenderStats.EndShadowPass();
                    // The whole-atlas cache stays invalid: dynamic casters re-render every frame.
                }
            }
            else
            {
                ShadowAtlas.Clear();
                ShadowAtlas.TryInitialize();
                RenderStats.RecordShadowAtlasClear(ShadowAtlas.GetSize());

                {
                    using var shadowSetup = Graphics.GetCommandBuffer("ShadowAtlasClear");
                    shadowSetup.SetRenderTarget(ShadowAtlas.GetAtlas()!.frameBuffer);
                    shadowSetup.ClearRenderTarget(ClearFlags.Depth | ClearFlags.Stencil, new Color(0, 0, 0, 1));
                    Graphics.Submit(shadowSetup);
                }

                RenderStats.BeginShadowPass();
                lightSystem.RenderShadows(this, css.CameraPosition, renderables);
                RenderStats.EndShadowPass();
                ShadowAtlas.MarkShadowCacheValid(shadowCacheKey);
            }
        }
        else if (shadowCacheHit)
        {
            RenderStats.RecordShadowPassCached();
        }
        else
        {
            RenderStats.RecordShadowPassSkipped();
        }

        AssignCameraMatrices(css.View, css.Projection);
        // Camera-aware overload: builds this camera's clustered light list before binding
        // the light globals, so forward + deferred lighting take the cluster lookup path.
        lightSystem.UploadGlobalUniforms(in css);
        UploadEnvironmentUniforms(css.Scene, in ctx.RenderingData, css.CameraPosition);
    }

    private void ExecuteShadows2D(ScriptableRenderContext ctx)
    {
        CameraSnapshot css = ctx.Snapshot;
        AssignCameraMatrices(css.View, css.Projection);
        UploadEnvironmentUniforms(css.Scene, in ctx.RenderingData, css.CameraPosition);

        // Volumes must be isolated by light. Do not pre-render the same edges into a
        // combined texture that the color pass immediately clears again.
    }

    private LightTargets2D? ActiveLightGroups => RendererKind == RendererKind.Renderer2D &&
        _rtHandles.LightGroups is { Count: > 1 } groups ? groups : null;

    private void ExecuteRenderer2DColor(ScriptableRenderContext ctx)
    {
        Camera camera = ctx.Camera;
        RenderingData data = ctx.RenderingData;
        CameraSnapshot css = ctx.Snapshot;
        RenderTexture? target = ctx.Target;

        TextureImageFormat[] colorFormat = CameraColorFormats(ctx);
        _rtHandles.SetReferenceSize((int)css.PixelWidth, (int)css.PixelHeight);
        RenderTexture colorRT = ResolveOrAllocCameraColor(data.StackShareColor, colorFormat, msaaSamples: 1);
        if (!data.StackShareColor) colorRT.MainTexture.Srgb = false;
        ctx.ColorRT = colorRT;
        ShaderWarmup.RecordCameraTarget(colorRT);

        // 2D renderer: grid is never drawn by this path and the 2D prepass was never rendered
        // nor bound to _CameraDepthTexture, so editor grid/gizmos must not force one here.
        // (Gizmo depth for this path is bound in ExecuteFinal.)
        bool requiresPrepass = data.StackShareColor
            ? RequiresPrepass(CameraClearFlags.SolidColor, ctx.RequiredFeatures)
            : RequiresPrepass(camera.ClearFlags, ctx.RequiredFeatures);
        bool needsMotionVectors = (ctx.RequiredFeatures & RenderFeatureRequirements.MotionVectors) != 0;
        if (requiresPrepass)
        {
            ctx.Prepass = _rtHandles.AllocCameraPrepass(needsMotionVectors && Graphics.MaxFramebufferColorAttachments >= 2
                ? s_prepassFormats : s_prepassNormalsOnlyFormats);
            RenderStats.RecordPrepassSubmitted();
        }
        else
        {
            _rtHandles.ReleasePrepass();
            ctx.Prepass = null;
            RenderStats.RecordPrepassSkipped();
        }

        var mainCmd = Graphics.GetCommandBuffer("ColorPass2D");
        mainCmd.SetRenderTarget(colorRT.frameBuffer);
        mainCmd.SetViewport(0, 0, (uint)colorRT.Width, (uint)colorRT.Height);
        if (data.StackShareColor)
        {
            if (camera.ClearFlags != CameraClearFlags.Nothing)
                mainCmd.ClearRenderTarget(ClearFlags.Depth, camera.ClearColor);
        }
        else
        {
            Color clear = camera.ClearFlags == CameraClearFlags.Skybox
                ? (css.Scene.Skybox.Mode == Scene.SkyboxMode.SolidColor ? css.Scene.Skybox.SolidColor : camera.ClearColor)
                : camera.ClearColor;
            if (camera.ClearFlags == CameraClearFlags.Nothing || camera.ClearFlags == CameraClearFlags.Depth)
            {
                if (target.IsValid())
                {
                    mainCmd.SetRenderTargets(colorRT.frameBuffer, target.frameBuffer);
                    mainCmd.BlitFramebuffer(0, 0, target.Width, target.Height,
                                            0, 0, colorRT.Width, colorRT.Height,
                                            ClearFlags.Color, BlitFilter.Nearest);
                    mainCmd.SetRenderTarget(colorRT.frameBuffer);
                }
            }
            else
                mainCmd.ClearRenderTarget(ClearFlags.Color | ClearFlags.Depth, clear);
        }

        Renderer2D.ExecuteLights(this, mainCmd, ctx, _rtHandles, ctx.IsHdr ? s_hdrColorFormat : s_ldrColorFormat,
            s_ldrColorFormat);
        mainCmd.SetRenderTarget(colorRT.frameBuffer);
        mainCmd.SetViewport(0, 0, (uint)colorRT.Width, (uint)colorRT.Height);
        RenderStats.BeginColorPass();
        List<IRenderable> opaqueOrder = SortRenderables(
            ctx.Renderables, ctx.CulledRenderableIndices, in css, SortMode.FrontToBack);
        if (opaqueOrder.Count > 0)
        {
            bool overdrawPass = data.DebugView == DebugViewMode.Overdraw;
            mainCmd.ForceWireframeFill = data.DebugView == DebugViewMode.Wireframe;
            mainCmd.ForceAdditiveNoDepth = overdrawPass;
            DrawRenderables(mainCmd, opaqueOrder, "RenderOrder", "Opaque", new ViewerData(css), null, false, colorRT,
                overrideMaterial: overdrawPass ? OverdrawMaterial : null, lightGroups: ActiveLightGroups);
            mainCmd.ForceWireframeFill = false;
            mainCmd.ForceAdditiveNoDepth = false;
        }
        Graphics.Submit(mainCmd);
    }

    private void ExecuteColor(ScriptableRenderContext ctx)
    {
        using var colorScope = s_colorPassMarker.Auto();
        if (RendererKind == RendererKind.Renderer2D)
        {
            ExecuteRenderer2DColor(ctx);
            return;
        }

        _rtHandles.ReleaseLight2D();
        Camera camera = ctx.Camera;
        RenderingData data = ctx.RenderingData;
        CameraSnapshot css = ctx.Snapshot;
        List<IRenderable> renderables = ctx.Renderables;
        List<IRenderableLight> lights = ctx.Lights;
        bool[] culledRenderableIndices = ctx.CulledRenderableIndices;
        RenderTexture? target = ctx.Target;

        TextureImageFormat[] colorFormat = CameraColorFormats(ctx);
        _rtHandles.SetReferenceSize((int)css.PixelWidth, (int)css.PixelHeight);

        // Editor grid/gizmos no longer force a prepass: grid is drawn right after the opaque
        // pass with a depth-only copy of the color RT depth bound as _CameraDepthTexture
        // (see the EditorGrid block at the end of this method), and FinalBlit gizmos reuse
        // the same binding. Prepass is now required only by clear flags / feature inputs.
        bool requiresPrepass = data.StackShareColor
            ? RequiresPrepass(CameraClearFlags.SolidColor, ctx.RequiredFeatures)
            : RequiresPrepass(camera.ClearFlags, ctx.RequiredFeatures);

        // That editor depth copy blits depth out of the camera target, which is illegal while the
        // target is multisampled, so it is one of the conditions that turns MSAA off for the frame.
        bool needsEditorDepthCopy = !requiresPrepass &&
            (data.DisplayGrid || (data.DisplayGizmos && Debug.HasGizmos));
        CameraClearFlags msaaClearFlags = data.StackShareColor ? CameraClearFlags.SolidColor : camera.ClearFlags;
        int msaaSamples = GetEffectiveMsaaSampleCount(msaaClearFlags, needsEditorDepthCopy);

        RenderTexture colorRT = ResolveOrAllocCameraColor(data.StackShareColor, colorFormat, msaaSamples);
        // Camera shading produces linear RGB. Reset reused/pooled output from a previous
        // tonemapped frame, while a stacked overlay inherits the Base camera's actual encoding.
        if (!data.StackShareColor) colorRT.MainTexture.Srgb = false;
        ctx.ColorRT = colorRT;
        ShaderWarmup.RecordCameraTarget(colorRT);

        bool needsMotionVectors = (ctx.RequiredFeatures & RenderFeatureRequirements.MotionVectors) != 0;
        VirtualGeometryBatch? coverage = requiresPrepass && needsMotionVectors && !data.StackShareColor &&
            !colorRT.IsMultisampled && data.DebugView is not (DebugViewMode.Overdraw or DebugViewMode.Wireframe)
            ? VirtualGeometryBatch.VisibilityOwner(renderables, culledRenderableIndices, camera, colorRT.Width, colorRT.Height)
            : null;
        RenderTexture? prepass;
        if (requiresPrepass)
            prepass = _rtHandles.AllocCameraPrepass(coverage != null ? s_visibilityFormats :
                needsMotionVectors && Graphics.MaxFramebufferColorAttachments >= 2 ? s_prepassFormats : s_prepassNormalsOnlyFormats);
        else
        {
            _rtHandles.ReleasePrepass();
            prepass = null;
        }
        ctx.Prepass = prepass;
        if (requiresPrepass)
            RenderStats.RecordPrepassSubmitted();
        else
            RenderStats.RecordPrepassSkipped();

        var mainCmd = Graphics.GetCommandBuffer("ColorPass");

        // Opaques (and the prepass) draw approximately front-to-back, the quantized approach:
        // DrawRenderables batches by key so batching is unchanged; batch discovery order and
        // within-batch order become near-to-far, cutting overdraw for the per-fragment lighting.
        List<IRenderable> opaqueOrder = SortRenderables(
            renderables, culledRenderableIndices, in css, SortMode.FrontToBack);

        if (prepass != null)
        {
            coverage?.PrepareCoverage(mainCmd);
            mainCmd.SetRenderTarget(prepass.frameBuffer);
            mainCmd.SetViewport(0, 0, (uint)prepass.Width, (uint)prepass.Height);
            mainCmd.ClearRenderTarget(ClearFlags.Color | ClearFlags.Depth, new Color(0, 0, 0, 0));
            DrawRenderables(mainCmd, opaqueOrder, "LightMode", "Prepass", new ViewerData(css), null, needsMotionVectors,
                visibilityOwner: coverage);

            mainCmd.SetGlobalTexture("_CameraDepthTexture", prepass.InternalDepth);
            mainCmd.SetGlobalTexture("_CameraNormalsTexture", prepass.InternalTextures[0]);
            if (needsMotionVectors && prepass.InternalTextures.Length == 1)
            {
                // On single-target devices keep normals in the prepass. A
                // fullscreen depth reprojection costs one draw regardless of
                // scene size and supplies camera motion to TAA and temporal GI.
                s_cameraMotion ??= new Material(Shader.LoadDefault(DefaultShader.CameraMotion));
                ctx.CameraMotion = RenderTexture.GetTemporaryRT(prepass.Width, prepass.Height, false, s_cameraMotionFormats);
                mainCmd.Blit(ctx.CameraMotion, s_cameraMotion);
            }
            if (ctx.MotionVectors is { } motion)
                mainCmd.SetGlobalTexture("_CameraMotionVectorsTexture", motion);

            // Seed the color RT depth with the prepass depth so opaques get early-z for free.
            // A multisample depth attachment cannot receive a single-sample copy (no API allows
            // it, and depth has no resolve), so the MSAA path clears instead and lets the opaque
            // draws write their own depth — same image, only the early-z shortcut is lost.
            if (colorRT.IsMultisampled)
            {
                mainCmd.SetRenderTarget(colorRT.frameBuffer);
                mainCmd.SetViewport(0, 0, (uint)colorRT.Width, (uint)colorRT.Height);
                mainCmd.ClearRenderTarget(ClearFlags.Depth, default);
            }
            else
            {
                mainCmd.SetRenderTargets(colorRT.frameBuffer, prepass.frameBuffer);
                mainCmd.BlitFramebuffer(0, 0, prepass.Width, prepass.Height,
                                         0, 0, colorRT.Width, colorRT.Height,
                                         ClearFlags.Depth, BlitFilter.Nearest);
            }
        }

        // Realtime GI albedo capture (forward): one extra opaque geometry pass into a dedicated
        // 1-MRT target so the SSGI composite can re-modulate irradiance by receiver albedo/AO.
        // Deferred binds the GBuffer albedo attachment instead (BindGBufferGlobals).
        if (_giCaptureActive && prepass != null)
        {
            _giAlbedoRT = RenderTexture.GetTemporaryRT(prepass.Width, prepass.Height, true, s_giAlbedoFormats);
            mainCmd.SetRenderTarget(_giAlbedoRT.frameBuffer);
            mainCmd.SetViewport(0, 0, (uint)_giAlbedoRT.Width, (uint)_giAlbedoRT.Height);
            mainCmd.ClearRenderTarget(ClearFlags.Color | ClearFlags.Depth, new Color(0, 0, 0, 0));
            DrawRenderables(mainCmd, opaqueOrder, "LightMode", "GiAlbedo", new ViewerData(css), null, true);
            mainCmd.SetGlobalTexture("_GiAlbedoTexture", _giAlbedoRT.MainTexture);
            RenderStats.RecordGiAlbedoPass();
        }

        // Probe-volume globals (atlas + grid data texture + default black screen-space irradiance)
        // must be bound before opaque draws sample _GIMode 3; re-bound every camera frame.
        GiProbeVolume.Bind(mainCmd);

        // SurfaceCache GI fast path: resolve 1/4-res world-space irradiance right after the
        // DepthNormals prepass and bind _ScreenSpaceIrradianceTexture before opaque draws, avoiding
        // the full-scene GiAlbedo geometry pass and full-res post-opaque scene copy.
        bool inlineSurfaceCacheActive = false;
        if (_activeSurfaceCacheEffect != null && prepass != null && !_giCaptureActive)
        {
            if (_activeSurfaceCacheEffect.ResolvePreOpaqueIrradiance(
                    mainCmd, camera, renderables, lights, prepass, prepass.Width, prepass.Height,
                    out Texture2D? irrTex) && irrTex != null)
            {
                mainCmd.SetGlobalTexture("_ScreenSpaceIrradianceTexture", irrTex);
                inlineSurfaceCacheActive = true;
            }
        }

        if (coverage != null)
            coverage.CompactVisible(mainCmd, prepass!.InternalTextures[2]);

        mainCmd.SetRenderTarget(colorRT.frameBuffer);
        mainCmd.SetViewport(0, 0, (uint)colorRT.Width, (uint)colorRT.Height);

        bool deferSkybox = false;
        if (data.StackShareColor)
        {
            // Keep the Base color; Overlay typically clears depth only.
            if (camera.ClearFlags != CameraClearFlags.Nothing)
                mainCmd.ClearRenderTarget(ClearFlags.Depth, camera.ClearColor);
        }
        else if (data.DebugView == DebugViewMode.Overdraw)
        {
            // Overdraw accumulates onto black and skips the skybox: the ramp is the layer count.
            mainCmd.ClearRenderTarget(ClearFlags.Color | (prepass == null ? ClearFlags.Depth : 0), Color.Black);
        }
        else
        {
            switch (camera.ClearFlags)
            {
                case CameraClearFlags.Skybox:
                {
                    var skyColor = css.Scene.Skybox.Mode == Scene.SkyboxMode.SolidColor
                        ? css.Scene.Skybox.SolidColor : camera.ClearColor;
                    mainCmd.ClearRenderTarget(ClearFlags.Color | (prepass == null ? ClearFlags.Depth : 0), skyColor);
                    if (CanDeferSkybox(css.Scene.Skybox))
                        deferSkybox = true;
                    else
                        RenderSkybox(mainCmd, css, ctx.SkyboxSunDirection);
                    break;
                }
                case CameraClearFlags.SolidColor:
                    mainCmd.ClearRenderTarget(ClearFlags.Color | (prepass == null ? ClearFlags.Depth : 0), camera.ClearColor);
                    break;
                case CameraClearFlags.Depth:
                    if (target.IsValid())
                    {
                        mainCmd.SetRenderTargets(colorRT.frameBuffer, target.frameBuffer);
                        mainCmd.BlitFramebuffer(0, 0, target.Width, target.Height,
                                                0, 0, colorRT.Width, colorRT.Height,
                                                ClearFlags.Color, BlitFilter.Nearest);
                        mainCmd.SetRenderTarget(colorRT.frameBuffer);
                    }
                    break;
                case CameraClearFlags.Nothing:
                    if (target.IsValid())
                    {
                        mainCmd.SetRenderTargets(colorRT.frameBuffer, target.frameBuffer);
                        mainCmd.BlitFramebuffer(0, 0, target.Width, target.Height,
                                                0, 0, colorRT.Width, colorRT.Height,
                                                ClearFlags.Color, BlitFilter.Nearest);
                        mainCmd.SetRenderTarget(colorRT.frameBuffer);
                    }
                    break;
            }
        }

        BindScreenSpaceShadows(mainCmd, prepass, colorRT);

        RenderStats.BeginColorPass();
        // Wireframe / Overdraw debug views apply to scene geometry only; grid/gizmos/UI stay solid.
        bool overdraw = data.DebugView == DebugViewMode.Overdraw;
        bool shadedWireframe = data.DebugView == DebugViewMode.ShadedWireframe;
        bool depthPriming = prepass != null && !colorRT.IsMultisampled && !overdraw && data.DebugView != DebugViewMode.Wireframe;
        mainCmd.ForceWireframeFill = data.DebugView == DebugViewMode.Wireframe;
        mainCmd.ForceAdditiveNoDepth = overdraw;
        DrawRenderables(mainCmd, opaqueOrder, "RenderOrder", "Opaque", new ViewerData(css), null, false, colorRT,
            overrideMaterial: overdraw ? OverdrawMaterial : null, depthPriming: depthPriming, visibilityOwner: coverage);
        mainCmd.ForceWireframeFill = false;
        mainCmd.ForceAdditiveNoDepth = false;

        if (inlineSurfaceCacheActive)
            mainCmd.SetGlobalTexture("_ScreenSpaceIrradianceTexture", Texture2D.LoadDefault(DefaultTexture.Emission));

        if (shadedWireframe)
        {
            // Preserve each surface's shaded fill, then overlay a depth-tested, non-depth-writing
            // dark wire pass. The override material has alpha 0.82; ForceWireframeOverlay supplies
            // the same blend/depth contract through the backend-neutral raster state.
            mainCmd.ForceWireframeOverlay = true;
            try
            {
                DrawRenderables(mainCmd, opaqueOrder, "RenderOrder", "Opaque", new ViewerData(css), null, false, colorRT,
                    overrideMaterial: ShadedWireframeMaterial);
            }
            finally { mainCmd.ForceWireframeOverlay = false; }
        }

        if (deferSkybox)
            RenderSkybox(mainCmd, css, ctx.SkyboxSunDirection);

        // EditorGrid: only copy colorRT depth when Gizmos need manual depth testing against
        // _CameraDepthTexture. When only the grid is drawn without a prepass, use hardware
        // ZTest Lequal directly on colorRT and skip the full-res depth blit completely.
        if (prepass == null && data.DisplayGizmos && Debug.HasGizmos)
            _editorDepthRT = BindEditorDepthCopy(mainCmd, colorRT);

        if (data.DisplayGrid)
        {
            EnsureGridResources();
            if (s_gridMesh != null && s_gridMaterial != null)
            {
                mainCmd.SetRenderTarget(colorRT.frameBuffer);
                mainCmd.SetViewport(0, 0, (uint)colorRT.Width, (uint)colorRT.Height);
                PropertyState gridProperties = _gridProperties ??= new PropertyState();
                Float4x4 gridModel = data.EditorGrid.CreateModelMatrix(css.CameraPosition, out Float4 uvData);
                data.EditorGrid.ApplyTo(gridProperties, uvData);
                gridProperties.SetFloat("_UseHardwareDepthTest", prepass == null && _editorDepthRT == null ? 1f : 0f);
                mainCmd.DrawMesh(s_gridMesh, s_gridMaterial, 0,
                    gridModel, instanceProperties: gridProperties);
            }
        }

        Graphics.Submit(mainCmd);
    }

    private void ExecuteGBuffer(ScriptableRenderContext ctx)
    {
        Camera camera = ctx.Camera;
        RenderingData data = ctx.RenderingData;
        CameraSnapshot css = ctx.Snapshot;
        List<IRenderable> renderables = ctx.Renderables;
        bool[] culledRenderableIndices = ctx.CulledRenderableIndices;
        RenderTexture? target = ctx.Target;

        TextureImageFormat[] colorFormat = CameraColorFormats(ctx);
        _rtHandles.SetReferenceSize((int)css.PixelWidth, (int)css.PixelHeight);
        RenderTexture colorRT = ResolveOrAllocCameraColor(data.StackShareColor, colorFormat, msaaSamples: 1);
        if (!data.StackShareColor) colorRT.MainTexture.Srgb = false;
        ctx.ColorRT = colorRT;
        ShaderWarmup.RecordCameraTarget(colorRT);

        RenderTexture prepass = _rtHandles.AllocCameraPrepass(s_gbufferFormats);
        ctx.Prepass = prepass;
        RenderStats.RecordPrepassSubmitted();

        var mainCmd = Graphics.GetCommandBuffer("GBufferPass");
        mainCmd.SetRenderTarget(prepass.frameBuffer);
        mainCmd.SetViewport(0, 0, (uint)prepass.Width, (uint)prepass.Height);
        mainCmd.ClearRenderTarget(ClearFlags.Color | ClearFlags.Depth, new Color(0, 0, 0, 0));
        DrawRenderables(mainCmd, renderables, "LightMode", "GBuffer", new ViewerData(css), culledRenderableIndices, true);

        BindGBufferGlobals(mainCmd, prepass);
        GiProbeVolume.Bind(mainCmd);

        mainCmd.SetRenderTargets(colorRT.frameBuffer, prepass.frameBuffer);
        mainCmd.BlitFramebuffer(0, 0, prepass.Width, prepass.Height,
                                 0, 0, colorRT.Width, colorRT.Height,
                                 ClearFlags.Depth, BlitFilter.Nearest);

        mainCmd.SetRenderTarget(colorRT.frameBuffer);
        mainCmd.SetViewport(0, 0, (uint)colorRT.Width, (uint)colorRT.Height);

        if (data.StackShareColor)
        {
            if (camera.ClearFlags != CameraClearFlags.Nothing)
                mainCmd.ClearRenderTarget(ClearFlags.Depth, camera.ClearColor);
        }
        else
        {
            switch (camera.ClearFlags)
            {
                case CameraClearFlags.Skybox:
                {
                    var skyColor = css.Scene.Skybox.Mode == Scene.SkyboxMode.SolidColor
                        ? css.Scene.Skybox.SolidColor : camera.ClearColor;
                    mainCmd.ClearRenderTarget(ClearFlags.Color, skyColor);
                    RenderSkybox(mainCmd, css, ctx.SkyboxSunDirection);
                    break;
                }
                case CameraClearFlags.SolidColor:
                    mainCmd.ClearRenderTarget(ClearFlags.Color, camera.ClearColor);
                    break;
                case CameraClearFlags.Depth:
                    if (target.IsValid())
                    {
                        mainCmd.SetRenderTargets(colorRT.frameBuffer, target.frameBuffer);
                        mainCmd.BlitFramebuffer(0, 0, target.Width, target.Height,
                                                0, 0, colorRT.Width, colorRT.Height,
                                                ClearFlags.Color, BlitFilter.Nearest);
                        mainCmd.SetRenderTarget(colorRT.frameBuffer);
                    }
                    break;
                case CameraClearFlags.Nothing:
                    if (target.IsValid())
                    {
                        mainCmd.SetRenderTargets(colorRT.frameBuffer, target.frameBuffer);
                        mainCmd.BlitFramebuffer(0, 0, target.Width, target.Height,
                                                0, 0, colorRT.Width, colorRT.Height,
                                                ClearFlags.Color, BlitFilter.Nearest);
                        mainCmd.SetRenderTarget(colorRT.frameBuffer);
                    }
                    break;
            }
        }

        Graphics.Submit(mainCmd);
    }

    private void ExecuteDeferredLighting(ScriptableRenderContext ctx)
    {
        RenderTexture? colorRT = ctx.ColorRT;
        RenderTexture? prepass = ctx.Prepass;
        if (colorRT == null || prepass == null || prepass.IsDisposed)
            return;

        CameraSnapshot css = ctx.Snapshot;
        var cmd = Graphics.GetCommandBuffer("DeferredLighting");
        BindGBufferGlobals(cmd, prepass);
        BindScreenSpaceShadows(cmd, prepass, colorRT);

        s_deferredLighting ??= new Material(Shader.LoadDefault(DefaultShader.DeferredLighting));
        cmd.Blit(colorRT, s_deferredLighting);

        RenderStats.BeginColorPass();
        List<IRenderable> forwardOpaqueOrder = SortRenderables(
            ctx.Renderables, ctx.CulledRenderableIndices, in css, SortMode.FrontToBack);
        DrawRenderables(cmd, forwardOpaqueOrder, "RenderOrder", "Opaque", new ViewerData(css), null, false, colorRT, skipGBufferMaterials: true);
        if (ctx.RenderingData.DebugView == DebugViewMode.ShadedWireframe)
        {
            cmd.ForceWireframeOverlay = true;
            try
            {
                DrawRenderables(cmd, ctx.Renderables, "RenderOrder", "Opaque", new ViewerData(css),
                    ctx.CulledRenderableIndices, false, colorRT, overrideMaterial: ShadedWireframeMaterial);
            }
            finally { cmd.ForceWireframeOverlay = false; }
        }
        Graphics.Submit(cmd);
    }

    private static void BindGBufferGlobals(CommandBuffer cmd, RenderTexture prepass)
    {
        cmd.SetGlobalTexture(RTHandleNames.CameraPrepass, prepass.InternalDepth);
        cmd.SetGlobalTexture("_CameraDepthTexture", prepass.InternalDepth);
        cmd.SetGlobalTexture("_CameraNormalsTexture", prepass.InternalTextures[0]);
        cmd.SetGlobalTexture("_CameraMotionVectorsTexture", prepass.InternalTextures[1]);
        if (prepass.InternalTextures.Length > 2)
        {
            cmd.SetGlobalTexture(RTHandleNames.GBufferAlbedo, prepass.InternalTextures[2]);
            // Deferred already has albedo+AO in the GBuffer; alias it for the SSGI composite.
            cmd.SetGlobalTexture("_GiAlbedoTexture", prepass.InternalTextures[2]);
        }
        if (prepass.InternalTextures.Length > 3)
            cmd.SetGlobalTexture(RTHandleNames.GBufferEmission, prepass.InternalTextures[3]);
    }

    private void BindScreenSpaceShadows(CommandBuffer cmd, RenderTexture? prepass, RenderTexture colorRT)
    {
        if (TryGetEnabledFeature(out ScreenSpaceShadowsRendererFeature feature) && prepass != null)
            feature.Execute(cmd, prepass, colorRT.Width, colorRT.Height);
        else
            ScreenSpaceShadowsRendererFeature.BindDisabled(cmd);

        cmd.SetRenderTarget(colorRT.frameBuffer);
        cmd.SetViewport(0, 0, (uint)colorRT.Width, (uint)colorRT.Height);
    }

    private void ExecuteAfterOpaques(ScriptableRenderContext ctx)
    {
        RenderStats.BeginPostFx();
        if (_afterOpaqueEffects.Count > 0)
        {
            CameraSnapshot css = ctx.Snapshot;
            RenderTexture? prepass = ctx.Prepass;
            _afterOpaqueContext.Dispose();
            _afterOpaqueContext.DepthNormals = prepass!;
            _afterOpaqueContext.MotionVectors = ctx.MotionVectors!;
            _afterOpaqueContext.GiAlbedoTexture = _giCaptureActive && _giAlbedoRT != null ? _giAlbedoRT.MainTexture : null;
            _afterOpaqueContext.SceneColor = ctx.ColorRT;
            _afterOpaqueContext.Camera = ctx.Camera;
            _afterOpaqueContext.Renderables = ctx.Renderables;
            _afterOpaqueContext.Lights = ctx.Lights;
            _afterOpaqueContext.Width = (int)css.PixelWidth;
            _afterOpaqueContext.Height = (int)css.PixelHeight;
            _afterOpaqueContext.CurrentStage = RenderStage.AfterOpaques;
            ExecuteImageEffects(_afterOpaqueContext, _afterOpaqueEffects);
            _afterOpaqueContext.Dispose();
        }
        RenderStats.EndPostFx();
    }

    private void ExecuteCopyColor(ScriptableRenderContext ctx)
    {
        if (ctx.OpaqueCopyConditionalOnShader && !ctx.AnyVisibleRequiresOpaqueTexture)
            return;

        RenderTexture? colorRT = ctx.ColorRT;
        if (colorRT == null)
            return;

        TextureImageFormat[] formats = CameraColorFormats(ctx);
        RenderTexture copy = _rtHandles.AllocCameraOpaque(formats);
        var cmd = Graphics.GetCommandBuffer("CopyColor");
        // The opaque copy is same-size, so with MSAA the resolve *is* the copy — one
        // fixed-function pass instead of a full-screen blit, and the only legal way to read a
        // multisample target into a sampleable texture.
        if (colorRT.IsMultisampled && copy.Width == colorRT.Width && copy.Height == colorRT.Height)
            cmd.ResolveTexture(colorRT, copy);
        else
            cmd.Blit(colorRT, copy);
        cmd.SetGlobalTexture(RTHandleNames.CameraOpaque, copy.MainTexture);
        Graphics.Submit(cmd);
        ctx.OpaqueColor = copy;
        RenderStats.RecordCopyColor();
    }

    private void ExecuteCopyDepth(ScriptableRenderContext ctx)
    {
        // Fallback to the camera target's own depth only while it is single-sample: a multisample
        // depth attachment cannot be sampled, and depth has no resolve path in either API.
        Texture2D? depth = ctx.Prepass != null && !ctx.Prepass.IsDisposed
            ? ctx.Prepass.InternalDepth
            : ctx.ColorRT is { IsDisposed: false, IsMultisampled: false } ? ctx.ColorRT.InternalDepth : null;
        if (depth == null)
            return;

        var cmd = Graphics.GetCommandBuffer("CopyDepth");
        cmd.SetGlobalTexture(RTHandleNames.CameraPrepass, depth);
        Graphics.Submit(cmd);
        RenderStats.RecordCopyDepth();
    }

    private void ExecuteTransparents(ScriptableRenderContext ctx)
    {
        using var transparentsScope = s_transparentsMarker.Auto();
        CameraSnapshot css = ctx.Snapshot;
        RenderTexture colorRT = ctx.ColorRT!;
        List<IRenderable> sortBackToFront = SortRenderables(
            ctx.Renderables, ctx.CulledRenderableIndices, in css, SortMode.BackToFront);
        // No candidates -> no CB at all (previously an empty Transparents CB was recorded and
        // submitted every frame even for scenes with zero renderables).
        if (sortBackToFront.Count > 0)
        {
            var transparentCmd = Graphics.GetCommandBuffer("Transparents");
            transparentCmd.SetRenderTarget(colorRT.frameBuffer);
            transparentCmd.SetViewport(0, 0, (uint)colorRT.Width, (uint)colorRT.Height);
            if (UsesStencilMask(sortBackToFront))
                transparentCmd.ClearRenderTarget(ClearFlags.Stencil, new Color(0f, 0f, 0f, 0f));
            bool overdrawPass = ctx.RenderingData.DebugView == DebugViewMode.Overdraw;
            transparentCmd.ForceWireframeFill = ctx.RenderingData.DebugView == DebugViewMode.Wireframe;
            transparentCmd.ForceAdditiveNoDepth = overdrawPass;
            DrawRenderables(transparentCmd, sortBackToFront, "RenderOrder", "Transparent", new ViewerData(css), null, false, colorRT,
                overrideMaterial: overdrawPass ? OverdrawMaterial : null, lightGroups: ActiveLightGroups);
            transparentCmd.ForceWireframeFill = false;
            transparentCmd.ForceAdditiveNoDepth = false;
            if (ctx.RenderingData.DebugView == DebugViewMode.ShadedWireframe)
            {
                // Keep each transparent shader's authored alpha, blend, depth test and depth-write
                // state. Only its triangle fill changes to lines for this overlay draw.
                transparentCmd.ForceWireframeFill = true;
                try
                {
                    DrawRenderables(transparentCmd, sortBackToFront, "RenderOrder", "Transparent", new ViewerData(css), null, false, colorRT, lightGroups: ActiveLightGroups);
                }
                finally { transparentCmd.ForceWireframeFill = false; }
            }
            Graphics.Submit(transparentCmd);
        }

        RenderSelectionOutline(ctx);

        RenderUIQueue(css, colorRT, UISurface.World, ctx.RenderingData);
        RenderUIQueue(css, colorRT, UISurface.Camera, ctx.RenderingData);
        RenderStats.EndColorPass();
        MaybeResolveMsaa(ctx);
    }

    /// <summary>
    /// Resolve the multisample camera color into a same-size single-sample target and hand that to
    /// every downstream consumer (post processing, final blit). Everything after this point samples
    /// the camera color as a texture, which a multisample attachment cannot serve.
    /// <para>
    /// This replaces the 2× SSAA stand-in's downsampling blit: the source is now native resolution,
    /// so the resolve is a same-size fixed-function sample average rather than a filtered
    /// downscale of a 4×-pixel image.
    /// </para>
    /// </summary>
    private void MaybeResolveMsaa(ScriptableRenderContext ctx)
    {
        RenderTexture? color = ctx.ColorRT;
        if (color == null)
            return;

        RenderStats.RecordMsaaSamples(color.SampleCount);
        if (!color.IsMultisampled)
            return;

        TextureImageFormat[] formats = CameraColorFormats(ctx);
        RenderTexture resolved = _rtHandles.AllocCameraResolve(color.Width, color.Height, formats);
        var cmd = Graphics.GetCommandBuffer("MsaaResolve");
        cmd.ResolveTexture(color, resolved);
        Graphics.Submit(cmd);
        resolved.MainTexture.Srgb = color.MainTexture.Srgb;
        ctx.ColorRT = resolved;
    }

    private void ExecutePostProcess(ScriptableRenderContext ctx)
    {
        RenderStats.BeginPostFx();
        if (_postProcessEffects.Count > 0)
        {
            CameraSnapshot css = ctx.Snapshot;
            RenderTexture? prepass = ctx.Prepass;
            _postProcessContext.Dispose();
            _postProcessContext.DepthNormals = prepass!;
            _postProcessContext.MotionVectors = ctx.MotionVectors!;
            _postProcessContext.SceneColor = ctx.ColorRT;
            _postProcessContext.Camera = ctx.Camera;
            _postProcessContext.Width = (int)css.PixelWidth;
            _postProcessContext.Height = (int)css.PixelHeight;
            _postProcessContext.PublishTargetColorEncoding = ctx.RenderingData.PublishTargetColorEncoding;
            _postProcessContext.AllowPostProcessAlphaOutput = AllowPostProcessAlphaOutput;
            _postProcessContext.CurrentStage = RenderStage.PostProcess;

            ExecutePostProcessWithUberFusion(_postProcessContext, _postProcessEffects);

            var replacedRTs = _postProcessContext.GetReplacedRTs();
            if (replacedRTs.Count > 0)
            {
                ctx.ColorRT = _postProcessContext.SceneColor;
                for (int i = 0; i < replacedRTs.Count; i++)
                {
                    RenderTexture oldRT = replacedRTs[i];
                    if (!_rtHandles.CameraColor.Owns(oldRT) && !_rtHandles.CameraResolve.Owns(oldRT))
                        RenderTexture.ReleaseTemporaryRT(oldRT);
                }

                // Only another camera in the stack needs the replacement to survive
                // this view. Otherwise ExecuteFinal returns it after presenting. Keep
                // the original HDR/depth target alive for reuse on the next frame.
                if (ctx.RenderingData.StackSkipFinalBlit && ctx.ColorRT != null &&
                    !_rtHandles.CameraColor.Owns(ctx.ColorRT))
                    _rtHandles.CameraColor.Adopt(ctx.ColorRT, pooled: true);
            }
            _postProcessContext.Dispose();
        }
        RenderStats.EndPostFx();
    }

    private void ExecuteFinal(ScriptableRenderContext ctx)
    {
        Camera camera = ctx.Camera;
        RenderingData data = ctx.RenderingData;
        CameraSnapshot css = ctx.Snapshot;
        RenderTexture colorRT = ctx.ColorRT!;
        RenderTexture? target = ctx.Target;
        RenderTexture? prepass = ctx.Prepass;

        var finalCmd = Graphics.GetCommandBuffer("FinalBlit");
        if (RendererKind == RendererKind.Renderer2D && RenderingDebugger.ActiveLightingView2D != LightingDebugView2D.None)
        {
            var debug = RenderingDebugger.ActiveLightingView2D == LightingDebugView2D.FirstLightGroup
                ? _rtHandles.Light2D : _rtHandles.Shadow2D;
            if (debug.RenderTexture is { IsDisposed: false } buffer) finalCmd.Blit(buffer, colorRT);
            else
            {
                finalCmd.SetRenderTarget(colorRT.frameBuffer);
                finalCmd.ClearRenderTarget(ClearFlags.Color, Color.White);
            }
        }
        if (data.DisplayGizmos)
        {
            // 3D binds _CameraDepthTexture either to the prepass depth (prepass exists) or to
            // the editor depth copy made in ExecuteColor. The 2D renderer produces no depth
            // producer at all (its prepass was never rendered or bound), so fall back to a
            // white texture: depth.r == 1 == far plane, i.e. "nothing occludes the gizmos",
            // instead of sampling a stale binding left over from a previous camera.
            if (prepass == null && _editorDepthRT == null)
                finalCmd.SetGlobalTexture("_CameraDepthTexture", Texture2D.LoadDefault(DefaultTexture.White));

            finalCmd.SetRenderTarget(colorRT.frameBuffer);
            finalCmd.SetViewport(0, 0, (uint)colorRT.Width, (uint)colorRT.Height);
            RenderGizmos(finalCmd, css);
            GiProbeVolume.DrawGizmos(css.Scene?.Gi.DebugView == 4);
        }

        bool gammaColorSpace = QualitySettings.ColorSpace == ColorSpace.Gamma;
        // ScreenSpaceOverlay UI belongs on the final presenting camera of the stack (after all
        // Overlay cameras have composited). Drawing it when StackSkipFinalBlit is true would draw
        // every overlay canvas twice and apply the final stack blit's Y-flip to the first copy.
        bool overlayBeforePresent = false;
        if (!data.StackSkipFinalBlit)
        {
            // Vulkan's swapchain has no depth/stencil attachment. Compose masks/cooldowns on
            // the camera target, which owns stencil, before presenting the combined image.
            float forceOpaqueAlpha = AllowPostProcessAlphaOutput ? 0f : 1f;
            overlayBeforePresent = target == null && Graphics.BackendDevice?.Backend == GraphicsBackend.Vulkan;
            RenderTexture presentSource = colorRT;
            if (overlayBeforePresent)
            {
                bool sourceEncoded = !gammaColorSpace && colorRT.MainTexture.Srgb;
                TextureImageFormat[] presentationFormat = sourceEncoded || ctx.UseSrgbLdrTarget
                    ? s_ldrSrgbColorFormat : s_ldrColorFormat;
                presentSource = _rtHandles.AllocPresentation((int)css.ViewportWidth, (int)css.ViewportHeight, presentationFormat);
                presentSource.MainTexture.Srgb = sourceEncoded;
                Material presentationCopy = RenderPipeline.GetBlitMaterial();
                presentationCopy.SetFloat("_FlipY", 1f);
                presentationCopy.SetFloat("_EncodeSrgb", 0f);
                presentationCopy.SetFloat("_ForceOpaqueAlpha", forceOpaqueAlpha);
                finalCmd.Blit(colorRT, presentSource, material: presentationCopy);
                RenderUIQueue(css, presentSource, UISurface.Overlay, data, finalCmd);
                if (OverlayRenderRegistry.HasLayers && !data.SkipUI && !data.IsSceneView)
                {
                    Graphics.Submit(finalCmd);
                    RenderCustomOverlays(css, camera, presentSource, data, isPresentation: true);
                    finalCmd = Graphics.GetCommandBuffer("FinalBlitPresent");
                }
            }
            float? targetFlipY = ResolveOffscreenCameraPresentationFlipY(
                Graphics.BackendDevice?.Backend ?? GraphicsBackend.Null);
            if (ResolveLinearOffscreenPresentationFlipY(
                    Graphics.BackendDevice?.Backend ?? GraphicsBackend.Null,
                    target != null,
                    !gammaColorSpace && colorRT.MainTexture.Srgb,
                    data.PublishTargetColorEncoding) is float linearFlipY)
            {
                targetFlipY = linearFlipY;
            }
            if (target != null && targetFlipY.HasValue)
            {
                Material targetPresentation = RenderPipeline.GetBlitMaterial();
                bool sourceEncoded = !gammaColorSpace && presentSource.MainTexture.Srgb;
                bool destinationHardwareSrgb = TextureSamplingMetadata.IsHardwareSrgb(target.MainTexture.ImageFormat);
                targetPresentation.SetFloat("_FlipY", targetFlipY.Value);
                targetPresentation.SetFloat("_EncodeSrgb", sourceEncoded && !destinationHardwareSrgb ? 1f : 0f);
                targetPresentation.SetFloat("_ForceOpaqueAlpha", forceOpaqueAlpha);
                finalCmd.Blit(
                    presentSource,
                    target,
                    css.ViewportX,
                    css.ViewportY,
                    css.ViewportWidth,
                    css.ViewportHeight,
                    targetPresentation,
                    0,
                    false,
                    false);
            }
            else
            {
                Material? targetPresentation = null;
                GraphicsBackend backend = Graphics.BackendDevice?.Backend ?? GraphicsBackend.Null;
                // Browser WebGPU and WebGL2 canvases are UNORM. Encode linear
                // scene samples once. Desktop sRGB framebuffers do this in hardware.
                bool encodeCanvas = target == null && NeedsCanvasSrgbEncoding(backend,
                    gammaColorSpace, Graphics.BackendDevice?.IsSwapchainSrgb ?? false);
                bool decodeGammaForSrgbSwapchain = target == null
                    && gammaColorSpace
                    && (Graphics.BackendDevice?.IsSwapchainSrgb ?? false);
                if (target != null)
                {
                    bool sourceEncoded = !gammaColorSpace && presentSource.MainTexture.Srgb;
                    bool destinationHardwareSrgb = TextureSamplingMetadata.IsHardwareSrgb(target.MainTexture.ImageFormat);
                    targetPresentation = RenderPipeline.GetBlitMaterial();
                    float defaultFlip = CommandBuffer.ResolveDefaultBlitFlipY(backend);
                    targetPresentation.SetFloat("_FlipY", defaultFlip);
                    targetPresentation.SetFloat("_EncodeSrgb", sourceEncoded && !destinationHardwareSrgb ? 1f : 0f);
                    targetPresentation.SetFloat("_ForceOpaqueAlpha", forceOpaqueAlpha);
                }
                else if (forceOpaqueAlpha > 0.5f || decodeGammaForSrgbSwapchain || encodeCanvas)
                {
                    targetPresentation = RenderPipeline.GetBlitMaterial();
                    float defaultFlip = CommandBuffer.ResolveDefaultBlitFlipY(backend);
                    targetPresentation.SetFloat("_FlipY", defaultFlip);
                    targetPresentation.SetFloat("_EncodeSrgb", encodeCanvas ? 1f : 0f);
                    targetPresentation.SetFloat("_DecodeSrgb", decodeGammaForSrgbSwapchain ? 1f : 0f);
                    targetPresentation.SetFloat("_ForceOpaqueAlpha", forceOpaqueAlpha);
                }
                finalCmd.Blit(
                    presentSource,
                    target,
                    css.ViewportX,
                    css.ViewportY,
                    css.ViewportWidth,
                    css.ViewportHeight,
                    targetPresentation,
                    0,
                    false,
                    false);
            }

            if (!overlayBeforePresent)
                RenderUIQueue(css, target, UISurface.Overlay, data, finalCmd);
        }
        Graphics.Submit(finalCmd);
        if (!data.StackSkipFinalBlit && !overlayBeforePresent && OverlayRenderRegistry.HasLayers && !data.SkipUI && !data.IsSceneView)
        {
            GraphicsBackend activeBackend = Graphics.BackendDevice?.Backend ?? GraphicsBackend.Null;
            bool overlayPresentation = _rtHandles.IsPresentation(target)
                || (target == null && activeBackend == GraphicsBackend.Metal)
                || activeBackend is GraphicsBackend.OpenGL or GraphicsBackend.WebGL2
                    or GraphicsBackend.Direct3D12 or GraphicsBackend.Direct3D11 or GraphicsBackend.WebGPU
                || (target != null && activeBackend == GraphicsBackend.Vulkan);
            RenderCustomOverlays(css, camera, target, data, overlayPresentation);
        }
        // Publish the actual target encoding. Gamma-space rendering and tonemapped linear output
        // both store display-referred sRGB in UNORM targets, so UI/Paper/screenshot consumers must
        // decode them as sRGB before writing to an sRGB swapchain instead of double-encoding.
        if (target != null && !data.StackSkipFinalBlit && data.PublishTargetColorEncoding)
            target.MainTexture.Srgb = gammaColorSpace || colorRT.MainTexture.Srgb ||
                TextureSamplingMetadata.IsHardwareSrgb(target.MainTexture.ImageFormat);
        // No trailing AssignCameraMatrices: nothing consumes GlobalUniforms between here and the
        // next camera's ExecuteSetup assign (gizmos draw earlier in this pass; PipelineReset only
        // touches RT/viewport), and the restore cost 3 matrix inversions + one UBO upload CB.

        var resetCmd = Graphics.GetCommandBuffer("PipelineReset");
        resetCmd.SetRenderTarget(null);
        uint resetWidth = css.PixelWidth;
        uint resetHeight = css.PixelHeight;
        if (Window.InternalWindow != null)
        {
            resetWidth = (uint)Window.InternalWindow.FramebufferSize.X;
            resetHeight = (uint)Window.InternalWindow.FramebufferSize.Y;
        }
        resetCmd.SetViewport(0, 0, resetWidth, resetHeight);
        if (_editorDepthRT != null)
        {
            ReleaseEditorDepthCopy(resetCmd, _editorDepthRT);
            _editorDepthRT = null;
        }
        Graphics.Submit(resetCmd);

        camera.SavePreviousViewProjectionMatrix();

        foreach (ImageEffect effect in _allEffects)
            try { effect.OnPostRender(camera); }
            catch (Exception ex) { LogEffectSkipped(effect, "OnPostRender", ex); }

        // Camera color/prepass stay in RTHandle across frames while size and format match.
        if (prepass != null && !_rtHandles.CameraPrepass.Owns(prepass))
            RenderTexture.ReleaseTemporaryRT(prepass);
        if (!_rtHandles.CameraColor.Owns(colorRT) && !_rtHandles.CameraResolve.Owns(colorRT))
            RenderTexture.ReleaseTemporaryRT(colorRT);
        if (_giAlbedoRT != null)
        {
            RenderTexture.ReleaseTemporaryRT(_giAlbedoRT);
            _giAlbedoRT = null;
        }
    }

    /// <summary>
    /// Preserve camera-target presentation independently of raw RT copies. Null selects
    /// the backend default (<see cref="CommandBuffer.ResolveDefaultBlitFlipY"/>); Metal
    /// reflects its camera projection in Y and undoes that reflection when writing to an
    /// offscreen target.
    /// </summary>
    internal static float? ResolveOffscreenCameraPresentationFlipY(GraphicsBackend backend) =>
        backend switch
        {
            GraphicsBackend.Metal => 1f,
            _ => null,
        };

    internal static bool NeedsCanvasSrgbEncoding(GraphicsBackend backend, bool gamma, bool hardwareSrgb) =>
        backend is GraphicsBackend.WebGPU or GraphicsBackend.WebGL2 && !gamma && !hardwareSrgb;

    /// <summary>
    /// Offscreen camera targets share the backend's native row order for both linear and
    /// sRGB/tonemapped camera buffers (Tonemapper and UberPost preserve rows via fragment
    /// coordinates). Kept for compatibility; null delegates to the default blit policy.
    /// </summary>
    internal static float? ResolveLinearOffscreenPresentationFlipY(
        GraphicsBackend backend, bool hasTarget, bool targetIsSrgb, bool publishTargetColorEncoding) =>
        null;

    /// <summary>
    /// Blit the color RT depth into a depth-only temporary and bind it as _CameraDepthTexture
    /// for the editor grid/gizmo shaders (see the EditorGrid comment in ExecuteColor). Must
    /// leave colorRT as the active draw target: the blit binds the depth-only FBO (zero color
    /// attachments) as the draw framebuffer, and the gizmos-only path (no grid) records no
    /// SetRenderTarget of its own before the color pass is submitted.
    /// </summary>
    private static TextureImageFormat[] CameraColorFormats(ScriptableRenderContext ctx)
        => ctx.IsHdr ? s_hdrColorFormat : ctx.UseSrgbLdrTarget ? s_ldrSrgbColorFormat : s_ldrColorFormat;

    private RenderTexture ResolveOrAllocCameraColor(bool stackShareColor, TextureImageFormat[] colorFormat, int msaaSamples)
    {
        if (stackShareColor && _rtHandles.CameraColor.RenderTexture is { IsDisposed: false } existing)
        {
            if (existing.HasDepthAttachment)
                return existing;

            // Base camera post-processing replaced CameraColor with a depthless RT. Copy its color
            // into a fresh depth-stencil target so the Overlay camera preserves Base color AND gets depth+stencil.
            var replacement = new RenderTexture(
                existing.Width,
                existing.Height,
                hasDepthAttachment: true,
                existing.ColorFormats,
                existing.SampleCount,
                TextureImageFormat.Depth24Stencil8);
            replacement.MainTexture.Srgb = existing.MainTexture.Srgb;
            var copyCmd = Graphics.GetCommandBuffer("StackShareColorCopy");
            copyCmd.Blit(existing, replacement);
            Graphics.Submit(copyCmd);
            _rtHandles.CameraColor.Adopt(replacement, pooled: false);
            return replacement;
        }

        return _rtHandles.AllocCameraColor(true, colorFormat, msaaSamples);
    }

    private static bool UsesStencilMask(List<IRenderable> renderables)
    {
        for (int i = 0; i < renderables.Count; i++)
        {
            IRenderable r = renderables[i];
            if (r.HasRasterStateOverride || r.MaskInteraction != SpriteMaskInteraction.None)
                return true;
            Material? mat = r.GetMaterial();
            if (mat != null && mat.HasProperty("_StencilComp"))
            {
                if (mat._properties.GetFloat("_StencilComp", 8f) != 8f || mat._properties.GetFloat("_StencilOp", 0f) != 0f)
                    return true;
            }
        }
        return false;
    }

    private static ColorSpace OverlayColorSpace(RenderTexture? target)
    {
        if (QualitySettings.ColorSpace == ColorSpace.Gamma) return ColorSpace.Gamma;

        // Metal's sRGB drawable encodes on write. Keep the existing direct overlay
        // output on other backends, which have their own presentation paths.
        if (target == null)
            return Graphics.BackendDevice is { Backend: GraphicsBackend.Metal, IsSwapchainSrgb: true }
                ? ColorSpace.Linear : ColorSpace.Gamma;

        TextureImageFormat format = target.MainTexture.ImageFormat;
        return TextureSamplingMetadata.IsHardwareSrgb(format) || format is TextureImageFormat.Float4 or TextureImageFormat.Float3
            ? ColorSpace.Linear : ColorSpace.Gamma;
    }

    private void RenderCustomOverlays(CameraSnapshot css, Camera camera, RenderTexture? targetRT, in RenderingData data, bool isPresentation)
    {
        GlobalUniforms.SetColorSpace(OverlayColorSpace(targetRT));

        int vpX;
        int vpY;
        uint vpW;
        uint vpH;
        if (targetRT != null)
        {
            if (css.ViewportWidth > 0 && css.ViewportHeight > 0 && !_rtHandles.IsPresentation(targetRT))
            {
                vpX = css.ViewportX;
                vpY = css.ViewportY;
                vpW = css.ViewportWidth;
                vpH = css.ViewportHeight;
            }
            else
            {
                vpX = 0;
                vpY = 0;
                vpW = (uint)targetRT.Width;
                vpH = (uint)targetRT.Height;
            }
        }
        else if (css.ViewportWidth > 0 && css.ViewportHeight > 0)
        {
            vpX = css.ViewportX;
            vpY = css.ViewportY;
            vpW = css.ViewportWidth;
            vpH = css.ViewportHeight;
        }
        else if (Window.InternalWindow != null)
        {
            vpX = 0;
            vpY = 0;
            vpW = (uint)Window.InternalWindow.FramebufferSize.X;
            vpH = (uint)Window.InternalWindow.FramebufferSize.Y;
        }
        else
        {
            vpX = 0;
            vpY = 0;
            vpW = css.PixelWidth;
            vpH = css.PixelHeight;
        }

        var overlayCtx = new OverlayRenderContext(
            css.Scene,
            camera,
            targetRT,
            vpX,
            vpY,
            vpW,
            vpH,
            isPresentation,
            data.IsSceneView,
            data.SkipUI,
            css.View,
            css.Projection);
        OverlayRenderRegistry.RenderAll(in overlayCtx);
        GlobalUniforms.SetColorSpace(QualitySettings.ColorSpace);
    }

    internal static RenderTexture BindEditorDepthCopy(CommandBuffer cmd, RenderTexture colorRT)
    {
        TextureImageFormat depthFormat = colorRT.HasDepthAttachment && colorRT.InternalDepth != null
            ? colorRT.InternalDepth.ImageFormat
            : TextureImageFormat.Depth24f;
        RenderTexture editorDepthRT = RenderTexture.GetTemporaryRT(
            colorRT.Width, colorRT.Height, true, s_editorDepthFormats, depthFormat);
        cmd.SetRenderTargets(editorDepthRT.frameBuffer, colorRT.frameBuffer);
        cmd.BlitFramebuffer(0, 0, colorRT.Width, colorRT.Height,
                            0, 0, editorDepthRT.Width, editorDepthRT.Height,
                            ClearFlags.Depth, BlitFilter.Nearest);
        cmd.SetRenderTarget(colorRT.frameBuffer);
        cmd.SetGlobalTexture("_CameraDepthTexture", editorDepthRT.InternalDepth);
        return editorDepthRT;
    }

    /// <summary>
    /// Drop the _CameraDepthTexture global binding made by <see cref="BindEditorDepthCopy"/>
    /// before returning the depth copy to the temporary pool, so a later pass or camera cannot
    /// sample the recycled texture.
    /// </summary>
    internal static void ReleaseEditorDepthCopy(CommandBuffer cmd, RenderTexture editorDepthRT)
    {
        cmd.ClearGlobalTexture("_CameraDepthTexture");
        RenderTexture.ReleaseTemporaryRT(editorDepthRT);
    }

    /// <summary>
    /// A prepass (full-scene depth/normals/motion draw) is required when the camera clear flags
    /// cannot initialize the color RT depth in-place (Depth/Nothing need a blit source) or when
    /// renderer features request prepass buffers. Editor grid/gizmos no longer force a prepass;
    /// they consume a depth-only copy of the color RT depth instead (see ExecuteColor).
    /// </summary>
    internal static bool RequiresPrepass(
        CameraClearFlags clearFlags,
        RenderFeatureRequirements requirements)
        => clearFlags is CameraClearFlags.Depth or CameraClearFlags.Nothing
            || requirements != RenderFeatureRequirements.None;

    /// <summary>Depth copy between the shadow atlas and its static-layer cache, scoped to the
    /// allocated tile bounding box on backends that support sub-rect depth copies.</summary>
    private static void BlitShadowAtlasDepth(RenderTexture source, RenderTexture destination, string name)
    {
        int size = ShadowAtlas.GetSize();
        int blitW = size;
        int blitH = size;
        GraphicsBackend backend = Graphics.BackendDevice?.Backend ?? GraphicsBackend.Null;
        // D3D12 CopyTextureRegion forbids non-null srcBox on depth-stencil formats; Vulkan/OpenGL/Null
        // support sub-rect depth copies cleanly, avoiding copying unused padding of the 4096^2 atlas.
        if (backend is GraphicsBackend.Vulkan or GraphicsBackend.OpenGL or GraphicsBackend.Null)
        {
            Int2 used = ShadowAtlas.GetUsedBounds();
            if (used.X > 0 && used.Y > 0)
            {
                blitW = Maths.Clamp(used.X, 1, size);
                blitH = Maths.Clamp(used.Y, 1, size);
            }
        }
        using var cmd = Graphics.GetCommandBuffer(name);
        cmd.SetRenderTargets(destination.frameBuffer, source.frameBuffer);
        cmd.BlitFramebuffer(0, 0, blitW, blitH, 0, 0, blitW, blitH, ClearFlags.Depth, BlitFilter.Nearest);
        Graphics.Submit(cmd);
    }

    private static ulong ComputeShadowCacheKey(SceneLightSystem lightSystem, Float3 cameraPosition,
        IReadOnlyList<IRenderable> renderables, bool staticSubsetOnly = false)
    {
        // Play Mode dynamic casters cannot prove pose stability across frames, so Play Mode bails
        // to the layered static+dynamic cache whenever a dynamic shadow caster exists.
        // In Edit Mode (!Application.IsPlaying), non-static MeshRenderable and SkinnedMeshRenderable
        // instances carry deterministic Transform.WorldVersion + skeleton pose versions, enabling
        // whole-atlas shadow caching across Scene View orbit/inspection frames until any caster moves.
        bool allowEditWholeAtlasCache = !staticSubsetOnly && !Application.IsPlaying;
        float shadowDistance = lightSystem.Directional is DirectionalLight dir
            ? Maths.Min(Maths.Max(0f, dir.ShadowDistance), QualitySettings.ShadowDistance)
            : 150f;
        float bucket = MathF.Max(0.5f, shadowDistance / 16f);
        int bx = (int)MathF.Floor(cameraPosition.X / bucket);
        int by = (int)MathF.Floor(cameraPosition.Y / bucket);
        int bz = (int)MathF.Floor(cameraPosition.Z / bucket);
        Float3 bucketCenter = new((bx + 0.5f) * bucket, (by + 0.5f) * bucket, (bz + 0.5f) * bucket);
        // When only directional shadows are active, dynamic casters strictly beyond shadowDistance
        // of the quantized camera bucket cannot enter any cascade; skipping them keeps the cache key
        // invariant as distant non-static objects enter or leave the camera frustum during rotation.
        bool filterDynamicByDirectionalRange = lightSystem.ShadowCasters.Count == 0 && shadowDistance > 0f;
        float maxDynamicShadowDistSq = shadowDistance * shadowDistance;

        ulong hash = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;
        int keyedCount = 0;
        for (int i = 0; i < renderables.Count; i++)
        {
            IRenderable renderable = renderables[i];
            if (renderable.ShadowCastingMode == ShadowCastingMode.Off)
                continue;
            if (!renderable.IsStaticForShadows)
            {
                if (staticSubsetOnly)
                    continue;
                if (filterDynamicByDirectionalRange)
                {
                    renderable.GetCullingData(out bool isRend, out AABB bounds);
                    if (isRend && DistanceSqPointToAabb(bucketCenter, bounds) > maxDynamicShadowDistSq)
                        continue;
                }
                if (!allowEditWholeAtlasCache || renderable.ShadowCasterVersion == 0)
                    return 0;
            }
            GameObject? owner = renderable.GetOwner();
            if (owner != null)
                hash = MixShadowCacheKey(hash, (ulong)(uint)owner.InstanceID, prime);
            hash = MixShadowCacheKey(hash, renderable.ShadowCasterVersion, prime);
            hash = MixShadowCacheKey(hash, (ulong)renderable.ShadowCastingMode, prime);
            keyedCount++;
        }

        hash = MixShadowCacheKey(hash, (ulong)keyedCount, prime);
        // Camera position enters the key only quantized: cascade fit drifts continuously with
        // the camera, but a stale fit inside one bucket is visually indistinguishable, and the
        // exact float key defeated the cache on every scene-view camera move (the dominant
        // editor case). Bucket = shadowDistance/16 so error stays a small fraction of a cascade.
        hash = MixShadowCacheKey(hash, (ulong)bx, prime);
        hash = MixShadowCacheKey(hash, (ulong)by, prime);
        hash = MixShadowCacheKey(hash, (ulong)bz, prime);
        hash = MixShadowCacheKey(hash, (ulong)ShadowAtlas.GetSize(), prime);
        hash = MixShadowCacheKey(hash, (ulong)QualitySettings.Tier, prime);
        hash = MixShadowCacheKey(hash, (ulong)QualitySettings.Version, prime);

        if (lightSystem.Directional is not Light directional)
        {
            hash = MixShadowCacheKey(hash, 0, prime);
        }
        else
        {
            hash = MixLightShadowCacheKey(hash, directional, prime);
        }

        IReadOnlyList<IRenderableLight> casters = lightSystem.ShadowCasters;
        hash = MixShadowCacheKey(hash, (ulong)casters.Count, prime);
        for (int i = 0; i < casters.Count; i++)
        {
            if (casters[i] is not Light light)
                return 0;
            hash = MixLightShadowCacheKey(hash, light, prime);
        }

        return hash;
    }

    private static ulong MixLightShadowCacheKey(ulong hash, Light light, ulong prime)
    {
        hash = MixShadowCacheKey(hash, (ulong)light.GetLightID(), prime);
        hash = MixShadowCacheKey(hash, light.Transform.Version, prime);
        hash = MixShadowCacheKey(hash, light.DoCastShadows() ? 1UL : 0UL, prime);
        hash = MixShadowCacheKey(hash, (ulong)light.ShadowQuality, prime);
        hash = MixShadowCacheKey(hash, (ulong)BitConverter.SingleToInt32Bits(light.ShadowBias), prime);
        hash = MixShadowCacheKey(hash, (ulong)BitConverter.SingleToInt32Bits(light.ShadowNormalBias), prime);
        hash = MixShadowCacheKey(hash, (ulong)BitConverter.SingleToInt32Bits(light.ShadowStrength), prime);

        switch (light)
        {
            case DirectionalLight directional:
                hash = MixShadowCacheKey(hash, (ulong)directional.ShadowResolution, prime);
                hash = MixShadowCacheKey(hash, (ulong)directional.Cascades, prime);
                hash = MixShadowCacheKey(hash, (ulong)BitConverter.SingleToInt32Bits(directional.ShadowDistance), prime);
                hash = MixShadowCacheKey(hash, (ulong)directional.SplitMode, prime);
                hash = MixShadowCacheKey(hash, (ulong)BitConverter.SingleToInt32Bits(directional.Cascade2Split), prime);
                hash = MixShadowCacheKey(hash, (ulong)BitConverter.SingleToInt32Bits(directional.Cascade4Splits.X), prime);
                hash = MixShadowCacheKey(hash, (ulong)BitConverter.SingleToInt32Bits(directional.Cascade4Splits.Y), prime);
                hash = MixShadowCacheKey(hash, (ulong)BitConverter.SingleToInt32Bits(directional.Cascade4Splits.Z), prime);
                hash = MixShadowCacheKey(hash, (ulong)BitConverter.SingleToInt32Bits(directional.CascadeBlendWidth), prime);
                hash = MixShadowCacheKey(hash, (ulong)BitConverter.SingleToInt32Bits(directional.ShadowFadeFraction), prime);
                hash = MixShadowCacheKey(hash, (ulong)BitConverter.SingleToInt32Bits(directional.ShadowPancakeDepth), prime);
                break;
            case PointLight point:
                hash = MixShadowCacheKey(hash, (ulong)point.ShadowResolution, prime);
                hash = MixShadowCacheKey(hash, (ulong)BitConverter.SingleToInt32Bits(point.Range), prime);
                break;
            case SpotLight spot:
                hash = MixShadowCacheKey(hash, (ulong)spot.ShadowResolution, prime);
                hash = MixShadowCacheKey(hash, (ulong)BitConverter.SingleToInt32Bits(spot.Range), prime);
                hash = MixShadowCacheKey(hash, (ulong)BitConverter.SingleToInt32Bits(spot.SpotAngle), prime);
                break;
        }

        return hash;
    }

    private static ulong MixShadowCacheKey(ulong hash, ulong value, ulong prime) => (hash ^ value) * prime;

    private static float DistanceSqPointToAabb(Float3 p, in AABB bounds)
    {
        float dx = p.X < bounds.Min.X ? bounds.Min.X - p.X : (p.X > bounds.Max.X ? p.X - bounds.Max.X : 0f);
        float dy = p.Y < bounds.Min.Y ? bounds.Min.Y - p.Y : (p.Y > bounds.Max.Y ? p.Y - bounds.Max.Y : 0f);
        float dz = p.Z < bounds.Min.Z ? bounds.Min.Z - p.Z : (p.Z > bounds.Max.Z ? p.Z - bounds.Max.Z : 0f);
        return dx * dx + dy * dy + dz * dz;
    }

    internal static Float3 ApplyViewLightOverrides(in RenderingData data, List<IRenderableLight> lights)
    {
        // Sky illumination belongs to the authored environment, independently of
        // Scene's temporary object lights and Unlit diagnostic rendering.
        IRenderableLight? sun = lights.FirstOrDefault(
            static l => l.GetLightType() == LightType.Directional);
        Float3 sunDirection = sun != null ? sun.GetLightDirection()
            : Float3.Normalize(new Float3(0.5f, 0.7f, 0.5f));
        if (data.IsSceneView && data.SceneViewLights is { } viewLights)
        {
            lights.Clear();
            for (int i = 0; i < viewLights.Count; i++)
                lights.Add(viewLights[i]);
        }
        if (data.DebugView == DebugViewMode.Unlit)
            lights.Clear();
        return sunDirection;
    }

    internal static Scene.AmbientLightParams ResolveViewAmbient(Scene scene, in RenderingData data)
        => data.IsSceneView && data.SceneViewAmbient.HasValue ? data.SceneViewAmbient.Value : scene.Ambient;

    // Fog + ambient share one command buffer instead of nine separate submissions.
    private static void UploadEnvironmentUniforms(Scene scene, in RenderingData data, Float3 cameraPosition)
    {
        using var cmd = Graphics.GetCommandBuffer("EnvironmentUniforms");

        Scene.FogParams fog = scene.Fog;
        Float4 fogParams = Float4.Zero;
        fogParams.X = fog.Density / 1.2011224f;
        fogParams.Y = fog.Density / 0.693147181f;
        float fogRange = fog.End - fog.Start;
        if (MathF.Abs(fogRange) < 0.0001f) fogRange = 0.0001f;
        fogParams.Z = -1.0f / fogRange;
        fogParams.W = fog.End / fogRange;

        cmd.SetGlobalColor("_FogColor", fog.Color);
        cmd.SetGlobalVector("_FogParams", fogParams);
        cmd.SetGlobalVector("_FogStates", new Float3(
            fog.Mode == Scene.FogParams.FogMode.Linear ? 1 : 0,
            fog.Mode == Scene.FogParams.FogMode.Exponential ? 1 : 0,
            fog.Mode == Scene.FogParams.FogMode.ExponentialSquared ? 1 : 0
        ));

        Scene.AmbientLightParams ambient = ResolveViewAmbient(scene, in data);
        cmd.SetGlobalVector("_AmbientMode", new Float2(
            ambient.Mode == Scene.AmbientLightParams.AmbientMode.Uniform ? 1 : 0,
            ambient.Mode == Scene.AmbientLightParams.AmbientMode.Hemisphere ? 1 : 0
        ));
        cmd.SetGlobalColor("_AmbientColor", ambient.Color);
        cmd.SetGlobalColor("_AmbientSkyColor", ambient.SkyColor);
        cmd.SetGlobalColor("_AmbientGroundColor", ambient.GroundColor);
        cmd.SetGlobalFloat("_AmbientStrength", (float)ambient.Strength);
        cmd.SetGlobalColor("_SubtractiveShadowColor", scene.BakedLighting.SubtractiveShadowColor);

        HeightFogConstants heightFog = HeightFogPacking.Pack(in scene.HeightFog, cameraPosition);
        cmd.SetGlobalVector("_HeightFogFirstData", heightFog.FirstData);
        cmd.SetGlobalVector("_HeightFogSecondData", heightFog.SecondData);
        cmd.SetGlobalVector("_HeightFogCommonData", heightFog.CommonData);
        cmd.SetGlobalVector("_HeightFogInscatterData", heightFog.InscatterData);
        cmd.SetGlobalVector("_HeightFogColor", heightFog.Color);
        cmd.SetGlobalVector("_HeightFogInscatteringColor", heightFog.InscatteringColor);

        Graphics.Submit(cmd);
    }

    // ─────────────────────── UI ───────────────────────

    // Release nodes at the end of each pass: after Stop there may be no next UI pass
    // to drop the last frame's canvas and its collectible script components.
    private static readonly List<CanvasRenderNode> s_uiTmp = new(64);
    private readonly UIBatchComposer _uiOverlayBatches = new();
    private readonly UIBatchComposer _uiWorldBatches = new();

    /// <summary>
    /// Draws the screen-space UI for one surface (Camera or Overlay) of a camera. Collects the scene's
    /// UI render items, sorts them by canvas/hierarchy order, sets an orthographic screen projection, and
    /// draws each item's baked mesh with its material's UI pass through a command buffer. World-space
    /// canvases are not handled here (they render alongside the scene transparents).
    /// </summary>
    private void RenderUIQueue(
        CameraSnapshot css,
        RenderTexture? targetRT,
        UISurface surface,
        in RenderingData data,
        CommandBuffer? recordedCommandBuffer = null)
    {
        RenderStats.BeginUIPass();
        try
        {
            RenderUIQueueCore(css, targetRT, surface, data, recordedCommandBuffer);
        }
        finally
        {
            RenderStats.EndUIPass();
        }
    }

    private void RenderUIQueueCore(
        CameraSnapshot css,
        RenderTexture? targetRT,
        UISurface surface,
        in RenderingData data,
        CommandBuffer? recordedCommandBuffer = null)
    {
        if (surface == UISurface.World || surface == UISurface.Camera) { RenderUIWorldCore(css, targetRT, surface, data); return; }
        // Screen-space UI is game-view only. In the scene view every canvas is drawn world-space instead
        // (see RenderUIWorld), so it can be seen and edited in 3D.
        if (data.SkipUI || data.IsSceneView) return;

        // Tell every screen-space GameCanvas the surface size so its design-pixel layout matches the
        // orthographic projection built below; canvases rebuild themselves when this changes.
        Float2? prevOverride = CanvasRegistry.ScreenSizeOverride;
        GraphicsBackend activeBackend = Graphics.BackendDevice?.Backend ?? GraphicsBackend.Null;
        bool presentation = _rtHandles.IsPresentation(targetRT)
            || (targetRT == null && activeBackend == GraphicsBackend.Metal)
            || activeBackend is GraphicsBackend.OpenGL or GraphicsBackend.WebGL2
                or GraphicsBackend.Direct3D12 or GraphicsBackend.Direct3D11 or GraphicsBackend.WebGPU
            || (targetRT != null && activeBackend == GraphicsBackend.Vulkan);
        uint uiWidth = css.ViewportWidth > 0 ? css.ViewportWidth : css.PixelWidth;
        uint uiHeight = css.ViewportHeight > 0 ? css.ViewportHeight : css.PixelHeight;
        CanvasRegistry.ScreenSizeOverride = new Float2(uiWidth, uiHeight);
        try
        {
            bool multiScene = _frameContext.Camera != null
                && ShouldCollectMultiScene(_frameContext.Camera, _frameContext.Camera.RenderScene, in data);
            using (s_overlayMarker.Auto())
                CanvasRegistry.CollectRenderNodesMultiScene(css.Scene, surface, s_uiTmp, camera: null, multiScene);
            if (s_uiTmp.Count == 0) return;

            // Items arrive in per-canvas hierarchy order; stable-sort by SortKey across canvases.
            s_uiTmp.Sort(static (a, b) => a.SortKey.CompareTo(b.SortKey));

            GlobalUniforms.SetColorSpace(OverlayColorSpace(targetRT));

            // RectTransform layout is bottom-left / +Y-up, while the final target is addressed
            // top-left on Vulkan. Reverse the orthographic Y range so a positive anchored Y
            // still moves a screen-space Canvas element toward the top of the presented image.
            Float4x4 uiProjection = presentation
                ? Float4x4.CreateOrthoOffCenter(0, uiWidth, 0, uiHeight, -1000f, 1000f)
                : BuildScreenOrtho(uiWidth, uiHeight);
            AssignCameraMatrices(Float4x4.Identity, uiProjection);

            CommandBuffer cmd = recordedCommandBuffer ?? Graphics.GetCommandBuffer("UI");
            if (targetRT != null)
            {
                cmd.SetRenderTarget(targetRT.frameBuffer);
                if (css.ViewportWidth > 0 && css.ViewportHeight > 0)
                    cmd.SetViewport(css.ViewportX, css.ViewportY, css.ViewportWidth, css.ViewportHeight);
                else
                    cmd.SetViewport(0, 0, (uint)targetRT.Width, (uint)targetRT.Height);
            }
            else
            {
                cmd.SetRenderTarget(null);
                if (css.ViewportWidth > 0 && css.ViewportHeight > 0)
                    cmd.SetViewport(css.ViewportX, css.ViewportY, css.ViewportWidth, css.ViewportHeight);
                else
                    cmd.SetViewport(0, 0, (uint)Window.InternalWindow.FramebufferSize.X, (uint)Window.InternalWindow.FramebufferSize.Y);
            }

            DrawUIItems(cmd, s_uiTmp, new ViewerData(css), _uiOverlayBatches);
            if (recordedCommandBuffer == null)
            {
                Graphics.Submit(cmd);
                // A separately submitted UI command buffer has already been queued. It is safe
                // to restore the game camera now because the later UBO upload follows the draw.
                GlobalUniforms.SetColorSpace(QualitySettings.ColorSpace);
                AssignCameraMatrices(css.View, css.Projection);
            }
        }
        finally
        {
            s_uiTmp.Clear();
            CanvasRegistry.ScreenSizeOverride = prevOverride;
        }
    }

    /// <summary>
    /// Draws world-space and screen-space-camera UI canvases into the camera color RT using the
    /// camera's own view/projection (already current after the transparents pass).
    /// </summary>
    private void RenderUIWorldCore(CameraSnapshot css, RenderTexture? targetRT, UISurface surface, in RenderingData data)
    {
        if (data.SkipUI) return;
        if (surface == UISurface.Camera && data.IsSceneView) return;

        // Provide the active surface size so ScreenSpaceCamera (and scene-view editor) canvases lay out
        // against the camera's real pixel dimensions.
        Float2? prevOverride = CanvasRegistry.ScreenSizeOverride;
        if (data.IsSceneView || surface == UISurface.Camera)
            CanvasRegistry.ScreenSizeOverride = new Float2(css.PixelWidth, css.PixelHeight);
        try
        {
            bool multiScene = _frameContext.Camera != null
                && ShouldCollectMultiScene(_frameContext.Camera, _frameContext.Camera.RenderScene, in data);
            if (data.IsSceneView)
                CanvasRegistry.CollectSceneViewRenderNodesMultiScene(css.Scene, _frameContext.Camera, s_uiTmp, multiScene);
            else
                CanvasRegistry.CollectRenderNodesMultiScene(css.Scene, surface, s_uiTmp,
                    surface == UISurface.Camera ? _frameContext.Camera : null, multiScene);
            if (s_uiTmp.Count == 0) return;

            s_uiTmp.Sort(static (a, b) => a.SortKey.CompareTo(b.SortKey));

            var cmd = Graphics.GetCommandBuffer(surface == UISurface.Camera ? "UICamera" : "UIWorld");
            if (targetRT != null)
            {
                cmd.SetRenderTarget(targetRT.frameBuffer);
                cmd.SetViewport(0, 0, (uint)targetRT.Width, (uint)targetRT.Height);
            }
            DrawUIItems(cmd, s_uiTmp, new ViewerData(css), _uiWorldBatches);
            Graphics.Submit(cmd);
            if (surface == UISurface.World)
                RecordWorldOcclusionProbes(css, targetRT);
        }
        finally
        {
            s_uiTmp.Clear();
            CanvasRegistry.ScreenSizeOverride = prevOverride;
        }
    }

    /// <summary>
    /// B7b — records one occlusion probe per pending world-surface click: the panel's quad is
    /// re-drawn into the same depth attachment with a single-pixel scissor at the click point,
    /// color writes blended out (Src=Zero, Dst=One), depth write off and depth test LEqual —
    /// the wrapped occlusion query then answers "would the panel be visible at this pixel"
    /// with the scene's depth/stencil/clip/MSAA state fully in effect. Runs after the regular
    /// UI draws in its own command buffer so a frame without UI items still probes.
    /// </summary>
    private void RecordWorldOcclusionProbes(CameraSnapshot css, RenderTexture? targetRT)
    {
        var device = Graphics.Device;
        if (device is null || !device.SupportsOcclusionQueries)
            return;
        IWorldOcclusionProbe[] probes = WorldOcclusionProbes.Snapshot();
        if (probes.Length == 0)
            return;

        var viewer = new ViewerData(css);
        var viewProjection = viewer.ProjectionMatrix * viewer.ViewMatrix;
        int viewportWidth = targetRT?.Width ?? (int)viewer.PixelWidth;
        int viewportHeight = targetRT?.Height ?? (int)viewer.PixelHeight;

        var cmd = Graphics.GetCommandBuffer("UIWorldOcclusionProbes");
        if (targetRT != null)
        {
            cmd.SetRenderTarget(targetRT.frameBuffer);
            cmd.SetViewport(0, 0, (uint)targetRT.Width, (uint)targetRT.Height);
        }

        foreach (IWorldOcclusionProbe probe in probes)
        {
            if (!probe.TryGetProbePixel(viewProjection, viewportWidth, viewportHeight, out int pixelX, out int pixelY))
            {
                Runtime.Debug.Log($"[OcclusionProbe] id={probe.QueryId} no-pixel (off-screen?)");
                continue;
            }
            Runtime.Debug.Log($"[OcclusionProbe] id={probe.QueryId} pixel=({pixelX},{pixelY}) viewport={viewportWidth}x{viewportHeight} meshVT={probe.ProbeMesh?.VertexCount ?? -1} pass={probe.ProbePass}");

            pixelX = Math.Clamp(pixelX, 0, Math.Max(0, viewportWidth - 1));
            pixelY = Math.Clamp(pixelY, 0, Math.Max(0, viewportHeight - 1));
            cmd.SetScissor(pixelX, pixelY, 1, 1);
            cmd.BeginOcclusionQuery(probe.QueryId);
            // The raster override keeps the probe a pure depth visibility test: the fragment's
            // contribution is blended to exactly zero (Src=Zero/Dst=One/Add leaves the target
            // unchanged), depth is tested LEqual but never written, and nothing touches stencil.
            var raster = new RasterizerState
            {
                DepthTest = true,
                DepthWrite = false,
                Depth = RasterizerState.DepthMode.Lequal,
                // Color contribution blended to exactly zero (Src=Zero/Dst=One/Add): the pass
                // disables color writes without a dedicated write-mask knob.
                DoBlend = true,
                BlendSrc = RasterizerState.Blending.Zero,
                BlendDst = RasterizerState.Blending.One,
                Blend = RasterizerState.BlendMode.Add,
                CullFace = RasterizerState.PolyFace.None,
                StencilEnabled = false,
            };
            cmd.DrawMesh(probe.ProbeMesh, probe.ProbeMaterial, probe.ProbePass, probe.ProbeModel,
                rasterOverride: raster);
            cmd.EndOcclusionQuery(probe.QueryId);
            cmd.DisableScissor();
        }
        Graphics.Submit(cmd);
    }

    private void DrawUIItems(CommandBuffer cmd, IReadOnlyList<CanvasRenderNode> items, ViewerData viewer, UIBatchComposer composer)
    {
        composer.Compose(items, viewer);

        // GetPassesWithTag allocates a fresh list per call, and UI items are drawn back-to-back with the
        // same shared material - so memoize the resolved pass index for the last shader seen instead of
        // re-querying (and allocating) for every one of potentially hundreds of items each frame.
        Shader? cachedShader = null;
        int cachedPass = -1;
        CanvasClipState lastClip = CanvasClipState.None;
        bool haveClip = false;

        bool usesStencil = false;
        IReadOnlyList<UIBatchDraw> draws = composer.Draws;
        for (int i = 0; i < draws.Count; i++)
        {
            if (!draws[i].Clip.UsesStencil) continue;
            usesStencil = true;
            break;
        }
        if (usesStencil)
            cmd.ClearRenderTarget(ClearFlags.Stencil, new Color(0f, 0f, 0f, 0f));

        for (int i = 0; i < draws.Count; i++)
        {
            UIBatchDraw item = draws[i];
            Material material = item.Material;
            if (material == null || material.Shader.IsNotValid()) continue;

            PropertyState properties = item.Properties;
            Mesh mesh = item.Mesh;
            Float4x4 model = item.Model;
            if (mesh == null || mesh.VertexCount <= 0) continue;

            // UI materials carry a single pass tagged RenderOrder=UI.
            int uiPass;
            if (ReferenceEquals(material.Shader, cachedShader))
                uiPass = cachedPass;
            else
            {
                var uiPasses = material.Shader.GetPassesWithTag("RenderOrder", "UI");
                uiPass = uiPasses.Count > 0 ? uiPasses[0] : -1;
                cachedShader = material.Shader;
                cachedPass = uiPass;
            }
            if (uiPass < 0) continue;

            // Ensure vertex-stream shader keywords match the UI mesh so GLSL backends (OpenGL/WebGL2)
            // bind vertexTexCoord0, vertexTexCoord1, and vertexColor instead of falling back to (0,0)/white.
            material.SetKeyword("HAS_UV", mesh.HasUV);
            material.SetKeyword("HAS_UV2", mesh.HasUV2);
            material.SetKeyword("HAS_COLORS", mesh.HasColors || mesh.HasColors32);

            // Rect clipping remains per-fragment so it follows rotation, scale and rounded corners.
            // Stencil masks alter only the backend-neutral raster state for this draw; the UI shader
            // and Canvas node remain package-agnostic.
            string? uiLabel = FrameDebugger.IsCapturing ? $"UI Batch #{i}" : null;
            if (item.Clip.UsesStencil)
            {
                CanvasClipState itemClip = item.Clip;
                RasterizerState raster = material.Shader.GetPass(uiPass).State;
                ConfigureUIStencilState(in itemClip, ref raster);
                cmd.DrawMesh(mesh, material, uiPass, model, properties, rasterOverride: raster, debugObjectName: uiLabel);
            }
            else
            {
                cmd.DrawMesh(mesh, material, uiPass, model, properties, debugObjectName: uiLabel);
            }
            RenderStats.RecordUIDraw(item.VertexCount, item.IndexCount);
            RenderStats.RecordUIBatch();
            if (!haveClip || !lastClip.Equals(item.Clip))
            {
                RenderStats.RecordClipStateChange(item.Clip.UsesStencil);
                lastClip = item.Clip;
                haveClip = true;
            }
        }

        // Leave the scissor test off so the next command buffer isn't clipped.
        cmd.DisableScissor();
    }

    private static void ConfigureUIStencilState(in CanvasClipState clip, ref RasterizerState raster)
    {
        raster.StencilEnabled = true;
        raster.StencilReadMask = byte.MaxValue;
        raster.StencilFailOp = RasterizerState.StencilOp.Keep;
        raster.StencilZFailOp = RasterizerState.StencilOp.Keep;
        if (clip.IsStencilWrite)
        {
            // A nested mask increments only fragments that already carry its parent's value. The
            // ensuing descendants test the incremented value, giving deterministic nested clipping
            // without reserving one stencil bit per nesting level.
            raster.StencilFunc = clip.StencilReference == 0
                ? RasterizerState.StencilFunction.Always
                : RasterizerState.StencilFunction.Equal;
            raster.StencilRef = checked((int)clip.StencilReference);
            raster.StencilWriteMask = byte.MaxValue;
            raster.StencilPassOp = RasterizerState.StencilOp.Incr;
            if (clip.SuppressStencilWriterColor)
            {
                // The stencil writer must retain its geometry but not affect the color target.
                // Source=0, destination=1 is portable across all three backends and leaves every
                // color channel unchanged without introducing a backend-specific color-write API.
                raster.DoBlend = true;
                raster.BlendSrc = RasterizerState.Blending.Zero;
                raster.BlendDst = RasterizerState.Blending.One;
                raster.Blend = RasterizerState.BlendMode.Add;
            }
            return;
        }

        if (clip.IsStencilUnwind)
        {
            raster.StencilFunc = RasterizerState.StencilFunction.Equal;
            raster.StencilRef = checked((int)clip.StencilReference);
            raster.StencilWriteMask = byte.MaxValue;
            raster.StencilPassOp = RasterizerState.StencilOp.Decr;
            raster.DoBlend = true;
            raster.BlendSrc = RasterizerState.Blending.Zero;
            raster.BlendDst = RasterizerState.Blending.One;
            raster.Blend = RasterizerState.BlendMode.Add;
            return;
        }

        raster.StencilFunc = RasterizerState.StencilFunction.Equal;
        raster.StencilRef = checked((int)clip.StencilDepth);
        raster.StencilWriteMask = 0;
        raster.StencilPassOp = RasterizerState.StencilOp.Keep;
    }

    internal static Float4x4 BuildScreenOrtho(uint width, uint height)
        => Float4x4.CreateOrthoOffCenter(0, width, height, 0, -1000f, 1000f);

    private void ExecutePostProcessWithUberFusion(RenderContext context, List<ImageEffect> effects)
    {
        // Fuse contiguous [Bloom?, Tonemap, ColorGradingLut?] into a single full-res UberPost pass.
        int tonemapIdx = -1;
        for (int i = 0; i < effects.Count; i++)
        {
            if (effects[i] is TonemapperEffect)
            {
                tonemapIdx = i;
                break;
            }
        }
        if (tonemapIdx < 0)
        {
            ExecuteImageEffects(context, effects);
            return;
        }

        BloomEffect? bloom = tonemapIdx > 0 && effects[tonemapIdx - 1] is BloomEffect b ? b : null;
        int startIdx = bloom != null ? tonemapIdx - 1 : tonemapIdx;
        TonemapperEffect tonemap = (TonemapperEffect)effects[tonemapIdx];
        ColorGradingLutEffect? lut = tonemapIdx + 1 < effects.Count && effects[tonemapIdx + 1] is ColorGradingLutEffect l ? l : null;
        int endIdx = lut != null ? tonemapIdx + 1 : tonemapIdx;
        if (startIdx == endIdx)
        {
            ExecuteImageEffects(context, effects);
            return;
        }

        if (startIdx > 0)
        {
            _postFxScratch.Clear();
            for (int i = 0; i < startIdx; i++) _postFxScratch.Add(effects[i]);
            ExecuteImageEffects(context, _postFxScratch);
        }

        RenderUberPost(context, bloom, tonemap, lut);

        if (endIdx + 1 < effects.Count)
        {
            _postFxScratch.Clear();
            for (int i = endIdx + 1; i < effects.Count; i++) _postFxScratch.Add(effects[i]);
            ExecuteImageEffects(context, _postFxScratch);
        }
    }

    private void RenderUberPost(RenderContext context, BloomEffect? bloom, TonemapperEffect tonemap, ColorGradingLutEffect? lut)
    {
        _uberPostMaterial ??= new Material(Shader.LoadDefault(DefaultShader.UberPost));
        if (_uberFallbackBlack == null || _uberFallbackBlack.IsDisposed)
            _uberFallbackBlack = Texture2D.LoadDefault(DefaultTexture.Emission);

        TonemapperType type = tonemap.ResolvedType();
        _uberPostMaterial.SetKeyword("TONEMAP_NONE", type == TonemapperType.None);
        _uberPostMaterial.SetKeyword("TONEMAP_MELON", type == TonemapperType.Melon);
        _uberPostMaterial.SetKeyword("TONEMAP_ACES", type == TonemapperType.ACES);
        _uberPostMaterial.SetKeyword("TONEMAP_ACES_SIMPLE", type == TonemapperType.ACESSimple);
        _uberPostMaterial.SetKeyword("TONEMAP_AGX", type == TonemapperType.AgX);
        _uberPostMaterial.SetKeyword("TONEMAP_REINHARD_SIMPLE", type == TonemapperType.ReinhardSimple);
        _uberPostMaterial.SetKeyword("TONEMAP_REINHARD_LUMA", type == TonemapperType.ReinhardLuma);
        _uberPostMaterial.SetKeyword("TONEMAP_REINHARD_WHITE", type == TonemapperType.ReinhardWhitePreserving);
        _uberPostMaterial.SetKeyword("TONEMAP_ROMBINDAHOUSE", type == TonemapperType.RomBinDaHouse);
        _uberPostMaterial.SetKeyword("TONEMAP_UNCHARTED2", type == TonemapperType.Uncharted2);

        // UberPost samples via fragment coordinates (SV_Position / gl_FragCoord), which preserve
        // attachment row order for both HDR (Short4) and LDR (Color4b) targets on every backend.
        float forceOpaqueAlpha = context.AllowPostProcessAlphaOutput ? 0f : 1f;

        Texture2D? lutA = null, lutB = null;
        float lutBlend = 0f, lutContribution = 0f;
        if (lut != null)
            lut.ResolveSettings(out lutA, out lutB, out lutBlend, out lutContribution);

        bool gammaColorSpace = QualitySettings.ColorSpace == ColorSpace.Gamma;
        bool presentationTarget = context.PublishTargetColorEncoding && !gammaColorSpace;
        TextureImageFormat[] ldrFormats = presentationTarget
            ? s_ldrSrgbColorFormat
            : s_ldrColorFormat;

        using var cmd = Graphics.GetCommandBuffer("UberPost");
        List<RenderTexture>? bloomMips = null;
        RenderTexture? bloomRT = null;
        if (bloom != null)
        {
            bloomRT = bloom.RenderBloomTexture(cmd, context.SceneColor, context.Width, context.Height, out bloomMips);
            Color tint = bloom.ResolvedTint();
            _uberPostMaterial.SetTexture("_BloomTex", bloomRT.MainTexture);
            _uberPostMaterial.SetVector("_BloomTint", new Float4(tint.R, tint.G, tint.B, bloom.ResolvedCompositePower()));
            _uberPostMaterial.SetVector("_BloomParams", new Float4(bloom.ResolvedIntensity(), 1f, 0f, forceOpaqueAlpha));
        }
        else
        {
            _uberPostMaterial.SetTexture("_BloomTex", _uberFallbackBlack);
            _uberPostMaterial.SetVector("_BloomTint", new Float4(1f, 1f, 1f, 1f));
            _uberPostMaterial.SetVector("_BloomParams", new Float4(0f, 0f, 0f, forceOpaqueAlpha));
        }

        _uberPostMaterial.SetVector("_ToneParams", new Float4(tonemap.ResolvedContrast(), tonemap.ResolvedSaturation(), 0f, 0f));
        _uberPostMaterial.SetTexture("_LutTexA", lutA ?? lutB ?? _uberFallbackBlack);
        _uberPostMaterial.SetTexture("_LutTexB", lutB ?? lutA ?? _uberFallbackBlack);
        _uberPostMaterial.SetVector("_LutParamsA", ColorGradingLutEffect.LutParams(lutA));
        _uberPostMaterial.SetVector("_LutParamsB", ColorGradingLutEffect.LutParams(lutB));
        _uberPostMaterial.SetVector("_LutBlend", new Float4(lutBlend, lutContribution, 0f, 0f));

        RenderTexture ldrBuffer = RenderTexture.GetTemporaryRT(context.Width, context.Height, false, ldrFormats);
        cmd.Blit(context.SceneColor, ldrBuffer, _uberPostMaterial, 0);
        Graphics.Submit(cmd);

        if (bloomMips != null)
            BloomEffect.ReleaseMipChain(bloomMips);

        context.ReplaceSceneColor(ldrBuffer).MainTexture.Srgb = presentationTarget;
    }

    private static bool CanDeferSkybox(Scene.SkyboxParams sky)
    {
        if (sky.Mode != Scene.SkyboxMode.Material)
            return true;
        Material? mat = sky.CustomMaterial.Res;
        if (mat?.Shader == null)
            return true;
        Rendering.Shaders.ShaderPass? pass = mat.Shader.GetPass(0);
        return pass != null && pass.State.DepthTest;
    }

    private void RenderSkybox(CommandBuffer cmd, CameraSnapshot css, Float3 sunDirection)
    {
        var skyParams = css.Scene.Skybox;
        // Overlay-only cameras and solid clears need neither the OBJ dome nor a sky shader.
        if (skyParams.Mode == Scene.SkyboxMode.SolidColor) return;
        if (s_skyDome.IsNotValid())
        {
            using var stream = EmbeddedResources.GetStream("Assets/Defaults/SkyDome.obj");
            s_skyDome = SimpleObjMeshLoader.Load(stream, "SkyDome");
        }

        switch (skyParams.Mode)
        {
            case Scene.SkyboxMode.Procedural:
            {
                s_skybox ??= new Material(Shader.LoadDefault(DefaultShader.ProceduralSkybox));
                s_skybox.SetVector("_SunDir", sunDirection);
                cmd.DrawMesh(s_skyDome, s_skybox, 0, Float4x4.Identity);
                break;
            }

            case Scene.SkyboxMode.Gradient:
            {
                s_gradientSkybox ??= new Material(Shader.LoadDefault(DefaultShader.GradientSkybox));
                s_gradientSkybox.SetColor("_TopColor", skyParams.GradientTop);
                s_gradientSkybox.SetColor("_BottomColor", skyParams.GradientBottom);
                s_gradientSkybox.SetFloat("_Exponent", skyParams.GradientExponent);
                cmd.DrawMesh(s_skyDome, s_gradientSkybox, 0, Float4x4.Identity);
                break;
            }

            case Scene.SkyboxMode.Material:
            {
                var customMat = skyParams.CustomMaterial.Res;
                if (customMat != null && customMat.Shader != null)
                    cmd.DrawMesh(s_skyDome, customMat, 0, Float4x4.Identity);
                else
                {
                    s_skybox ??= new Material(Shader.LoadDefault(DefaultShader.ProceduralSkybox));
                    cmd.DrawMesh(s_skyDome, s_skybox, 0, Float4x4.Identity);
                }
                break;
            }
        }
    }

    /// <summary>
    /// CPU copy of <c>TransformSkyboxClip</c> in XEngineCG. Ortho must expand the unit dome so
    /// NDC covers the far plane; perspective already does via the projection.
    /// </summary>
    internal static Float4 TransformSkyboxClip(Float3 objectPos, in Float4x4 view, in Float4x4 projection)
    {
        Float4 viewDir4 = Float4x4.TransformPoint(new Float4(objectPos.X, objectPos.Y, objectPos.Z, 0f), view);
        Float3 viewDir = new(viewDir4.X, viewDir4.Y, viewDir4.Z);
        Float4 clip = Float4x4.TransformPoint(new Float4(viewDir.X, viewDir.Y, viewDir.Z, 1f), projection);
        Float4 origin = Float4x4.TransformPoint(new Float4(0f, 0f, 0f, 1f), projection);
        if (MathF.Abs(origin.W) > 0.5f)
        {
            clip.X = viewDir.X * 4f * origin.W;
            clip.Y = viewDir.Y * 4f * origin.W;
        }
        clip.Z = clip.W;
        // Ortho flattens the dome along view Z, so with ZTest Off the behind-camera hemisphere
        // lands on the same pixels as the sky and submission order decides each pixel.
        // Perspective is safe (w = -viewZ hardware-clips it); here push those verts past the
        // far plane so the clipper removes them.
        if (MathF.Abs(origin.W) > 0.5f && viewDir.Z > 0f)
            clip.Z = 2f * MathF.Abs(clip.W) + 1f;
        return clip;
    }

    private static void EnsureGridResources()
    {
        if (s_gridMesh == null)
        {
            const float e = 500f;
            s_gridMesh = new Mesh();
            s_gridMesh.Vertices = [new(-e, 0, -e), new(e, 0, -e), new(e, 0, e), new(-e, 0, e)];
            s_gridMesh.UV = [new(-e, -e), new(e, -e), new(e, e), new(-e, e)];
            s_gridMesh.Normals = [Float3.UnitY, Float3.UnitY, Float3.UnitY, Float3.UnitY];
            s_gridMesh.Indices = [0, 2, 1, 0, 3, 2];
            s_gridMesh.RecalculateBounds();
            s_gridMesh.Upload();
        }

        if (s_gridMaterial == null)
        {
            var shader = Shader.LoadDefault(DefaultShader.Grid);
            if (shader != null)
            {
                s_gridMaterial = new Material(shader);
                s_gridMaterial.SetColor("_GridColor", new Color(0.5f, 0.5f, 0.5f, 0.3f));
                s_gridMaterial.SetFloat("_LineWidth", 0.02f);
                s_gridMaterial.SetFloat("_Falloff", 1.5f);
                s_gridMaterial.SetFloat("_MaxDist", 500f);
            }
        }
    }

    private void RenderGizmos(CommandBuffer cmd, CameraSnapshot css)
    {
        // Post-process / UI passes may have replaced the global VP with a screen ortho.
        // Gizmo shaders read XENGINE_MATRIX_VP, so restore the camera before recording draws.
        AssignCameraMatrices(css.View, css.Projection);
        (Mesh? wire, Mesh? solid) = Debug.GetGizmoDrawData();

        if (wire.IsValid() || solid.IsValid())
        {
            s_gizmo ??= new Material(Shader.LoadDefault(DefaultShader.Gizmos));
            if (wire.IsValid()) cmd.DrawMesh(wire, s_gizmo);
            if (solid.IsValid()) cmd.DrawMesh(solid, s_gizmo);
        }

        var icons = Debug.GetGizmoIcons();
        if (icons.Count > 0)
        {
            s_iconMaterial ??= new Material(Shader.LoadDefault(DefaultShader.GizmoIcon));
            s_iconQuad ??= Mesh.GetFullscreenQuad();

            foreach (var icon in icons)
            {
                if (icon.Texture == null || icon.Texture.IsDisposed) continue;
                s_iconMaterial.SetTexture("_MainTex", icon.Texture);
                s_iconMaterial.SetVector("_IconCenter", icon.Center);
                s_iconMaterial.SetFloat("_IconScale", icon.Scale);
                s_iconMaterial.SetVector("_IconColor", new Float4(icon.Color.R, icon.Color.G, icon.Color.B, icon.Color.A));
                cmd.DrawMesh(s_iconQuad, s_iconMaterial);
            }
        }
    }

    #endregion
}
