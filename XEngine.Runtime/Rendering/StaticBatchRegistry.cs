// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Runtime.Rendering;

/// <summary>
/// Scene-owned static geometry batches. The Static flag is a contract that the renderer may
/// move stable transforms into a persistent batch; it is not a request to rebuild a mesh every
/// frame. This registry builds compatible groups once, splits them into spatial chunks for useful
/// frustum culling, and exposes one instanced renderable per visible chunk.
/// </summary>
internal sealed class StaticBatchRegistry
{
    private const float ChunkSize = 192f;
    private const int MaxCombinedChunkVertices = 65535;
    private const int MaxCombineSourceVertices = 16384;
    private const int MaxCombineGroupVertices = 16384;

    private sealed class CameraCache
    {
        public readonly List<StaticBatch> Batches = new();
        public readonly Dictionary<BatchKey, Group> Groups = new();
        public readonly HashSet<MeshRenderer> BatchedRenderers = new(ReferenceEqualityComparer.Instance);
        public readonly HashSet<MeshRenderer> DirtyRenderers = new(ReferenceEqualityComparer.Instance);
        public readonly List<MeshRenderer> PendingRenderers = new();
        public readonly HashSet<MeshRenderer> PendingRendererSet = new(ReferenceEqualityComparer.Instance);
        public int PendingStallFrames;
        public long BuiltStructureVersion = -1;
        public bool HasBatches;
        public bool Incomplete;
        public bool FullRebuildRequired = true;
        public GraphicsBuffer? StaticInstanceBuffer;
        public RHI.IGraphicsDevice? StaticInstanceDevice;
        public InstanceData[]? StaticInstanceScratch;

        public void TrackPending(MeshRenderer renderer)
        {
            if (PendingRendererSet.Add(renderer))
            {
                PendingRenderers.Add(renderer);
                PendingStallFrames = 0;
            }
        }

        public void ClearPending()
        {
            PendingRenderers.Clear();
            PendingRendererSet.Clear();
            PendingStallFrames = 0;
        }

        public void DisposeCombinedMeshes()
        {
            for (int i = 0; i < Batches.Count; i++)
            {
                Mesh? combined = Batches[i].CombinedMesh;
                if (combined != null)
                    Graphics.DeferDispose(combined);
            }
        }

        public void ReleaseStaticInstanceBuffer()
        {
            if (StaticInstanceBuffer != null)
            {
                Graphics.DeferDispose(StaticInstanceBuffer);
                StaticInstanceBuffer = null;
            }
            StaticInstanceDevice = null;
            for (int i = 0; i < Batches.Count; i++)
                Batches[i].InstancedRenderable?.ClearResidentInstanceBuffer();
        }

        public void ReleaseAllResources()
        {
            DisposeCombinedMeshes();
            ReleaseStaticInstanceBuffer();
        }
    }

    private readonly Scene _scene;
    private readonly List<IRenderable> _sourceScratch = new(4);
    private readonly List<BatchKey> _removedKeysScratch = new();
    private readonly List<Camera> _prunedCamerasScratch = new();
    private readonly Dictionary<CombineKey, List<(BatchKey Key, Group Group)>> _combineBucketsScratch = new();
    private readonly Dictionary<Camera, CameraCache> _cameraCaches = new(ReferenceEqualityComparer.Instance);
    private int[] _vertexRemapScratch = Array.Empty<int>();
    private CameraCache? _activeCache;

    private readonly struct CombineKey : IEquatable<CombineKey>
    {
        private readonly Material _material;
        private readonly ulong _materialHash;
        private readonly ulong _propertyHash;
        private readonly int _layer;
        private readonly uint _renderingLayer;
        private readonly ShadowCastingMode _shadowCastingMode;
        private readonly bool _receiveShadows;
        private readonly int _chunkX;
        private readonly int _chunkZ;
        private readonly byte _vertexAttrMask;
        private readonly int _giMode;

        public CombineKey(Material material, ulong materialHash, ulong propertyHash,
            int layer, uint renderingLayer, ShadowCastingMode shadowCastingMode,
            bool receiveShadows, int chunkX, int chunkZ, byte vertexAttrMask, int giMode)
        {
            _material = material;
            _materialHash = materialHash;
            _propertyHash = propertyHash;
            _layer = layer;
            _renderingLayer = renderingLayer;
            _shadowCastingMode = shadowCastingMode;
            _receiveShadows = receiveShadows;
            _chunkX = chunkX;
            _chunkZ = chunkZ;
            _vertexAttrMask = vertexAttrMask;
            _giMode = giMode;
        }

        public bool Equals(CombineKey other)
            => ReferenceEquals(_material, other._material)
            && _materialHash == other._materialHash
            && _propertyHash == other._propertyHash
            && _layer == other._layer
            && _renderingLayer == other._renderingLayer
            && _shadowCastingMode == other._shadowCastingMode
            && _receiveShadows == other._receiveShadows
            && _chunkX == other._chunkX
            && _chunkZ == other._chunkZ
            && _vertexAttrMask == other._vertexAttrMask
            && _giMode == other._giMode;

        public override bool Equals(object? obj) => obj is CombineKey other && Equals(other);
        public override int GetHashCode()
        {
            HashCode hash = new();
            hash.Add(_material);
            hash.Add(_materialHash);
            hash.Add(_propertyHash);
            hash.Add(_layer);
            hash.Add(_renderingLayer);
            hash.Add(_shadowCastingMode);
            hash.Add(_receiveShadows);
            hash.Add(_chunkX);
            hash.Add(_chunkZ);
            hash.Add(_vertexAttrMask);
            hash.Add(_giMode);
            return hash.ToHashCode();
        }
    }

    private readonly struct BatchKey : IEquatable<BatchKey>
    {
        private readonly Mesh _mesh;
        private readonly Material _material;
        private readonly ulong _materialHash;
        private readonly ulong _propertyHash;
        private readonly int _subMesh;
        private readonly int _layer;
        private readonly uint _renderingLayer;
        private readonly ShadowCastingMode _shadowCastingMode;
        private readonly bool _receiveShadows;
        private readonly int _chunkX;
        private readonly int _chunkZ;

        public BatchKey(Mesh mesh, Material material, ulong materialHash, ulong propertyHash,
            int subMesh, int layer, uint renderingLayer, ShadowCastingMode shadowCastingMode,
            bool receiveShadows, int chunkX, int chunkZ)
        {
            _mesh = mesh;
            _material = material;
            _materialHash = materialHash;
            _propertyHash = propertyHash;
            _subMesh = subMesh;
            _layer = layer;
            _renderingLayer = renderingLayer;
            _shadowCastingMode = shadowCastingMode;
            _receiveShadows = receiveShadows;
            _chunkX = chunkX;
            _chunkZ = chunkZ;
        }

        public ulong MaterialHash => _materialHash;
        public ulong PropertyHash => _propertyHash;
        public int ChunkX => _chunkX;
        public int ChunkZ => _chunkZ;

        public bool Equals(BatchKey other)
            => ReferenceEquals(_mesh, other._mesh)
            && ReferenceEquals(_material, other._material)
            && _materialHash == other._materialHash
            && _propertyHash == other._propertyHash
            && _subMesh == other._subMesh
            && _layer == other._layer
            && _renderingLayer == other._renderingLayer
            && _shadowCastingMode == other._shadowCastingMode
            && _receiveShadows == other._receiveShadows
            && _chunkX == other._chunkX
            && _chunkZ == other._chunkZ;

        public override bool Equals(object? obj) => obj is BatchKey other && Equals(other);
        public override int GetHashCode()
        {
            HashCode hash = new();
            hash.Add(_mesh);
            hash.Add(_material);
            hash.Add(_materialHash);
            hash.Add(_propertyHash);
            hash.Add(_subMesh);
            hash.Add(_layer);
            hash.Add(_renderingLayer);
            hash.Add(_shadowCastingMode);
            hash.Add(_receiveShadows);
            hash.Add(_chunkX);
            hash.Add(_chunkZ);
            return hash.ToHashCode();
        }
    }

    private sealed class Group
    {
        public readonly List<IRenderable> Sources = new(8);
        public Mesh Mesh = null!;
        public Material Material = null!;
        public PropertyState Properties = null!;
        public int SubMesh;
        public int Layer;
        public uint RenderingLayer;
        public ShadowCastingMode ShadowCastingMode;
        public bool ReceiveShadows;
        public bool StaticForShadows;
    }

    private sealed class StaticBatch : IRenderable, IRenderableDebugInfo
    {
        private readonly IRenderable _renderable;
        private readonly bool _hasExplicitBounds;
        private readonly AABB _explicitBounds;
        private readonly Float3 _explicitPosition;

        public BatchKey Key { get; }
        public bool HasCombineKey { get; }
        public CombineKey CombineGroupKey { get; }
        internal Mesh? CombinedMesh { get; }
        public string? DebugName => (_renderable as IRenderableDebugInfo)?.DebugName;
        internal InstancedMeshRenderable? InstancedRenderable => _renderable as InstancedMeshRenderable;
        internal int NormalWindingCount { get; }
        internal int FlippedWindingCount { get; }
        internal bool PrePartitionedWinding { get; }

        public StaticBatch(BatchKey key, IRenderable renderable, int normalWindingCount = 0, int flippedWindingCount = 0, bool prePartitionedWinding = false)
        {
            Key = key;
            _renderable = renderable;
            NormalWindingCount = normalWindingCount;
            FlippedWindingCount = flippedWindingCount;
            PrePartitionedWinding = prePartitionedWinding;
        }

        public StaticBatch(CombineKey combineKey, IRenderable renderable, Mesh combinedMesh, in AABB bounds, in Float3 position)
        {
            HasCombineKey = true;
            CombineGroupKey = combineKey;
            CombinedMesh = combinedMesh;
            _renderable = renderable;
            _hasExplicitBounds = true;
            _explicitBounds = bounds;
            _explicitPosition = position;
        }

        public Material GetMaterial() => _renderable.GetMaterial();
        public bool UseMeshSkinning => false;
        public bool UseMeshBlendShapes => _renderable.UseMeshBlendShapes;
        public int GetLayer() => _renderable.GetLayer();
        public uint GetRenderingLayerMask() => _renderable.GetRenderingLayerMask();
        public ShadowCastingMode ShadowCastingMode => _renderable.ShadowCastingMode;
        public bool ReceiveShadows => _renderable.ReceiveShadows;
        public int GetSubMeshIndex() => _renderable.GetSubMeshIndex();
        public GameObject? GetOwner() => _renderable.GetOwner();
        public bool IsStaticForShadows => _renderable.IsStaticForShadows;
        public ulong ShadowCasterVersion => _renderable.ShadowCasterVersion;
        public Float3 GetPosition() => _hasExplicitBounds ? _explicitPosition : _renderable.GetPosition();
        public Float4x4 GetWorldToObjectMatrix(in Float4x4 model) => _renderable.GetWorldToObjectMatrix(model);
        public GraphicsBuffer? GetIndirectDrawArgs() => _renderable.GetIndirectDrawArgs();
        public void GetRenderingData(ViewerData viewer, out PropertyState properties, out Mesh mesh,
            out Float4x4 model, out InstanceData[]? instanceData)
            => _renderable.GetRenderingData(viewer, out properties, out mesh, out model, out instanceData);
        public void GetCullingData(out bool isRenderable, out AABB bounds)
        {
            if (_hasExplicitBounds)
            {
                isRenderable = true;
                bounds = _explicitBounds;
                return;
            }
            _renderable.GetCullingData(out isRenderable, out bounds);
        }
    }

    internal StaticBatchRegistry(Scene scene) => _scene = scene;

    internal bool HasBatches => _activeCache?.HasBatches == true;
    /// <summary>
    /// True when every enabled static MeshRenderer reached the registry during the last build for
    /// the currently collecting camera. A complete registry owns the static collection channel for
    /// the scene, including singleton groups; an incomplete build must leave the source callback
    /// path enabled for streaming assets and other fallbacks.
    /// </summary>
    internal bool IsComplete => _activeCache != null
        && !_activeCache.Incomplete
        && !_activeCache.FullRebuildRequired
        && _activeCache.DirtyRenderers.Count == 0
        && _activeCache.BuiltStructureVersion == _scene.StructureVersion;
    internal int BatchedRendererCount => _activeCache?.BatchedRenderers.Count ?? 0;

    internal int CachedCameraCount => _cameraCaches.Count;

    internal bool Contains(MeshRenderer renderer) => _activeCache?.BatchedRenderers.Contains(renderer) == true;

    /// <summary>Identifies the registry-owned wrapper so render stats can classify its direct
    /// instanced draw; the wrapper deliberately has no GameObject owner.</summary>
    internal static bool IsRegistryBatch(IRenderable renderable) => renderable is StaticBatch;

    internal static InstancedMeshRenderable? TryUnwrapInstanced(IRenderable renderable)
        => renderable is StaticBatch sb ? sb.InstancedRenderable : renderable as InstancedMeshRenderable;

    internal void Invalidate()
    {
        foreach (CameraCache cache in _cameraCaches.Values)
            cache.ReleaseAllResources();
        _cameraCaches.Clear();
        _activeCache = null;
    }

    internal void MarkDirty(GameObject gameObject)
    {
        if (gameObject.GetComponent<MeshRenderer>() is MeshRenderer renderer)
        {
            foreach (CameraCache cache in _cameraCaches.Values)
                cache.DirtyRenderers.Add(renderer);
        }
        else
        {
            foreach (CameraCache cache in _cameraCaches.Values)
                cache.FullRebuildRequired = true;
        }
    }

    internal void MarkDirty(LODGroup group, Camera? camera = null)
    {
        if (camera != null)
        {
            if (!_cameraCaches.TryGetValue(camera, out CameraCache? cache))
                return;
            for (int levelIndex = 0; levelIndex < group.Levels.Count; levelIndex++)
            {
                List<MonoBehaviour> renderers = group.Levels[levelIndex].Renderers;
                for (int rendererIndex = 0; rendererIndex < renderers.Count; rendererIndex++)
                    if (renderers[rendererIndex] is MeshRenderer renderer)
                        cache.DirtyRenderers.Add(renderer);
            }
            return;
        }

        for (int levelIndex = 0; levelIndex < group.Levels.Count; levelIndex++)
        {
            List<MonoBehaviour> renderers = group.Levels[levelIndex].Renderers;
            for (int rendererIndex = 0; rendererIndex < renderers.Count; rendererIndex++)
                if (renderers[rendererIndex] is MeshRenderer renderer)
                {
                    foreach (CameraCache cache in _cameraCaches.Values)
                        cache.DirtyRenderers.Add(renderer);
                }
        }
    }

    internal void Collect(Camera camera, List<IRenderable> destination)
    {
        RenderStats.BeginStaticRegistry();
        try
        {
            PruneDisposedCameras();
            if (!_cameraCaches.TryGetValue(camera, out CameraCache? cache))
            {
                cache = new CameraCache();
                _cameraCaches.Add(camera, cache);
            }
            _activeCache = cache;

            if (!cache.Incomplete && !cache.FullRebuildRequired && cache.PendingRenderers.Count > 0)
                PollPendingRenderers(cache);

            if (cache.Incomplete || cache.FullRebuildRequired || cache.DirtyRenderers.Count > 128)
                Rebuild(camera, cache);
            else if (cache.DirtyRenderers.Count > 0)
                RebuildDirty(camera, cache);
            else if (Graphics.Device != null && !ReferenceEquals(cache.StaticInstanceDevice, Graphics.Device) && cache.HasBatches)
                UploadStaticInstanceBuffer(cache);

            if (!cache.HasBatches) return;
            for (int i = 0; i < cache.Batches.Count; i++)
                destination.Add(cache.Batches[i]);
        }
        finally
        {
            RenderStats.EndStaticRegistry();
        }
    }

    private void PruneDisposedCameras()
    {
        if (_cameraCaches.Count <= 2) return;
        _prunedCamerasScratch.Clear();
        foreach (Camera cam in _cameraCaches.Keys)
        {
            if (cam.IsDisposed)
                _prunedCamerasScratch.Add(cam);
        }
        for (int i = 0; i < _prunedCamerasScratch.Count; i++)
        {
            Camera cam = _prunedCamerasScratch[i];
            if (_cameraCaches.TryGetValue(cam, out CameraCache? pruned))
                pruned.ReleaseAllResources();
            _cameraCaches.Remove(cam);
        }
        _prunedCamerasScratch.Clear();
    }

    private void Rebuild(Camera camera, CameraCache cache)
    {
        cache.DisposeCombinedMeshes();
        cache.Batches.Clear();
        cache.Groups.Clear();
        cache.BatchedRenderers.Clear();
        cache.DirtyRenderers.Clear();
        cache.ClearPending();
        cache.HasBatches = false;
        cache.Incomplete = false;
        cache.FullRebuildRequired = false;

        Dictionary<BatchKey, Group> groups = cache.Groups;
        foreach (GameObject go in _scene.AllObjects)
        {
            if (Scene.RenderCollectFilter != null && !Scene.RenderCollectFilter(go, camera))
                // SceneView visibility and per-camera editor filters apply per object. A hidden
                // object must simply stay out of this camera's registry build; aborting the whole
                // build makes one filtered helper/overlay disable static batching for the scene.
                continue;
            if (!go.IsStatic)
                continue;

            MeshRenderer? renderer = go.GetComponent<MeshRenderer>();
            // LODGroup has already selected the visible level for this camera before the
            // registry runs. Hidden levels stay on the ordinary component path; visible levels
            // can participate in a chunk without changing the LOD decision.
            if (renderer == null || renderer._lodHidden || renderer._lodFade != 0f || !renderer.EnabledInHierarchy) continue;

            _sourceScratch.Clear();
            renderer.TryCollectStatic(_sourceScratch);
            if (renderer.HasPendingStaticAssets())
                cache.TrackPending(renderer);
            for (int i = 0; i < _sourceScratch.Count; i++)
            {
                IRenderable source = _sourceScratch[i];
                source.GetRenderingData(default, out PropertyState properties, out Mesh mesh,
                    out Float4x4 model, out _);
                Material material = source.GetMaterial();
                if (mesh == null || material == null || material.Shader.IsNotValid())
                {
                    cache.Incomplete = true;
                    continue;
                }

                // Once a source has passed the static contract, the registry owns its collection
                // even when no compatible peer exists in the same chunk. A one-instance proxy is
                // still useful: it keeps static collection out of the per-frame component loop and
                // preserves a stable fallback while the renderer remains immutable.
                cache.BatchedRenderers.Add(renderer);

                Float3 position = source.GetPosition();
                int chunkX = (int)MathF.Floor(position.X / ChunkSize);
                int chunkZ = (int)MathF.Floor(position.Z / ChunkSize);
                BatchKey key = new(mesh, material, material.GetStateHash(), properties.ComputeBatchHash(),
                    source.GetSubMeshIndex(), source.GetLayer(), source.GetRenderingLayerMask(),
                    source.ShadowCastingMode, source.ReceiveShadows, chunkX, chunkZ);
                if (!groups.TryGetValue(key, out Group? group))
                {
                    group = new Group
                    {
                        Mesh = mesh,
                        Material = material,
                        Properties = properties,
                        SubMesh = source.GetSubMeshIndex(),
                        Layer = source.GetLayer(),
                        RenderingLayer = source.GetRenderingLayerMask(),
                        ShadowCastingMode = source.ShadowCastingMode,
                        ReceiveShadows = source.ReceiveShadows,
                        StaticForShadows = source.IsStaticForShadows,
                    };
                    groups.Add(key, group);
                }
                group.Sources.Add(source);
            }
        }

        _combineBucketsScratch.Clear();
        foreach (KeyValuePair<BatchKey, Group> pair in groups)
        {
            if (IsCombineCandidateGroup(pair.Key, pair.Value, out CombineKey combineKey))
            {
                if (!_combineBucketsScratch.TryGetValue(combineKey, out List<(BatchKey Key, Group Group)>? bucket))
                {
                    bucket = new List<(BatchKey, Group)>(4);
                    _combineBucketsScratch.Add(combineKey, bucket);
                }
                bucket.Add((pair.Key, pair.Value));
            }
            else
            {
                cache.Batches.Add(BuildBatch(pair.Key, pair.Value));
            }
        }

        EmitCombineBuckets(cache.Batches, _combineBucketsScratch);
        _combineBucketsScratch.Clear();

        cache.HasBatches = cache.Batches.Count > 0;
        cache.BuiltStructureVersion = cache.Incomplete ? -1 : _scene.StructureVersion;
        UploadStaticInstanceBuffer(cache);
        RenderStats.RecordStaticRegistryRebuild(partial: false);
    }

    private static void PollPendingRenderers(CameraCache cache)
    {
        // Once streaming settles (e.g. a genuinely broken GUID left behind), back off polling to
        // every 15 frames so steady-state frame cost stays negligible.
        if (cache.PendingStallFrames > 60 && (cache.PendingStallFrames % 15) != 0)
        {
            cache.PendingStallFrames++;
            return;
        }

        bool promoted = false;
        for (int i = cache.PendingRenderers.Count - 1; i >= 0; i--)
        {
            MeshRenderer renderer = cache.PendingRenderers[i];
            if (renderer.IsDisposed || renderer.GameObject == null || !renderer.GameObject.IsStatic)
            {
                cache.PendingRendererSet.Remove(renderer);
                cache.PendingRenderers.RemoveAt(i);
                continue;
            }

            if (!renderer.HasPendingStaticAssets())
            {
                cache.PendingRendererSet.Remove(renderer);
                cache.PendingRenderers.RemoveAt(i);
                cache.DirtyRenderers.Add(renderer);
                promoted = true;
            }
        }

        cache.PendingStallFrames = promoted ? 0 : cache.PendingStallFrames + 1;
    }

    private void RebuildDirty(Camera camera, CameraCache cache)
    {
        HashSet<BatchKey> affected = new();
        HashSet<CombineKey> affectedCombines = new();
        foreach (MeshRenderer renderer in cache.DirtyRenderers)
        {
            GameObject owner = renderer.GameObject;
            cache.BatchedRenderers.Remove(renderer);
            _removedKeysScratch.Clear();
            foreach (KeyValuePair<BatchKey, Group> pair in cache.Groups)
            {
                Group group = pair.Value;
                bool hadOwner = false;
                for (int i = group.Sources.Count - 1; i >= 0; i--)
                {
                    if (!ReferenceEquals(group.Sources[i].GetOwner(), owner)) continue;
                    if (!hadOwner && TryGetCombineKey(pair.Key, group, out CombineKey oldCombineKey, out _, out _))
                        affectedCombines.Add(oldCombineKey);
                    group.Sources.RemoveAt(i);
                    affected.Add(pair.Key);
                    hadOwner = true;
                }

                if (group.Sources.Count == 0)
                    _removedKeysScratch.Add(pair.Key);
                else if (hadOwner && TryGetCombineKey(pair.Key, group, out CombineKey remainingCombineKey, out _, out _))
                    affectedCombines.Add(remainingCombineKey);
            }
            for (int i = 0; i < _removedKeysScratch.Count; i++)
                cache.Groups.Remove(_removedKeysScratch[i]);
            _removedKeysScratch.Clear();

            if (!owner.IsStatic || renderer._lodHidden || renderer._lodFade != 0f || !renderer.EnabledInHierarchy
                || (Scene.RenderCollectFilter != null && !Scene.RenderCollectFilter(owner, camera)))
                continue;

            _sourceScratch.Clear();
            renderer.TryCollectStatic(_sourceScratch);
            if (renderer.HasPendingStaticAssets())
                cache.TrackPending(renderer);
            for (int i = 0; i < _sourceScratch.Count; i++)
            {
                IRenderable source = _sourceScratch[i];
                source.GetRenderingData(default, out PropertyState properties, out Mesh mesh,
                    out _, out _);
                Material material = source.GetMaterial();
                if (mesh == null || material == null || material.Shader.IsNotValid())
                {
                    cache.Incomplete = true;
                    continue;
                }

                Float3 position = source.GetPosition();
                int chunkX = (int)MathF.Floor(position.X / ChunkSize);
                int chunkZ = (int)MathF.Floor(position.Z / ChunkSize);
                BatchKey key = new(mesh, material, material.GetStateHash(), properties.ComputeBatchHash(),
                    source.GetSubMeshIndex(), source.GetLayer(), source.GetRenderingLayerMask(),
                    source.ShadowCastingMode, source.ReceiveShadows, chunkX, chunkZ);
                if (!cache.Groups.TryGetValue(key, out Group? group))
                {
                    group = new Group
                    {
                        Mesh = mesh,
                        Material = material,
                        Properties = properties,
                        SubMesh = source.GetSubMeshIndex(),
                        Layer = source.GetLayer(),
                        RenderingLayer = source.GetRenderingLayerMask(),
                        ShadowCastingMode = source.ShadowCastingMode,
                        ReceiveShadows = source.ReceiveShadows,
                        StaticForShadows = source.IsStaticForShadows,
                    };
                    cache.Groups.Add(key, group);
                }
                else if (TryGetCombineKey(key, group, out CombineKey existingCombineKey, out _, out _))
                {
                    affectedCombines.Add(existingCombineKey);
                }
                group.Sources.Add(source);
                affected.Add(key);
                if (TryGetCombineKey(key, group, out CombineKey newCombineKey, out _, out _))
                    affectedCombines.Add(newCombineKey);
                cache.BatchedRenderers.Add(renderer);
            }
        }

        cache.DirtyRenderers.Clear();
        // Remove stale regular batches and combined batches touching any affected BatchKey or CombineKey.
        for (int i = cache.Batches.Count - 1; i >= 0; i--)
        {
            StaticBatch existing = cache.Batches[i];
            bool remove = existing.HasCombineKey
                ? affectedCombines.Contains(existing.CombineGroupKey)
                : affected.Contains(existing.Key);
            if (!remove && !existing.HasCombineKey
                && cache.Groups.TryGetValue(existing.Key, out Group? peerGroup)
                && IsCombineCandidateGroup(existing.Key, peerGroup, out CombineKey peerCk)
                && affectedCombines.Contains(peerCk))
            {
                remove = true;
            }
            if (remove)
            {
                if (existing.CombinedMesh != null)
                    Graphics.DeferDispose(existing.CombinedMesh);
                cache.Batches.RemoveAt(i);
            }
        }

        // Emit affected non-combined batches (large multi-instance groups or non-combinable meshes).
        foreach (BatchKey key in affected)
        {
            if (!cache.Groups.TryGetValue(key, out Group? group))
                continue;
            if (IsCombineCandidateGroup(key, group, out CombineKey ck)
                && affectedCombines.Contains(ck))
                continue;
            cache.Batches.Add(BuildBatch(key, group));
        }

        // Rebuild affected combine buckets from all current candidate groups matching each CombineKey.
        if (affectedCombines.Count > 0)
        {
            _combineBucketsScratch.Clear();
            foreach (KeyValuePair<BatchKey, Group> pair in cache.Groups)
            {
                if (!IsCombineCandidateGroup(pair.Key, pair.Value, out CombineKey ck))
                    continue;
                if (!affectedCombines.Contains(ck))
                    continue;
                if (!_combineBucketsScratch.TryGetValue(ck, out List<(BatchKey Key, Group Group)>? bucket))
                {
                    bucket = new List<(BatchKey, Group)>(4);
                    _combineBucketsScratch.Add(ck, bucket);
                }
                bucket.Add((pair.Key, pair.Value));
            }
            EmitCombineBuckets(cache.Batches, _combineBucketsScratch);
            _combineBucketsScratch.Clear();
        }

        cache.HasBatches = cache.Batches.Count > 0;
        cache.BuiltStructureVersion = cache.Incomplete ? -1 : _scene.StructureVersion;
        UploadStaticInstanceBuffer(cache);
        RenderStats.RecordStaticRegistryRebuild(partial: true);
    }

    private static bool IsCombineCandidateGroup(BatchKey key, Group group, out CombineKey combineKey)
    {
        combineKey = default;
        int count = group.Sources.Count;
        if (count <= 0)
            return false;
        int verts = group.Mesh?.VerticesForEngine.Length ?? 0;
        // Singletons up to MaxCombineSourceVertices, or small multi-instance groups whose combined
        // vertex footprint stays <= MaxCombineGroupVertices (larger/high-instance groups stay on
        // zero-duplication persistent GPU instancing).
        if (count == 1)
        {
            if (verts > MaxCombineSourceVertices)
                return false;
        }
        else if ((long)verts * count > MaxCombineGroupVertices)
        {
            return false;
        }
        return TryGetCombineKey(key, group, out combineKey, out _, out _);
    }

    private static bool TryGetCombineKey(BatchKey key, Group group, out CombineKey combineKey, out byte attrMask, out int giMode)
    {
        combineKey = default;
        attrMask = 0;
        giMode = 0;

        Mesh mesh = group.Mesh;
        Material material = group.Material;
        if (mesh == null || material == null || material.TransparentSurface)
            return false;
        // Shaders that declare "DisableBatching" = "True" rely on object-space vertex coordinates
        // (e.g. local-space wind sway or vertex billboards) and must NOT be baked into world space.
        if (material.Shader != null)
        {
            var passes = material.Shader.PassArray;
            for (int p = 0; p < passes.Length; p++)
            {
                if (passes[p].DisableBatching)
                    return false;
            }
        }
        // Keep unreadable multi-instance groups on zero-duplication same-mesh GPU instancing
        // (matching StaticRegistryFallsBackToSameMeshInstancingWhenMeshIsUnreadable), while letting
        // distinct unreadable singleton meshes combine via engine-owned backing streams.
        if (!mesh.isReadable && group.Sources.Count > 1)
            return false;
        if (mesh.HasBoneIndices || mesh.HasBoneWeights || mesh.HasBlendShapes || mesh.HasUV3 || mesh.HasUV4)
            return false;
        if (mesh.VerticesForEngine.Length == 0 || mesh.VerticesForEngine.Length > MaxCombineSourceVertices
            || mesh.IndicesForEngine.Length < 3)
            return false;

        int subIdx = group.SubMesh;
        if (subIdx < 0) subIdx = 0;
        if (subIdx >= mesh.SubMeshCount)
            return false;
        SubMeshDescriptor sub = mesh.GetSubMesh(subIdx);
        if (sub.Topology != Topology.Triangles || sub.IndexCount < 3 || (sub.IndexCount % 3) != 0)
            return false;

        byte mask = 0;
        if (mesh.HasNormals) mask |= 1 << 0;
        if (mesh.HasTangents) mask |= 1 << 1;
        if (mesh.HasUV) mask |= 1 << 2;
        if (mesh.HasUV2) mask |= 1 << 3;
        if (mesh.HasColors) mask |= 1 << 4;
        if (mesh.HasColors32) mask |= 1 << 5;

        giMode = group.Properties?.GetInt("_GIMode") ?? 0;
        if (giMode == 1 && !mesh.HasUV2 && !mesh.HasUV)
            return false;

        attrMask = mask;
        combineKey = new CombineKey(
            material, key.MaterialHash, key.PropertyHash,
            group.Layer, group.RenderingLayer, group.ShadowCastingMode, group.ReceiveShadows,
            key.ChunkX, key.ChunkZ, mask, giMode);
        return true;
    }

    private void EmitCombineBuckets(List<StaticBatch> destination, Dictionary<CombineKey, List<(BatchKey Key, Group Group)>> buckets)
    {
        foreach (KeyValuePair<CombineKey, List<(BatchKey Key, Group Group)>> pair in buckets)
        {
            List<(BatchKey Key, Group Group)> items = pair.Value;
            if (items.Count < 2)
            {
                // Preserve exact singleton proxy (and GetOwner()) when no peer shares this material+chunk.
                destination.Add(BuildBatch(items[0].Key, items[0].Group));
                continue;
            }

            // Partition into vertex-capped chunks (<= 65,535 vertices each).
            int start = 0;
            while (start < items.Count)
            {
                int chunkVerts = 0;
                int end = start;
                while (end < items.Count)
                {
                    Group g = items[end].Group;
                    int vCount = g.Mesh.VerticesForEngine.Length * g.Sources.Count;
                    if (end > start && chunkVerts + vCount > MaxCombinedChunkVertices)
                        break;
                    chunkVerts += vCount;
                    end++;
                }

                if (end - start < 2)
                {
                    destination.Add(BuildBatch(items[start].Key, items[start].Group));
                }
                else
                {
                    StaticBatch? combined = TryBuildCombinedBatch(pair.Key, items, start, end);
                    if (combined != null)
                        destination.Add(combined);
                    else
                    {
                        for (int k = start; k < end; k++)
                            destination.Add(BuildBatch(items[k].Key, items[k].Group));
                    }
                }
                start = end;
            }
        }
    }

    private StaticBatch? TryBuildCombinedBatch(CombineKey combineKey, List<(BatchKey Key, Group Group)> items, int start, int end)
    {
        Group firstGroup = items[start].Group;
        Mesh firstMesh = firstGroup.Mesh;
        bool hasNormals = firstMesh.HasNormals;
        bool hasTangents = firstMesh.HasTangents;
        bool hasUV = firstMesh.HasUV;
        bool hasUV2 = firstMesh.HasUV2;
        bool hasColors = firstMesh.HasColors;
        bool hasColors32 = firstMesh.HasColors32;
        int giMode = firstGroup.Properties?.GetInt("_GIMode") ?? 0;

        // Pass 1: count exact referenced vertices and indices across every source instance in each group.
        int totalIndices = 0;
        int estVerts = 0;
        int totalSources = 0;
        for (int k = start; k < end; k++)
        {
            Group g = items[k].Group;
            int subIdx = g.SubMesh < 0 ? 0 : g.SubMesh;
            SubMeshDescriptor sub = g.Mesh.GetSubMesh(subIdx);
            int srcCount = g.Sources.Count;
            totalIndices += sub.IndexCount * srcCount;
            estVerts += g.Mesh.VerticesForEngine.Length * srcCount;
            totalSources += srcCount;
        }
        if (totalIndices < 3 || estVerts <= 0 || totalSources < 2)
            return null;

        var outPositions = new List<Float3>(estVerts);
        List<Float3>? outNormals = hasNormals ? new List<Float3>(estVerts) : null;
        List<Float4>? outTangents = hasTangents ? new List<Float4>(estVerts) : null;
        List<Float2>? outUV = hasUV ? new List<Float2>(estVerts) : null;
        List<Float2>? outUV2 = hasUV2 ? new List<Float2>(estVerts) : null;
        List<Color>? outColors = hasColors ? new List<Color>(estVerts) : null;
        List<Color32>? outColors32 = hasColors32 ? new List<Color32>(estVerts) : null;
        uint[] outIndices = new uint[totalIndices];

        AABB combinedBounds = default;
        bool boundsSet = false;
        Float3 centerSum = Float3.Zero;
        ulong combinedShadowVersion = 14695981039346656037UL;
        bool allStaticForShadows = true;
        int idxWrite = 0;

        for (int k = start; k < end; k++)
        {
            Group g = items[k].Group;
            int subIdx = g.SubMesh < 0 ? 0 : g.SubMesh;
            for (int s = 0; s < g.Sources.Count; s++)
            {
                IRenderable source = g.Sources[s];
                source.GetRenderingData(default, out PropertyState sourceProps, out Mesh srcMesh, out Float4x4 model, out _);
                source.GetCullingData(out _, out AABB srcBounds);
                combinedBounds = boundsSet ? Merge(combinedBounds, srcBounds) : srcBounds;
                boundsSet = true;
                centerSum += source.GetPosition();
                allStaticForShadows &= g.StaticForShadows;
                GameObject? owner = source.GetOwner();
                combinedShadowVersion = (combinedShadowVersion ^ (ulong)(uint)(owner?.InstanceID ?? (k * 397 + s))) * 1099511628211UL;
                combinedShadowVersion = (combinedShadowVersion ^ source.ShadowCasterVersion) * 1099511628211UL;

                Float3[] srcVerts = srcMesh.VerticesForEngine;
                uint[] srcInds = srcMesh.IndicesForEngine;
                Float3[]? srcNormals = hasNormals ? srcMesh.NormalsForEngine : null;
                Float4[]? srcTangents = hasTangents ? srcMesh.TangentsForEngine : null;
                Float2[]? srcUV = hasUV ? srcMesh.UVForEngine : null;
                Float2[]? srcUV2 = hasUV2 ? srcMesh.UV2ForEngine : null;
                Color[]? srcColors = hasColors ? srcMesh.ColorsForEngine : null;
                Color32[]? srcColors32 = hasColors32 ? srcMesh.Colors32ForEngine : null;

                SubMeshDescriptor sub = srcMesh.GetSubMesh(subIdx);
                int indEnd = sub.IndexStart + sub.IndexCount;
                if (sub.IndexStart < 0 || indEnd > srcInds.Length)
                    return null;

                if (_vertexRemapScratch.Length < srcVerts.Length)
                    _vertexRemapScratch = new int[Math.Max(srcVerts.Length, _vertexRemapScratch.Length * 2)];
                Array.Fill(_vertexRemapScratch, -1, 0, srcVerts.Length);

                bool flipped = RenderPipeline.IsModelWindingFlipped(in model);
                Float4x4 normalMatrix = Float4x4.Invert(model, out Float4x4 invModel)
                    ? Float4x4.Transpose(invModel)
                    : model;
                Float4 lmSt = giMode == 1 ? sourceProps.GetVector4("_LightmapScaleOffset") : new Float4(1f, 1f, 0f, 0f);
                bool bakeLmUv2 = giMode == 1 && hasUV2;
                bool bakeLmUv0 = giMode == 1 && !hasUV2 && hasUV;

                for (int t = sub.IndexStart; t < indEnd; t += 3)
                {
                    uint r0 = srcInds[t];
                    uint r1 = srcInds[flipped ? t + 2 : t + 1];
                    uint r2 = srcInds[flipped ? t + 1 : t + 2];
                    if (r0 >= (uint)srcVerts.Length || r1 >= (uint)srcVerts.Length || r2 >= (uint)srcVerts.Length)
                        return null;

                    outIndices[idxWrite++] = RemapAndEmitVertex(r0, srcVerts, srcNormals, srcTangents, srcUV, srcUV2, srcColors, srcColors32,
                        in model, in normalMatrix, flipped, bakeLmUv2, bakeLmUv0, in lmSt,
                        outPositions, outNormals, outTangents, outUV, outUV2, outColors, outColors32);
                    outIndices[idxWrite++] = RemapAndEmitVertex(r1, srcVerts, srcNormals, srcTangents, srcUV, srcUV2, srcColors, srcColors32,
                        in model, in normalMatrix, flipped, bakeLmUv2, bakeLmUv0, in lmSt,
                        outPositions, outNormals, outTangents, outUV, outUV2, outColors, outColors32);
                    outIndices[idxWrite++] = RemapAndEmitVertex(r2, srcVerts, srcNormals, srcTangents, srcUV, srcUV2, srcColors, srcColors32,
                        in model, in normalMatrix, flipped, bakeLmUv2, bakeLmUv0, in lmSt,
                        outPositions, outNormals, outTangents, outUV, outUV2, outColors, outColors32);
                }
            }
        }

        if (outPositions.Count == 0 || outPositions.Count > MaxCombinedChunkVertices)
            return null;
        if (combinedShadowVersion == 0) combinedShadowVersion = 1;

        var combinedMesh = new Mesh
        {
            Name = $"StaticCombined[{totalSources}]",
            IndexFormat = outPositions.Count <= 65535 ? IndexFormat.UInt16 : IndexFormat.UInt32,
            Vertices = outPositions.ToArray(),
            Indices = outIndices,
        };
        if (outNormals != null) combinedMesh.Normals = outNormals.ToArray();
        if (outTangents != null) combinedMesh.Tangents = outTangents.ToArray();
        if (outUV != null) combinedMesh.UV = outUV.ToArray();
        if (outUV2 != null) combinedMesh.UV2 = outUV2.ToArray();
        if (outColors != null) combinedMesh.Colors = outColors.ToArray();
        if (outColors32 != null) combinedMesh.Colors32 = outColors32.ToArray();
        combinedMesh.SetSubMeshCount(1);
        combinedMesh.SetSubMesh(0, new SubMeshDescriptor(0, outIndices.Length, Topology.Triangles));
        combinedMesh.RecalculateBounds();

        PropertyState combinedProps = firstGroup.Properties;
        if (giMode == 1)
        {
            combinedProps = new PropertyState(firstGroup.Properties);
            combinedProps.SetVector("_LightmapScaleOffset", new Float4(1f, 1f, 0f, 0f));
        }

        Float3 avgCenter = centerSum / totalSources;
        var renderable = new MeshRenderable(
            combinedMesh, firstGroup.Material, Float4x4.Identity, firstGroup.Layer,
            combinedProps, subMeshIndex: 0,
            staticForShadows: allStaticForShadows,
            shadowCasterVersion: combinedShadowVersion,
            renderingLayerMask: firstGroup.RenderingLayer,
            shadowCastingMode: firstGroup.ShadowCastingMode,
            receiveShadows: firstGroup.ReceiveShadows);

        RenderStats.AddStaticBatch(totalSources);
        return new StaticBatch(combineKey, renderable, combinedMesh, in combinedBounds, in avgCenter);
    }

    private uint RemapAndEmitVertex(
        uint srcIdx,
        Float3[] srcVerts,
        Float3[]? srcNormals,
        Float4[]? srcTangents,
        Float2[]? srcUV,
        Float2[]? srcUV2,
        Color[]? srcColors,
        Color32[]? srcColors32,
        in Float4x4 model,
        in Float4x4 normalMatrix,
        bool flipped,
        bool bakeLmUv2,
        bool bakeLmUv0,
        in Float4 lmSt,
        List<Float3> outPositions,
        List<Float3>? outNormals,
        List<Float4>? outTangents,
        List<Float2>? outUV,
        List<Float2>? outUV2,
        List<Color>? outColors,
        List<Color32>? outColors32)
    {
        int mapped = _vertexRemapScratch[srcIdx];
        if (mapped >= 0)
            return (uint)mapped;

        int dst = outPositions.Count;
        _vertexRemapScratch[srcIdx] = dst;

        outPositions.Add(Float4x4.TransformPoint(srcVerts[srcIdx], model));
        if (outNormals != null)
        {
            Float3 n = srcNormals != null && srcIdx < (uint)srcNormals.Length ? srcNormals[srcIdx] : Float3.UnitY;
            outNormals.Add(Float4x4.TransformNormal(n, normalMatrix));
        }
        if (outTangents != null)
        {
            Float4 t = srcTangents != null && srcIdx < (uint)srcTangents.Length ? srcTangents[srcIdx] : new Float4(1f, 0f, 0f, 1f);
            Float3 td = Float4x4.TransformNormal(new Float3(t.X, t.Y, t.Z), model);
            outTangents.Add(new Float4(td.X, td.Y, td.Z, flipped ? -t.W : t.W));
        }
        if (outUV != null)
        {
            Float2 uv = srcUV != null && srcIdx < (uint)srcUV.Length ? srcUV[srcIdx] : Float2.Zero;
            if (bakeLmUv0)
                uv = new Float2(uv.X * lmSt.X + lmSt.Z, uv.Y * lmSt.Y + lmSt.W);
            outUV.Add(uv);
        }
        if (outUV2 != null)
        {
            Float2 uv2 = srcUV2 != null && srcIdx < (uint)srcUV2.Length ? srcUV2[srcIdx] : Float2.Zero;
            if (bakeLmUv2)
                uv2 = new Float2(uv2.X * lmSt.X + lmSt.Z, uv2.Y * lmSt.Y + lmSt.W);
            outUV2.Add(uv2);
        }
        if (outColors != null)
            outColors.Add(srcColors != null && srcIdx < (uint)srcColors.Length ? srcColors[srcIdx] : Color.White);
        if (outColors32 != null)
            outColors32.Add(srcColors32 != null && srcIdx < (uint)srcColors32.Length ? srcColors32[srcIdx] : new Color32(255, 255, 255, 255));

        return (uint)dst;
    }

    private StaticBatch BuildBatch(BatchKey key, Group group)
    {
        int count = group.Sources.Count;
        if (count == 1)
            return new StaticBatch(key, group.Sources[0]);

        InstanceData[] instances = new InstanceData[count];
        AABB bounds = default;
        bool boundsSet = false;
        Float3 sortPosition = Float3.Zero;
        string[] sourceIds = new string[count];
        ulong batchShadowVersion = 14695981039346656037UL;
        for (int i = 0; i < count; i++)
        {
            IRenderable source = group.Sources[i];
            source.GetRenderingData(default, out PropertyState sourceProperties, out _,
                out Float4x4 model, out _);
            Float4 lightmapScaleOffset = sourceProperties.GetInt("_GIMode") == 1
                ? sourceProperties.GetVector4("_LightmapScaleOffset")
                : Float4.Zero;
            instances[i] = new InstanceData(model, Color.White, lightmapScaleOffset);
            source.GetCullingData(out _, out AABB sourceBounds);
            bounds = boundsSet ? Merge(bounds, sourceBounds) : sourceBounds;
            boundsSet = true;
            sortPosition += source.GetPosition();
            GameObject? owner = source.GetOwner();
            sourceIds[i] = owner?.Identifier.ToString("N") ?? "unknown";
            batchShadowVersion = (batchShadowVersion ^ (ulong)(uint)(owner?.InstanceID ?? i)) * 1099511628211UL;
            batchShadowVersion = (batchShadowVersion ^ source.ShadowCasterVersion) * 1099511628211UL;
        }
        if (batchShadowVersion == 0) batchShadowVersion = 1;
        sortPosition /= count;

        // Pre-partition opaque/cutout static instances into contiguous [normal | flipped] winding
        // slices once at build time so DrawInstancedRenderablePass never re-computes determinants
        // or re-uploads instance buffers per frame.
        int normalCount = 0;
        int flippedCount = 0;
        bool prePartitioned = false;
        bool preserveOrder = group.Material.TransparentSurface;
        if (!preserveOrder)
        {
            int writeNormal = 0;
            for (int i = 0; i < count; i++)
            {
                Float4x4 m = instances[i].GetMatrix();
                if (!RenderPipeline.IsModelWindingFlipped(in m))
                {
                    if (i != writeNormal)
                        (instances[writeNormal], instances[i]) = (instances[i], instances[writeNormal]);
                    writeNormal++;
                }
            }
            normalCount = writeNormal;
            flippedCount = count - writeNormal;
            prePartitioned = true;
        }
        else
        {
            for (int i = 0; i < count; i++)
            {
                Float4x4 m = instances[i].GetMatrix();
                if (RenderPipeline.IsModelWindingFlipped(in m))
                    flippedCount++;
                else
                    normalCount++;
            }
            // Uniform winding transparent batches can also safely use the persistent GPU buffer.
            prePartitioned = normalCount == 0 || flippedCount == 0;
        }

        InstancedMeshRenderable instanced = new(group.Mesh, group.Material, instances,
            sortPosition, group.Layer, group.Properties, bounds, group.SubMesh,
            group.RenderingLayer, instanceCount: count, staticForShadows: group.StaticForShadows,
            shadowCasterVersion: batchShadowVersion, shadowCastingMode: group.ShadowCastingMode,
            receiveShadows: group.ReceiveShadows)
        {
            UseMeshSkinning = false,
            DebugName = $"StaticBatch[{count}] sources={string.Join(',', sourceIds)}",
        };
        RenderStats.RecordStaticInstanceUpload((long)count * InstanceData.SizeInBytes);
        return new StaticBatch(key, instanced, normalCount, flippedCount, prePartitioned);
    }

    private static void UploadStaticInstanceBuffer(CameraCache cache)
    {
        RHI.IGraphicsDevice? device = Graphics.Device;
        if (device == null)
        {
            cache.ReleaseStaticInstanceBuffer();
            return;
        }

        int totalInstances = 0;
        for (int i = 0; i < cache.Batches.Count; i++)
        {
            StaticBatch batch = cache.Batches[i];
            if (batch.PrePartitionedWinding && batch.InstancedRenderable is { InstanceCount: > 0 } inst)
                totalInstances += inst.InstanceCount;
        }

        if (totalInstances == 0)
        {
            cache.ReleaseStaticInstanceBuffer();
            cache.StaticInstanceDevice = device;
            return;
        }

        if (cache.StaticInstanceScratch == null || cache.StaticInstanceScratch.Length < totalInstances)
            cache.StaticInstanceScratch = new InstanceData[totalInstances];

        InstanceData[] packed = cache.StaticInstanceScratch;
        int cursor = 0;
        for (int i = 0; i < cache.Batches.Count; i++)
        {
            StaticBatch batch = cache.Batches[i];
            if (!batch.PrePartitionedWinding || batch.InstancedRenderable is not { InstanceCount: > 0 } inst)
                continue;

            Array.Copy(inst.InstanceDataBuffer, inst.InstanceDataOffset, packed, cursor, inst.InstanceCount);
            cursor += inst.InstanceCount;
        }

        GraphicsBuffer? previous = cache.StaticInstanceBuffer;
        GraphicsBuffer uploaded = Graphics.CreateBuffer<InstanceData>(
            BufferType.VertexBuffer,
            packed.AsSpan(0, totalInstances),
            dynamic: false);
        cache.StaticInstanceBuffer = uploaded;
        cache.StaticInstanceDevice = device;
        if (previous != null)
            Graphics.DeferDispose(previous);

        cursor = 0;
        for (int i = 0; i < cache.Batches.Count; i++)
        {
            StaticBatch batch = cache.Batches[i];
            if (!batch.PrePartitionedWinding || batch.InstancedRenderable is not { InstanceCount: > 0 } inst)
            {
                batch.InstancedRenderable?.ClearResidentInstanceBuffer();
                continue;
            }

            int normCount = batch.NormalWindingCount;
            int flipCount = batch.FlippedWindingCount;
            inst.SetResidentInstanceSlices(
                uploaded,
                device,
                normalFirst: cursor,
                normalCount: normCount,
                flippedFirst: cursor + normCount,
                flippedCount: flipCount,
                prePartitioned: true);
            cursor += inst.InstanceCount;
        }
    }

    private static AABB Merge(in AABB left, in AABB right)
        => new(new Float3(Maths.Min(left.Min.X, right.Min.X), Maths.Min(left.Min.Y, right.Min.Y), Maths.Min(left.Min.Z, right.Min.Z)),
            new Float3(Maths.Max(left.Max.X, right.Max.X), Maths.Max(left.Max.Y, right.Max.Y), Maths.Max(left.Max.Z, right.Max.Z)));
}
