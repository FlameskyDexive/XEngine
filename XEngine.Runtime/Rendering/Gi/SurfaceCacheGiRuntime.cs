// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

using XEngine.Runtime.Rendering.RayTracing;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Runtime.Rendering;

/// <summary>Per-camera state for Surface Cache GI. Scene geometry is shared; patch history is not.</summary>
public sealed class SurfaceCacheGiContext : IDisposable
{
    internal const int MaxResolvedPatches = 1024;
    internal int WorkingSetCapacity => Math.Min(Settings.CacheCapacity, Settings.Quality switch
    {
        GiQuality.Low => 128,
        GiQuality.Medium => 256,
        GiQuality.High => 512,
        _ => MaxResolvedPatches,
    });

    private readonly SurfaceCacheSeedSelector _selector = new();
    private int[] _prefetched = [];
    private int _prefetchCount;
    private uint _prefetchVersion;
    private Float3 _prefetchPosition;

    /// <summary>
    /// Resolve the candidate surfaces for an upcoming teleport or camera cut.
    /// Call from the main thread between frames. This only reads the acceleration
    /// structure and never replaces the currently visible light cache.
    /// </summary>
    public void PrefetchNeighborhood(Float3 position)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        SceneGeometry.EnsureTlasBuilt();
        var selected = _selector.Select(SceneGeometry, position, Settings.CacheSize, WorkingSetCapacity);
        if (_prefetched.Length < selected.Length) _prefetched = new int[selected.Length];
        selected.CopyTo(_prefetched);
        _prefetchCount = selected.Length;
        _prefetchPosition = position;
        _prefetchVersion = SceneGeometry.TlasVersion;
    }

    internal ReadOnlySpan<int> SelectNeighborhood(Float3 eye)
    {
        // Allow less than half a patch cell of travel between prediction and cut.
        // A cut resets lighting history, but does not change the scene indices.
        float tolerance = Settings.CacheSize / 64f;
        if (_prefetchCount != 0 && SceneGeometry.TlasVersion == _prefetchVersion &&
            Float3.DistanceSquared(eye, _prefetchPosition) <= tolerance * tolerance)
        {
            int count = _prefetchCount;
            _prefetchCount = 0;
            return _prefetched.AsSpan(0, count);
        }
        return _selector.Select(SceneGeometry, eye, Settings.CacheSize, WorkingSetCapacity);
    }

    internal int GpuUpdatesPerFrame => Math.Min(Settings.UpdatesPerFrame, Settings.Quality switch
    {
        GiQuality.Low => 32,
        GiQuality.High => 128,
        GiQuality.Ultra or GiQuality.Custom => 256,
        _ => 64,
    });
    internal int LastGpuBatchSize { get; private set; }
    internal uint NeighborhoodRevision { get; private set; }
    private Float3 _neighborhoodCenter;

    private SurfaceCachePatchCache _patches;
    private GraphicsBuffer? _gpuPatchBuffer;
    private GraphicsBuffer? _gpuLightsBuffer;
    private GraphicsBuffer? _gpuParamsBuffer;
    private SurfaceCachePatchGpu[]? _gpuPatchScratch;
    private SurfaceCacheGpuLight[]? _gpuLightScratch;
    private int _gpuPatchCapacity;
    private int _gpuLightCapacity;
    private uint _lastGpuTracedLightingGen;
    private uint _lastGpuTracedMutationVersion;
    private int _gpuTracedPatchCount;
    private int _gpuTraceCursor;
    private int _gpuTraceTotal;
    private bool _gpuTraceFilterPending;
    private RayTracingContext? _unifiedRtContext;
    private IRayTracingAccelStruct? _unifiedAccelStruct;
    private IRayTracingShader? _unifiedShader;
    private uint _unifiedSyncedTlasVersion = uint.MaxValue;
    private readonly Dictionary<int, (SurfaceCacheRayScene.MeshBlas Mesh, int Handle, uint Version)> _unifiedInstances = new();
    private readonly List<int> _unifiedStale = new();
    private RayTracingBackend? _activeGpuTraceBackend;
    private bool _disposed;

    public SurfaceCacheGiContext(in SurfaceCacheSettings settings)
        : this(in settings, new SurfaceCacheRayScene())
    {
    }

    public SurfaceCacheGiContext(in SurfaceCacheSettings settings, SurfaceCacheRayScene sceneGeometry)
    {
        Settings = settings;
        _patches = new SurfaceCachePatchCache(settings.CacheCapacity);
        SceneGeometry = sceneGeometry ?? throw new ArgumentNullException(nameof(sceneGeometry));
        Lighting = new SurfaceCacheLightingIntegrator(SceneGeometry);
    }

    public SurfaceCacheSettings Settings { get; private set; }
    public SurfaceCachePatchCache Patches => _patches;
    public SurfaceCacheRayScene SceneGeometry { get; }
    public SurfaceCacheLightingIntegrator Lighting { get; }
    public uint Generation { get; private set; }
    internal uint LightingGeneration { get; private set; } = 1;
    private ulong _lastLightingHash;
    private bool _hasLightingHash;
    private Float3 _lastCameraPosition;
    private bool _hasCameraHistory;
    private uint _validatedScene, _validatedLayout;

    // SceneGeometry is fixed for this camera. A light update alters neither
    // the instance revisions nor the keys owned by the working set.
    internal int InvalidateStaleGeometry()
    {
        uint scene = SceneGeometry.TlasVersion;
        if (_validatedScene == scene && _validatedLayout == _patches.LayoutVersion)
            return 0;
        int removed = _patches.InvalidateStaleGeometry(SceneGeometry);
        _validatedScene = scene;
        _validatedLayout = _patches.LayoutVersion;
        return removed;
    }

    public void Reconfigure(in SurfaceCacheSettings settings)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        bool invalidate = settings.CacheSize != Settings.CacheSize
            || settings.CascadeCount != Settings.CascadeCount
            || settings.Quality != Settings.Quality
            // A changed work quota affects how quickly we update, never the validity
            // of already traced patches. Keep the history during frame-pressure changes.
            || settings.TraceMode != Settings.TraceMode
            || settings.MultiBounce != Settings.MultiBounce;
        if (settings.CacheCapacity != Settings.CacheCapacity)
        {
            _patches = new SurfaceCachePatchCache(settings.CacheCapacity);
            _validatedLayout = 0;
            invalidate = true;
        }
        else if (invalidate)
            _patches.Clear();
        Settings = settings;
        if (invalidate)
        {
            _prefetchCount = 0;
            Generation++;
            NeighborhoodRevision++;
            _lastGpuTracedMutationVersion = uint.MaxValue;
            _gpuTraceCursor = 0;
            _gpuTraceTotal = 0;
            _gpuTraceFilterPending = false;
        }
    }

    internal void BeginFrame(Float3 cameraPosition, Float3 cameraForward)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        // Rotation preserves world-space history. Detect smooth travel relative to the last
        // working set, not just the previous frame, so a long fly-through also visits new cells.
        float step = MathF.Max(Settings.CacheSize / 8f, 0.25f);
        bool reject = _hasCameraHistory && Float3.DistanceSquared(_lastCameraPosition, cameraPosition) > step * step;
        if (!_hasCameraHistory || reject || Float3.DistanceSquared(_neighborhoodCenter, cameraPosition) > step * step)
        {
            _neighborhoodCenter = cameraPosition;
            NeighborhoodRevision++;
        }
        if (reject)
        {
            _patches.Clear();
            Generation++;
            _gpuTraceCursor = 0;
            _gpuTraceTotal = 0;
            _gpuTraceFilterPending = false;
        }
        _lastCameraPosition = cameraPosition;
        _hasCameraHistory = true;
    }

    internal uint UpdateLightingGeneration(ulong lightingHash)
    {
        if (!_hasLightingHash || _lastLightingHash != lightingHash)
        {
            _lastLightingHash = lightingHash;
            _hasLightingHash = true;
            LightingGeneration = LightingGeneration == uint.MaxValue ? 1 : LightingGeneration + 1;
        }
        return LightingGeneration;
    }

    public ref SurfaceCachePatch RequestPatch(in SurfaceCachePatchKey key, Float3 position, Float3 normal, out bool added)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return ref _patches.GetOrAdd(key, position, normal, out added);
    }

    public void UpdatePatch(in SurfaceCachePatchKey key, Float3 position, Float3 normal,
        ReadOnlySpan<SurfaceCacheLight> lights, Float3 skyColor, float skyIntensity,
        bool multiBounce, out bool added)
    {
        ref SurfaceCachePatch patch = ref RequestPatch(in key, position, normal, out added);
        Lighting.UpdatePatch(ref patch, lights, skyColor, skyIntensity, multiBounce);
        patch.EvaluatedLightingGen = LightingGeneration;
        _patches.MarkLightingUpdated();
    }

    public void InvalidateInstance(int instanceId) => _patches.InvalidateInstance(instanceId);

    public void Dispose()
    {
        if (_disposed) return;
        _patches.Clear();
        _gpuPatchBuffer?.Dispose();
        _gpuPatchBuffer = null;
        _gpuLightsBuffer?.Dispose();
        _gpuLightsBuffer = null;
        _gpuParamsBuffer?.Dispose();
        _gpuParamsBuffer = null;
        _gpuPatchScratch = null;
        _gpuLightScratch = null;
        _gpuPatchCapacity = 0;
        _gpuLightCapacity = 0;
        _gpuTracedPatchCount = 0;
        _gpuTraceCursor = 0;
        _gpuTraceTotal = 0;
        _gpuTraceFilterPending = false;
        _unifiedShader?.Dispose();
        _unifiedShader = null;
        _unifiedAccelStruct?.Dispose();
        _unifiedAccelStruct = null;
        _unifiedRtContext?.Dispose();
        _unifiedRtContext = null;
        _unifiedSyncedTlasVersion = uint.MaxValue;
        _unifiedInstances.Clear();
        _unifiedStale.Clear();
        _activeGpuTraceBackend = null;
        _hasCameraHistory = false;
        _disposed = true;
    }

    internal GraphicsBuffer? GpuPatchBuffer => _gpuPatchBuffer;
    internal int GpuTracedPatchCount => _gpuTracedPatchCount;
    internal RayTracingBackend? ActiveGpuTraceBackend => _activeGpuTraceBackend;

    /// <summary>
    /// Ensures GPU BVH, patch, light, and parameter buffers are ready and dispatches the GPU
    /// Compute BVH raytracer only when geometry, lighting, or patch positions changed.
    /// </summary>
    internal bool TryEncodeGpuRayTrace(
        CommandBuffer command,
        ReadOnlySpan<SurfaceCacheLight> lights,
        Float3 skyColor,
        float skyIntensity,
        bool multiBounce,
        int maxPatches,
        out int resolvedPatchCount,
        out bool dispatched)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        resolvedPatchCount = 0;
        dispatched = false;
        LastGpuBatchSize = 0;
        if (!SurfaceCacheGpu.IsGpuRayTracingSupported || _patches.Count == 0)
            return false;

        // Hardware tracing consumes the scene BLAS directly. Do not allocate a second full
        // software BVH just to discover the hardware path is available.
        SceneGeometry.EnsureTlasBuilt();
        int patchCount = Math.Min(_patches.Count, maxPatches);
        if (patchCount <= 0)
            return false;

        bool patchesChanged = _lastGpuTracedMutationVersion != _patches.MutationVersion
            || _gpuPatchBuffer == null
            || _gpuPatchCapacity < patchCount;
        bool lightingChanged = _lastGpuTracedLightingGen != LightingGeneration;

        if (_gpuPatchBuffer == null || _gpuPatchCapacity < patchCount)
        {
            // Resolve both kernels while the scene is initializing. Compiling
            // PatchUpdate when the last slice arrives stalls a moving camera.
            // Filtering itself still runs only when the entire set is ready.
            SurfaceCacheGpu.TryGetUpdateVariant(out _);
            _gpuPatchBuffer?.Dispose();
            int cap = Math.Max(patchCount, 256);
            _gpuPatchScratch = new SurfaceCachePatchGpu[cap];
            _gpuPatchBuffer = Graphics.CreateBuffer(BufferType.StructuredBuffer, _gpuPatchScratch, dynamic: true);
            _gpuPatchCapacity = cap;
        }

        if (patchesChanged)
        {
            int copied = _patches.CopyTo(_gpuPatchScratch.AsSpan(0, patchCount));
            Float3 skySeed = skyColor * MathF.Max(skyIntensity, 0.1f);
            for (int i = 0; i < copied; i++)
            {
                if (_gpuPatchScratch![i].IrradianceConfidence.W <= 0.001f)
                {
                    // Pre-seed untraced slices with sky ambient (w = 0 so EstimateCompute overwrites
                    // with response = 1.0 when this slice is traced over the next 1..4 frames).
                    _gpuPatchScratch[i].IrradianceConfidence = new Float4(skySeed.X, skySeed.Y, skySeed.Z, 0f);
                }
            }
            command.UpdateBuffer(_gpuPatchBuffer, System.Runtime.InteropServices.MemoryMarshal.AsBytes(
                _gpuPatchScratch.AsSpan(0, copied)));
            patchCount = copied;
        }

        if (patchesChanged || lightingChanged)
        {
            int lightCapacity = Math.Max(lights.Length, 1);
            if (_gpuLightsBuffer == null || _gpuLightCapacity < lightCapacity)
            {
                _gpuLightsBuffer?.Dispose();
                _gpuLightScratch = new SurfaceCacheGpuLight[lightCapacity];
                _gpuLightsBuffer = Graphics.CreateBuffer(BufferType.StructuredBuffer, _gpuLightScratch, dynamic: true);
                _gpuLightCapacity = lightCapacity;
            }
            for (int i = 0; i < lights.Length; i++)
                _gpuLightScratch![i] = SurfaceCacheGpuLight.FromCpuLight(in lights[i]);
            if (lights.Length == 0)
                _gpuLightScratch![0] = default;
            command.UpdateBuffer(_gpuLightsBuffer, System.Runtime.InteropServices.MemoryMarshal.AsBytes(
                _gpuLightScratch.AsSpan(0, lightCapacity)));

            _lastGpuTracedLightingGen = LightingGeneration;
            _lastGpuTracedMutationVersion = _patches.MutationVersion;
            _gpuTracedPatchCount = patchCount;
            // A moving sun changes the lighting hash every frame. Always restarting at zero
            // would starve patches past the first dispatch slice indefinitely.
            if (patchesChanged || _gpuTraceCursor >= patchCount) _gpuTraceCursor = 0;
            _gpuTraceTotal = patchCount;
            _gpuTraceFilterPending = true;
        }

        if (_gpuTraceCursor < _gpuTraceTotal && _gpuLightsBuffer != null)
        {
            if (_gpuParamsBuffer == null)
            {
                var initParams = new SurfaceCacheGpuEstimateParams[1];
                _gpuParamsBuffer = Graphics.CreateBuffer(BufferType.StructuredBuffer, initParams, dynamic: true);
            }

            int startPatch = _gpuTraceCursor;
            int batchCount = Math.Min(GpuUpdatesPerFrame, _gpuTraceTotal - startPatch);
            bool isFinalSlice = startPatch + batchCount >= _gpuTraceTotal;

            var paramData = new SurfaceCacheGpuEstimateParams
            {
                SkyAndIntensity = new Float4(skyColor.X, skyColor.Y, skyColor.Z, skyIntensity),
                CountsAndFlags = new Float4(_gpuTraceTotal, lights.Length, SceneGeometry.TlasNodes.Length, multiBounce ? 1f : 0f),
                SliceRange = new Float4(startPatch, batchCount, 0f, 0f),
            };
            command.UpdateBuffer(_gpuParamsBuffer, System.Runtime.InteropServices.MemoryMarshal.CreateReadOnlySpan(ref paramData, 1));

            bool preferHardwareUnified = Settings.TraceMode == GiTraceMode.Hardware
                || (Settings.TraceMode == GiTraceMode.Auto && SurfaceCacheGpu.IsHardwareRayTracingSupported);
            bool encoded = false;
            if (preferHardwareUnified && TryEnsureUnifiedHardwareTracer())
            {
                SyncSurfaceCacheSceneToUnifiedAccelStruct();
                encoded = SurfaceCacheGpu.EncodeEstimateUnified(
                    command, _unifiedShader!, _unifiedAccelStruct!,
                    _gpuParamsBuffer, _gpuLightsBuffer, _gpuPatchBuffer,
                    _gpuTraceTotal, batchCount, runSpatialFilter: isFinalSlice && _gpuTraceFilterPending);
                if (encoded)
                    _activeGpuTraceBackend = _unifiedRtContext!.ActiveBackend;
            }

            if (!encoded)
            {
                SurfaceCacheGpuBvh gpuBvh = SceneGeometry.GetOrCreateGpuBvh();
                if (!gpuBvh.SyncIfNeeded(SceneGeometry, command)) return false;
                if (!SurfaceCacheGpu.EncodeEstimateCompute(
                        command, gpuBvh, _gpuParamsBuffer, _gpuLightsBuffer, _gpuPatchBuffer,
                        _gpuTraceTotal, batchCount, runSpatialFilter: isFinalSlice && _gpuTraceFilterPending))
                    return false;
                _activeGpuTraceBackend = RayTracingBackend.Compute;
            }

            _gpuTraceCursor = startPatch + batchCount;
            LastGpuBatchSize = batchCount;
            if (isFinalSlice)
                _gpuTraceFilterPending = false;
            dispatched = true;
        }

        resolvedPatchCount = _gpuTracedPatchCount;
        return resolvedPatchCount > 0;
    }

    private bool TryEnsureUnifiedHardwareTracer()
    {
        if (_unifiedShader != null && _unifiedAccelStruct != null && _unifiedRtContext != null)
            return true;
        if (!SurfaceCacheGpu.IsHardwareRayTracingSupported)
            return false;

        try
        {
            _unifiedRtContext = new RayTracingContext(RayTracingBackend.Hardware);
            _unifiedAccelStruct = _unifiedRtContext.CreateAccelerationStructure(
                RHI.AccelerationStructureBuildFlags.PreferFastTrace | RHI.AccelerationStructureBuildFlags.AllowUpdate);
            _unifiedShader = _unifiedRtContext.CreateDefaultShader(DefaultShader.SurfaceCacheUnified, "EstimateUnified");
            return true;
        }
        catch
        {
            _unifiedShader?.Dispose();
            _unifiedShader = null;
            _unifiedAccelStruct?.Dispose();
            _unifiedAccelStruct = null;
            _unifiedRtContext?.Dispose();
            _unifiedRtContext = null;
            return false;
        }
    }

    private void SyncSurfaceCacheSceneToUnifiedAccelStruct()
    {
        if (_unifiedAccelStruct == null)
            return;
        SceneGeometry.EnsureTlasBuilt();
        if (_unifiedSyncedTlasVersion == SceneGeometry.TlasVersion && _unifiedAccelStruct.InstanceCount > 0)
            return;

        // A moving car changes the TLAS version, but its mesh and all stationary
        // buildings keep the same BLAS. Match by instance ID, never by BVH order.
        uint version = SceneGeometry.TlasVersion;
        SurfaceCacheRayScene.Instance[] instances = SceneGeometry.TlasInstances;
        for (int i = 0; i < instances.Length; i++)
        {
            SurfaceCacheRayScene.Instance inst = instances[i];
            var mat = new RayTracingMaterialDesc
            {
                Albedo = inst.Albedo,
                Emission = inst.Emission,
                Roughness = 0.85f,
                Metallic = 0f,
                Opacity = inst.Opacity,
                AlphaClipThreshold = inst.AlphaClipThreshold,
                AlphaClip = inst.AlphaClip,
                Ior = 1.5f,
                Transmission = 0f,
            };
            if (_unifiedInstances.TryGetValue(inst.Id, out var tracked) && ReferenceEquals(inst.Blas, tracked.Mesh))
            {
                _unifiedAccelStruct.UpdateInstanceTransform(tracked.Handle, in inst.LocalToWorld);
                _unifiedAccelStruct.UpdateInstanceMaterial(tracked.Handle, in mat);
                _unifiedInstances[inst.Id] = (tracked.Mesh, tracked.Handle, version);
                continue;
            }
            var desc = RayTracingMeshInstanceDesc.Create(
                inst.Blas.Vertices,
                inst.Blas.Indices,
                in inst.LocalToWorld,
                in mat,
                meshKey: inst.Blas,
                customInstanceId: (uint)inst.Id,
                opaque: !inst.AlphaClip);
            int handle = _unifiedAccelStruct.AddInstance(in desc);
            if (tracked.Mesh != null) _unifiedAccelStruct.RemoveInstance(tracked.Handle);
            _unifiedInstances[inst.Id] = (inst.Blas, handle, version);
        }
        // Remove after insertion so meshes shared by replaced objects remain resident.
        if (_unifiedInstances.Count > instances.Length)
        {
            foreach (var pair in _unifiedInstances)
                if (pair.Value.Version != version) _unifiedStale.Add(pair.Key);
            foreach (int key in _unifiedStale)
            {
                if (_unifiedInstances.Remove(key, out var stale))
                    _unifiedAccelStruct.RemoveInstance(stale.Handle);
            }
            _unifiedStale.Clear();
        }
        _unifiedSyncedTlasVersion = version;
    }

    internal bool EncodeGpuUpdate(CommandBuffer command)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!SurfaceCacheGpu.IsSupported || _patches.Count == 0)
            return false;
        int capacity = Settings.CacheCapacity;
        if (_gpuPatchBuffer == null || _gpuPatchCapacity != capacity)
        {
            _gpuPatchBuffer?.Dispose();
            _gpuPatchScratch = new SurfaceCachePatchGpu[capacity];
            _gpuPatchBuffer = Graphics.CreateBuffer(BufferType.StructuredBuffer,
                _gpuPatchScratch, dynamic: true);
            _gpuPatchCapacity = capacity;
        }
        SurfaceCachePatchGpu[] scratch = _gpuPatchScratch!;
        int count = _patches.CopyTo(scratch);
        return SurfaceCacheGpu.EncodePatchUpdate(command, _gpuPatchBuffer, scratch.AsSpan(0, count));
    }
}

/// <summary>
/// Owns per-camera cache contexts and resolves the scene-level method switch. This is the
/// isolation point used by the renderer before GPU cache resources are attached to the contexts.
/// </summary>
public static class SurfaceCacheGiRuntime
{
    private sealed class CameraState
    {
        public required Scene Scene;
        public required SurfaceCacheGiContext Context;
    }

    private static readonly ConditionalWeakTable<Camera, CameraState> Contexts = new();

    public static bool TryGetContext(Camera camera, out SurfaceCacheGiContext context)
    {
        if (camera != null && Contexts.TryGetValue(camera, out CameraState? state))
        {
            context = state.Context;
            return true;
        }
        context = null!;
        return false;
    }

    public static bool TryPrepare(Camera camera, Scene? scene, out SurfaceCacheGiContext context)
    {
        context = null!;
        if (camera == null)
            return false;
        if (scene == null || scene.IsDisposed || !QualitySettings.ImageEffectsEnabled)
        {
            Reset(camera);
            return false;
        }
        SurfaceCacheSettings settings = SurfaceCacheSettings.FromSceneAndVolume(
            in scene.Gi,
            VolumeManager.Instance.Get<GlobalIlluminationVolumeComponent>());
        if (settings.Enabled)
            settings = camera.WorldBudget.Current.Limit(in settings);
        if (!settings.Enabled)
        {
            Reset(camera);
            return false;
        }
        if (Contexts.TryGetValue(camera, out CameraState? state) && !ReferenceEquals(state.Scene, scene))
        {
            Reset(camera);
            state = null;
        }
        if (state == null)
        {
            state = new CameraState
            {
                Scene = scene,
                Context = new SurfaceCacheGiContext(in settings, scene.GetOrCreateSurfaceCacheRayScene()),
            };
            Contexts.Add(camera, state);
        }
        context = state.Context;
        context.Reconfigure(in settings);
        return true;
    }

    public static void Reset(Camera camera)
    {
        if (camera != null && Contexts.TryGetValue(camera, out CameraState? state))
        {
            Contexts.Remove(camera);
            state.Context.Dispose();
        }
    }
}
