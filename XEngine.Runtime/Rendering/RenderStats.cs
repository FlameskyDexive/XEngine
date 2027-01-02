// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Runtime.Resources;

namespace XEngine.Runtime.Rendering;

/// <summary>
/// Per-frame rendering counters captured by the pipeline and the low-level <see cref="Graphics"/>
/// draw calls. The pipeline calls <see cref="BeginFrame"/> before its first draw and
/// <see cref="EndFrame"/> after the last one; the editor reads the snapshot exposed in
/// <see cref="Last"/>. Counters are global because both <see cref="Graphics"/> and the active
/// pipeline write to the same accumulator; multi-camera renders are summed into one frame.
/// </summary>
public static class RenderStats
{
    public struct Frame
    {
        // ── Geometry (color pass) ────────────────────────────
        public int DrawCalls;
        public int InstancedDrawCalls;
        public long Triangles;
        public long Vertices;
        public int Batches;
        /// <summary>Static scene batches promoted to GPU instanced draws.</summary>
        public int StaticBatchGroups;
        /// <summary>Instances submitted through static scene batches.</summary>
        public int StaticBatchInstances;
        /// <summary>Dynamic mesh batches promoted to GPU instanced draws.</summary>
        public int DynamicBatchGroups;
        /// <summary>Instances submitted through dynamic mesh batches.</summary>
        public int DynamicBatchInstances;
        /// <summary>Static MeshRenderer collections served from their scene-lifetime cache.</summary>
        public int StaticCollectionCacheHits;
        /// <summary>Static MeshRenderer cache rebuilds caused by a first load or invalidation.</summary>
        public int StaticCollectionCacheBuilds;
        /// <summary>Full scene static registry rebuilds recorded this frame.</summary>
        public int StaticRegistryFullRebuilds;
        /// <summary>Dirty-renderer static registry rebuilds recorded this frame.</summary>
        public int StaticRegistryPartialRebuilds;
        /// <summary>Instance payload bytes rebuilt for static batches this frame.</summary>
        public long StaticInstanceUploadBytes;
        /// <summary>Dynamic MeshRenderer collections served from their proxy cache.</summary>
        public int DynamicCollectionCacheHits;
        /// <summary>Dynamic MeshRenderer proxy cache rebuilds.</summary>
        public int DynamicCollectionCacheBuilds;
        public int SpriteSkinUploads, SpriteSkinVertices;
        /// <summary>Sprite sequence particles and texture runs submitted across cameras.</summary>
        public int SpriteParticles, SpriteParticleBatches;
        /// <summary>XY ribbon submissions and active vertices, excluding padding.</summary>
        public int EffectRibbons2D, EffectVertices2D;
        /// <summary>Light groups with additional directional attachments.</summary>
        public int NormalLightGroups2D;
        public long MeshVertexUploadBytes;
        public long MeshVertexBytesSaved;

        // ── Culling ──────────────────────────────────────────
        public int RenderablesCollected;
        public int RenderablesCulled;
        public int RenderablesDrawn;
        /// <summary>Renderers hidden by <see cref="LODGroup"/>s for the camera that collected last.</summary>
        public int LodRenderersHidden;

        // ── Shadows ──────────────────────────────────────────
        public int ShadowDrawCalls;
        public int ShadowInstancedDrawCalls;
        public long ShadowTriangles;
        public long ShadowVertices;
        public int ShadowBatches;
        public int ShadowPasses;
        public int ShadowRenderablesCollected;
        public int ShadowRenderablesCulled;
        public int ShadowRenderablesDrawn;

        // ── Lighting ─────────────────────────────────────────
        public int Lights;
        public int VisibleLights2D, CulledLights2D, ShadowQuads2D, ShadowBatches2D, LightTargets2D;
        public int DirectionalLights;
        public int PointLights;
        public int SpotLights;
        public int ShadowCasters;

        // ── Image Effects / Post-Processing ──────────────────
        public int ImageEffects;
        public int ImageEffectPasses;

        // ── Cameras ──────────────────────────────────────────
        public int Cameras;

        // ── Shadow atlas / pipeline mode (idle-budget diagnostics) ──
        /// <summary>How many times this frame submitted a full shadow-atlas depth clear.</summary>
        public int ShadowAtlasClears;
        /// <summary>Resolved atlas edge length (0 if never initialized).</summary>
        public int ShadowAtlasSize;
        /// <summary>How many times this frame cleared the local light-cookie atlas.</summary>
        public int CookieAtlasClears;
        /// <summary>Cookie atlas edge length (0 if never initialized).</summary>
        public int CookieAtlasSize;
        /// <summary>Cameras that skipped the shadow atlas pass entirely.</summary>
        public int ShadowPassesSkipped;
        public int ShadowPassesCached;
        /// <summary>Quality tier used while this snapshot was recorded.</summary>
        public QualitySettings.QualityTier QualityTier;
        /// <summary>Whether image effects were enabled for this snapshot.</summary>
        public bool ImageEffectsEnabled;
        /// <summary>Image effects omitted by the active quality tier.</summary>
        public int ImageEffectsSkipped;

        // ── Submission / bandwidth observability ─────────────────
        /// <summary>Command buffers submitted while this frame was active.</summary>
        public int CommandBufferSubmissions;
        public int ColorPassSubmissions;
        public int ShadowPassSubmissions;
        public int PostFxSubmissions;
        public int FinalPassSubmissions;
        public int UiSubmissions;
        public int ClearOperations;
        public int ColorClears;
        public int DepthClears;
        public int StencilClears;
        public int BlitOperations;
        /// <summary>Destination pixels touched by framebuffer blits, a bandwidth proxy.</summary>
        public long BlitPixels;
        /// <summary>Estimated bytes of transient color/depth attachments requested this frame.</summary>
        public long TransientRenderTargetBytes;
        public int TransientRenderTargetCount;
        public int PrepassSubmissions;
        public int PrepassSkipped;
        /// <summary>Passes accepted into the <see cref="ScriptableRenderer"/> queue this frame.</summary>
        public int EnqueuedPasses;
        /// <summary>Passes whose <see cref="RenderPass.Execute"/> ran this frame.</summary>
        public int ExecutedPasses;
        /// <summary>RenderGraph nodes culled because no live pass reads their writes (M18).</summary>
        public int CulledGraphPasses;
        /// <summary>Transient RenderGraph textures aliased onto reused physical GPU slots (URP 17.7 parity).</summary>
        public int RenderGraphAliasedTargets;
        /// <summary>On-demand opaque color copies (M7).</summary>
        public int CopyColorPasses;
        /// <summary>On-demand depth binds/copies (M7).</summary>
        public int CopyDepthPasses;
        /// <summary>Real-time GI albedo-capture geometry passes (forward path, realtime GI active).</summary>
        public int GiAlbedoPasses;
        /// <summary>Real-time GI fullscreen passes submitted (SSGI gather/temporal/blur/composite).</summary>
        public int GiPasses;
        /// <summary>World-space Surface Cache GI passes that had resident patches.</summary>
        public int SurfaceCachePasses;
        /// <summary>Probe tiles refreshed by the dynamic irradiance volume this frame.</summary>
        public int GiProbesUpdated;
        /// <summary>RTHandle allocations that constructed or adopted a render target.</summary>
        public int RTHandleAllocations;
        /// <summary>RTHandle allocs that reused the existing target (stable size/format).</summary>
        public int RTHandleReuses;
        /// <summary>RTHandle releases (resize, unused prepass, or device shutdown).</summary>
        public int RTHandleReleases;
        /// <summary>CPU overdraw proxy: extra color draw calls beyond objects drawn (M20).</summary>
        public int OverdrawProxy;
        /// <summary>Directional shadow cascade count uploaded this frame (0 if no directional shadow).</summary>
        public int ShadowCascades;
        /// <summary>
        /// Sample count of the camera color target actually allocated this frame (1 = no MSAA).
        /// This is the effective value after device-capability clamping and the single-sample
        /// fallbacks, not the requested quality tier — use it to confirm MSAA really engaged.
        /// </summary>
        public int MsaaSamples;
        /// <summary>Multisample resolve operations recorded this frame.</summary>
        public int MsaaResolves;

        // Retained-mode UI.
        public int CanvasCount;
        public int ActiveGraphics;
        public int DirtyLayoutRoots;
        public int LayoutRebuilds;
        public int GraphicRebuilds;
        public int MaterialUpdates;
        public int MeshUploads;
        public long UploadedBytes;
        public long UIVertices;
        public long UIIndices;
        public int UIDrawCalls;
        public int UIBatches;
        public int ClipStateChanges;
        public int StencilPasses;

        // ── 2D sprites / atlases ─────────────────────────────
        public int SpritesVisible;
        public int SpritesCulled;
        public int SpriteInstances;
        /// <summary>Compatible runs collected before pass selection and GPU command encoding.</summary>
        public int SpriteBatches;
        /// <summary>Encoded draw commands for instanced sprite quads, including winding splits and passes.</summary>
        public int SpriteDraws;
        public long SpriteUploadBytes;
        /// <summary>Main texture changes between adjacent sorted sprite runs in each collection.</summary>
        public int SpriteAtlasSwitches;
        /// <summary>Main texture changes between consecutive sprite draw commands in this frame.</summary>
        public int SpriteDrawTextureSwitches;
        public SpriteBatchBreaks SpriteBreaks;
        public long SpriteAtlasResidentBytes;

        // ── Virtual geometry ─────────────────────────────────
        /// <summary>Clusters selected across all renderers and views this frame.</summary>
        public int VgVisibleClusters;
        /// <summary>Triangles of selected clusters (pre-GPU, includes all views).</summary>
        public long VgTriangles;
        /// <summary>Virtual geometry draw calls (one per renderer-submesh-view-pass).</summary>
        public int VgDrawCalls;
        /// <summary>Index bytes re-uploaded into scratch index buffers this frame.</summary>
        public long VgScratchUploadBytes;
        /// <summary>Bytes resident in virtual geometry vertex buffers (gauge, not per-frame delta).</summary>
        public long VgResidentBytes;
        /// <summary>Per-view vertex pages missed and uploaded by the streaming path.</summary>
        public int VgPageUploads;
        public long VgPageUploadBytes;

        // ── Ray tracing (RT-8) ───────────────────────────────
        /// <summary>Active RT backend: 0=None, 1=Compute SAH BVH, 2=Hardware RayQuery/DXR/KHR.</summary>
        public int RtActiveBackend;
        /// <summary>TLAS instance count synchronized this frame.</summary>
        public int RtInstanceCount;
        /// <summary>Unique BLAS meshes resident in the acceleration structure.</summary>
        public int RtUniqueBlasCount;
        /// <summary>Estimated GPU memory footprint of BLAS + TLAS + geometry tables (bytes).</summary>
        public long RtAccelStructMemoryBytes;
        /// <summary>Bitmask of active RT effects (1=Shadows, 2=AO, 4=Reflections, 8=RTGI, 16=Recursive, 32=PathTracing).</summary>
        public int RtActiveEffectsMask;
        /// <summary>CPU milliseconds spent in <c>RayTracingSceneManager.SyncScene</c> this frame.</summary>
        public float RtSceneSyncMs;
        /// <summary>Native hardware <c>DispatchRays</c> calls submitted this frame.</summary>
        public int RtDispatchRaysCount;
        /// <summary>Progressive path tracing accumulated sample count.</summary>
        public int PathTraceAccumulatedSamples;

        // ── Clustered light lists (P3.2) ─────────────────────
        /// <summary>CPU ms spent building per-camera cluster light lists this frame (all cameras).</summary>
        public float LightClusterBuildMs;
        /// <summary>Cluster light-index entries emitted this frame (all cameras).</summary>
        public int LightClusterEntries;

        // ── Timing (ms) ──────────────────────────────────────
        // CPU wall-clock on the encoding thread how long the pipeline spent
        // building the pass's CommandBuffers, not actual GPU execution time.
        public float FrameTimeMs;
        public float ColorPassMs;
        public float ShadowPassMs;
        public float PostFxMs;
        public float UIPassCpuMs;
        /// <summary>CPU time spent collecting scene renderables for the active camera(s).</summary>
        public float RenderCollectMs;
        /// <summary>CPU time spent in the scene static registry during collection.</summary>
        public float StaticRegistryMs;
        /// <summary>CPU time spent invoking component render-collection callbacks.</summary>
        public float ComponentCollectMs;
        /// <summary>Diagnostic CPU time spent in MeshRenderer collection callbacks.</summary>
        public float MeshRendererCollectMs;
        /// <summary>Diagnostic CPU time spent in SkinnedMeshRenderer collection callbacks.</summary>
        public float SkinnedRendererCollectDetailedMs;
        /// <summary>Diagnostic CPU time spent in particle collection callbacks.</summary>
        public float ParticleCollectDetailedMs;
        /// <summary>Diagnostic CPU time spent in other collection callbacks.</summary>
        public float OtherComponentCollectMs;
        /// <summary>CPU time spent selecting LOD levels for the active camera(s).</summary>
        public float LodUpdateMs;
        /// <summary>CPU time spent collecting skinned mesh renderers.</summary>
        public float SkinnedCollectMs;
        /// <summary>CPU time spent collecting particle-system renderables.</summary>
        public float ParticleCollectMs;
        /// <summary>CPU time spent recomputing and uploading skinned bone palettes.</summary>
        public float SkinningUpdateMs;
        /// <summary>CPU/command encoding time spent uploading skinned bone textures.</summary>
        public float BoneTextureUploadMs;
        /// <summary>Skinned palette rows packed into the scene atlas this frame.</summary>
        public int SkinnedPaletteRows;
        /// <summary>Scene skinned palette texture uploads encoded this frame.</summary>
        public int SkinnedPaletteUploads;
    }

    private static Frame s_current;
    private static Frame s_last;
    private static long s_frameIndex;
    private static bool s_inShadowPass;
    private static bool s_frameActive;
    private static int s_staticRegistryFullRebuildsTotal;
    private static int s_staticRegistryPartialRebuildsTotal;
    private static long s_staticInstanceUploadBytesTotal;
    private static long s_sectionStart;
    private static long s_uiPassStart;
    private static long s_renderCollectStart;
    private static long s_staticRegistryStart;
    private static long s_componentCollectStart;
    private static readonly bool s_detailedCollectTimings =
        string.Equals(Environment.GetEnvironmentVariable("XENGINE_RENDER_DIAG"), "1", StringComparison.Ordinal);
    private static long s_lodUpdateStart;

    // Frame time history for graphs
    private static readonly float[] s_frameTimeHistory = new float[120];
    private static int s_frameTimeIndex;

    /// <summary>Snapshot of the most recently completed frame. Safe for UI to read.</summary>
    public static Frame Last => s_last;

    internal static void RecordSpriteParticles(int count, int batches)
    {
        s_current.SpriteParticles += count;
        s_current.SpriteParticleBatches += batches;
    }

    internal static void RecordRibbon2D(int vertices)
    {
        s_current.EffectRibbons2D++;
        s_current.EffectVertices2D += vertices;
    }

    internal static void RecordNormalLightGroup() => s_current.NormalLightGroups2D++;

    internal static void RecordSpriteSkinUpload(int count)
    {
        s_current.SpriteSkinUploads++;
        s_current.SpriteSkinVertices += count;
    }

    [HotPath] public static void RecordMeshVertexUpload(int bytes, int savedBytes)
    {
        s_current.MeshVertexUploadBytes += bytes;
        s_current.MeshVertexBytesSaved += savedBytes;
    }

    /// <summary>Ring buffer of recent frame times (ms) for plotting. Length = 120.</summary>
    public static float[] FrameTimeHistory => s_frameTimeHistory;

    /// <summary>Current write index in the history ring buffer.</summary>
    public static int FrameTimeIndex => s_frameTimeIndex;

    /// <summary>True while a frame's counters are being recorded.</summary>
    public static bool IsFrameActive => s_frameActive;
    public static int StaticRegistryFullRebuildsTotal => s_staticRegistryFullRebuildsTotal;
    public static int StaticRegistryPartialRebuildsTotal => s_staticRegistryPartialRebuildsTotal;
    public static long StaticInstanceUploadBytesTotal => s_staticInstanceUploadBytesTotal;

    /// <summary>Monotonic render-frame counter for same-frame snapshot mutation detection.</summary>
    internal static long FrameIndex => s_frameIndex;

    // A device frame may contain a Scene.BeginFrame for the counters. Do not count
    // both boundaries: consecutive changes to dynamic materials must reach the pool.
    private static bool s_pendingStatistics;
    internal static void AdvanceFrameIndex()
    {
        s_frameIndex++;
        s_pendingStatistics = true;
    }

    /// <summary>Reset all counters. Called by the pipeline at the start of a frame.</summary>
    [HotPath]
    public static void BeginFrame()
    {
        if (!s_pendingStatistics)
            s_frameIndex++;
        s_pendingStatistics = false;
        s_current = default;
        s_lastSpriteTexture = 0;
        s_inShadowPass = false;
        s_frameActive = true;
        s_uiPassStart = 0;
        s_current.QualityTier = QualitySettings.Tier;
        s_current.ImageEffectsEnabled = QualitySettings.ImageEffectsEnabled;
    }

    private static readonly Profiling.ProfilerCounterValue<int> s_ctrDrawCalls = new(Profiling.ProfilerCategory.Render, "Render.DrawCalls", Profiling.ProfilerMarkerDataUnit.Count);
    private static readonly Profiling.ProfilerCounterValue<int> s_ctrBatches = new(Profiling.ProfilerCategory.Render, "Render.Batches", Profiling.ProfilerMarkerDataUnit.Count);
    private static readonly Profiling.ProfilerCounterValue<long> s_ctrTriangles = new(Profiling.ProfilerCategory.Render, "Render.Triangles", Profiling.ProfilerMarkerDataUnit.Count);
    private static readonly Profiling.ProfilerCounterValue<long> s_ctrVertices = new(Profiling.ProfilerCategory.Render, "Render.Vertices", Profiling.ProfilerMarkerDataUnit.Count);
    private static readonly Profiling.ProfilerCounterValue<int> s_ctrShadowDraws = new(Profiling.ProfilerCategory.Lighting, "Render.ShadowDrawCalls", Profiling.ProfilerMarkerDataUnit.Count);
    private static readonly Profiling.ProfilerCounterValue<int> s_ctrUiDraws = new(Profiling.ProfilerCategory.Gui, "UI.DrawCalls", Profiling.ProfilerMarkerDataUnit.Count);
    private static readonly Profiling.ProfilerCounterValue<int> s_ctrUiGraphics = new(Profiling.ProfilerCategory.Gui, "UI.ActiveGraphics", Profiling.ProfilerMarkerDataUnit.Count);
    private static readonly Profiling.ProfilerCounterValue<int> s_ctrSprites = new(Profiling.ProfilerCategory.Render, "Render.SpriteDraws", Profiling.ProfilerMarkerDataUnit.Count);

    /// <summary>Promote the in-progress counters to <see cref="Last"/>. Called by the pipeline at the end of a frame.</summary>
    [HotPath]
    public static void EndFrame()
    {
        s_current.FrameTimeMs = (float)Time.UnscaledDeltaTime * 1000f;
        int extraDraws = s_current.DrawCalls - s_current.RenderablesDrawn;
        s_current.OverdrawProxy = extraDraws > 0 ? extraDraws : 0;
        s_current.SpriteAtlasResidentBytes = SpriteAtlas.ResidentBytes;
        s_last = s_current;
        s_frameActive = false;

        s_frameTimeHistory[s_frameTimeIndex] = s_last.FrameTimeMs;
        s_frameTimeIndex = (s_frameTimeIndex + 1) % s_frameTimeHistory.Length;

        s_ctrDrawCalls.Value = s_last.DrawCalls;
        s_ctrBatches.Value = s_last.Batches;
        s_ctrTriangles.Value = s_last.Triangles;
        s_ctrVertices.Value = s_last.Vertices;
        s_ctrShadowDraws.Value = s_last.ShadowDrawCalls;
        s_ctrUiDraws.Value = s_last.UIDrawCalls;
        s_ctrUiGraphics.Value = s_last.ActiveGraphics;
        s_ctrSprites.Value = s_last.SpriteDraws;
    }

    // Per-section CPU stopwatch on the encoding thread. Post-fx accumulates
    // across both BeginPostFx / EndPostFx cycles (AfterOpaques + PostProcess).

    [HotPath] public static void BeginShadowPass()
    {
        s_inShadowPass = true;
        s_current.ShadowPasses++;
        s_sectionStart = System.Diagnostics.Stopwatch.GetTimestamp();
    }

    [HotPath] public static void EndShadowPass()
    {
        s_current.ShadowPassMs += ElapsedMs();
        s_inShadowPass = false;
    }

    [HotPath] public static void BeginColorPass() => s_sectionStart = System.Diagnostics.Stopwatch.GetTimestamp();
    [HotPath] public static void EndColorPass() => s_current.ColorPassMs += ElapsedMs();

    [HotPath] public static void BeginPostFx() => s_sectionStart = System.Diagnostics.Stopwatch.GetTimestamp();
    [HotPath] public static void EndPostFx() => s_current.PostFxMs += ElapsedMs();

    [HotPath]
    public static void BeginRenderCollect()
    {
        if (s_frameActive) s_renderCollectStart = System.Diagnostics.Stopwatch.GetTimestamp();
    }

    [HotPath]
    public static void EndRenderCollect()
    {
        if (!s_frameActive || s_renderCollectStart == 0) return;
        s_current.RenderCollectMs += ElapsedSince(s_renderCollectStart);
        s_renderCollectStart = 0;
    }

    [HotPath]
    public static void BeginStaticRegistry()
    {
        if (s_frameActive) s_staticRegistryStart = System.Diagnostics.Stopwatch.GetTimestamp();
    }

    [HotPath]
    public static void EndStaticRegistry()
    {
        if (!s_frameActive || s_staticRegistryStart == 0) return;
        s_current.StaticRegistryMs += ElapsedSince(s_staticRegistryStart);
        s_staticRegistryStart = 0;
    }

    [HotPath]
    public static void BeginComponentCollect()
    {
        if (s_frameActive) s_componentCollectStart = System.Diagnostics.Stopwatch.GetTimestamp();
    }

    [HotPath]
    public static void EndComponentCollect()
    {
        if (!s_frameActive || s_componentCollectStart == 0) return;
        s_current.ComponentCollectMs += ElapsedSince(s_componentCollectStart);
        s_componentCollectStart = 0;
    }

    internal static bool DetailedCollectTimings => s_detailedCollectTimings;
    [HotPath] public static void RecordMeshRendererCollect(float milliseconds) => s_current.MeshRendererCollectMs += milliseconds;
    [HotPath] public static void RecordSkinnedRendererCollectDetailed(float milliseconds) => s_current.SkinnedRendererCollectDetailedMs += milliseconds;
    [HotPath] public static void RecordParticleCollectDetailed(float milliseconds) => s_current.ParticleCollectDetailedMs += milliseconds;
    [HotPath] public static void RecordOtherComponentCollect(float milliseconds) => s_current.OtherComponentCollectMs += milliseconds;

    [HotPath]
    public static void BeginLodUpdate()
    {
        if (s_frameActive) s_lodUpdateStart = System.Diagnostics.Stopwatch.GetTimestamp();
    }

    [HotPath]
    public static void EndLodUpdate()
    {
        if (!s_frameActive || s_lodUpdateStart == 0) return;
        s_current.LodUpdateMs += ElapsedSince(s_lodUpdateStart);
        s_lodUpdateStart = 0;
    }

    [HotPath] public static void RecordSkinnedCollect(float milliseconds) => s_current.SkinnedCollectMs += milliseconds;
    [HotPath] public static void RecordParticleCollect(float milliseconds) => s_current.ParticleCollectMs += milliseconds;
    [HotPath] public static void RecordSkinningUpdate(float milliseconds) => s_current.SkinningUpdateMs += milliseconds;
    [HotPath] public static void RecordBoneTextureUpload(float milliseconds) => s_current.BoneTextureUploadMs += milliseconds;
    [HotPath] public static void RecordSkinnedPaletteRows(int rows) => s_current.SkinnedPaletteRows = rows;
    [HotPath] public static void RecordSkinnedPaletteUpload() => s_current.SkinnedPaletteUploads++;

    /// <summary>Starts timing one retained-mode UI collection and submission.</summary>
    [HotPath]
    public static void BeginUIPass()
    {
        if (!s_frameActive) return;
        s_uiPassStart = System.Diagnostics.Stopwatch.GetTimestamp();
    }

    /// <summary>Accumulates CPU time spent collecting and encoding retained-mode UI.</summary>
    [HotPath]
    public static void EndUIPass()
    {
        if (!s_frameActive || s_uiPassStart == 0) return;
        s_current.UIPassCpuMs += (float)((System.Diagnostics.Stopwatch.GetTimestamp() - s_uiPassStart)
            * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
        s_uiPassStart = 0;
    }

    private static float ElapsedMs()
    {
        return ElapsedSince(s_sectionStart);
    }

    private static float ElapsedSince(long start)
        => (float)((System.Diagnostics.Stopwatch.GetTimestamp() - start)
            * 1000.0 / System.Diagnostics.Stopwatch.Frequency);

    [HotPath] public static void AddCamera() => s_current.Cameras++;

    /// <summary>Record a command buffer submission and classify the stable pipeline labels.</summary>
    [HotPath]
    public static void RecordCommandBufferSubmission(string? name)
    {
        if (!s_frameActive) return;
        s_current.CommandBufferSubmissions++;
        if (name == "ShadowAtlasClear"
            || name?.StartsWith("DirectionalLightCascade", StringComparison.Ordinal) == true
            || name?.StartsWith("PointLightFace", StringComparison.Ordinal) == true
            || name?.StartsWith("SpotLightShadow", StringComparison.Ordinal) == true)
        {
            s_current.ShadowPassSubmissions++;
            return;
        }

        switch (name)
        {
            case "ColorPass":
            case "Transparents": s_current.ColorPassSubmissions++; break;
            case "FinalBlit": s_current.FinalPassSubmissions++; break;
            case "UI": s_current.UiSubmissions++; break;
            case "Bloom":
            case "Tonemapper":
            case "UberPost":
            case "ColorGradingLut":
            case "ScreenEffects":
            case "TAA":
            case "SMAA":
            case "FXAA":
            case "SSR":
            case "GTAO":
            case "MotionBlur":
            case "VolumetricFog":
            case "BokehDoF":
            case "AutoExposure":
            case "Cinematic":
            case "MsaaResolve": s_current.PostFxSubmissions++; break;
        }
    }

    [HotPath]
    public static void RecordClear(ClearFlags flags)
    {
        if (!s_frameActive) return;
        s_current.ClearOperations++;
        if ((flags & ClearFlags.Color) != 0) s_current.ColorClears++;
        if ((flags & ClearFlags.Depth) != 0) s_current.DepthClears++;
        if ((flags & ClearFlags.Stencil) != 0) s_current.StencilClears++;
    }

    [HotPath]
    public static void RecordBlit(int destinationWidth, int destinationHeight)
    {
        if (!s_frameActive) return;
        s_current.BlitOperations++;
        s_current.BlitPixels += (long)Math.Max(0, destinationWidth) * Math.Max(0, destinationHeight);
    }

    /// <summary>Estimate requested transient attachment storage from format byte sizes.</summary>
    [HotPath]
    public static void RecordTransientRenderTarget(int width, int height, bool hasDepth,
        ReadOnlySpan<TextureImageFormat> formats)
    {
        if (!s_frameActive) return;
        long pixels = (long)Math.Max(0, width) * Math.Max(0, height);
        long bytesPerPixel = hasDepth ? Texture.GetBytesPerPixel(TextureImageFormat.Depth24f) : 0;
        for (int i = 0; i < formats.Length; i++)
            bytesPerPixel += Texture.GetBytesPerPixel(formats[i]);
        s_current.TransientRenderTargetCount++;
        s_current.TransientRenderTargetBytes += pixels * bytesPerPixel;
    }

    [HotPath] public static void RecordPrepassSubmitted() => s_current.PrepassSubmissions++;
    [HotPath] public static void RecordPrepassSkipped() => s_current.PrepassSkipped++;
    [HotPath] public static void RecordPassEnqueued() => s_current.EnqueuedPasses++;
    [HotPath] public static void RecordPassExecuted() => s_current.ExecutedPasses++;
    [HotPath] public static void RecordCulledGraphPass() => s_current.CulledGraphPasses++;
    [HotPath] public static void RecordRenderGraphAliasedTargets(int aliasedCount)
    {
        if (aliasedCount > 0)
            s_current.RenderGraphAliasedTargets += aliasedCount;
    }
    [HotPath] public static void RecordShadowCascades(int count)
    {
        if (!s_frameActive) return;
        s_current.ShadowCascades = count < 0 ? 0 : count;
    }
    [HotPath] public static void RecordCopyColor() => s_current.CopyColorPasses++;
    [HotPath] public static void RecordCopyDepth() => s_current.CopyDepthPasses++;
    [HotPath] public static void RecordGiAlbedoPass() => s_current.GiAlbedoPasses++;
    [HotPath] public static void RecordGiPass() => s_current.GiPasses++;
    [HotPath] public static void RecordSurfaceCachePass() => s_current.SurfaceCachePasses++;
    [HotPath] public static void RecordGiProbesUpdated(int count) => s_current.GiProbesUpdated += count;
    [HotPath] public static void RecordRTHandleAlloc() => s_current.RTHandleAllocations++;
    [HotPath] public static void RecordRTHandleReuse() => s_current.RTHandleReuses++;
    [HotPath] public static void RecordRTHandleRelease() => s_current.RTHandleReleases++;
    [HotPath] public static void RecordMsaaSamples(int samples)
    {
        if (!s_frameActive) return;
        s_current.MsaaSamples = samples < 1 ? 1 : samples;
    }
    [HotPath] public static void RecordMsaaResolve() => s_current.MsaaResolves++;

    /// <summary>Record a full shadow-atlas depth clear submission.</summary>
    [HotPath]
    public static void RecordShadowAtlasClear(int atlasSize)
    {
        s_current.ShadowAtlasClears++;
        s_current.ShadowAtlasSize = atlasSize;
    }

    [HotPath]
    public static void RecordCookieAtlasClear(int atlasSize)
    {
        s_current.CookieAtlasClears++;
        s_current.CookieAtlasSize = atlasSize;
    }

    /// <summary>Record that a camera skipped the shadow atlas pass (no shadow lights).</summary>
    [HotPath] public static void RecordLightClusterBuild(float milliseconds, int entries)
    {
        s_current.LightClusterBuildMs += milliseconds;
        s_current.LightClusterEntries += entries;
    }

    internal static void RecordLights2D(int visible, int culled, int quads, int batches, int targets)
    {
        s_current.VisibleLights2D += visible;
        s_current.CulledLights2D += culled;
        s_current.ShadowQuads2D += quads;
        s_current.ShadowBatches2D += batches;
        s_current.LightTargets2D += targets;
    }

    [HotPath] public static void RecordShadowPassSkipped() => s_current.ShadowPassesSkipped++;
    [HotPath] public static void RecordShadowPassCached() => s_current.ShadowPassesCached++;

    [HotPath] public static void RecordImageEffectsSkipped(int count) => s_current.ImageEffectsSkipped += count;

    [HotPath] public static void AddBatch() => s_current.Batches++;

    [HotPath]
    public static void AddStaticBatch(int instances)
    {
        s_current.StaticBatchGroups++;
        s_current.StaticBatchInstances += instances;
    }

    [HotPath]
    public static void AddDynamicBatch(int instances)
    {
        s_current.DynamicBatchGroups++;
        s_current.DynamicBatchInstances += instances;
    }

    [HotPath]
    public static void RecordStaticCollectionCache(bool rebuilt)
    {
        if (rebuilt) s_current.StaticCollectionCacheBuilds++;
        else s_current.StaticCollectionCacheHits++;
    }

    [HotPath]
    public static void RecordStaticRegistryRebuild(bool partial)
    {
        if (partial)
        {
            s_current.StaticRegistryPartialRebuilds++;
            s_staticRegistryPartialRebuildsTotal++;
        }
        else
        {
            s_current.StaticRegistryFullRebuilds++;
            s_staticRegistryFullRebuildsTotal++;
        }
    }

    [HotPath]
    public static void RecordStaticInstanceUpload(long bytes)
    {
        if (bytes > 0)
        {
            s_current.StaticInstanceUploadBytes += bytes;
            s_staticInstanceUploadBytesTotal += bytes;
        }
    }

    [HotPath]
    public static void RecordDynamicCollectionCache(bool rebuilt)
    {
        if (rebuilt) s_current.DynamicCollectionCacheBuilds++;
        else s_current.DynamicCollectionCacheHits++;
    }

    [HotPath]
    public static void RecordVirtualGeometry(int visibleClusters, int visibleTriangles)
    {
        if (!s_frameActive) return;
        s_current.VgVisibleClusters += visibleClusters;
        s_current.VgTriangles += visibleTriangles;
    }

    [HotPath]
    public static void RecordVirtualGeometryDraw(uint indexCount)
    {
        if (!s_frameActive) return;
        s_current.VgDrawCalls++;
        s_current.VgScratchUploadBytes += (long)indexCount * 4;
    }

    [HotPath]
    public static void RecordVirtualGeometryPages(int pages, long bytes)
    {
        if (!s_frameActive) return;
        s_current.VgPageUploads += pages;
        s_current.VgPageUploadBytes += bytes;
    }

    [HotPath]
    public static void SetVirtualGeometryResidentBytes(long bytes)
    {
        if (!s_frameActive) return;
        s_current.VgResidentBytes = bytes;
    }

    [HotPath] public static void RecordCanvasCollection(int activeGraphics)
    {
        if (!s_frameActive) return;
        s_current.CanvasCount++;
        if (activeGraphics > 0) s_current.ActiveGraphics += activeGraphics;
    }

    [HotPath]
    public static void RecordDirtyLayoutRoot(int count = 1)
    {
        if (!s_frameActive || count <= 0) return;
        s_current.DirtyLayoutRoots += count;
    }

    [HotPath] public static void RecordLayoutRebuild() { if (s_frameActive) s_current.LayoutRebuilds++; }
    [HotPath] public static void RecordGraphicRebuild() { if (s_frameActive) s_current.GraphicRebuilds++; }
    [HotPath] public static void RecordMaterialUpdate() { if (s_frameActive) s_current.MaterialUpdates++; }

    /// <summary>Records a UI mesh upload and its estimated vertex/index payload size.</summary>
    [HotPath]
    public static void RecordMeshUpload(int vertexCount, int indexCount, long uploadedBytes)
    {
        if (!s_frameActive) return;
        s_current.MeshUploads++;
        if (uploadedBytes > 0) s_current.UploadedBytes += uploadedBytes;
    }

    [HotPath]
    public static void RecordUIDraw(int vertexCount, int indexCount)
    {
        if (!s_frameActive) return;
        s_current.UIDrawCalls++;
        if (vertexCount > 0) s_current.UIVertices += vertexCount;
        if (indexCount > 0) s_current.UIIndices += indexCount;
    }

    [HotPath] public static void RecordUIBatch() { if (s_frameActive) s_current.UIBatches++; }

    [HotPath]
    public static void RecordClipStateChange(bool usesStencil)
    {
        if (!s_frameActive) return;
        s_current.ClipStateChanges++;
        if (usesStencil) s_current.StencilPasses++;
    }

    [HotPath]
    internal static void RecordSpriteCollection(int instances, int batches, int atlasSwitches, in SpriteBatchBreaks breaks)
    {
        if (!s_frameActive) return;
        s_current.SpritesVisible += instances;
        s_current.SpriteInstances += instances;
        s_current.SpriteBatches += batches;
        s_current.SpriteAtlasSwitches += atlasSwitches;
        s_current.SpriteBreaks.Add(breaks);
    }

    private static int s_lastSpriteTexture;

    [HotPath]
    internal static void RecordSpriteDraw(int textureId, uint instanceCount)
    {
        if (!s_frameActive || s_inShadowPass || instanceCount == 0) return;
        if (s_current.SpriteDraws > 0 && s_lastSpriteTexture != textureId) s_current.SpriteDrawTextureSwitches++;
        s_lastSpriteTexture = textureId;
        s_current.SpriteDraws++;
        s_current.SpriteUploadBytes += (long)instanceCount * System.Runtime.CompilerServices.Unsafe.SizeOf<InstanceData>();
    }

    [HotPath]
    public static void RecordSprites(int visible, int culled, int instances, int batches, int draws, long uploadBytes, int atlasSwitches)
    {
        if (!s_frameActive) return;
        if (visible > 0) s_current.SpritesVisible += visible;
        if (culled > 0) s_current.SpritesCulled += culled;
        if (instances > 0) s_current.SpriteInstances += instances;
        if (batches > 0) s_current.SpriteBatches += batches;
        if (draws > 0) s_current.SpriteDraws += draws;
        if (uploadBytes > 0) s_current.SpriteUploadBytes += uploadBytes;
        if (atlasSwitches > 0) s_current.SpriteAtlasSwitches += atlasSwitches;
    }

    [HotPath]
    public static void AddRenderables(int collected, int culled, int drawn)
    {
        if (s_inShadowPass)
        {
            s_current.ShadowRenderablesCollected += collected;
            s_current.ShadowRenderablesCulled += culled;
            s_current.ShadowRenderablesDrawn += drawn;
        }
        else
        {
            s_current.RenderablesCollected += collected;
            s_current.RenderablesCulled += culled;
            s_current.RenderablesDrawn += drawn;
        }
    }

    /// <summary>Renderers LOD groups left hidden for the camera that is collecting now.</summary>
    [HotPath]
    public static void AddLodRenderersHidden(int hidden) => s_current.LodRenderersHidden += hidden;

    public static void AddLightCounts(int total, int directional, int point, int spot, int shadowCasters)
    {
        s_current.Lights += total;
        s_current.DirectionalLights += directional;
        s_current.PointLights += point;
        s_current.SpotLights += spot;
        s_current.ShadowCasters += shadowCasters;
    }

    /// <summary>Record an image effect execution.</summary>
    public static void AddImageEffect(int passes = 1)
    {
        s_current.ImageEffects++;
        s_current.ImageEffectPasses += passes;
    }

    /// <summary>Records per-frame ray-tracing scene &amp; effect telemetry (RT-8).</summary>
    [HotPath]
    public static void RecordRayTracing(
        int activeBackend,
        int instanceCount,
        int uniqueBlasCount,
        long accelStructMemoryBytes,
        int activeEffectsMask,
        float sceneSyncMs,
        int dispatchRaysCount = 0,
        int pathTraceSamples = 0)
    {
        if (!s_frameActive) return;
        s_current.RtActiveBackend = activeBackend;
        s_current.RtInstanceCount = instanceCount;
        s_current.RtUniqueBlasCount = uniqueBlasCount;
        s_current.RtAccelStructMemoryBytes = accelStructMemoryBytes;
        s_current.RtActiveEffectsMask |= activeEffectsMask;
        s_current.RtSceneSyncMs += sceneSyncMs;
        if (dispatchRaysCount > 0) s_current.RtDispatchRaysCount += dispatchRaysCount;
        if (pathTraceSamples > s_current.PathTraceAccumulatedSamples)
            s_current.PathTraceAccumulatedSamples = pathTraceSamples;
    }

    /// <summary>
    /// Record a draw call. Called from <see cref="Graphics"/>. <paramref name="indexCount"/> is
    /// the number of indices and <paramref name="topology"/> determines the triangle count.
    /// </summary>
    public static void RecordDraw(Topology topology, uint indexCount, uint instances = 1)
    {
        long primCount = topology switch
        {
            Topology.Triangles => indexCount / 3,
            Topology.TriangleStrip => indexCount >= 2 ? indexCount - 2 : 0,
            Topology.TriangleFan => indexCount >= 2 ? indexCount - 2 : 0,
            _ => 0
        };

        long tris = primCount * instances;
        long verts = (long)indexCount * instances;

        if (s_inShadowPass)
        {
            s_current.ShadowDrawCalls++;
            if (instances > 1) s_current.ShadowInstancedDrawCalls++;
            s_current.ShadowTriangles += tris;
            s_current.ShadowVertices += verts;
        }
        else
        {
            s_current.DrawCalls++;
            if (instances > 1) s_current.InstancedDrawCalls++;
        }

        // Always count total geometry
        s_current.Triangles += tris;
        s_current.Vertices += verts;
    }
}
