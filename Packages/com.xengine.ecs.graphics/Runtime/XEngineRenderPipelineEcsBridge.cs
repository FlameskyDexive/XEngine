#if !XENGINE_DOTS_STANDALONE
using System;
using System.Collections.Generic;
using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Ecs.Graphics;

/// <summary>
/// Backend-agnostic <see cref="IEcsGraphicsRhiSink"/> bridging <see cref="EcsRenderWorld"/> batches
/// directly into XEngine's <see cref="RenderPipeline"/> GPU instancing path (<see cref="IRenderable"/> +
/// <see cref="InstanceData"/>[]). Works transparently across Vulkan, D3D12, OpenGL, and Null RHI backends
/// with pooled batch renderables and reusable instance arrays (0 B steady-state allocation).
/// </summary>
public sealed class XEngineRenderPipelineEcsSink : IEcsGraphicsRhiSink
{
    private readonly Dictionary<int, Mesh> _meshes = new();
    private readonly Dictionary<int, ShadowCastingMode> _meshShadowModes = new();
    private readonly Dictionary<int, Material> _materials = new();
    private readonly List<EcsInstancedBatchRenderable> _activeRenderables = new(32);
    private readonly List<EcsInstancedBatchRenderable> _pool = new(32);
    private RenderInstance[] _uploaded = Array.Empty<RenderInstance>();
    private int _uploadedCount;
    private bool _attached;
    private bool _disposed;

    public int ActiveBatchCount => _activeRenderables.Count;

    public void RegisterMesh(int meshId, Mesh mesh)
        => RegisterMesh(meshId, mesh, ShadowCastingMode.On);

    public void RegisterMesh(int meshId, Mesh mesh, ShadowCastingMode shadowCastingMode)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        _meshes[meshId] = mesh;
        _meshShadowModes[meshId] = shadowCastingMode;
    }

    public void RegisterMaterial(int materialId, Material material)
    {
        ArgumentNullException.ThrowIfNull(material);
        _materials[materialId] = material;
    }

    public void AttachToRenderPipeline()
    {
        if (_attached || _disposed) return;
        RenderPipeline.OnCollectAdditionalRenderables += CollectIntoPipeline;
        _attached = true;
    }

    public void DetachFromRenderPipeline()
    {
        if (!_attached) return;
        RenderPipeline.OnCollectAdditionalRenderables -= CollectIntoPipeline;
        _attached = false;
    }

    public void UploadInstances(ReadOnlySpan<RenderInstance> instances)
    {
        _activeRenderables.Clear();
        _uploadedCount = instances.Length;
        if (instances.Length == 0) return;

        if (_uploaded.Length < instances.Length)
        {
            int cap = Math.Max(64, _uploaded.Length * 2);
            while (cap < instances.Length) cap *= 2;
            _uploaded = new RenderInstance[cap];
        }
        instances.CopyTo(_uploaded);
    }

    public void SubmitBatch(in RenderBatch batch)
    {
        if (batch.InstanceCount <= 0) return;
        if (!_meshes.TryGetValue(batch.Key.MeshId, out Mesh? mesh) ||
            !_materials.TryGetValue(batch.Key.MaterialId, out Material? material))
        {
            return;
        }

        int slot = _activeRenderables.Count;
        EcsInstancedBatchRenderable renderable;
        if (slot < _pool.Count)
        {
            renderable = _pool[slot];
        }
        else
        {
            renderable = new EcsInstancedBatchRenderable();
            _pool.Add(renderable);
        }

        ShadowCastingMode shadowMode = _meshShadowModes.TryGetValue(batch.Key.MeshId, out ShadowCastingMode sm)
            ? sm
            : ShadowCastingMode.On;
        renderable.UpdateBatch(mesh, material, batch.Key.Layer, shadowMode,
            _uploaded.AsSpan(batch.FirstInstance, batch.InstanceCount));
        _activeRenderables.Add(renderable);
    }

    private void CollectIntoPipeline(Scene scene, Camera camera, List<IRenderable> destination)
    {
        for (int i = 0; i < _activeRenderables.Count; i++)
            destination.Add(_activeRenderables[i]);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DetachFromRenderPipeline();
        _activeRenderables.Clear();
        _pool.Clear();
        _meshes.Clear();
        _meshShadowModes.Clear();
        _materials.Clear();
        _uploaded = Array.Empty<RenderInstance>();
        _uploadedCount = 0;
    }

    private sealed class EcsInstancedBatchRenderable : IRenderable
    {
        private Mesh _mesh = null!;
        private Material _material = null!;
        private readonly PropertyState _properties = new();
        private InstanceData[] _instances = Array.Empty<InstanceData>();
        private int _instanceCount;
        private int _layer;
        private ShadowCastingMode _shadowCastingMode = ShadowCastingMode.On;
        private Float3 _center;
        private AABB _bounds;

        public ShadowCastingMode ShadowCastingMode => _shadowCastingMode;
        public bool UseMeshSkinning => false;
        public bool UseMeshBlendShapes => false;
        public int GetInstanceCount() => _instanceCount;
        public Float4x4 GetWorldToObjectMatrix(in Float4x4 model) => Float4x4.Identity;

        public void UpdateBatch(Mesh mesh, Material material, int layer, ShadowCastingMode shadowCastingMode, ReadOnlySpan<RenderInstance> src)
        {
            _mesh = mesh;
            _material = material;
            _layer = layer;
            _shadowCastingMode = shadowCastingMode;
            _instanceCount = src.Length;

            // Grow-only reusable backing array + GetInstanceCount() => 0 B steady-state allocation
            // even when frustum culling varies visible counts every frame.
            if (_instances.Length < src.Length)
            {
                int cap = Math.Max(64, _instances.Length * 2);
                while (cap < src.Length) cap *= 2;
                _instances = new InstanceData[cap];
            }

            Float3 min = new(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
            Float3 max = new(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);

            for (int i = 0; i < src.Length; i++)
            {
                ref readonly RenderInstance inst = ref src[i];
                _instances[i] = new InstanceData(inst.Transform.Value, Color.White, Float4.Zero);

                Float3 c = inst.Bounds.Extents.X > 0 || inst.Bounds.Extents.Y > 0 || inst.Bounds.Extents.Z > 0
                    ? inst.Bounds.Center
                    : new Float3(inst.Transform.Value.c3.X, inst.Transform.Value.c3.Y, inst.Transform.Value.c3.Z);
                Float3 e = inst.Bounds.Extents;
                Float3 bMin = c - e;
                Float3 bMax = c + e;
                if (bMin.X < min.X) min.X = bMin.X;
                if (bMin.Y < min.Y) min.Y = bMin.Y;
                if (bMin.Z < min.Z) min.Z = bMin.Z;
                if (bMax.X > max.X) max.X = bMax.X;
                if (bMax.Y > max.Y) max.Y = bMax.Y;
                if (bMax.Z > max.Z) max.Z = bMax.Z;
            }

            _center = (min + max) * 0.5f;
            _bounds = new AABB(min, max);
        }

        public Material GetMaterial() => _material;
        public int GetLayer() => _layer;
        public Float3 GetPosition() => _center;

        public void GetRenderingData(ViewerData viewer, out PropertyState properties, out Mesh mesh,
            out Float4x4 model, out InstanceData[]? instanceData)
        {
            properties = _properties;
            mesh = _mesh;
            model = Float4x4.Identity;
            instanceData = _instances;
        }

        public void GetCullingData(out bool isRenderable, out AABB bounds)
        {
            isRenderable = _instanceCount > 0;
            bounds = _bounds;
        }
    }
}
#endif
