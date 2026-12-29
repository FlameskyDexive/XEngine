// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Diagnostics;

using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;
using XEngine.Vector;

namespace XEngine.Runtime.Rendering.RayTracing;

/// <summary>
/// Scene-owned Unified Ray Tracing scene synchronizer (RT-3).
/// Synchronizes active <see cref="MeshRenderer"/> and <see cref="SkinnedMeshRenderer"/> components
/// into a shared <see cref="IRayTracingAccelStruct"/> while honoring <see cref="RayTracingMode"/>,
/// <see cref="RayTracingSubMeshFlags"/>, culling layer masks, distance culling, GPU compute skinning
/// → BLAS refit, and an O(1) zero-allocation steady-state fast path when the scene is unchanged.
/// </summary>
public sealed class RayTracingSceneManager : IDisposable
{
    private readonly struct CachedMaterialInfo
    {
        public readonly ulong StateHash;
        public readonly RayTracingMaterialDesc Desc;

        public CachedMaterialInfo(ulong stateHash, in RayTracingMaterialDesc desc)
        {
            StateHash = stateHash;
            Desc = desc;
        }
    }

    private sealed class TrackedInstance
    {
        public long Key;
        public int AccelHandle;
        public GameObject Owner = null!;
        public MeshRenderer? MeshRenderer;
        public SkinnedMeshRenderer? SkinnedRenderer;
        public Mesh Mesh = null!;
        public Material Material = null!;
        public RayTracingMode Mode;
        public RayTracingSubMeshFlags SubMeshFlags;
        public uint InstanceMask;
        public ulong TransformVersion;
        public ulong PoseVersion;
        public ulong MaterialHash;
        public uint LastSyncGeneration;
        public bool WasOwnerEnabled;
        public bool WasComponentEnabled;
        public bool IsSkinned;
    }

    private readonly RayTracingContext _context;
    private readonly IRayTracingAccelStruct _accelStruct;
    private readonly Dictionary<long, TrackedInstance> _trackedByKey = new();
    private readonly List<TrackedInstance> _trackedList = new();
    private readonly List<long> _staleKeysScratch = new();
    private readonly Dictionary<Material, CachedMaterialInfo> _materialCache = new(ReferenceEqualityComparer.Instance);
    private readonly List<IRenderable> _renderablesScratch = new(128);
    private readonly List<IRenderableLight> _lightsScratch = new(16);

    private long _lastStructureVersion = -1;
    private long _lastRenderStateVersion = -1;
    private long _lastMaterialMutationVersion = -1;
    private uint _lastCullingLayerMask = ~0u;
    private float _lastCullingRadius;
    private Float3 _lastCameraPosition;
    private uint _syncGeneration;
    private bool _hasSyncedOnce;
    private bool _hasSkinnedTracked;
    private bool _disposed;

    /// <summary>Bitmask of <see cref="GameObject.LayerIndex"/> layers included in ray tracing. Default: all layers.</summary>
    public uint CullingLayerMask { get; set; } = ~0u;

    /// <summary>Optional world-space culling radius around the active camera (0 = unlimited).</summary>
    public float CullingRadius { get; set; }

    /// <summary>Active ray tracing context.</summary>
    public RayTracingContext Context => _context;

    /// <summary>Underlying scene acceleration structure.</summary>
    public IRayTracingAccelStruct AccelerationStructure => _accelStruct;

    /// <summary>Resolved concrete backend (<see cref="RayTracingBackend.Hardware"/> or <see cref="RayTracingBackend.Compute"/>).</summary>
    public RayTracingBackend ActiveBackend => _context.ActiveBackend;

    /// <summary>Graphics device backing this scene manager.</summary>
    public IGraphicsDevice Device => _context.Device;

    public bool IsDisposed => _disposed;
    public int InstanceCount => _accelStruct.InstanceCount;
    public int UniqueMeshCount => _accelStruct.UniqueMeshCount;
    public ulong EstimatedGpuMemoryBytes => _accelStruct.EstimatedGpuMemoryBytes;

    /// <summary>True when the most recent <see cref="SyncScene"/> call hit the O(1) zero-work fast path.</summary>
    public bool LastSyncHitFastPath { get; private set; }

    /// <summary>CPU duration in milliseconds of the most recent <see cref="SyncScene"/> call.</summary>
    public double LastSyncCpuMs { get; private set; }

    /// <summary>Number of dynamic skinned meshes dispatched for GPU skinning + BLAS refit on the last sync.</summary>
    public int LastSkinnedRefitCount { get; private set; }

    public RayTracingSceneManager(RayTracingBackend requestedBackend = RayTracingBackend.Auto, IGraphicsDevice? device = null)
    {
        _context = new RayTracingContext(requestedBackend, device);
        _accelStruct = _context.CreateAccelerationStructure(
            AccelerationStructureBuildFlags.PreferFastTrace | AccelerationStructureBuildFlags.AllowUpdate);
    }

    /// <summary>
    /// Synchronizes all ray-traced renderers in <paramref name="scene"/> into the acceleration
    /// structure and records any required BLAS/TLAS/skinning GPU work onto <paramref name="cmd"/>.
    /// In steady-state frames where no tracked transforms, poses, or materials changed, executes in
    /// O(1) with zero managed allocations and zero GPU commands.
    /// </summary>
    public int SyncScene(Scene scene, Camera? camera, CommandBuffer cmd)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(cmd);

        long startTick = Stopwatch.GetTimestamp();
        LastSkinnedRefitCount = 0;

        long structureVersion = scene.StructureVersion;
        long renderStateVersion = scene.RenderStateVersion;
        long materialVersion = Material.SurfaceCacheMaterialMutationVersion;
        Float3 camPos = camera != null && !camera.IsDisposed ? camera.Transform.Position : Float3.Zero;
        bool radiusActive = CullingRadius > 0f && camera != null;
        bool cullingMoved = radiusActive
            && Float3.DistanceSquared(camPos, _lastCameraPosition) > MathF.Max(CullingRadius * 0.02f, 0.25f);

        // O(1) zero-allocation steady-state fast path.
        if (_hasSyncedOnce
            && !cullingMoved
            && _lastCullingLayerMask == CullingLayerMask
            && _lastCullingRadius == CullingRadius
            && _lastStructureVersion == structureVersion)
        {
            if (!_hasSkinnedTracked
                && _lastRenderStateVersion == renderStateVersion
                && _lastMaterialMutationVersion == materialVersion)
            {
                _accelStruct.Build(cmd);
                LastSyncHitFastPath = true;
                LastSyncCpuMs = Stopwatch.GetElapsedTime(startTick).TotalMilliseconds;
                return _accelStruct.InstanceCount;
            }

            if (TryIncrementalUpdateTracked(cmd))
            {
                _lastRenderStateVersion = renderStateVersion;
                _lastMaterialMutationVersion = materialVersion;
                _accelStruct.Build(cmd);
                LastSyncHitFastPath = true;
                LastSyncCpuMs = Stopwatch.GetElapsedTime(startTick).TotalMilliseconds;
                return _accelStruct.InstanceCount;
            }
        }

        LastSyncHitFastPath = false;
        _renderablesScratch.Clear();
        _lightsScratch.Clear();
        if (camera != null && ReferenceEquals(_context.Device, Graphics.Device))
        {
            scene.CollectRenderables(camera, _renderablesScratch, _lightsScratch, includeOffscreen: true);
            SyncRenderablesCore(_renderablesScratch, camPos, radiusActive, cmd);
        }
        else
        {
            SyncDirectSceneObjects(scene, camPos, radiusActive, cmd);
        }

        _lastStructureVersion = scene.StructureVersion;
        _lastRenderStateVersion = scene.RenderStateVersion;
        _lastMaterialMutationVersion = Material.SurfaceCacheMaterialMutationVersion;
        _lastCullingLayerMask = CullingLayerMask;
        _lastCullingRadius = CullingRadius;
        _lastCameraPosition = camPos;
        _hasSyncedOnce = true;

        _accelStruct.Build(cmd);
        LastSyncCpuMs = Stopwatch.GetElapsedTime(startTick).TotalMilliseconds;
        return _accelStruct.InstanceCount;
    }

    /// <summary>
    /// Synchronizes an already-collected <paramref name="renderables"/> list (avoiding a second
    /// <see cref="Scene.CollectRenderables"/> walk inside the render pipeline).
    /// </summary>
    public int SyncRenderables(IReadOnlyList<IRenderable> renderables, Float3 cameraPosition, CommandBuffer cmd)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(renderables);
        ArgumentNullException.ThrowIfNull(cmd);

        long startTick = Stopwatch.GetTimestamp();
        LastSyncHitFastPath = false;
        LastSkinnedRefitCount = 0;

        SyncRenderablesCore(renderables, cameraPosition, CullingRadius > 0f, cmd);
        _accelStruct.Build(cmd);

        LastSyncCpuMs = Stopwatch.GetElapsedTime(startTick).TotalMilliseconds;
        return _accelStruct.InstanceCount;
    }

    private bool TryIncrementalUpdateTracked(CommandBuffer cmd)
    {
        int skinnedRefits = 0;
        for (int i = 0; i < _trackedList.Count; i++)
        {
            TrackedInstance item = _trackedList[i];
            GameObject owner = item.Owner;
            if (owner.IsDisposed || owner.EnabledInHierarchy != item.WasOwnerEnabled)
                return false;

            if (item.IsSkinned)
            {
                SkinnedMeshRenderer? smr = item.SkinnedRenderer;
                if (smr == null || smr.IsDisposed || smr.Enabled != item.WasComponentEnabled
                    || smr.RayTracingMode != item.Mode || smr.RayTracingSubMeshFlags != item.SubMeshFlags)
                    return false;

                ulong tVer = owner.Transform.WorldVersion;
                if (tVer != item.TransformVersion)
                {
                    item.TransformVersion = tVer;
                    _accelStruct.UpdateInstanceTransform(item.AccelHandle, owner.Transform.LocalToWorldMatrix);
                }

                ulong poseVer = smr.GetSurfaceCachePoseVersion();
                if (poseVer != item.PoseVersion && item.Mode == RayTracingMode.DynamicGeometry)
                {
                    Float4x4[]? matrices = smr.GetSkinMatricesForRayTracing();
                    if (matrices != null && matrices.Length > 0
                        && item.Mesh.HasBoneIndices && item.Mesh.HasBoneWeights)
                    {
                        _accelStruct.UpdateInstanceSkinning(
                            item.AccelHandle,
                            item.Mesh.BoneIndicesForEngine,
                            item.Mesh.BoneWeightsForEngine,
                            matrices);
                        skinnedRefits++;
                    }
                    item.PoseVersion = poseVer;
                }
            }
            else
            {
                MeshRenderer? mr = item.MeshRenderer;
                if (mr != null && (mr.IsDisposed || mr.Enabled != item.WasComponentEnabled
                    || mr.RayTracingMode != item.Mode || mr.RayTracingSubMeshFlags != item.SubMeshFlags))
                    return false;

                ulong tVer = owner.Transform.WorldVersion;
                if (tVer != item.TransformVersion)
                {
                    if (item.Mode != RayTracingMode.Static)
                        _accelStruct.UpdateInstanceTransform(item.AccelHandle, owner.Transform.LocalToWorldMatrix);
                    item.TransformVersion = tVer;
                }
            }

            if (item.Material.IsDisposed)
                return false;
            ulong matHash = item.Material.GetStateHash();
            if (matHash != item.MaterialHash)
            {
                RayTracingMaterialDesc matDesc = ExtractMaterialDesc(item.Material, out ulong freshHash);
                _accelStruct.UpdateInstanceMaterial(item.AccelHandle, in matDesc);
                item.MaterialHash = freshHash;
            }
        }

        LastSkinnedRefitCount = skinnedRefits;
        return true;
    }

    private void SyncRenderablesCore(IReadOnlyList<IRenderable> renderables, Float3 camPos, bool radiusActive, CommandBuffer cmd)
    {
        _syncGeneration = _syncGeneration == uint.MaxValue ? 1u : _syncGeneration + 1u;
        float radiusSq = CullingRadius * CullingRadius;
        int skinnedRefits = 0;

        for (int i = 0; i < renderables.Count; i++)
        {
            IRenderable renderable = renderables[i];
            GameObject? owner = renderable.GetOwner();
            if (owner == null || owner.IsDisposed || !owner.EnabledInHierarchy)
                continue;

            int layerBit = owner.LayerIndex >= 0 && owner.LayerIndex < 32 ? (1 << owner.LayerIndex) : 1;
            if ((CullingLayerMask & (uint)layerBit) == 0u)
                continue;

            bool isSkinned = renderable is SkinnedMeshRenderable skinnedRenderable
                && skinnedRenderable.SkinMatrices is { Length: > 0 };

            MeshRenderer? mr = isSkinned ? null : owner.GetComponent<MeshRenderer>();
            SkinnedMeshRenderer? smr = isSkinned ? owner.GetComponent<SkinnedMeshRenderer>() : null;

            RayTracingMode mode = isSkinned
                ? (smr != null ? smr.RayTracingMode : RayTracingMode.DynamicGeometry)
                : (mr != null ? mr.RayTracingMode : RayTracingMode.DynamicTransform);
            if (mode == RayTracingMode.Off)
                continue;

            RayTracingSubMeshFlags subFlags = isSkinned
                ? (smr != null ? smr.RayTracingSubMeshFlags : RayTracingSubMeshFlags.Default)
                : (mr != null ? mr.RayTracingSubMeshFlags : RayTracingSubMeshFlags.Default);
            if ((subFlags & RayTracingSubMeshFlags.Enabled) == 0)
                continue;

            renderable.GetRenderingData(default, out _, out Mesh mesh, out Float4x4 model, out InstanceData[]? instances);
            if (renderable is Rendering.VirtualGeometry.VirtualGeometryRenderable vg)
                mesh = vg.RayProxy!;
            if ((instances != null && !isSkinned) || mesh == null || mesh.IsDisposed
                || mesh.VerticesForEngine.Length == 0 || mesh.IndicesForEngine.Length < 3)
                continue;

            if (radiusActive)
            {
                Float3 worldPos = new(model.c3.X, model.c3.Y, model.c3.Z);
                if (Float3.DistanceSquared(worldPos, camPos) > radiusSq)
                    continue;
            }

            Material? material = renderable.GetMaterial();
            if (material == null || material.IsDisposed)
                continue;

            int subMesh = renderable.GetSubMeshIndex();
            ShadowCastingMode shadowMode = isSkinned
                ? (smr != null ? smr.ShadowCastingMode : ShadowCastingMode.On)
                : (mr != null ? mr.ShadowCastingMode : ShadowCastingMode.On);
            uint mask = BuildInstanceMask(shadowMode);

            Float4x4[]? skinMatrices = isSkinned ? ((SkinnedMeshRenderable)renderable).SkinMatrices : null;
            UpsertTrackedInstance(
                owner, mr, smr, mesh, subMesh, material, in model,
                mode, subFlags, mask, isSkinned, skinMatrices, ref skinnedRefits);
        }

        RemoveStaleInstances();
        LastSkinnedRefitCount = skinnedRefits;
    }

    private void SyncDirectSceneObjects(Scene scene, Float3 camPos, bool radiusActive, CommandBuffer cmd)
    {
        _syncGeneration = _syncGeneration == uint.MaxValue ? 1u : _syncGeneration + 1u;
        float radiusSq = CullingRadius * CullingRadius;
        int skinnedRefits = 0;

        foreach (GameObject obj in scene.AllObjects)
        {
            if (obj == null || obj.IsDisposed || !obj.EnabledInHierarchy)
                continue;

            int layerBit = obj.LayerIndex >= 0 && obj.LayerIndex < 32 ? (1 << obj.LayerIndex) : 1;
            if ((CullingLayerMask & (uint)layerBit) == 0u)
                continue;

            MeshRenderer? mr = obj.GetComponent<MeshRenderer>();
            if (mr != null && mr.Enabled && mr.RayTracingMode != RayTracingMode.Off
                && (mr.RayTracingSubMeshFlags & RayTracingSubMeshFlags.Enabled) != 0)
            {
                Mesh? mesh = mr.Mesh.Res;
                if (mesh != null && !mesh.IsDisposed && mesh.VerticesForEngine.Length > 0 && mesh.IndicesForEngine.Length >= 3)
                {
                    Float4x4 model = obj.Transform.LocalToWorldMatrix;
                    if (!radiusActive || Float3.DistanceSquared(new Float3(model.c3.X, model.c3.Y, model.c3.Z), camPos) <= radiusSq)
                    {
                        Material? mat = mr.Material.Res;
                        if (mat != null && !mat.IsDisposed)
                        {
                            UpsertTrackedInstance(
                                obj, mr, null, mesh, 0, mat, in model,
                                mr.RayTracingMode, mr.RayTracingSubMeshFlags, BuildInstanceMask(mr.ShadowCastingMode),
                                isSkinned: false, skinMatrices: null, ref skinnedRefits);
                        }
                    }
                }
            }

            VirtualGeometryRenderer? vg = obj.GetComponent<VirtualGeometryRenderer>();
            if (vg != null && vg.Enabled && vg.Data is { IsDisposed: false } data && vg.Materials.Count != 0)
            {
                Float4x4 model = obj.Transform.LocalToWorldMatrix;
                if (!radiusActive || Float3.DistanceSquared(model.c3.XYZ, camPos) <= radiusSq)
                {
                    for (int s = 0; s < data.SubMeshCount; s++)
                    {
                        Material? mat = vg.Materials[Math.Min(s, vg.Materials.Count - 1)].Res;
                        if (mat == null || mat.IsDisposed || data.RayProxy(s) is not { } proxy) continue;
                        UpsertTrackedInstance(obj, null, null, proxy, s, mat, in model,
                            RayTracingMode.DynamicTransform, RayTracingSubMeshFlags.Default, BuildInstanceMask(ShadowCastingMode.On),
                            isSkinned: false, skinMatrices: null, ref skinnedRefits);
                    }
                }
            }

            SkinnedMeshRenderer? smr = obj.GetComponent<SkinnedMeshRenderer>();
            if (smr != null && smr.Enabled && smr.RayTracingMode != RayTracingMode.Off
                && (smr.RayTracingSubMeshFlags & RayTracingSubMeshFlags.Enabled) != 0)
            {
                Mesh? mesh = smr.SharedMesh.Res;
                if (mesh != null && !mesh.IsDisposed && mesh.VerticesForEngine.Length > 0 && mesh.IndicesForEngine.Length >= 3)
                {
                    Float4x4 model = obj.Transform.LocalToWorldMatrix;
                    if (!radiusActive || Float3.DistanceSquared(new Float3(model.c3.X, model.c3.Y, model.c3.Z), camPos) <= radiusSq)
                    {
                        Material? mat = smr.Materials.Count > 0 ? smr.Materials[0].Res : null;
                        if (mat != null && !mat.IsDisposed)
                        {
                            Float4x4[]? matrices = smr.GetSkinMatricesForRayTracing();
                            UpsertTrackedInstance(
                                obj, null, smr, mesh, 0, mat, in model,
                                smr.RayTracingMode, smr.RayTracingSubMeshFlags, BuildInstanceMask(smr.ShadowCastingMode),
                                isSkinned: true, skinMatrices: matrices, ref skinnedRefits);
                        }
                    }
                }
            }
        }

        RemoveStaleInstances();
        LastSkinnedRefitCount = skinnedRefits;
    }

    private void UpsertTrackedInstance(
        GameObject owner,
        MeshRenderer? mr,
        SkinnedMeshRenderer? smr,
        Mesh mesh,
        int subMesh,
        Material material,
        in Float4x4 model,
        RayTracingMode mode,
        RayTracingSubMeshFlags subFlags,
        uint mask,
        bool isSkinned,
        Float4x4[]? skinMatrices,
        ref int skinnedRefits)
    {
        long key = ((long)owner.InstanceID << 16) | (uint)(subMesh & 0xFFFF);
        RayTracingMaterialDesc matDesc = ExtractMaterialDesc(material, out ulong matHash);
        bool wantsDynamicGeom = isSkinned || mode == RayTracingMode.DynamicGeometry;

        if (_trackedByKey.TryGetValue(key, out TrackedInstance? existing)
            && ReferenceEquals(existing.Mesh, mesh)
            && existing.IsSkinned == isSkinned
            && existing.Mode == mode)
        {
            existing.LastSyncGeneration = _syncGeneration;
            existing.Owner = owner;
            existing.MeshRenderer = mr;
            existing.SkinnedRenderer = smr;
            existing.Material = material;
            existing.SubMeshFlags = subFlags;
            existing.WasOwnerEnabled = owner.EnabledInHierarchy;
            existing.WasComponentEnabled = isSkinned ? (smr == null || smr.Enabled) : (mr == null || mr.Enabled);

            ulong tVer = owner.Transform.WorldVersion;
            if (tVer != existing.TransformVersion)
            {
                if (mode != RayTracingMode.Static)
                    _accelStruct.UpdateInstanceTransform(existing.AccelHandle, in model);
                existing.TransformVersion = tVer;
            }
            if (mask != existing.InstanceMask)
            {
                _accelStruct.UpdateInstanceMask(existing.AccelHandle, mask);
                existing.InstanceMask = mask;
            }
            if (matHash != existing.MaterialHash)
            {
                _accelStruct.UpdateInstanceMaterial(existing.AccelHandle, in matDesc);
                existing.MaterialHash = matHash;
            }
            if (isSkinned && mode == RayTracingMode.DynamicGeometry && skinMatrices is { Length: > 0 }
                && mesh.HasBoneIndices && mesh.HasBoneWeights)
            {
                ulong poseVer = smr != null ? smr.GetSurfaceCachePoseVersion() : 0ul;
                if (smr == null || poseVer != existing.PoseVersion)
                {
                    _accelStruct.UpdateInstanceSkinning(
                        existing.AccelHandle,
                        mesh.BoneIndicesForEngine,
                        mesh.BoneWeightsForEngine,
                        skinMatrices);
                    existing.PoseVersion = poseVer;
                    skinnedRefits++;
                }
            }
            return;
        }

        if (existing != null)
        {
            _accelStruct.RemoveInstance(existing.AccelHandle);
            _trackedByKey.Remove(key);
            _trackedList.Remove(existing);
        }

        Float3[] positions = mesh.VerticesForEngine;
        Float3[]? normals = mesh.HasNormals && mesh.NormalsForEngine.Length == positions.Length ? mesh.NormalsForEngine : null;
        Float2[]? uvs = mesh.HasUV && mesh.UVForEngine.Length == positions.Length ? mesh.UVForEngine : null;
        uint[] indices = ExtractSubMeshIndices(mesh, subMesh);
        if (indices.Length < 3)
            return;

        bool opaque = !matDesc.AlphaClip && (subFlags & RayTracingSubMeshFlags.ClosestHitOnly) != 0;
        var desc = new RayTracingMeshInstanceDesc
        {
            Positions = positions,
            Normals = normals,
            Uvs = uvs,
            Indices = indices,
            MeshKey = wantsDynamicGeom ? null : mesh,
            LocalToWorld = model,
            Mask = mask,
            CustomInstanceId = (uint)owner.InstanceID,
            SubMeshFlags = subFlags,
            Opaque = opaque,
            EnableTriangleCulling = false,
            FrontTriangleCounterClockwise = true,
            IsDynamicGeometry = wantsDynamicGeom,
            Material = matDesc,
        };

        int accelHandle = _accelStruct.AddInstance(in desc);
        ulong initialPoseVer = smr != null ? smr.GetSurfaceCachePoseVersion() : 0ul;
        if (isSkinned && mode == RayTracingMode.DynamicGeometry && skinMatrices is { Length: > 0 }
            && mesh.HasBoneIndices && mesh.HasBoneWeights)
        {
            _accelStruct.UpdateInstanceSkinning(
                accelHandle,
                mesh.BoneIndicesForEngine,
                mesh.BoneWeightsForEngine,
                skinMatrices);
            skinnedRefits++;
        }

        material._isTrackedBySurfaceCache = true;
        var tracked = new TrackedInstance
        {
            Key = key,
            AccelHandle = accelHandle,
            Owner = owner,
            MeshRenderer = mr,
            SkinnedRenderer = smr,
            Mesh = mesh,
            Material = material,
            Mode = mode,
            SubMeshFlags = subFlags,
            InstanceMask = mask,
            TransformVersion = owner.Transform.WorldVersion,
            PoseVersion = initialPoseVer,
            MaterialHash = matHash,
            LastSyncGeneration = _syncGeneration,
            WasOwnerEnabled = owner.EnabledInHierarchy,
            WasComponentEnabled = isSkinned ? (smr == null || smr.Enabled) : (mr == null || mr.Enabled),
            IsSkinned = isSkinned,
        };
        _trackedByKey[key] = tracked;
        _trackedList.Add(tracked);
    }

    private void RemoveStaleInstances()
    {
        _staleKeysScratch.Clear();
        bool anySkinned = false;
        for (int i = _trackedList.Count - 1; i >= 0; i--)
        {
            TrackedInstance item = _trackedList[i];
            if (item.LastSyncGeneration != _syncGeneration)
            {
                _staleKeysScratch.Add(item.Key);
                _accelStruct.RemoveInstance(item.AccelHandle);
                _trackedList.RemoveAt(i);
            }
            else if (item.IsSkinned)
            {
                anySkinned = true;
            }
        }
        for (int i = 0; i < _staleKeysScratch.Count; i++)
            _trackedByKey.Remove(_staleKeysScratch[i]);
        _hasSkinnedTracked = anySkinned;
    }

    private RayTracingMaterialDesc ExtractMaterialDesc(Material material, out ulong stateHash)
    {
        stateHash = material.GetStateHash();
        if (_materialCache.TryGetValue(material, out CachedMaterialInfo cached) && cached.StateHash == stateHash)
            return cached.Desc;

        PropertyState props = material._properties;
        Color baseColor = props.HasColor("_BaseColor") ? props.GetColor("_BaseColor")
            : props.HasColor("_MainColor") ? props.GetColor("_MainColor") : Color.White;
        Color emission = props.GetColor("_EmissionColor");
        float emissionIntensity = props.GetFloat("_EmissionIntensity", 1f);
        float roughness = props.HasFloat("_Roughness") ? props.GetFloat("_Roughness", 0.5f)
            : props.HasFloat("_Smoothness") ? (1f - props.GetFloat("_Smoothness", 0.5f)) : 0.5f;
        float metallic = props.GetFloat("_Metallic", 0f);
        float alphaCutoff = props.HasFloat("_AlphaCutoff") ? props.GetFloat("_AlphaCutoff", 0f)
            : props.GetFloat("_Cutoff", 0f);
        bool alphaClip = props.GetFloat("_AlphaClip", 0f) > 0.5f || alphaCutoff > 0f;
        float ior = props.HasFloat("_Ior") ? props.GetFloat("_Ior", 1.5f) : 1.5f;
        float transmission = props.GetFloat("_Transmission", 0f);

        var desc = new RayTracingMaterialDesc
        {
            Albedo = new Float3(baseColor.R, baseColor.G, baseColor.B),
            Emission = new Float3(emission.R, emission.G, emission.B) * emissionIntensity,
            Roughness = Math.Clamp(roughness, 0.02f, 1f),
            Metallic = Math.Clamp(metallic, 0f, 1f),
            Opacity = Math.Clamp(baseColor.A, 0f, 1f),
            AlphaClipThreshold = alphaCutoff > 0f ? alphaCutoff : 0.5f,
            AlphaClip = alphaClip,
            Ior = ior,
            Transmission = Math.Clamp(transmission, 0f, 1f),
        };
        _materialCache[material] = new CachedMaterialInfo(stateHash, in desc);
        return desc;
    }

    private static uint[] ExtractSubMeshIndices(Mesh mesh, int subMesh)
    {
        uint[] all = mesh.IndicesForEngine;
        if (subMesh <= 0 || subMesh >= mesh.SubMeshCount)
            return all;

        SubMeshDescriptor sm = mesh.GetSubMesh(subMesh);
        int start = Math.Clamp(sm.IndexStart, 0, all.Length);
        int count = Math.Clamp(sm.IndexCount, 0, all.Length - start);
        if (count == all.Length && start == 0)
            return all;
        if (count < 3)
            return Array.Empty<uint>();

        var slice = new uint[count];
        Array.Copy(all, start, slice, 0, count);
        return slice;
    }

    private static uint BuildInstanceMask(ShadowCastingMode shadowMode)
    {
        // Bit 0 (0x01): primary / reflection / GI visibility; Bit 1 (0x02): shadow caster; Bits 2..7: general.
        return shadowMode switch
        {
            ShadowCastingMode.Off => 0xFDu,         // visible to GI/reflections, excluded from shadow bit 0x02
            ShadowCastingMode.ShadowsOnly => 0x02u, // only hits shadow rays
            _ => 0xFFu,
        };
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _trackedByKey.Clear();
        _trackedList.Clear();
        _materialCache.Clear();
        _accelStruct.Dispose();
        _context.Dispose();
    }
}
