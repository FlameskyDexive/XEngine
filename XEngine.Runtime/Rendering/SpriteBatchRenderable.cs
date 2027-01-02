// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Runtime.Rendering;

/// <summary>
/// One GPU-instanced sprite batch: a shared unit quad plus per-instance transforms.
/// Full-rect Simple sprites use this instead of a per-renderer <see cref="MeshRenderable"/>.
/// </summary>
public sealed class SpriteBatchRenderable : IRenderable
{
    private InstanceData[] _instances;
    private int _instanceCount;
    private Float3 _sortPosition;
    private Material? _material;
    private readonly PropertyState _properties;
    private int _layer;
    private uint _renderingLayerMask;
    private AABB _bounds;
    private RenderableSortKey _sortKey;
    private SpriteMaskInteraction _maskInteraction;

    public SpriteBatchRenderable(
        int materialId,
        int atlasId,
        InstanceData[] instances,
        Float3 sortPosition,
        Material? material,
        int layer,
        uint renderingLayerMask,
        PropertyState? properties = null,
        RenderableSortKey sortKey = default,
        SpriteMaskInteraction maskInteraction = SpriteMaskInteraction.None)
    {
        MaterialId = materialId;
        AtlasId = atlasId;
        _instances = instances;
        _instanceCount = instances.Length;
        _sortPosition = sortPosition;
        _material = material;
        _properties = properties ?? new PropertyState();
        _layer = layer;
        _renderingLayerMask = renderingLayerMask;
        _sortKey = sortKey;
        _maskInteraction = maskInteraction;
        _bounds = ComputeBounds(instances, _instanceCount);
    }

    public int MaterialId { get; private set; }
    public int AtlasId { get; private set; }
    public int InstanceCount => _instanceCount;
    internal PropertyState Properties => _properties;

    public Material GetMaterial() => _material!;
    public int GetInstanceCount() => _instanceCount;
    public int GetLayer() => _layer;
    public uint GetRenderingLayerMask() => _renderingLayerMask;
    public ShadowCastingMode ShadowCastingMode => ShadowCastingMode.Off;
    public Float3 GetPosition() => _sortPosition;
    public RenderableSortKey GetSortKey() => _sortKey;
    public SpriteMaskInteraction MaskInteraction => _maskInteraction;

    /// <summary>Rearms a retained sprite batch without replacing its proxy or backing array.</summary>
    internal InstanceData[] Reset(int materialId, int atlasId, int instanceCount,
        Float3 sortPosition, Material? material, int layer, uint renderingLayerMask,
        RenderableSortKey sortKey = default, SpriteMaskInteraction maskInteraction = SpriteMaskInteraction.None)
    {
        MaterialId = materialId;
        AtlasId = atlasId;
        _instanceCount = instanceCount;
        _sortPosition = sortPosition;
        _material = material;
        _layer = layer;
        _renderingLayerMask = renderingLayerMask;
        _sortKey = sortKey;
        _maskInteraction = maskInteraction;
        if (_instances.Length < instanceCount)
            _instances = new InstanceData[Math.Max(instanceCount, _instances.Length * 2)];
        _bounds = new AABB(Float3.Zero, Float3.Zero);
        return _instances;
    }

    internal void RecalculateBounds() => _bounds = ComputeBounds(_instances, _instanceCount);

    internal void ReleaseBindings()
    {
        _properties.Clear();
        _material = null;
        _instanceCount = 0;
    }

    public void GetRenderingData(ViewerData viewer, out PropertyState properties, out Mesh mesh, out Float4x4 model, out InstanceData[]? instanceData)
    {
        properties = _properties;
        mesh = SpriteRendererRegistry.SharedQuad;
        model = Float4x4.Identity;
        instanceData = _instances;
    }

    public void GetCullingData(out bool isRenderable, out AABB bounds)
    {
        isRenderable = _instanceCount > 0;
        bounds = _bounds;
    }

    private static AABB ComputeBounds(InstanceData[] instances, int count)
    {
        if (count == 0)
            return new AABB(Float3.Zero, Float3.Zero);

        Float3 min = new(float.MaxValue);
        Float3 max = new(float.MinValue);
        for (int i = 0; i < count; i++)
        {
            Float4x4 m = instances[i].GetMatrix();
            Float3 center = m.c3.XYZ;
            // Half-extents of the unit quad [-0.5, 0.5] x [-0.5, 0.5] x {0} transformed by m.
            Float3 ex = new Float3(
                MathF.Abs(m.c0.X) * 0.5f + MathF.Abs(m.c1.X) * 0.5f,
                MathF.Abs(m.c0.Y) * 0.5f + MathF.Abs(m.c1.Y) * 0.5f,
                MathF.Abs(m.c0.Z) * 0.5f + MathF.Abs(m.c1.Z) * 0.5f);
            min = new Float3(Maths.Min(min.X, center.X - ex.X), Maths.Min(min.Y, center.Y - ex.Y), Maths.Min(min.Z, center.Z - ex.Z));
            max = new Float3(Maths.Max(max.X, center.X + ex.X), Maths.Max(max.Y, center.Y + ex.Y), Maths.Max(max.Z, center.Z + ex.Z));
        }

        return new AABB(min, max);
    }
}
