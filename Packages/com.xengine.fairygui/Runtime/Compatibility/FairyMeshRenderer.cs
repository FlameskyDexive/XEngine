// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Collections.Generic;

using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace FairyGUI;

/// <summary>
/// Lightweight <see cref="MonoBehaviour"/> attached to each <see cref="NGraphics"/> host
/// <see cref="GameObject"/>. Submits the dynamic FairyGUI <see cref="Mesh"/> and
/// <see cref="Material"/> into XEngine's render pipeline via <see cref="OnRenderCollect"/>
/// with exact <see cref="SortingOrder"/> ordering.
/// </summary>
public sealed class FairyMeshRenderer : MonoBehaviour
{
    [System.NonSerialized] public Mesh? Mesh;
    [System.NonSerialized] public Material? SharedMaterial;
    [System.NonSerialized] public int SortingLayer;
    [System.NonSerialized] public int SortingOrder;
    [System.NonSerialized] public bool RendererEnabled = true;
    [System.NonSerialized] public bool IsOverlayManaged;
    [System.NonSerialized] public RenderingLayerMask RenderingLayers = RenderingLayerMask.Everything;

    [System.NonSerialized] private PropertyState? _propertyBlock;
    [System.NonSerialized] private readonly PropertyState _emptyProperties = new();

    public void SetPropertyBlock(MaterialPropertyBlock? properties)
    {
        if (properties == null || properties.IsEmpty)
            _propertyBlock = null;
        else
            _propertyBlock = MaterialPropertyBlock.CloneDeep(properties.State);
    }

    public PropertyState? PropertyBlockState => _propertyBlock;

    public override void OnRenderCollect(Camera camera, List<IRenderable> renderables, List<IRenderableLight> lights)
    {
        if (IsOverlayManaged || !RendererEnabled || Mesh == null || SharedMaterial == null || Mesh.IsDisposed || SharedMaterial.IsDisposed)
            return;

        if (Mesh.VertexCount == 0 || Mesh.IndexCount == 0)
            return;

        Float4x4 world = Transform.LocalToWorldMatrix;
        RenderableSortKey sortKey = new(hasSorting: true, sortingLayerOrder: SortingLayer, sortingOrder: SortingOrder);
        renderables.Add(new MeshRenderable(
            Mesh,
            SharedMaterial,
            world,
            GameObject.LayerIndex,
            _propertyBlock ?? _emptyProperties,
            renderingLayerMask: RenderingLayers.Mask,
            shadowCastingMode: ShadowCastingMode.Off,
            receiveShadows: false,
            sortKey: sortKey));
    }

    public override void OnDispose()
    {
        Mesh = null;
        SharedMaterial = null;
        _propertyBlock = null;
    }
}
