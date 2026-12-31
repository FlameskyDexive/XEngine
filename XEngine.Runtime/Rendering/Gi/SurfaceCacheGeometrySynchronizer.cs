// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

using XEngine.Runtime.Resources;
using XEngine.Runtime.Rendering.VirtualGeometry;
using XEngine.Vector;

namespace XEngine.Runtime.Rendering;

/// <summary>Feeds rigid, skinned and virtualized geometry into a scene-owned ray scene.</summary>
public static class SurfaceCacheGeometrySynchronizer
{
    private sealed record RigidProxy(uint Version, uint[] Indices);
    private static readonly ConditionalWeakTable<Mesh, RigidProxy> s_rigidProxies = new();

    /// <summary>
    /// Supply a lower-cost triangle list for the diffuse ray scene on a runtime rigid mesh,
    /// before its first submission. Indices refer to the visual mesh's vertices. The source
    /// may be reused immediately. An empty proxy omits a decorative mesh from the ray scene.
    /// Changing the source mesh invalidates this override. Does not change rasterization.
    /// </summary>
    public static void SetRigidProxy(Mesh mesh, ReadOnlySpan<uint> indices)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (indices.Length % 3 != 0) throw new ArgumentException("Expected a triangle list.", nameof(indices));
        int size = mesh.VerticesForEngine.Length;
        foreach (uint index in indices)
            if (index >= size) throw new ArgumentOutOfRangeException(nameof(indices));
        s_rigidProxies.AddOrUpdate(mesh, new RigidProxy(mesh.Version, indices.ToArray()));
    }

    private readonly struct CachedMaterialProps
    {
        public readonly ulong StateHash;
        public readonly Float3 Albedo;
        public readonly Float3 Emission;
        public readonly bool AlphaClip;
        public readonly float Cutoff;
        public readonly float Opacity;

        public CachedMaterialProps(ulong stateHash, Float3 albedo, Float3 emission,
            bool alphaClip, float cutoff, float opacity)
        {
            StateHash = stateHash;
            Albedo = albedo;
            Emission = emission;
            AlphaClip = alphaClip;
            Cutoff = cutoff;
            Opacity = opacity;
        }
    }

    private struct TrackedStaticRenderer
    {
        public GameObject Owner;
        public MeshRenderer? MeshRenderer;
        public VirtualGeometryRenderer? VirtualRenderer;
        public Material Material;
        public ulong TransformVersion;
        public ulong MaterialHash;
        public bool WasEnabled;
        public bool WasComponentEnabled;
    }

    private struct TrackedSkinnedRenderer
    {
        public GameObject Owner;
        public SkinnedMeshRenderer? SkinnedRenderer;
        public Material Material;
        public ulong PoseVersion;
        public ulong MaterialHash;
        public bool WasEnabled;
        public bool WasComponentEnabled;
    }

    private sealed class SyncSceneState
    {
        public readonly Dictionary<int, Float3[]> DeformedVertices = new();
        public readonly Dictionary<int, bool> HasLodGroupByObjectId = new();
        public readonly Dictionary<Material, CachedMaterialProps> MaterialCache = new(ReferenceEqualityComparer.Instance);
        public readonly List<TrackedStaticRenderer> Tracked = new();
        public readonly List<TrackedSkinnedRenderer> TrackedSkinned = new();
        public long LodCacheStructureVersion = -1;
        public long LastSyncedStructureVersion = -1;
        public long LastSyncedRenderStateVersion = -1;
        public long LastSyncedMaterialMutationVersion = -1;
        public ulong LastSyncedGiLodFingerprint;
        public bool HasUntrackedSkinned;
        public bool HasSyncedOnce;
        public bool UpdatesDeferred;
    }

    private static readonly ConditionalWeakTable<Scene, SyncSceneState> s_sceneState = new();

    /// <summary>
    /// Temporarily reuse this scene's last nonempty ray geometry across cameras while streaming
    /// a batch of meshes. Lighting still updates and an empty scene can still collect its first
    /// geometry. Call on the scene thread. Pair true with false when the batch ends or is cancelled.
    /// Resuming forces the next automatic collection even if only mesh references changed.
    /// Explicit calls to <see cref="Sync"/> still take effect immediately.
    /// </summary>
    public static void DeferUpdates(Scene scene, bool defer)
    {
        if (scene == null) return;
        if (defer)
        {
            s_sceneState.GetOrCreateValue(scene).UpdatesDeferred = true;
        }
        else if (s_sceneState.TryGetValue(scene, out var state) && state.UpdatesDeferred)
        {
            state.UpdatesDeferred = false;
            state.HasSyncedOnce = false;
        }
    }

    /// <summary>Telemetry for last sync: number of alpha-cutout and LOD-managed renderers synced.</summary>
    public static int LastSyncedCutoutRenderers { get; private set; }
    public static int LastSyncedLodRenderers { get; private set; }

    /// <summary>
    /// Fast-path scene sync used by the render pipeline: skips the second full-scene
    /// <see cref="Scene.CollectRenderables"/> pass completely when scene topology, LOD selection,
    /// transforms, and materials have not changed since the previous sync.
    /// </summary>
    internal static int SyncSceneIfNeeded(
        Scene scene,
        Camera camera,
        List<IRenderable> renderablesScratch,
        List<IRenderableLight> lightsScratch)
    {
        if (scene == null || camera == null)
            return 0;

        SurfaceCacheRayScene rayScene = scene.GetOrCreateSurfaceCacheRayScene();
        SyncSceneState state = s_sceneState.GetOrCreateValue(scene);
        if (state.UpdatesDeferred && state.HasSyncedOnce && rayScene.InstanceCount > 0)
            return rayScene.InstanceCount;

        ulong giLodFingerprint = LodGroupRegistry.ComputeGiLodFingerprint(scene);
        long renderStateVersion = scene.RenderStateVersion;
        long materialMutationVersion = Material.SurfaceCacheMaterialMutationVersion;

        if (state.HasSyncedOnce
            && !state.HasUntrackedSkinned
            && rayScene.InstanceCount > 0
            && state.LastSyncedStructureVersion == scene.StructureVersion
            && state.LastSyncedGiLodFingerprint == giLodFingerprint)
        {
            // O(1) fast path: when no scene transform, enable flag, or material has mutated and
            // there are no tracked skinned meshes, skip scanning all tracked static renderers.
            if (state.TrackedSkinned.Count == 0
                && state.LastSyncedRenderStateVersion == renderStateVersion
                && state.LastSyncedMaterialMutationVersion == materialMutationVersion)
            {
                return rayScene.InstanceCount;
            }

            if (!AnyTrackedRendererChanged(state.Tracked)
                && !AnyTrackedSkinnedChanged(state.TrackedSkinned))
            {
                state.LastSyncedRenderStateVersion = renderStateVersion;
                state.LastSyncedMaterialMutationVersion = materialMutationVersion;
                return rayScene.InstanceCount;
            }
        }

        renderablesScratch.Clear();
        lightsScratch.Clear();
        scene.CollectRenderables(camera, renderablesScratch, lightsScratch, includeOffscreen: true);
        int synced = SyncCore(scene, rayScene, state, renderablesScratch, recordTracked: true);
        state.LastSyncedStructureVersion = scene.StructureVersion;
        state.LastSyncedRenderStateVersion = scene.RenderStateVersion;
        state.LastSyncedMaterialMutationVersion = Material.SurfaceCacheMaterialMutationVersion;
        state.LastSyncedGiLodFingerprint = giLodFingerprint;
        state.HasSyncedOnce = true;
        return synced;
    }

    public static int Sync(Scene scene, IReadOnlyList<IRenderable> renderables)
    {
        if (scene == null || renderables == null)
            return 0;
        SurfaceCacheRayScene rayScene = scene.GetOrCreateSurfaceCacheRayScene();
        SyncSceneState state = s_sceneState.GetOrCreateValue(scene);
        return SyncCore(scene, rayScene, state, renderables, recordTracked: false);
    }

    private static bool AnyTrackedRendererChanged(List<TrackedStaticRenderer> tracked)
    {
        for (int i = 0; i < tracked.Count; i++)
        {
            TrackedStaticRenderer entry = tracked[i];
            GameObject owner = entry.Owner;
            if (owner.IsDisposed || owner.EnabledInHierarchy != entry.WasEnabled)
                return true;
            if (owner.Transform.WorldVersion != entry.TransformVersion)
                return true;
            MeshRenderer? mr = entry.MeshRenderer;
            if (mr != null && (mr.IsDisposed || mr.Enabled != entry.WasComponentEnabled))
                return true;
            VirtualGeometryRenderer? vg = entry.VirtualRenderer;
            if (vg != null && (vg.IsDisposed || vg.Enabled != entry.WasComponentEnabled))
                return true;
            if (entry.Material.IsDisposed || entry.Material.GetStateHash() != entry.MaterialHash)
                return true;
        }
        return false;
    }

    private static bool AnyTrackedSkinnedChanged(List<TrackedSkinnedRenderer> tracked)
    {
        for (int i = 0; i < tracked.Count; i++)
        {
            TrackedSkinnedRenderer entry = tracked[i];
            GameObject owner = entry.Owner;
            if (owner.IsDisposed || owner.EnabledInHierarchy != entry.WasEnabled)
                return true;
            SkinnedMeshRenderer? smr = entry.SkinnedRenderer;
            if (smr == null || smr.IsDisposed || smr.Enabled != entry.WasComponentEnabled)
                return true;
            if (smr.GetSurfaceCachePoseVersion() != entry.PoseVersion)
                return true;
            if (entry.Material.IsDisposed || entry.Material.GetStateHash() != entry.MaterialHash)
                return true;
        }
        return false;
    }

    private static int SyncCore(
        Scene scene,
        SurfaceCacheRayScene rayScene,
        SyncSceneState state,
        IReadOnlyList<IRenderable> renderables,
        bool recordTracked)
    {
        long structureVersion = scene.StructureVersion;
        if (state.LodCacheStructureVersion != structureVersion)
        {
            state.HasLodGroupByObjectId.Clear();
            state.LodCacheStructureVersion = structureVersion;
        }

        if (recordTracked)
        {
            state.Tracked.Clear();
            state.TrackedSkinned.Clear();
            state.HasUntrackedSkinned = false;
        }

        rayScene.BeginInstanceSync();
        int synced = 0;
        int cutoutCount = 0;
        int lodCount = 0;
        try
        {
            for (int i = 0; i < renderables.Count; i++)
            {
                IRenderable renderable = renderables[i];
                GameObject? owner = renderable.GetOwner();
                if (owner == null || !owner.EnabledInHierarchy)
                    continue;
                if (renderable is VirtualGeometryBatch.BatchDraw batch)
                {
                    // This is an immutable set in world space. The draw list may change every
                    // frame while the view-independent GI instances stay resident.
                    if (batch.GetSubMeshIndex() == 0) synced += batch.Batch.SyncRays(rayScene);
                    continue;
                }
                bool skinned = renderable is SkinnedMeshRenderable skinnedRenderable
                    && skinnedRenderable.SkinMatrices is { Length: > 0 };
                Mesh mesh;
                Float4x4 model;
                InstanceData[]? instances;
                VirtualGeometryRenderable? vg = renderable as VirtualGeometryRenderable;
                if (vg != null)
                {
                    mesh = vg.RayProxy!;
                    model = vg.World;
                    instances = null;
                }
                else
                    renderable.GetRenderingData(default, out _, out mesh, out model, out instances);
                if ((instances != null && !skinned) || mesh == null || mesh.VerticesForEngine.Length == 0
                    || mesh.IndicesForEngine.Length < 3)
                    continue;
                Material? material = renderable.GetMaterial();
                if (material == null)
                    continue;

                CachedMaterialProps matProps = GetCachedMaterialProps(state.MaterialCache, material);
                if (matProps.AlphaClip) cutoutCount++;
                if (HasParentLodGroupCached(state.HasLodGroupByObjectId, owner)) lodCount++;

                int submesh = renderable.GetSubMeshIndex();
                int instanceId = unchecked(owner.InstanceID * 31 + submesh + 1);
                uint[] indices = mesh.IndicesForEngine;
                if (!skinned && vg == null && s_rigidProxies.TryGetValue(mesh, out RigidProxy? proxy)
                    && proxy.Version == mesh.Version)
                {
                    indices = proxy.Indices;
                    if (indices.Length == 0) continue;
                }

                if (skinned)
                {
                    if (!state.DeformedVertices.TryGetValue(instanceId, out Float3[]? vertices)
                        || vertices.Length != mesh.VerticesForEngine.Length)
                    {
                        vertices = new Float3[mesh.VerticesForEngine.Length];
                        state.DeformedVertices[instanceId] = vertices;
                    }
                    DeformVertices(mesh, ((SkinnedMeshRenderable)renderable).SkinMatrices!, vertices);
                    rayScene.AddOrUpdateDeformedInstance(instanceId, vertices, indices, model, matProps.Albedo,
                        matProps.Emission, matProps.AlphaClip, matProps.Cutoff, matProps.Opacity);
                    if (recordTracked)
                    {
                        SkinnedMeshRenderer? smr = owner.GetComponent<SkinnedMeshRenderer>();
                        if (smr != null)
                        {
                            material._isTrackedBySurfaceCache = true;
                            state.TrackedSkinned.Add(new TrackedSkinnedRenderer
                            {
                                Owner = owner,
                                SkinnedRenderer = smr,
                                Material = material,
                                PoseVersion = smr.GetSurfaceCachePoseVersion(),
                                MaterialHash = matProps.StateHash,
                                WasEnabled = owner.EnabledInHierarchy,
                                WasComponentEnabled = smr.Enabled,
                            });
                        }
                        else
                        {
                            state.HasUntrackedSkinned = true;
                        }
                    }
                }
                else
                {
                    rayScene.AddOrUpdateInstance(instanceId, mesh.VerticesForEngine, indices, in model, matProps.Albedo,
                        matProps.Emission, matProps.AlphaClip, matProps.Cutoff, matProps.Opacity);
                    if (recordTracked)
                    {
                        material._isTrackedBySurfaceCache = true;
                        MeshRenderer? mr = vg != null ? null : owner.GetComponent<MeshRenderer>();
                        state.Tracked.Add(new TrackedStaticRenderer
                        {
                            Owner = owner,
                            MeshRenderer = mr,
                            VirtualRenderer = vg?.Owner,
                            Material = material,
                            TransformVersion = owner.Transform.WorldVersion,
                            MaterialHash = matProps.StateHash,
                            WasEnabled = owner.EnabledInHierarchy,
                            WasComponentEnabled = vg != null ? vg.Owner.Enabled : mr != null && mr.Enabled,
                        });
                    }
                }
                synced++;
            }
        }
        finally
        {
            rayScene.EndInstanceSync();
            LastSyncedCutoutRenderers = cutoutCount;
            LastSyncedLodRenderers = lodCount;
        }
        return synced;
    }

    private static bool HasParentLodGroupCached(Dictionary<int, bool> cache, GameObject owner)
    {
        int id = owner.InstanceID;
        if (cache.TryGetValue(id, out bool hasLod))
            return hasLod;
        hasLod = owner.GetComponentInParent<LODGroup>() != null;
        cache[id] = hasLod;
        return hasLod;
    }

    private static CachedMaterialProps GetCachedMaterialProps(
        Dictionary<Material, CachedMaterialProps> cache, Material material)
    {
        ulong stateHash = material.GetStateHash();
        if (cache.TryGetValue(material, out CachedMaterialProps cached) && cached.StateHash == stateHash)
            return cached;

        PropertyState properties = material._properties;
        Color baseColor = properties.HasColor("_BaseColor") ? properties.GetColor("_BaseColor")
            : properties.HasColor("_MainColor") ? properties.GetColor("_MainColor") : Color.White;
        Color emissionColor = properties.GetColor("_EmissionColor");
        float emissionIntensity = properties.GetFloat("_EmissionIntensity", 1f);
        float alphaCutoff = properties.HasFloat("_AlphaCutoff")
            ? properties.GetFloat("_AlphaCutoff", 0f)
            : properties.GetFloat("_Cutoff", 0f);
        bool alphaClip = properties.GetFloat("_AlphaClip", 0f) > 0.5f || alphaCutoff > 0f;
        float resolvedCutoff = alphaCutoff > 0f ? alphaCutoff : 0.5f;
        var fresh = new CachedMaterialProps(
            stateHash,
            new Float3(baseColor.R, baseColor.G, baseColor.B),
            new Float3(emissionColor.R, emissionColor.G, emissionColor.B) * emissionIntensity,
            alphaClip,
            resolvedCutoff,
            baseColor.A);
        cache[material] = fresh;
        return fresh;
    }

    private static void DeformVertices(Mesh mesh, Float4x4[] skinMatrices, Span<Float3> result)
    {
        Float3[] source = mesh.VerticesForEngine;
        Float4[] indices = mesh.BoneIndicesForEngine;
        Float4[] weights = mesh.BoneWeightsForEngine;
        if (indices.Length != source.Length || weights.Length != source.Length)
        {
            source.AsSpan().CopyTo(result);
            return;
        }
        for (int i = 0; i < source.Length; i++)
        {
            Float4 joints = indices[i];
            Float4 influence = weights[i];
            Float3 deformed = Float3.Zero;
            AddBone(ref deformed, source[i], skinMatrices, (int)joints.X, influence.X);
            AddBone(ref deformed, source[i], skinMatrices, (int)joints.Y, influence.Y);
            AddBone(ref deformed, source[i], skinMatrices, (int)joints.Z, influence.Z);
            AddBone(ref deformed, source[i], skinMatrices, (int)joints.W, influence.W);
            result[i] = deformed;
        }
    }

    private static void AddBone(ref Float3 sum, Float3 vertex, Float4x4[] skinMatrices, int bone, float weight)
    {
        if (weight <= 0f || (uint)bone >= (uint)skinMatrices.Length) return;
        sum += Float4x4.TransformPoint(vertex, skinMatrices[bone]) * weight;
    }
}
