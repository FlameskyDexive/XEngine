// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Collections.Generic;

using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>
/// A simple instanced renderable for drawing multiple instances of a mesh.
/// Useful for drawing many copies of the same object efficiently (trees, grass, particles, etc.)
/// Uses the mesh's cached instance VAO for optimal performance.
/// </summary>
public class InstancedMeshRenderable : IRenderable, IRenderableDebugInfo
{
    /// <summary>Optional editor-facing source summary for Frame Debugger draw annotations.</summary>
    public string? DebugName { get; internal set; }

    private Mesh _mesh;
    private Material _material;
    private int _layerIndex;
    private PropertyState _sharedProperties;
    private AABB _bounds;
    private InstanceData[] _instanceData;
    private int _instanceCount;
    private int _instanceDataOffset;
    private Float3 _sortPosition;
    private int _subMeshIndex;
    private uint _renderingLayerMask;
    private bool _staticForShadows;
    private ulong _shadowCasterVersion;
    private ShadowCastingMode _shadowCastingMode;
    private bool _receiveShadows;
    private RenderableSortKey _sortKey;
    private SpriteMaskInteraction _maskInteraction;
    private System.Action<CommandBuffer>? _preDrawUpload;

    // Optional persistent GPU-resident instance buffer slices populated by StaticBatchRegistry.
    // When valid for the active Graphics.Device, DrawInstancedRenderablePass binds this buffer
    // directly with firstInstance offsets (zero per-frame UpdateBuffer / barriers / render-pass splits).
    private GraphicsBuffer? _residentInstanceBuffer;
    private RHI.IGraphicsDevice? _residentInstanceDevice;
    private int _residentNormalFirstInstance;
    private int _residentNormalInstanceCount;
    private int _residentFlippedFirstInstance;
    private int _residentFlippedInstanceCount;
    private bool _residentPrePartitioned;

    /// <summary>Pool constructor used by <see cref="RenderPipeline"/> for frame-scoped dynamic batches.</summary>
    internal InstancedMeshRenderable()
    {
        _mesh = null!;
        _material = null!;
        _sharedProperties = null!;
        _instanceData = null!;
    }

    internal void ResetForDynamicBatch(
        Mesh mesh,
        Material material,
        InstanceData[] instanceData,
        Float3 sortPosition,
        int layerIndex,
        PropertyState sharedProperties,
        int subMeshIndex,
        uint renderingLayerMask,
        int instanceCount,
        ShadowCastingMode shadowCastingMode,
        bool receiveShadows,
        bool useMeshBlendShapes)
    {
        DebugName = null;
        _mesh = mesh;
        _material = material;
        _instanceData = instanceData;
        _layerIndex = layerIndex;
        _sharedProperties = sharedProperties;
        _sortPosition = sortPosition;
        _subMeshIndex = subMeshIndex;
        _renderingLayerMask = renderingLayerMask;
        _staticForShadows = false;
        _shadowCasterVersion = 0;
        _shadowCastingMode = shadowCastingMode;
        _receiveShadows = receiveShadows;
        _sortKey = default;
        _maskInteraction = SpriteMaskInteraction.None;
        _instanceDataOffset = 0;
        _instanceCount = instanceData == null ? 0 : Maths.Min(instanceCount, instanceData.Length);
        _bounds = default;
        _residentInstanceBuffer = null;
        _residentInstanceDevice = null;
        _residentNormalFirstInstance = 0;
        _residentNormalInstanceCount = 0;
        _residentFlippedFirstInstance = 0;
        _residentFlippedInstanceCount = 0;
        _residentPrePartitioned = false;
        UseMeshSkinning = false;
        UseMeshBlendShapes = useMeshBlendShapes;
        _preDrawUpload = null;
    }

    internal void ReleasePooledReferences()
    {
        DebugName = null;
        _mesh = null!;
        _material = null!;
        _sharedProperties = null!;
        _instanceData = null!;
        _instanceCount = 0;
        _residentInstanceBuffer = null;
        _residentInstanceDevice = null;
        _preDrawUpload = null;
    }

    /// <param name="mesh">Source mesh whose vertex/index buffers are reused for every instance.</param>
    /// <param name="material">Material applied to all instances.</param>
    /// <param name="instanceData">Per-instance transform/colour data uploaded as the instance buffer.</param>
    /// <param name="sortPosition">World-space origin for depth sorting. Should be a stable position (e.g., particle system transform, terrain chunk center) to avoid flickering.</param>
    /// <param name="layerIndex">Layer index used for culling/render-ordering.</param>
    /// <param name="sharedProperties">Optional shared property block applied to the material; null creates an empty one.</param>
    /// <param name="bounds">Optional explicit world-space AABB for culling; falls back to the mesh bounds when null.</param>
    /// <param name="subMeshIndex">Which submesh to draw (0..mesh.SubMeshCount-1), or -1 for the entire mesh.</param>
    public InstancedMeshRenderable(
        Mesh mesh,
        Material material,
        InstanceData[] instanceData,
        Float3 sortPosition,
        int layerIndex = 0,
        PropertyState? sharedProperties = null,
        AABB? bounds = null,
        int subMeshIndex = -1,
        uint renderingLayerMask = 0xFFu,
        int instanceCount = -1,
        int instanceDataOffset = 0,
        bool staticForShadows = false,
        ulong shadowCasterVersion = 0,
        ShadowCastingMode shadowCastingMode = ShadowCastingMode.On,
        bool receiveShadows = true)
    {
        _mesh = mesh;
        _material = material;
        _instanceData = instanceData;
        _layerIndex = layerIndex;
        _sharedProperties = sharedProperties ?? new PropertyState();
        _sortPosition = sortPosition;
        _subMeshIndex = subMeshIndex;
        _renderingLayerMask = renderingLayerMask;
        _staticForShadows = staticForShadows;
        _shadowCasterVersion = shadowCasterVersion;
        _shadowCastingMode = shadowCastingMode;
        _receiveShadows = receiveShadows;
        _instanceCount = instanceData == null ? 0 : instanceCount < 0
            ? instanceData.Length
            : Maths.Min(instanceCount, instanceData.Length);
        _instanceDataOffset = instanceData == null
            ? 0
            : Maths.Min(Maths.Max(0, instanceDataOffset), instanceData.Length);
        _instanceCount = Maths.Min(_instanceCount, instanceData.Length - _instanceDataOffset);

        // Calculate bounds if not provided
        if (bounds.HasValue)
        {
            _bounds = bounds.Value;
        }
        else if (_instanceCount > 0 && mesh != null)
        {
            // Calculate bounds from all instances
            AABB meshBounds = mesh.bounds;
            Float3 min = new Float3(float.MaxValue);
            Float3 max = new Float3(float.MinValue);

            for (int i = 0; i < _instanceCount; i++)
            {
                InstanceData instance = instanceData[_instanceDataOffset + i];
                AABB instanceBounds = meshBounds.TransformBy((Float4x4)instance.GetMatrix());
                min = new Float3(
                    Maths.Min(min.X, instanceBounds.Min.X),
                    Maths.Min(min.Y, instanceBounds.Min.Y),
                    Maths.Min(min.Z, instanceBounds.Min.Z)
                );
                max = new Float3(
                    Maths.Max(max.X, instanceBounds.Max.X),
                    Maths.Max(max.Y, instanceBounds.Max.Y),
                    Maths.Max(max.Z, instanceBounds.Max.Z)
                );
            }

            _bounds = new AABB(min, max);
        }
        else
        {
            _bounds = new AABB(Float3.Zero, Float3.Zero);
        }
    }

    /// <summary>Updates a component-owned instanced proxy without replacing the proxy object.</summary>
    internal void ResetInstances(
        Mesh mesh,
        Material material,
        InstanceData[] instanceData,
        int instanceCount,
        Float3 sortPosition,
        int layerIndex,
        PropertyState sharedProperties,
        AABB bounds,
        int subMeshIndex,
        uint renderingLayerMask,
        bool useMeshSkinning,
        bool useMeshBlendShapes,
        int instanceDataOffset = 0,
        bool staticForShadows = false,
        ulong shadowCasterVersion = 0,
        ShadowCastingMode shadowCastingMode = ShadowCastingMode.On,
        bool receiveShadows = true,
        RenderableSortKey sortKey = default,
        SpriteMaskInteraction maskInteraction = SpriteMaskInteraction.None)
    {
        _mesh = mesh;
        _material = material;
        _instanceData = instanceData;
        _instanceDataOffset = Maths.Min(Maths.Max(0, instanceDataOffset), instanceData.Length);
        _instanceCount = Maths.Min(Maths.Max(0, instanceCount), instanceData.Length - _instanceDataOffset);
        _sortPosition = sortPosition;
        _layerIndex = layerIndex;
        _sharedProperties = sharedProperties;
        _bounds = bounds;
        _subMeshIndex = subMeshIndex;
        _renderingLayerMask = renderingLayerMask;
        _staticForShadows = staticForShadows;
        _shadowCasterVersion = shadowCasterVersion;
        _shadowCastingMode = shadowCastingMode;
        _receiveShadows = receiveShadows;
        _sortKey = sortKey;
        _maskInteraction = maskInteraction;
        UseMeshSkinning = useMeshSkinning;
        UseMeshBlendShapes = useMeshBlendShapes;
        _preDrawUpload = null;
        ClearResidentInstanceBuffer();
    }

    internal void SetPreDrawUpload(System.Action<CommandBuffer>? preDrawUpload) => _preDrawUpload = preDrawUpload;
    internal void EncodePreDrawUpload(CommandBuffer cmd) => _preDrawUpload?.Invoke(cmd);

    internal GraphicsBuffer? ResidentInstanceBuffer => _residentInstanceBuffer;
    internal RHI.IGraphicsDevice? ResidentInstanceDevice => _residentInstanceDevice;
    internal int ResidentNormalFirstInstance => _residentNormalFirstInstance;
    internal int ResidentNormalInstanceCount => _residentNormalInstanceCount;
    internal int ResidentFlippedFirstInstance => _residentFlippedFirstInstance;
    internal int ResidentFlippedInstanceCount => _residentFlippedInstanceCount;
    internal bool ResidentPrePartitioned => _residentPrePartitioned;

    internal void SetResidentInstanceSlices(
        GraphicsBuffer buffer,
        RHI.IGraphicsDevice? device,
        int normalFirst,
        int normalCount,
        int flippedFirst,
        int flippedCount,
        bool prePartitioned)
    {
        _residentInstanceBuffer = buffer;
        _residentInstanceDevice = device;
        _residentNormalFirstInstance = normalFirst;
        _residentNormalInstanceCount = normalCount;
        _residentFlippedFirstInstance = flippedFirst;
        _residentFlippedInstanceCount = flippedCount;
        _residentPrePartitioned = prePartitioned;
    }

    internal void ClearResidentInstanceBuffer()
    {
        _residentInstanceBuffer = null;
        _residentInstanceDevice = null;
        _residentNormalFirstInstance = 0;
        _residentNormalInstanceCount = 0;
        _residentFlippedFirstInstance = 0;
        _residentFlippedInstanceCount = 0;
        _residentPrePartitioned = false;
    }

    public Material GetMaterial() => _material;
    /// <summary>Opt out when instances use bind-pose geometry without a skin palette.</summary>
    public bool UseMeshSkinning { get; set; } = true;
    /// <summary>Opt out when instance custom data does not describe a morph palette.</summary>
    public bool UseMeshBlendShapes { get; set; } = true;
    public int GetLayer() => _layerIndex;
    public uint GetRenderingLayerMask() => _renderingLayerMask;
    public ShadowCastingMode ShadowCastingMode => _shadowCastingMode;
    public bool ReceiveShadows => _receiveShadows;
    public int GetSubMeshIndex() => _subMeshIndex;
    public bool IsStaticForShadows => _staticForShadows;
    public ulong ShadowCasterVersion => _shadowCasterVersion;
    public RenderableSortKey GetSortKey() => _sortKey;
    public SpriteMaskInteraction MaskInteraction => _maskInteraction;
    public void SetSortKey(RenderableSortKey sortKey) => _sortKey = sortKey;
    public void SetMaskInteraction(SpriteMaskInteraction maskInteraction) => _maskInteraction = maskInteraction;

    /// <summary>Number of valid entries in the backing instance array.
    /// The array may be rented with spare capacity by the render pipeline.</summary>
    public int InstanceCount => _instanceCount;

    /// <summary>Offset of this proxy's valid instances in the shared backing array.</summary>
    public int InstanceDataOffset => _instanceDataOffset;

    /// <summary>Backing storage used by the render pipeline for returning a rented buffer
    /// after command encoding has copied the instance payload.</summary>
    internal InstanceData[] InstanceDataBuffer => _instanceData;

    public Float3 GetPosition()
    {
        // Return the explicit world origin provided by the caller
        return _sortPosition;
    }

    public void GetRenderingData(ViewerData viewer, out PropertyState properties, out Mesh mesh, out Float4x4 model, out InstanceData[]? instanceData)
    {
        properties = _sharedProperties;
        mesh = _mesh;
        model = Float4x4.Identity; // Not used for instanced rendering
        instanceData = _instanceData; // Return instance data for GPU instancing
    }

    public void GetCullingData(out bool isRenderable, out AABB bounds)
    {
        isRenderable = _instanceCount > 0 && _mesh != null && _material != null;
        bounds = _bounds;
    }

    /// <summary>
    /// Creates batched instanced renderables from transform/color/custom arrays.
    /// Automatically splits into batches of maxBatchSize for GPU limits.
    /// </summary>
    public static void CreateBatched(
        List<IRenderable> output,
        Mesh mesh,
        Material material,
        Float4x4[] transforms,
        Float3 sortPosition,
        Float4[]? colors = null,
        Float4[]? customData = null,
        int layer = 0,
        PropertyState? properties = null,
        AABB? bounds = null,
        int maxBatchSize = 1023,
        uint renderingLayerMask = 0xFFu)
    {
        if (mesh == null || material == null || transforms == null || transforms.Length == 0) return;

        int remaining = transforms.Length;
        int offset = 0;

        while (remaining > 0)
        {
            int batchSize = Maths.Min(remaining, maxBatchSize);

            var instanceData = new InstanceData[batchSize];
            for (int i = 0; i < batchSize; i++)
            {
                int idx = offset + i;
                Float4 color = colors != null && idx < colors.Length ? colors[idx] : new Float4(1, 1, 1, 1);
                Float4 custom = customData != null && idx < customData.Length ? customData[idx] : Float4.Zero;
                instanceData[i] = new InstanceData(transforms[idx], color, custom);
            }

            output.Add(new InstancedMeshRenderable(mesh, material, instanceData, sortPosition, layer, properties, bounds,
                renderingLayerMask: renderingLayerMask));

            remaining -= batchSize;
            offset += batchSize;
        }
    }
}
