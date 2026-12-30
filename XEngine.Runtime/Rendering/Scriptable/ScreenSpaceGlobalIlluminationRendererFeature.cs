// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Runtime.Jobs;
using XEngine.Runtime.Resources;
using XEngine.Vector;

using Material = XEngine.Runtime.Resources.Material;
using Shader = XEngine.Runtime.Resources.Shader;

namespace XEngine.Runtime.Rendering;

/// <summary>
/// World-space Surface Cache GI entry point. It is separate from SSGI so selecting SurfaceCache
/// cannot add a screen-space result a second time.
/// </summary>
public sealed class SurfaceCacheGlobalIlluminationEffect : ImageEffect
{
    private const int MaxGpuResolvedPatches = SurfaceCacheGiContext.MaxResolvedPatches;
    private const int MaxSamplesPerMesh = 6;
    private const int SpatialGridDim = 8;
    private const int SpatialGridCells = SpatialGridDim * SpatialGridDim * SpatialGridDim; // 512 cells -> 64x8 Float4 tex
    private const double FrameRayBudgetMs = 2.0;

    private struct PatchJob
    {
        public SurfaceCachePatchKey Key;
        public Float3 Position;
        public Float3 Normal;
        public Float3 SampleIrradiance;
    }

    private SurfaceCacheLight[] _lightScratch = Array.Empty<SurfaceCacheLight>();
    private PatchJob[] _jobScratch = Array.Empty<PatchJob>();
    private SurfaceCachePatchGpu[] _patchReadback = Array.Empty<SurfaceCachePatchGpu>();
    private Float4[] _patchTexScratch = Array.Empty<Float4>();
    private Float4[] _gridTexScratch = Array.Empty<Float4>();
    private Texture2D? _patchTex;
    private Texture2D? _gridTex;
    private GraphicsBuffer? _dummyPatchBuf;
    private int _patchTexCapacity;
    private Material? _compositeMat;
    private Material? _detailMat;
    private TextureImageFormat[]? _formatScratch;
    private static readonly TextureImageFormat[] s_screenIrradianceFormats = [TextureImageFormat.Short4];
    private RenderTexture? _screenIrradianceRT;
    private long _inlineResolvedFrame = -1;
    private Camera? _inlineResolvedCamera;
    private SurfaceCacheGiContext? _lastUploadedContext;
    private uint _lastUploadedGeneration;
    private uint _lastUploadedMutationVersion;
    private int _uploadedPatchCount;
    private SurfaceCacheGiContext? _lastSeededContext;
    private uint _lastSeededTlasVersion;
    private uint _lastSeededLightingGen;
    private uint _lastNeighborhood;
    private uint _lastGridLayout;
    private bool _seededForGpu;
    private SurfaceCacheGiContext? _failedGpuContext;
    private uint _failedGpuGeneration, _failedGpuTlasVersion;
    private int _jobCount, _jobCursor, _remainingJobs;
    private Float3 _gridMin;
    private Float3 _gridInvCellSize;
    private Float3 _fallbackIrradiance;
    private float _effectivePatchRadius = 2.5f;
    private bool _gridReady;

    // Parallel job scratch (main-thread-driven sequential frame encode; zero closure alloc).
    private SurfaceCacheLightingIntegrator? _parallelIntegrator;
    private int _parallelLightCount;
    private Float3 _parallelSky;
    private float _parallelSkyIntensity;
    private bool _parallelMultiBounce;
    private int _parallelWaveOffset;
    private Action<int, int>? _parallelBody;

    /// <summary>Telemetry: number of patches CPU-traced during the last frame.</summary>
    public static int LastFrameUpdatedPatches { get; private set; }
    /// <summary>Telemetry: number of patches dispatched to GPU Compute BVH raytracing during the last frame.</summary>
    public static int LastFrameGpuTracedPatches { get; private set; }

    public override RenderStage Stage => RenderStage.AfterOpaques;
    public override RenderFeatureRequirements Requirements => RenderFeatureRequirements.Depth | RenderFeatureRequirements.Normals;

    internal static int ResolveDebugView(Camera? camera)
    {
        GlobalIlluminationVolumeComponent giVol = VolumeManager.Instance.Get<GlobalIlluminationVolumeComponent>();
        if (giVol.Active && giVol.OverrideDebugView)
            return giVol.DebugView;
        return camera?.RenderScene?.Gi.DebugView ?? 0;
    }

    /// <summary>
    /// Surface Cache GI fast path: resolves world-space Surface Cache
    /// irradiance into a persistent 1/4-resolution RGBA16F texture right after the DepthNormals
    /// prepass and before opaque forward shading, eliminating the full-scene <c>GiAlbedo</c>
    /// geometry pass and the full-res post-opaque composite/copy blits.
    /// </summary>
    internal bool ResolvePreOpaqueIrradiance(
        CommandBuffer command,
        Camera camera,
        IReadOnlyList<IRenderable>? renderables,
        IReadOnlyList<IRenderableLight>? lights,
        RenderTexture depthNormals,
        int fullWidth,
        int fullHeight,
        out Texture2D? irradianceTex)
    {
        irradianceTex = null;
        LastFrameUpdatedPatches = 0;
        LastFrameGpuTracedPatches = 0;

        if (camera == null || !depthNormals.IsValid() || fullWidth <= 0 || fullHeight <= 0)
            return false;
        if (ResolveDebugView(camera) != 0)
            return false;
        if (!PreparePatchesAndGrid(command, camera, renderables, lights,
                out SurfaceCacheGiContext? gi, out SurfaceCacheSettings settings,
                out bool gpuBufferActive, out int activePatchCount))
            return false;
        if (gi == null || activePatchCount <= 0 || _patchTex == null || _gridTex == null)
            return false;

        int irrW = Math.Max(1, fullWidth / 4);
        int irrH = Math.Max(1, fullHeight / 4);
        if (_screenIrradianceRT == null || _screenIrradianceRT.IsDisposed
            || _screenIrradianceRT.Width != irrW || _screenIrradianceRT.Height != irrH)
        {
            if (_screenIrradianceRT != null)
                Graphics.DeferDispose(_screenIrradianceRT);
            _screenIrradianceRT = new RenderTexture(irrW, irrH, false, s_screenIrradianceFormats);
            _screenIrradianceRT.SetDebugName("SurfaceCacheIrradianceQuarter");
            _screenIrradianceRT.MainTexture.SetTextureFilters(TextureMin.Linear, TextureMag.Linear);
            Graphics.SetWrapS(_screenIrradianceRT.MainTexture.Handle, TextureWrap.ClampToEdge);
            Graphics.SetWrapT(_screenIrradianceRT.MainTexture.Handle, TextureWrap.ClampToEdge);
        }

        _compositeMat ??= new Material(Shader.LoadDefault(DefaultShader.SSGI));
        Float4x4 invView = camera.ViewMatrix.Invert();

        _compositeMat.SetMatrix("_SurfaceCacheInvView", invView);
        _compositeMat.SetFloat("_Intensity", settings.Intensity);
        _compositeMat.SetInt("_SurfaceCachePatchCount", activePatchCount);
        _compositeMat.SetFloat("_SurfaceCacheRadius", _effectivePatchRadius);
        _compositeMat.SetInt("_SurfaceCacheGridEnabled", _gridReady ? 1 : 0);
        _compositeMat.SetInt("_SurfaceCacheUseGpuBuffer", gpuBufferActive ? 1 : 0);
        _compositeMat.SetVector("_SurfaceCacheGridMin", new Float4(_gridMin, 0f));
        _compositeMat.SetVector("_SurfaceCacheGridInvCellSize", new Float4(_gridInvCellSize, SpatialGridDim));
        _compositeMat.SetVector("_SurfaceCacheFallbackIrr", new Float4(_fallbackIrradiance, 1f));
        _compositeMat.SetVector("_SurfaceCacheTargetSize", new Float4(irrW, irrH, 1f / fullWidth, 1f / fullHeight));
        _compositeMat.SetTexture("_SurfaceCachePatchTex", _patchTex);
        _compositeMat.SetTexture("_SurfaceCacheGridTex", _gridTex);

        if (gpuBufferActive && gi.GpuPatchBuffer != null)
        {
            command.SetBuffer("_SurfaceCachePatchBuf", gi.GpuPatchBuffer);
        }
        else if (SurfaceCacheGpu.IsGpuRayTracingSupported)
        {
            _dummyPatchBuf ??= Graphics.CreateBuffer(BufferType.StructuredBuffer, new SurfaceCachePatchGpu[1], dynamic: false);
            command.SetBuffer("_SurfaceCachePatchBuf", _dummyPatchBuf);
        }

        // Pass 6 = "SurfaceCacheIrradiance" in Default/SSGI.shader (reads already-bound
        // _CameraDepthTexture & _CameraNormalsTexture from the prepass without copying SceneColor).
        command.Blit(_screenIrradianceRT, _compositeMat, 6);

        _inlineResolvedFrame = RenderStats.FrameIndex;
        _inlineResolvedCamera = camera;
        irradianceTex = _screenIrradianceRT.MainTexture;
        RenderStats.RecordSurfaceCachePass();
        return true;
    }

    private bool PreparePatchesAndGrid(
        CommandBuffer? command,
        Camera camera,
        IReadOnlyList<IRenderable>? renderables,
        IReadOnlyList<IRenderableLight>? contextLights,
        out SurfaceCacheGiContext? giOut,
        out SurfaceCacheSettings settingsOut,
        out bool gpuBufferActive,
        out int activePatchCount)
    {
        giOut = null;
        settingsOut = default;
        gpuBufferActive = false;
        activePatchCount = 0;

        if (camera == null || !SurfaceCacheGiRuntime.TryGetContext(camera, out SurfaceCacheGiContext? gi))
            return false;
        if (renderables == null || renderables.Count == 0 || gi.SceneGeometry.InstanceCount == 0)
            return false;

        int lightCount = BuildLights(contextLights);
        int removedPatches = gi.Patches.InvalidateStaleGeometry(gi.SceneGeometry);
        ReadOnlySpan<SurfaceCacheLight> lights = _lightScratch.AsSpan(0, lightCount);
        Scene.AmbientLightParams ambient = camera.RenderScene.Ambient;
        Float3 sky = ambient.UseHemisphere
            ? new Float3(ambient.SkyColor.X, ambient.SkyColor.Y, ambient.SkyColor.Z)
            : new Float3(ambient.Color.X, ambient.Color.Y, ambient.Color.Z);
        SurfaceCacheSettings settings = gi.Settings;

        gi.SceneGeometry.EnsureTlasBuilt();
        ulong lightingHash = ComputeLightingHash(lights, sky, ambient.Strength, settings.MultiBounce, gi.SceneGeometry.TlasVersion);
        uint lightingGen = gi.UpdateLightingGeneration(lightingHash);

        bool useGpuRayTrace = command != null && SurfaceCacheGpu.IsGpuRayTracingSupported
            && settings.TraceMode != GiTraceMode.Software
            && (!ReferenceEquals(_failedGpuContext, gi) || gi.Generation != _failedGpuGeneration
                || gi.SceneGeometry.TlasVersion != _failedGpuTlasVersion)
            && SurfaceCacheGpu.TryGetEstimateVariant(out _);

        int capacity = gi.WorkingSetCapacity;
        // Residency and work per frame have independent budgets. A small
        // UpdatesPerFrame must not starve the rest of a large working set.
        int budget = Math.Min(settings.UpdatesPerFrame, capacity);
        if (_jobScratch.Length < capacity)
            _jobScratch = new PatchJob[capacity];

        SurfaceCacheRayScene.Instance[] sceneInstances = gi.SceneGeometry.TlasInstances;
        if (sceneInstances.Length == 0)
            return false;

        bool seedStateChanged = !ReferenceEquals(_lastSeededContext, gi)
            || removedPatches != 0
            || _lastNeighborhood != gi.NeighborhoodRevision
            || _lastSeededTlasVersion != gi.SceneGeometry.TlasVersion
            || _seededForGpu != useGpuRayTrace
            || gi.Patches.Count == 0;
        if (seedStateChanged)
        {
            gi.Patches.BeginWorkingSet();
            ReadOnlySpan<int> selected = gi.SelectNeighborhood(camera.Transform.Position);
            int samplesPerInst = Math.Clamp(capacity / Math.Max(selected.Length, 1), 1, MaxSamplesPerMesh);
            _jobCursor = _jobCount = 0;
            int totalSeededOrChecked = 0;
            foreach (int index in selected)
            {
                SurfaceCacheRayScene.Instance inst = sceneInstances[index];
                Float3[] verts = inst.Blas.Vertices;
                uint[] indices = inst.Blas.Indices;
                int triCount = indices.Length / 3;
                if (verts.Length == 0 || triCount <= 0)
                    continue;

                int sampleCount = Math.Min(triCount, samplesPerInst);
                Float4x4 model = inst.LocalToWorld;
                for (int sample = 0; sample < sampleCount && totalSeededOrChecked < capacity; sample++)
                {
                    int t = (int)((2L * sample + 1) * triCount / (2L * sampleCount));
                    int i0 = (int)indices[t * 3 + 0];
                    int i1 = (int)indices[t * 3 + 1];
                    int i2 = (int)indices[t * 3 + 2];
                    if ((uint)i0 >= (uint)verts.Length || (uint)i1 >= (uint)verts.Length || (uint)i2 >= (uint)verts.Length)
                        continue;
                    Float3 p0 = Float4x4.TransformPoint(verts[i0], model);
                    Float3 p1 = Float4x4.TransformPoint(verts[i1], model);
                    Float3 p2 = Float4x4.TransformPoint(verts[i2], model);
                    Float3 centroid = (p0 + p1 + p2) * (1f / 3f);
                    Float3 normal = Float3.NormalizeSafe(Float3.Cross(p1 - p0, p2 - p0), Float3.UnitY);
                    SurfaceCachePatchKey key = SurfaceCachePatchKey.FromWorldPosition(inst.Id, centroid, normal,
                        Float3.Zero, settings.CacheSize, 0, inst.GeometryVersion);
                    totalSeededOrChecked++;
                    gi.Patches.Retain(in key);
                    _jobScratch[_jobCount++] = new PatchJob { Key = key, Position = centroid, Normal = normal };
                }
            }

            // Free outgoing slots first. Otherwise a full cache can evict a
            // just-added zero-confidence surface before it is even traced.
            gi.Patches.EndWorkingSet();
            for (int j = 0; j < _jobCount; j++)
            {
                ref var job = ref _jobScratch[j];
                gi.RequestPatch(in job.Key, job.Position, job.Normal, out _);
            }
            _lastNeighborhood = gi.NeighborhoodRevision;
            _lastSeededContext = gi;
            _lastSeededTlasVersion = gi.SceneGeometry.TlasVersion;
            _seededForGpu = useGpuRayTrace;
        }

        if (seedStateChanged || _lastSeededLightingGen != lightingGen)
        {
            _lastSeededLightingGen = lightingGen;
            _remainingJobs = _jobCount;
        }

        if (gi.Patches.Count == 0)
            return false;

        int resolvedGpuCount = 0;
        if (command != null && useGpuRayTrace && gi.TryEncodeGpuRayTrace(command, lights, sky, ambient.Strength,
                settings.MultiBounce, MaxGpuResolvedPatches, out resolvedGpuCount, out bool gpuDispatched))
        {
            gpuBufferActive = true;
            if (gpuDispatched)
                LastFrameGpuTracedPatches = gi.LastGpuBatchSize;
        }

        else if (useGpuRayTrace)
        {
            // A backend may expose compute but reject this scene's BVH. Use the
            // same seeds immediately and retry only after the scene or settings change.
            _failedGpuContext = gi;
            _failedGpuGeneration = gi.Generation;
            _failedGpuTlasVersion = gi.SceneGeometry.TlasVersion;
            _remainingJobs = _jobCount;
            _jobCursor = 0;
            _seededForGpu = useGpuRayTrace = false;
        }

        if (!useGpuRayTrace && _remainingJobs > 0)
        {
            // A moving light invalidates the values but not the geometry. Keep
            // the cursor so later slices still receive a turn in this case.
            int count = Math.Min(budget, Math.Min(_remainingJobs, _jobCount - _jobCursor));
            int evaluated = EvaluatePendingPatches(gi, lightCount, sky, ambient.Strength, settings.MultiBounce, count);
            for (int i = 0; i < evaluated; i++)
            {
                ref PatchJob job = ref _jobScratch[_jobCursor + i];
                ref SurfaceCachePatch patch = ref gi.RequestPatch(in job.Key, job.Position, job.Normal, out _);
                float response = patch.Confidence <= 0f ? 1f : 0.25f;
                patch.FastIrradiance = patch.FastIrradiance * (1f - response) + job.SampleIrradiance * response;
                float stableResponse = patch.Confidence <= 0f ? 1f : 0.1f;
                patch.StableIrradiance = patch.StableIrradiance * (1f - stableResponse) + job.SampleIrradiance * stableResponse;
                patch.Confidence = MathF.Min(1f, patch.Confidence + 0.25f);
                patch.Age = 0;
                patch.EvaluatedLightingGen = lightingGen;
            }
            if (evaluated > 0)
                gi.Patches.MarkLightingUpdated();
            _remainingJobs -= evaluated;
            _jobCursor = (_jobCursor + evaluated) % _jobCount;
            LastFrameUpdatedPatches = evaluated;
        }

        if (command != null)
        {
            bool layoutDirty = !ReferenceEquals(_lastUploadedContext, gi)
                || _lastUploadedGeneration != gi.Generation
                || _lastGridLayout != gi.Patches.LayoutVersion
                || _gridTex == null;
            bool patchDataDirty = layoutDirty || _patchTex == null
                || _lastUploadedMutationVersion != gi.Patches.MutationVersion;

            if (patchDataDirty)
            {
                int patchCount = Math.Min(gi.Patches.Count, MaxGpuResolvedPatches);
                EnsurePatchTexture(patchCount);
                int copied = gi.Patches.CopyTo(_patchReadback.AsSpan(0, patchCount));
                _uploadedPatchCount = copied;
                if (copied > 0)
                {
                    if (!gpuBufferActive)
                    {
                        float patchRadius = MathF.Max(settings.CacheSize / 6f, 2.5f);
                        for (int i = 0; i < copied; i++)
                        {
                            SurfaceCachePatchGpu p = _patchReadback[i];
                            _patchTexScratch[i * 3 + 0] = new Float4(p.Position.X, p.Position.Y, p.Position.Z, patchRadius);
                            _patchTexScratch[i * 3 + 1] = new Float4(p.Normal.X, p.Normal.Y, p.Normal.Z, p.IrradianceConfidence.W);
                            _patchTexScratch[i * 3 + 2] = new Float4(p.IrradianceConfidence.X, p.IrradianceConfidence.Y, p.IrradianceConfidence.Z, 1f);
                        }
                        command.UpdateTexture<Float4>(_patchTex!, 0, 0, (uint)(copied * 3), 1, _patchTexScratch.AsSpan(0, copied * 3));
                    }

                    // Updating a slice changes radiance, not the four nearest
                    // patch indices in each cell. Reuse the grid on portable GPUs.
                    BuildSpatialGrid(copied, sky * MathF.Max(ambient.Strength, 0.1f), settings.CacheSize, layoutDirty);
                    if (layoutDirty)
                    {
                        command.UpdateTexture<Float4>(_gridTex!, 0, 0, SpatialGridDim * SpatialGridDim, SpatialGridDim,
                            _gridTexScratch.AsSpan(0, SpatialGridCells));
                        _lastGridLayout = gi.Patches.LayoutVersion;
                    }
                }
                _lastUploadedContext = gi;
                _lastUploadedGeneration = gi.Generation;
                _lastUploadedMutationVersion = gi.Patches.MutationVersion;
            }
        }

        giOut = gi;
        settingsOut = settings;
        activePatchCount = gpuBufferActive ? resolvedGpuCount : _uploadedPatchCount;
        return true;
    }

    public override void OnRenderEffect(RenderContext context)
    {
        // Skip post-opaque composite when pre-opaque inline 1/4-res irradiance already resolved
        // this camera on the current frame (normal forward path with DebugView == 0).
        if (_inlineResolvedFrame == RenderStats.FrameIndex && ReferenceEquals(_inlineResolvedCamera, context.Camera))
        {
            ApplyScreenDetail(context);
            return;
        }

        LastFrameUpdatedPatches = 0;
        LastFrameGpuTracedPatches = 0;
        if (context.Camera == null)
            return;

        bool canComposite = context.DepthNormals.IsValid() && context.SceneColor != null
            && context.Width > 0 && context.Height > 0;
        using var command = canComposite ? Graphics.GetCommandBuffer("SurfaceCacheGI") : null;

        if (!PreparePatchesAndGrid(command, context.Camera, context.Renderables, context.Lights,
                out SurfaceCacheGiContext? gi, out SurfaceCacheSettings settings,
                out bool gpuBufferActive, out int activePatchCount))
            return;

        if (canComposite && command != null && gi != null && activePatchCount > 0 && _patchTex != null && _gridTex != null)
        {
            float patchRadius = _effectivePatchRadius;
            _compositeMat ??= new Material(Shader.LoadDefault(DefaultShader.SSGI));
            int debugView = ResolveDebugView(context.Camera);
            Float4x4 invView = context.Camera.ViewMatrix.Invert();

            _compositeMat.SetMatrix("_SurfaceCacheInvView", invView);
            _compositeMat.SetFloat("_Intensity", settings.Intensity);
            _compositeMat.SetInt("_SurfaceCachePatchCount", activePatchCount);
            _compositeMat.SetInt("_GiDebugView", debugView);
            _compositeMat.SetFloat("_SurfaceCacheRadius", patchRadius);
            _compositeMat.SetInt("_SurfaceCacheGridEnabled", _gridReady ? 1 : 0);
            _compositeMat.SetInt("_SurfaceCacheUseGpuBuffer", gpuBufferActive ? 1 : 0);
            _compositeMat.SetVector("_SurfaceCacheGridMin", new Float4(_gridMin, 0f));
            _compositeMat.SetVector("_SurfaceCacheGridInvCellSize", new Float4(_gridInvCellSize, SpatialGridDim));
            _compositeMat.SetVector("_SurfaceCacheFallbackIrr", new Float4(_fallbackIrradiance, 1f));
            _compositeMat.SetTexture("_SurfaceCachePatchTex", _patchTex);
            _compositeMat.SetTexture("_SurfaceCacheGridTex", _gridTex);

            if (gpuBufferActive && gi.GpuPatchBuffer != null)
            {
                command.SetBuffer("_SurfaceCachePatchBuf", gi.GpuPatchBuffer);
            }
            else if (SurfaceCacheGpu.IsGpuRayTracingSupported)
            {
                _dummyPatchBuf ??= Graphics.CreateBuffer(BufferType.StructuredBuffer, new SurfaceCachePatchGpu[1], dynamic: false);
                command.SetBuffer("_SurfaceCachePatchBuf", _dummyPatchBuf);
            }

            command.SetGlobalTexture("_CameraDepthTexture", context.DepthNormals.InternalDepth);
            command.SetGlobalTexture("_CameraNormalsTexture", context.DepthNormals.InternalTextures[0]);
            if (context.GiAlbedoTexture != null)
                command.SetGlobalTexture("_GiAlbedoTexture", context.GiAlbedoTexture);

            _formatScratch ??= new TextureImageFormat[1];
            _formatScratch[0] = context.SceneColor!.MainTexture.ImageFormat;
            RenderTexture temp = RenderTexture.GetTemporaryRT(context.Width, context.Height, false, _formatScratch);
            // Pass 5 = "SurfaceCacheComposite" in Default/SSGI.shader
            command.Blit(context.SceneColor, temp, _compositeMat, 5);
            command.Blit(temp, context.SceneColor, null, 0);

            command.ClearGlobalTexture("_CameraDepthTexture");
            command.ClearGlobalTexture("_CameraNormalsTexture");
            if (context.GiAlbedoTexture != null)
                command.ClearGlobalTexture("_GiAlbedoTexture");
            RenderTexture.ReleaseTemporaryRT(temp);
        }

        if (command != null)
        {
            Graphics.Submit(command);
            RenderStats.RecordSurfaceCachePass();
            if (ResolveDebugView(context.Camera) == 0) ApplyScreenDetail(context);
        }
    }

    /// <summary>
    /// Add a short-range screen-space correction after opaque lighting is available. Samples
    /// are local, view-dependent and bounded. Misses keep world-space GI, including all
    /// off-screen illumination. No second geometry pass or full-resolution scene copy.
    /// </summary>
    private void ApplyScreenDetail(RenderContext context)
    {
        var camera = context.Camera;
        if (camera?.RenderScene == null || !context.DepthNormals.IsValid() || !context.SceneColor.IsValid()
            || context.SceneColor.IsMultisampled) return;
        ref readonly var gi = ref camera.RenderScene.Gi;
        float strength = Math.Clamp(gi.ScreenDetail, 0f, 1f) * Math.Clamp(gi.Intensity, 0f, 1f);
        if (!(strength > 0f) || !float.IsFinite(gi.Radius) || gi.Radius <= 0f) return;

        _detailMat ??= new Material(Shader.LoadDefault(DefaultShader.SSGI));
        using var cmd = Graphics.GetCommandBuffer("SurfaceCache.ScreenDetail");
        EncodeScreenDetail(cmd, _detailMat, context.SceneColor, context.DepthNormals.InternalDepth,
            context.DepthNormals.InternalTextures[0], camera.ProjectionMatrix.Invert(), strength, gi.Radius);
        Graphics.Submit(cmd);
        RenderStats.RecordGiPass();
        RenderStats.RecordGiPass();
    }

    internal static void EncodeScreenDetail(CommandBuffer cmd, Material mat, RenderTexture color,
        Texture2D depth, Texture2D normals, in Float4x4 inverseProjection, float strength, float radius)
    {
        int width = Math.Max(1, color.Width / 4), height = Math.Max(1, color.Height / 4);
        var detail = RenderTexture.GetTemporaryRT(width, height, false, s_screenIrradianceFormats);
        try
        {
            detail.MainTexture.SetTextureFilters(TextureMin.Linear, TextureMag.Linear);
            mat.SetMatrix("_DetailInvProjection", inverseProjection);
            mat.SetVector("_DetailSize", new Float4(1f / width, 1f / height, 1f / color.Width, 1f / color.Height));
            mat.SetVector("_DetailParams", new Float4(strength, radius, width, height));
            cmd.SetGlobalTexture("_CameraDepthTexture", depth);
            cmd.SetGlobalTexture("_CameraNormalsTexture", normals);
            cmd.Blit(color, detail, mat, 7);
            cmd.Blit(detail, color, mat, 8);
            cmd.ClearGlobalTexture("_CameraDepthTexture");
            cmd.ClearGlobalTexture("_CameraNormalsTexture");
        }
        finally
        {
            RenderTexture.ReleaseTemporaryRT(detail);
        }
    }

    private int EvaluatePendingPatches(SurfaceCacheGiContext gi, int lightCount, Float3 sky,
        float skyIntensity, bool multiBounce, int pendingCount)
    {
        _parallelIntegrator = gi.Lighting;
        _parallelLightCount = lightCount;
        _parallelSky = sky;
        _parallelSkyIntensity = skyIntensity;
        _parallelMultiBounce = multiBounce;
        _parallelBody ??= ExecutePatchJobRange;

        long startTick = System.Diagnostics.Stopwatch.GetTimestamp();
        double ticksPerMs = System.Diagnostics.Stopwatch.Frequency / 1000.0;
        int waveSize = JobSystem.Enabled && pendingCount >= 8 ? 32 : 8;
        int completed = 0;

        while (completed < pendingCount)
        {
            int batch = Math.Min(waveSize, pendingCount - completed);
            if (JobSystem.Enabled && batch >= 4)
            {
                _parallelWaveOffset = _jobCursor + completed;
                JobSystem.ParallelFor(batch, 4, _parallelBody).Complete();
            }
            else
            {
                for (int k = 0; k < batch; k++)
                    EvaluateSingleJob(_jobCursor + completed + k);
            }
            completed += batch;

            // Stop after the wave if we hit the frame budget (always guarantees >= 1 wave progress).
            double elapsedMs = (System.Diagnostics.Stopwatch.GetTimestamp() - startTick) / ticksPerMs;
            if (elapsedMs >= FrameRayBudgetMs)
                break;
        }
        return completed;
    }

    private void ExecutePatchJobRange(int start, int end)
    {
        int offset = _parallelWaveOffset;
        for (int i = start; i < end; i++)
            EvaluateSingleJob(offset + i);
    }

    private void EvaluateSingleJob(int index)
    {
        ref PatchJob job = ref _jobScratch[index];
        ReadOnlySpan<SurfaceCacheLight> lights = _lightScratch.AsSpan(0, _parallelLightCount);
        job.SampleIrradiance = _parallelIntegrator!.EvaluateIrradiance(
            job.Position, job.Normal, Float3.One, lights, _parallelSky, _parallelSkyIntensity, _parallelMultiBounce);
    }

    private void BuildSpatialGrid(int patchCount, Float3 skyFallback, float cacheSize, bool rebuild)
    {
        if (_gridTexScratch.Length < SpatialGridCells)
            _gridTexScratch = new Float4[SpatialGridCells];

        Float3 min = new(float.PositiveInfinity);
        Float3 max = new(float.NegativeInfinity);
        Float3 irrSum = Float3.Zero;
        float irrNonZero = 0f;
        for (int i = 0; i < patchCount; i++)
        {
            Float4 pos = _patchReadback[i].Position;
            if (pos.X < min.X) min.X = pos.X;
            if (pos.Y < min.Y) min.Y = pos.Y;
            if (pos.Z < min.Z) min.Z = pos.Z;
            if (pos.X > max.X) max.X = pos.X;
            if (pos.Y > max.Y) max.Y = pos.Y;
            if (pos.Z > max.Z) max.Z = pos.Z;
            Float4 irr = _patchReadback[i].IrradianceConfidence;
            if (irr.W > 0f)
            {
                irrSum += new Float3(irr.X, irr.Y, irr.Z);
                irrNonZero += 1f;
            }
        }
        _fallbackIrradiance = irrNonZero > 0f ? (irrSum / irrNonZero) : skyFallback * 0.29f;

        if (!rebuild) return;

        Float3 pad = new(1f, 1f, 1f);
        min -= pad;
        max += pad;
        Float3 span = new(
            MathF.Max(max.X - min.X, 1f),
            MathF.Max(max.Y - min.Y, 1f),
            MathF.Max(max.Z - min.Z, 1f));
        Float3 cellSize = span / SpatialGridDim;
        float cellDiag = MathF.Sqrt(cellSize.X * cellSize.X + cellSize.Y * cellSize.Y + cellSize.Z * cellSize.Z);
        _effectivePatchRadius = MathF.Max(MathF.Max(cacheSize / 6f, cellDiag * 1.25f), 2.5f);
        _gridMin = min;
        _gridInvCellSize = new Float3(1f / cellSize.X, 1f / cellSize.Y, 1f / cellSize.Z);

        // Precompute the 4 nearest patches for each 8x8x8 voxel cell so the GPU composite shader
        // does O(1) constant-time 4-patch lookup (13 L1-cached fetches) instead of looping 256 patches.
        for (int cy = 0; cy < SpatialGridDim; cy++)
        {
            float wy = min.Y + (cy + 0.5f) * cellSize.Y;
            for (int cz = 0; cz < SpatialGridDim; cz++)
            {
                float wz = min.Z + (cz + 0.5f) * cellSize.Z;
                for (int cx = 0; cx < SpatialGridDim; cx++)
                {
                    float wx = min.X + (cx + 0.5f) * cellSize.X;
                    int i0 = -1, i1 = -1, i2 = -1, i3 = -1;
                    float d0 = float.PositiveInfinity, d1 = float.PositiveInfinity,
                          d2 = float.PositiveInfinity, d3 = float.PositiveInfinity;

                    for (int p = 0; p < patchCount; p++)
                    {
                        Float4 pp = _patchReadback[p].Position;
                        float dx = pp.X - wx, dy = pp.Y - wy, dz = pp.Z - wz;
                        float distSq = dx * dx + dy * dy + dz * dz;
                        if (distSq >= d3) continue;
                        if (distSq < d0)
                        {
                            d3 = d2; i3 = i2;
                            d2 = d1; i2 = i1;
                            d1 = d0; i1 = i0;
                            d0 = distSq; i0 = p;
                        }
                        else if (distSq < d1)
                        {
                            d3 = d2; i3 = i2;
                            d2 = d1; i2 = i1;
                            d1 = distSq; i1 = p;
                        }
                        else if (distSq < d2)
                        {
                            d3 = d2; i3 = i2;
                            d2 = distSq; i2 = p;
                        }
                        else if (distSq < d3)
                        {
                            d3 = distSq; i3 = p;
                        }
                    }

                    // Pack cell (cx, cy, cz) at 2D texel (cx + cz * 8, cy) -> row-major index cy * 64 + cz * 8 + cx.
                    int texIdx = (cy * SpatialGridDim + cz) * SpatialGridDim + cx;
                    _gridTexScratch[texIdx] = new Float4(i0, i1, i2, i3);
                }
            }
        }
        _gridReady = patchCount > 4;
    }

    private static ulong ComputeLightingHash(ReadOnlySpan<SurfaceCacheLight> lights, Float3 sky,
        float skyIntensity, bool multiBounce, uint tlasVersion)
    {
        ulong hash = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;
        hash = (hash ^ tlasVersion) * prime;
        hash = (hash ^ (multiBounce ? 1UL : 0UL)) * prime;
        hash = (hash ^ (uint)BitConverter.SingleToInt32Bits(sky.X)) * prime;
        hash = (hash ^ (uint)BitConverter.SingleToInt32Bits(sky.Y)) * prime;
        hash = (hash ^ (uint)BitConverter.SingleToInt32Bits(sky.Z)) * prime;
        hash = (hash ^ (uint)BitConverter.SingleToInt32Bits(skyIntensity)) * prime;
        hash = (hash ^ (uint)lights.Length) * prime;
        for (int i = 0; i < lights.Length; i++)
        {
            SurfaceCacheLight l = lights[i];
            hash = (hash ^ (ulong)l.Type) * prime;
            hash = (hash ^ (uint)BitConverter.SingleToInt32Bits(l.Position.X)) * prime;
            hash = (hash ^ (uint)BitConverter.SingleToInt32Bits(l.Position.Y)) * prime;
            hash = (hash ^ (uint)BitConverter.SingleToInt32Bits(l.Position.Z)) * prime;
            hash = (hash ^ (uint)BitConverter.SingleToInt32Bits(l.DirectionToLight.X)) * prime;
            hash = (hash ^ (uint)BitConverter.SingleToInt32Bits(l.DirectionToLight.Y)) * prime;
            hash = (hash ^ (uint)BitConverter.SingleToInt32Bits(l.DirectionToLight.Z)) * prime;
            hash = (hash ^ (uint)BitConverter.SingleToInt32Bits(l.Color.X)) * prime;
            hash = (hash ^ (uint)BitConverter.SingleToInt32Bits(l.Color.Y)) * prime;
            hash = (hash ^ (uint)BitConverter.SingleToInt32Bits(l.Color.Z)) * prime;
            hash = (hash ^ (uint)BitConverter.SingleToInt32Bits(l.Intensity)) * prime;
            hash = (hash ^ (uint)BitConverter.SingleToInt32Bits(l.Range)) * prime;
            hash = (hash ^ (l.CastShadows ? 1UL : 0UL)) * prime;
        }
        return hash;
    }

    private void EnsurePatchTexture(int count)
    {
        int needed = Math.Max(count, 16);
        if (_patchReadback.Length < needed)
            _patchReadback = new SurfaceCachePatchGpu[needed];
        if (_patchTexScratch.Length < needed * 3)
            _patchTexScratch = new Float4[needed * 3];
        if (_patchTex == null || _patchTexCapacity < needed)
        {
            _patchTex?.Dispose();
            _patchTex = new Texture2D((uint)(needed * 3), 1, false, TextureImageFormat.Float4);
            _patchTex.SetTextureFilters(TextureMin.Nearest, TextureMag.Nearest);
            Graphics.SetWrapS(_patchTex.Handle, TextureWrap.ClampToEdge);
            Graphics.SetWrapT(_patchTex.Handle, TextureWrap.ClampToEdge);
            _patchTexCapacity = needed;
        }
        if (_gridTex == null)
        {
            _gridTex = new Texture2D(SpatialGridDim * SpatialGridDim, SpatialGridDim, false, TextureImageFormat.Float4);
            _gridTex.SetTextureFilters(TextureMin.Nearest, TextureMag.Nearest);
            Graphics.SetWrapS(_gridTex.Handle, TextureWrap.ClampToEdge);
            Graphics.SetWrapT(_gridTex.Handle, TextureWrap.ClampToEdge);
        }
    }

    private int BuildLights(IReadOnlyList<IRenderableLight>? source)
    {
        int count = source?.Count ?? 0;
        if (_lightScratch.Length < count)
            _lightScratch = new SurfaceCacheLight[Math.Max(count, _lightScratch.Length * 2 + 1)];
        for (int i = 0; i < count; i++)
        {
            ForwardLightData data = source![i].GetForwardLightData();
            SurfaceCacheLightType type = data.Type switch
            {
                LightType.Directional => SurfaceCacheLightType.Directional,
                LightType.Spot => SurfaceCacheLightType.Spot,
                _ => SurfaceCacheLightType.Point,
            };
            Float3 direction = type == SurfaceCacheLightType.Directional ? -data.Direction : data.Direction;
            _lightScratch[i] = new SurfaceCacheLight(type, data.Color, data.Intensity, data.Position,
                direction, data.Range, data.SpotAngle, data.InnerSpotAngle, data.ShadowEnabled);
        }
        return count;
    }

    public override void OnDisable()
    {
        _lightScratch = Array.Empty<SurfaceCacheLight>();
        _jobScratch = Array.Empty<PatchJob>();
        _patchReadback = Array.Empty<SurfaceCachePatchGpu>();
        _patchTexScratch = Array.Empty<Float4>();
        _gridTexScratch = Array.Empty<Float4>();
        _patchTex?.Dispose();
        _patchTex = null;
        _gridTex?.Dispose();
        _gridTex = null;
        _dummyPatchBuf?.Dispose();
        _dummyPatchBuf = null;
        if (_screenIrradianceRT != null)
        {
            Graphics.DeferDispose(_screenIrradianceRT);
            _screenIrradianceRT = null;
        }
        _inlineResolvedFrame = -1;
        _inlineResolvedCamera = null;
        _patchTexCapacity = 0;
        _lastUploadedContext = null;
        _lastSeededContext = _failedGpuContext = null;
        _lastSeededTlasVersion = 0;
        _lastSeededLightingGen = 0;
        _seededForGpu = false;
        _remainingJobs = _jobCount = _jobCursor = 0;
        _uploadedPatchCount = 0;
        _gridReady = false;
        _compositeMat?.Dispose();
        _compositeMat = null;
        _detailMat?.Dispose();
        _detailMat = null;
    }
}

/// <summary>
/// Screen-space global illumination (Surface Cache GI, screen-space tier). Per-pixel
/// cosine-distributed rays gather 1-bounce diffuse irradiance from the opaque colour +
/// prepass (Depth/Normal/Motion), temporal accumulation reuses a persistent history, an
/// edge-aware bilateral denoises, and the composite re-modulates by the pipeline-captured
/// albedo/AO (<see cref="RenderContext.GiAlbedoTexture"/>) with a (1-metallic) diffuse factor.
/// See docs/superpowers/specs/2026-08-16-realtime-gi-surface-cache.md.
/// </summary>
public sealed class ScreenSpaceGlobalIlluminationEffect : ImageEffect
{
    public override RenderStage Stage => RenderStage.AfterOpaques;

    public override RenderFeatureRequirements Requirements =>
        RenderFeatureRequirements.Depth | RenderFeatureRequirements.Normals |
        (UseTemporal ? RenderFeatureRequirements.MotionVectors : RenderFeatureRequirements.None);

    /// <summary>GI contribution multiplier at composite.</summary>
    public float Intensity = 1f;

    /// <summary>Maximum bounce distance in world units. Larger = wider light spread, more leaks.</summary>
    public float Radius = 2.5f;

    /// <summary>Cosine-distributed rays per pixel (blue-noise dithered, temporally jittered).</summary>
    public int Rays = 2;

    /// <summary>Maximum depth-march steps per ray.</summary>
    public int Steps = 24;

    /// <summary>Accumulate irradiance over frames using motion vectors to converge the noise.</summary>
    public bool UseTemporal = true;

    /// <summary>How much irradiance history to keep (higher = cleaner, more ghosting on motion).</summary>
    [Range(0f, 1f)] public float TemporalResponse = 0.9f;

    /// <summary>Spatial bilateral blur radius. With temporal on, a small value is enough.</summary>
    public float BlurRadius = 1.0f;

    /// <summary>Resolution the irradiance is gathered at; composited back at full resolution.</summary>
    public EffectResolution Resolution = EffectResolution.Half;

    /// <summary>Debug overlay: 0 = off, 1 = irradiance, 2 = albedo capture, 3 = AO + ray hit rate.</summary>
    public int DebugView;

    private Material _mat;
    private Texture2D _noise;
    private RenderTexture _history;
    private bool _historyValid;
    private int _frameIndex;
    private Float2 _jitter;

    // Settings resolution (Bloom pattern, extended): active .volumeprofile overrides win for
    // spatial blending, then the camera-scene Gi params (EnvironmentPanel), then instance fields.
    internal GlobalIlluminationVolumeComponent VolumeStack =>
        UseVolumeOverrides ? VolumeManager.Instance.Get<GlobalIlluminationVolumeComponent>() : null!;

    private static Scene.GiParams SceneGi(Camera camera) => camera?.GameObject?.Scene?.Gi ?? default;

    internal float ResolvedIntensity(Camera camera)
    {
        var vol = VolumeStack;
        if (vol != null && vol.OverrideIntensity) return vol.Intensity;
        var gi = SceneGi(camera);
        if (gi.Enable && gi.Method == GiMethod.ScreenSpace) return gi.Intensity;
        return Intensity;
    }

    internal float ResolvedRadius(Camera camera)
    {
        var vol = VolumeStack;
        if (vol != null && vol.OverrideRadius) return vol.Radius;
        var gi = SceneGi(camera);
        if (gi.Enable && gi.Method == GiMethod.ScreenSpace) return gi.Radius;
        return Radius;
    }

    internal bool ResolvedUseTemporal(Camera camera)
    {
        var vol = VolumeStack;
        if (vol != null && vol.OverrideTemporal) return vol.UseTemporal;
        var gi = SceneGi(camera);
        if (gi.Enable && gi.Method == GiMethod.ScreenSpace) return gi.UseTemporal;
        return UseTemporal;
    }

    internal float ResolvedTemporalResponse(Camera camera)
    {
        var vol = VolumeStack;
        if (vol != null && vol.OverrideTemporalResponse) return vol.TemporalResponse;
        var gi = SceneGi(camera);
        if (gi.Enable && gi.Method == GiMethod.ScreenSpace) return gi.TemporalResponse;
        return TemporalResponse;
    }

    internal float ResolvedBlurRadius(Camera camera)
    {
        var vol = VolumeStack;
        if (vol != null && vol.OverrideBlur) return vol.BlurRadius;
        var gi = SceneGi(camera);
        if (gi.Enable && gi.Method == GiMethod.ScreenSpace) return gi.BlurRadius;
        return BlurRadius;
    }

    internal EffectResolution ResolvedResolution(Camera camera)
    {
        var vol = VolumeStack;
        int resolution;
        if (vol != null && vol.OverrideResolution)
            resolution = vol.Resolution;
        else
        {
            var gi = SceneGi(camera);
            if (!gi.Enable || gi.Method != GiMethod.ScreenSpace) return Resolution;
            resolution = gi.Resolution;
        }
        return resolution switch
        {
            0 => EffectResolution.Full,
            2 => EffectResolution.Quarter,
            _ => EffectResolution.Half,
        };
    }

    internal int ResolvedDebugView(Camera camera)
    {
        var vol = VolumeStack;
        if (vol != null && vol.OverrideDebugView) return vol.DebugView;
        var gi = SceneGi(camera);
        if (gi.Enable && gi.Method == GiMethod.ScreenSpace) return gi.DebugView;
        return DebugView;
    }

    public override void OnPreCull(Camera camera)
    {
        // Per-frame Halton offset scrolls the blue-noise dither so temporal accumulation converges.
        _jitter = new Float2(Halton(_frameIndex + 1, 2), Halton(_frameIndex + 1, 3));
        _frameIndex = (_frameIndex + 1) % 64;
    }

    public override void OnRenderEffect(RenderContext context)
    {
        // The pipeline only captures albedo while a realtime-GI effect is active; without it the
        // composite has nothing to modulate, so stay a no-op instead of rendering black GI.
        if (!context.DepthNormals.IsValid() || context.GiAlbedoTexture == null)
            return;

        _mat ??= new Material(Shader.LoadDefault(DefaultShader.SSGI));
        _noise ??= Texture2D.LoadDefault(DefaultTexture.Noise);

        var camera = context.Camera;
        bool useTemporal = ResolvedUseTemporal(camera);
        float scale = ResolvedResolution(camera).Scale();
        int width = Maths.Max(1, (int)(context.Width * scale));
        int height = Maths.Max(1, (int)(context.Height * scale));
        var formats = new[] { context.SceneColor.MainTexture.ImageFormat };

        // Persistent history at gather resolution; freed when temporal is off or on resize.
        if ((!useTemporal || (_history != null && (_history.Width != width || _history.Height != height))))
            ReleaseHistory();
        if (useTemporal)
            _history ??= new RenderTexture(width, height, false, formats);

        RenderTexture gatherRT = RenderTexture.GetTemporaryRT(width, height, false, formats);

        // Pass 0: gather — cosine rays march the depth buffer and sample the scene colour.
        _mat.SetFloat("_NumSteps", Steps);
        _mat.SetFloat("_Radius", ResolvedRadius(camera));
        _mat.SetInt("_GiRays", Rays);
        _mat.SetTexture("_Noise", _noise);
        _mat.SetVector("_NoiseScale", new Float2(width / (float)_noise.Width, height / (float)_noise.Height));
        _mat.SetVector("_JitterOffset", _jitter);
        using var cmd = Graphics.GetCommandBuffer("RealtimeGI");
        cmd.SetGlobalTexture("_CameraDepthTexture", context.DepthNormals.InternalDepth);
        cmd.SetGlobalTexture("_CameraNormalsTexture", context.DepthNormals.InternalTextures[0]);
        cmd.SetGlobalTexture("_GiAlbedoTexture", context.GiAlbedoTexture);
        cmd.Blit(context.SceneColor, gatherRT, _mat, 0);
        RenderStats.RecordGiPass();

        // Pass 1: temporal — reproject + neighbourhood-clamp against the history, then store
        // the (pre-blur) result for the next frame.
        RenderTexture gi = gatherRT;
        RenderTexture temporalRT = null;
        if (useTemporal)
        {
            if (_historyValid)
            {
                temporalRT = RenderTexture.GetTemporaryRT(width, height, false, formats);
                _mat.SetTexture("_PreviousBuffer", _history.MainTexture);
                _mat.SetTexture("_CameraMotionVectorsTexture", context.MotionVectors);
                _mat.SetFloat("_TResponse", ResolvedTemporalResponse(camera));
                cmd.Blit(gatherRT, temporalRT, _mat, 1);
                gi = temporalRT;
                RenderStats.RecordGiPass();
            }
            cmd.Blit(gi, _history, null, 0);
        }

        // Pass 2: spatial bilateral blur (edge-aware via depth + view-normal weights).
        RenderTexture blurTempRT = null;
        float blurRadius = ResolvedBlurRadius(camera);
        if (blurRadius > 0.01f)
        {
            blurTempRT = RenderTexture.GetTemporaryRT(width, height, false, formats);
            _mat.SetVector("_BlurDirection", new Float2(1.0f, 0.0f));
            _mat.SetFloat("_BlurRadius", blurRadius);
            cmd.Blit(gi, blurTempRT, _mat, 2);
            _mat.SetVector("_BlurDirection", new Float2(0.0f, 1.0f));
            cmd.Blit(blurTempRT, gi, _mat, 2);
            RenderStats.RecordGiPass();
        }

        // Pass 3: composite at full res — add irradiance * albedo * AO * (1-metallic) * Intensity.
        _mat.SetTexture("_GiTex", gi.MainTexture);
        _mat.SetFloat("_Intensity", ResolvedIntensity(camera));
        _mat.SetInt("_GiDebugView", ResolvedDebugView(camera));
        var temp = RenderTexture.GetTemporaryRT(context.Width, context.Height, false, formats);
        cmd.Blit(context.SceneColor, temp, _mat, 3);
        cmd.Blit(temp, context.SceneColor, null, 0);
        RenderStats.RecordGiPass();

        cmd.ClearGlobalTexture("_CameraDepthTexture");
        cmd.ClearGlobalTexture("_CameraNormalsTexture");
        cmd.ClearGlobalTexture("_GiAlbedoTexture");

        // Probe-volume refresh rides the same command buffer after the composite so its rays
        // sample the GI-composited colour of the current frame (one frame of latency at shade
        // time, which the EMA absorbs).
        GiProbeVolume.UpdateProbes(cmd, camera, camera?.GameObject?.Scene, context.SceneColor, context.DepthNormals.InternalDepth);

        Graphics.Submit(cmd);
        if (useTemporal) _historyValid = true;

        RenderTexture.ReleaseTemporaryRT(temp);
        if (blurTempRT != null) RenderTexture.ReleaseTemporaryRT(blurTempRT);
        if (temporalRT != null) RenderTexture.ReleaseTemporaryRT(temporalRT);
        RenderTexture.ReleaseTemporaryRT(gatherRT);
    }

    private void ReleaseHistory()
    {
        if (_history != null) _history.Dispose();
        _history = null;
        _historyValid = false;
    }

    public override void OnDisable()
    {
        if (_mat != null) _mat.Dispose();
        _mat = null;
        ReleaseHistory();
        _frameIndex = 0;
    }

    private static float Halton(int index, int b)
    {
        float r = 0f, f = 1f / b;
        int i = index;
        while (i > 0) { r += f * (i % b); i /= b; f /= b; }
        return r;
    }
}

/// <summary>
/// Toggles screen-space GI as a renderer feature. Requests Color+Depth+Normal/(Motion)
/// only while enabled. Does not replace LightBVH or Adaptive Probe Volumes.
/// </summary>
public sealed class ScreenSpaceGlobalIlluminationRendererFeature : RendererFeature
{
    public ScreenSpaceGlobalIlluminationEffect Effect { get; } = new();

    public override void Create() { }

    public override void AddRenderPasses(ScriptableRenderer renderer, ScriptableRenderContext context)
    {
        if (!QualitySettings.ImageEffectsEnabled)
            return;
        ConfigureInput(RequiredInputs(Effect.UseTemporal));
    }

    internal static ScriptableRenderPassInput RequiredInputs(bool useTemporal)
    {
        ScriptableRenderPassInput input =
            ScriptableRenderPassInput.Color
            | ScriptableRenderPassInput.Depth
            | ScriptableRenderPassInput.Normal;
        if (useTemporal)
            input |= ScriptableRenderPassInput.Motion;
        return input;
    }
}
