// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

using XEngine.Echo;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Rendering.RayTracing;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>
/// Renders a static mesh with one or more materials (one per submesh).
/// For single-material meshes, use Materials[0] or the legacy Material property.
/// </summary>
[AddComponentMenu("Rendering/Mesh Renderer")]
[ComponentIcon("\uf1b2")] // Cube
[GenerateSerializer]
public partial class MeshRenderer : MonoBehaviour
{
    public AssetRef<Mesh> Mesh;

    /// <summary>Materials array one per submesh. Legacy single-material meshes use index 0.</summary>
    public List<AssetRef<Material>> Materials = new();

    /// <summary>Legacy single-material accessor. Gets/sets Materials[0].</summary>
    public AssetRef<Material> Material
    {
        get => Materials.Count > 0 ? Materials[0] : default;
        set { if (Materials.Count == 0) Materials.Add(value); else Materials[0] = value; }
    }

    /// <summary>Index into <c>Scene.BakedLighting.Lightmaps</c>, or -1 if this renderer isn't
    /// lightmapped. Assigned by the lightmap bake. Lightmap-static is driven by <c>GameObject.IsStatic</c>.</summary>
    [HideInInspector] public int LightmapIndex = -1;

    /// <summary>UV2 → atlas transform: <c>uv2 * xy + zw</c>. Assigned by the lightmap bake.</summary>
    [HideInInspector] public Float4 LightmapScaleOffset = new(1, 1, 0, 0);

    /// <summary>Which rendering layers this renderer belongs to. Independent of <see cref="GameObject.LayerIndex"/>.</summary>
    public RenderingLayerMask RenderingLayers = RenderingLayerMask.Everything;

    /// <summary>Controls whether and how this renderer casts shadows into shadow maps.</summary>
    [SerializeField] public ShadowCastingMode ShadowCastingMode = ShadowCastingMode.On;

    /// <summary>When false, this renderer ignores real-time shadows cast onto it.</summary>
    [SerializeField] public bool ReceiveShadows = true;

    /// <summary>Controls how this renderer participates in scene ray tracing acceleration structures.</summary>
    [SerializeField] public RayTracingMode RayTracingMode = RayTracingMode.DynamicTransform;

    /// <summary>Per-submesh ray tracing flags (enabled, closest-hit only, unique any-hit).</summary>
    [SerializeField] public RayTracingSubMeshFlags RayTracingSubMeshFlags = RayTracingSubMeshFlags.Default;

    /// <summary>
    /// Runtime per-renderer texture override (e.g. video playback): applied to every
    /// submesh's property block without touching the shared material asset. Pass null to
    /// clear the override for that property.
    /// </summary>
    public void SetTextureOverride(string propertyName, Texture2D? texture)
    {
        if (string.IsNullOrEmpty(propertyName))
        {
            return;
        }

        if (texture is null)
        {
            _textureOverrides.Remove(propertyName);
        }
        else
        {
            _textureOverrides[propertyName] = texture;
        }
        _staticOverrideRevision++;
    }

    /// <summary>Clears every texture override set through <see cref="SetTextureOverride"/>.</summary>
    public void ClearTextureOverrides()
    {
        if (_textureOverrides.Count == 0) return;
        _textureOverrides.Clear();
        _staticOverrideRevision++;
    }

    /// <summary>Assigns a per-renderer <see cref="MaterialPropertyBlock"/> snapshot (applied to all submeshes).
    /// Pass null or an empty block to clear.</summary>
    public void SetPropertyBlock(MaterialPropertyBlock? properties)
    {
        _propertyBlock = properties == null || properties.IsEmpty
            ? null
            : MaterialPropertyBlock.CloneDeep(properties.State);
        _staticOverrideRevision++;
    }

    /// <summary>Assigns a per-submesh <see cref="MaterialPropertyBlock"/> snapshot. Pass null or empty to clear.</summary>
    public void SetPropertyBlock(MaterialPropertyBlock? properties, int materialIndex)
    {
        if (materialIndex < 0)
            return;
        if (properties == null || properties.IsEmpty)
        {
            _submeshPropertyBlocks?.Remove(materialIndex);
        }
        else
        {
            _submeshPropertyBlocks ??= new Dictionary<int, PropertyState>();
            _submeshPropertyBlocks[materialIndex] = MaterialPropertyBlock.CloneDeep(properties.State);
        }
        _staticOverrideRevision++;
    }

    /// <summary>Copies the current renderer-level property block into <paramref name="properties"/>.</summary>
    public void GetPropertyBlock(MaterialPropertyBlock properties)
    {
        ArgumentNullException.ThrowIfNull(properties);
        properties.CopyFrom(_propertyBlock);
    }

    internal PropertyState GetOrCreatePropertyBlockState()
    {
        _propertyBlock ??= new PropertyState();
        _staticOverrideRevision++;
        return _propertyBlock;
    }

    /// <summary>Copies the current submesh property block (falling back to the renderer-level block) into <paramref name="properties"/>.</summary>
    public void GetPropertyBlock(MaterialPropertyBlock properties, int materialIndex)
    {
        ArgumentNullException.ThrowIfNull(properties);
        if (_submeshPropertyBlocks != null && _submeshPropertyBlocks.TryGetValue(materialIndex, out PropertyState? sub))
            properties.CopyFrom(sub);
        else
            properties.CopyFrom(_propertyBlock);
    }

    /// <summary>True when a renderer-level or per-submesh <see cref="MaterialPropertyBlock"/> is active.</summary>
    public bool HasPropertyBlock()
        => (_propertyBlock != null && !_propertyBlock.IsEmpty)
        || (_submeshPropertyBlocks != null && _submeshPropertyBlocks.Count > 0);

    // Per-instance property blocks, reused across frames so a static scene collects without allocating.
    // The command buffer snapshots these at encode time, so mutating them next frame is safe.
    [System.NonSerialized] private PropertyState[] _propCache;

    // Runtime texture overrides applied to every submesh's property block (video playback).
    // Deliberately NOT a material asset mutation: the shared material asset stays untouched.
    [System.NonSerialized] private readonly Dictionary<string, Texture2D> _textureOverrides = new();
    [System.NonSerialized] private PropertyState? _propertyBlock;
    [System.NonSerialized] private Dictionary<int, PropertyState>? _submeshPropertyBlocks;

    // Renderables carry per-frame state only and are consumed within the camera's render, so one
    // cached instance per submesh replaces the per-collect allocation (same contract as _propCache).
    [System.NonSerialized] private MeshRenderable[] _renderableCache;
    [System.NonSerialized] private IRenderable[]? _staticRenderables;
    [System.NonSerialized] private List<IRenderable>? _staticBuildScratch;
    [System.NonSerialized] private Mesh? _staticMesh;
    [System.NonSerialized] private Guid _staticMeshAssetId;
    [System.NonSerialized] private ulong _staticMaterialAvailabilitySignature;
    [System.NonSerialized] private ulong _staticTransformVersion;
    [System.NonSerialized] private ulong _staticMaterialSignature;
    [System.NonSerialized] private int _staticLightmapIndex;
    [System.NonSerialized] private Float4 _staticLightmapScaleOffset;
    [System.NonSerialized] private int _staticOverrideVersion;
    [System.NonSerialized] private ShadowCastingMode _staticShadowCastingMode = ShadowCastingMode.On;
    [System.NonSerialized] private bool _staticReceiveShadows = true;
    [System.NonSerialized] private bool _staticCacheComplete;
    [System.NonSerialized] private int _staticOverrideRevision;

    // Many imported scene props are left dynamic by the converter even though their transform
    // does not change during Play. Keep a second cache for that case; a moving object naturally
    // misses on its Transform.Version and rebuilds through the existing path.
    [System.NonSerialized] private IRenderable[]? _dynamicRenderables;
    [System.NonSerialized] private List<IRenderable>? _dynamicBuildScratch;
    [System.NonSerialized] private Mesh? _dynamicMesh;
    [System.NonSerialized] private ulong _dynamicTransformVersion;
    [System.NonSerialized] private ulong _dynamicMaterialSignature;
    [System.NonSerialized] private int _dynamicLightmapIndex;
    [System.NonSerialized] private Float4 _dynamicLightmapScaleOffset;
    [System.NonSerialized] private int _dynamicOverrideVersion;
    [System.NonSerialized] private ShadowCastingMode _dynamicShadowCastingMode = ShadowCastingMode.On;
    [System.NonSerialized] private bool _dynamicReceiveShadows = true;
    [System.NonSerialized] private float _dynamicLodFade;
    [System.NonSerialized] private bool _dynamicCacheComplete;

    public override void OnRenderCollect(Camera camera, List<IRenderable> renderables, List<IRenderableLight> lights)
    {
        if (GameObject.IsStatic && GameObject.Scene?.IsStaticBatchingActive == true
            && GameObject.Scene.IsStaticRendererBatched(this))
        {
            return;
        }
        if (GameObject.IsStatic && TryCollectStatic(renderables)) return;
        if (TryCollectDynamic(renderables)) return;
        BuildRenderables(renderables);
    }

    internal override bool CanCastShadows => ShadowCastingMode != ShadowCastingMode.Off;

    internal override bool TryGetRenderBounds(out AABB bounds)
    {
        // Static objects are owned by StaticBatchRegistry during Play. For dynamics, only trust
        // a proxy whose transform/version still matches the cache; an unknown/streaming renderer
        // deliberately falls back to the existing collect path for correctness.
        if (GameObject.IsStatic || _dynamicRenderables is not { Length: > 0 }
            || _dynamicTransformVersion != Transform.WorldVersion
            || _dynamicMesh == null
            || _dynamicMesh.IsDisposed
            // Runtime meshes share Guid.Empty. Replacing one while its old bounds were
            // offscreen must not keep culling the replacement against a stale proxy.
            || !ReferenceEquals(_dynamicMesh, Mesh.ResWeak))
        {
            bounds = default;
            return false;
        }

        _dynamicRenderables[0].GetCullingData(out bool renderable, out bounds);
        return renderable;
    }

    /// <summary>Appends cached proxies for an unchanged dynamic MeshRenderer.</summary>
    private bool TryCollectDynamic(List<IRenderable> renderables)
    {
        if (GameObject.IsStatic) return false;

        Mesh? mesh = Mesh.Res;
        ulong worldVersion = Transform.WorldVersion;
        ulong materialSignature = ComputeDynamicMaterialSignature();
        bool baseValid = _dynamicRenderables != null
            && _dynamicCacheComplete
            && ReferenceEquals(_dynamicMesh, mesh)
            && _dynamicMaterialSignature == materialSignature
            && _dynamicLightmapIndex == LightmapIndex
            && _dynamicLightmapScaleOffset == LightmapScaleOffset
            && _dynamicOverrideVersion == _staticOverrideRevision
            && _dynamicShadowCastingMode == ShadowCastingMode
            && _dynamicReceiveShadows == ReceiveShadows
            && _dynamicLodFade == _lodFade;
        bool valid = baseValid && _dynamicTransformVersion == worldVersion;
        if (!valid)
        {
            // Transform-only fast path: when only the object's transform moved and no world-position-dependent
            // GI (baked lightmap, realtime GI probe volume, or baked light probes) is active, update the cached
            // MeshRenderable world matrices in place with zero allocations and zero PropertyState churn.
            Scene? scene = GameObject.Scene;
            bool transformOnlyFastPath = baseValid
                && _dynamicRenderables!.Length > 0
                && LightmapIndex < 0
                && !GiProbeVolume.Active
                && !(scene?.ProbeVolume?.HasProbes ?? false);
            if (transformOnlyFastPath)
            {
                Float4x4 world = Transform.LocalToWorldMatrix;
                ulong shadowVersion = worldVersion + 1UL;
                int layerIndex = GameObject.LayerIndex;
                uint renderLayerMask = RenderingLayers.Mask;
                IRenderable[] existing = _dynamicRenderables!;
                for (int i = 0; i < existing.Length; i++)
                {
                    if (existing[i] is MeshRenderable mr)
                        mr.UpdateDynamicTransform(in world, shadowVersion, layerIndex, renderLayerMask);
                }
                _dynamicTransformVersion = worldVersion;
                RenderStats.RecordDynamicCollectionCache(false);
                for (int i = 0; i < existing.Length; i++)
                    renderables.Add(existing[i]);
                return true;
            }

            _dynamicBuildScratch ??= new List<IRenderable>(2);
            _dynamicBuildScratch.Clear();
            BuildRenderables(_dynamicBuildScratch);
            if (_dynamicBuildScratch.Count == 0)
            {
                _dynamicRenderables = Array.Empty<IRenderable>();
            }
            else if (_dynamicRenderables != null && _dynamicRenderables.Length == _dynamicBuildScratch.Count)
            {
                for (int i = 0; i < _dynamicBuildScratch.Count; i++)
                    _dynamicRenderables[i] = _dynamicBuildScratch[i];
            }
            else
            {
                _dynamicRenderables = _dynamicBuildScratch.ToArray();
            }
            _dynamicMesh = mesh;
            _dynamicTransformVersion = worldVersion;
            _dynamicMaterialSignature = materialSignature;
            _dynamicLightmapIndex = LightmapIndex;
            _dynamicLightmapScaleOffset = LightmapScaleOffset;
            _dynamicOverrideVersion = _staticOverrideRevision;
            _dynamicShadowCastingMode = ShadowCastingMode;
            _dynamicReceiveShadows = ReceiveShadows;
            _dynamicLodFade = _lodFade;
            // A renderer with no material slots is a stable empty renderer. Treat its empty
            // proxy list as complete so editor Play does not rebuild the same cache every frame.
            // ComputeDynamicMaterialSignature includes the material count, so adding a material
            // still invalidates this cache and allows the renderer to become visible.
            _dynamicCacheComplete = mesh != null
                && (Materials.Count == 0 || _dynamicBuildScratch.Count == mesh.SubMeshCount);
        }

        RenderStats.RecordDynamicCollectionCache(!valid);

        IRenderable[] cached = _dynamicRenderables;
        for (int i = 0; i < cached.Length; i++)
            renderables.Add(cached[i]);
        return true;
    }

    private ulong ComputeDynamicMaterialSignature()
        // Material uniform mutations are consumed by DrawRenderables.GetStateHash() and do not
        // change the MeshRenderable proxy. Resolve only the AssetRef identity here so 1,100+
        // unchanged dynamic props do not touch the material resolver on every collection.
        => ComputeMaterialSignature();

    /// <summary>Appends cached proxies for an immutable static renderer. Returns false when the
    /// object is dynamic, allowing the normal callback list to handle it.</summary>
    internal bool TryCollectStatic(List<IRenderable> renderables)
    {
        if (!GameObject.IsStatic) return false;

        Mesh? mesh = Mesh.Res;
        ulong worldVersion = Transform.WorldVersion;
        ulong materialSignature = ComputeMaterialSignature();
        Guid meshAssetId = Mesh.AssetID;
        ulong materialAvailabilitySignature = ComputeMaterialAvailabilitySignature();
        bool rebuild = _staticRenderables == null
            || !ReferenceEquals(_staticMesh, mesh)
            || _staticMeshAssetId != meshAssetId
            || _staticMaterialAvailabilitySignature != materialAvailabilitySignature
            || _staticTransformVersion != worldVersion
            || _staticMaterialSignature != materialSignature
            || _staticLightmapIndex != LightmapIndex
            || _staticLightmapScaleOffset != LightmapScaleOffset
            || _staticOverrideVersion != _staticOverrideRevision
            || _staticShadowCastingMode != ShadowCastingMode
            || _staticReceiveShadows != ReceiveShadows;
        if (rebuild)
        {
            _staticBuildScratch ??= new List<IRenderable>(2);
            _staticBuildScratch.Clear();
            BuildRenderables(_staticBuildScratch);
            _staticRenderables = _staticBuildScratch.Count == 0
                ? Array.Empty<IRenderable>()
                : _staticBuildScratch.ToArray();
            _staticMesh = mesh;
            _staticMeshAssetId = meshAssetId;
            _staticMaterialAvailabilitySignature = materialAvailabilitySignature;
            _staticTransformVersion = worldVersion;
            _staticMaterialSignature = materialSignature;
            _staticLightmapIndex = LightmapIndex;
            _staticLightmapScaleOffset = LightmapScaleOffset;
            _staticOverrideVersion = _staticOverrideRevision;
            _staticShadowCastingMode = ShadowCastingMode;
            _staticReceiveShadows = ReceiveShadows;
            _staticCacheComplete = mesh != null
                && (Materials.Count == 0 || _staticBuildScratch.Count == mesh.SubMeshCount);
        }
        RenderStats.RecordStaticCollectionCache(rebuild);

        IRenderable[] cached = _staticRenderables;
        for (int i = 0; i < cached.Length; i++)
            renderables.Add(cached[i]);
        return true;
    }

    /// <summary>
    /// True while this static renderer still references a non-empty mesh, material, or shader asset
    /// whose asynchronous load has not resolved yet. Calling this checks/resolves AssetRefs in place
    /// so <see cref="StaticBatchRegistry"/> can promote the renderer as soon as streaming completes.
    /// </summary>
    internal bool HasPendingStaticAssets()
    {
        if (Mesh.AssetID != Guid.Empty && Mesh.Res is null)
            return true;
        Span<AssetRef<Material>> materials = CollectionsMarshal.AsSpan(Materials);
        for (int i = 0; i < materials.Length; i++)
        {
            if (materials[i].AssetID == Guid.Empty)
                continue;
            Material? mat = materials[i].Res;
            if (mat is null)
                return true;
            if (mat.ShaderRef.AssetID != Guid.Empty && mat.ShaderRef.Res is null)
                return true;
        }
        return false;
    }

    /// <summary>
    /// Returns a stable availability signature without requesting any loads. A renderer that
    /// attempted to build while an async mesh/material/shader was still streaming can keep its empty
    /// result until one of those references becomes resolved; that transition changes this hash
    /// and triggers exactly one rebuild.
    /// </summary>
    private ulong ComputeMaterialAvailabilitySignature()
    {
        ulong hash = 1469598103934665603UL;
        Span<AssetRef<Material>> materials = CollectionsMarshal.AsSpan(Materials);
        for (int i = 0; i < materials.Length; i++)
        {
            Material? mat = materials[i].ResWeak;
            ulong state = mat is null ? 0UL : (mat.ShaderRef.AssetID == Guid.Empty || mat.ShaderRef.ResWeak is not null ? 2UL : 1UL);
            hash ^= state;
            hash *= 1099511628211UL;
        }
        return hash;
    }

    private ulong ComputeMaterialSignature()
    {
        ulong hash = 1469598103934665603UL;
        var materials = CollectionsMarshal.AsSpan(Materials);
        for (int i = 0; i < materials.Length; i++)
        {
            Guid id = materials[i].AssetID;
            hash ^= (ulong)id.GetHashCode();
            hash *= 1099511628211UL;
        }
        hash ^= (uint)materials.Length;
        return hash;
    }

    private void BuildRenderables(List<IRenderable> renderables)
    {
        var mesh = Mesh.Res;
        if (mesh == null || Materials.Count == 0) return;

        int subCount = mesh.SubMeshCount;
        if (_propCache == null || _propCache.Length != subCount)
        {
            _propCache = new PropertyState[subCount];
            for (int i = 0; i < subCount; i++)
                _propCache[i] = new PropertyState();
            _renderableCache = new MeshRenderable[subCount];
        }

        // LocalToWorldMatrix is cached on Transform, so this is cheap for a static renderer.
        Float4x4 world = Transform.LocalToWorldMatrix;
        Float3 giAnchor = Float4x4.TransformPoint(mesh.bounds.Center, world);

        // AssetRef<T> caches its resolved instance as a side effect of .Res - List<T>'s indexer
        // returns value-type elements by copy, so Materials[s].Res would mutate a throwaway copy
        // and never actually cache anything. CollectionsMarshal.AsSpan gives a ref to the real
        // backing elements so the cache (and the async-load dedup it drives) actually sticks.
        var materials = CollectionsMarshal.AsSpan(Materials);
        for (int s = 0; s < subCount; s++)
        {
            Material? mat = null;
            if (s < materials.Length)
                mat = materials[s].Res;
            else if (materials.Length > 0)
                mat = materials[^1].Res;

            if (mat == null) continue;

            PropertyState props = _propCache[s];
            props.Clear();
            props.SetInt("_ObjectID", InstanceID);
            if (_lodFade != 0f)
                props.SetFloat("_LodFade", _lodFade);
            // Runtime texture overrides (video playback) ride the property block.
            foreach (var overridePair in _textureOverrides)
                props.SetTexture(overridePair.Key, overridePair.Value);
            // A blend-shape mesh forces the BLENDSHAPES shader variant (keyword is mesh-derived).
            // MeshRenderer doesn't drive morph weights, so pin the morph loop to a no-op rather than
            // inherit a stale count from a previous skinned draw using the same program.
            if (mesh.HasBlendShapes)
                props.SetInt("morphActiveCount", 0);
            LightmapBinding.Fill(props, GameObject.Scene, LightmapIndex, LightmapScaleOffset, giAnchor, mesh.HasUV2);
            if (_propertyBlock != null)
                props.ApplyOverride(_propertyBlock);
            if (_submeshPropertyBlocks != null && _submeshPropertyBlocks.TryGetValue(s, out PropertyState? subBlock))
                props.ApplyOverride(subBlock);

            MeshRenderable renderable = _renderableCache[s] ??= new MeshRenderable(
                mesh, mat, world, GameObject.LayerIndex, props);
            renderable.Reset(
                mesh, mat, world,
                GameObject.LayerIndex, props, subMeshIndex: subCount > 1 ? s : -1,
                staticForShadows: GameObject.IsStatic,
                shadowCasterVersion: (ulong)Transform.WorldVersion + 1UL,
                renderingLayerMask: RenderingLayers.Mask, useMeshSkinning: false,
                shadowCastingMode: ShadowCastingMode,
                receiveShadows: ReceiveShadows);
            renderable.SetOwner(GameObject);
            renderables.Add(renderable);
        }
    }

    /// <summary>
    /// Raycast against this renderer's mesh in world space.
    /// </summary>
    public bool Raycast(Ray worldRay, out float distance)
    {
        distance = float.MaxValue;
        var mesh = Mesh.Res;
        if (mesh == null) return false;

        Float4x4 worldToLocal = Transform.WorldToLocalMatrix;
        Float3 localOrigin = Float4x4.TransformPoint(worldRay.Origin, worldToLocal);
        Float3 localDirRaw = Float4x4.TransformPoint(worldRay.Origin + worldRay.Direction, worldToLocal) - localOrigin;
        Float3 localDir = Float3.Normalize(localDirRaw);
        var localRay = new Ray(localOrigin, localDir);

        if (!localRay.Intersects(mesh.bounds, out _, out _))
            return false;

        if (mesh.Raycast(localRay, out float localDist))
        {
            Float3 localHit = localOrigin + localDir * localDist;
            Float3 worldHit = Float4x4.TransformPoint(localHit, Transform.LocalToWorldMatrix);
            distance = Float3.Distance(worldRay.Origin, worldHit);
            return true;
        }
        return false;
    }
}
