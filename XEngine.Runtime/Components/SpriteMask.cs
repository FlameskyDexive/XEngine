// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>
/// 2D stencil mask component (Unity <c>SpriteMask</c> parity).
/// Writes stencil for fragments where <see cref="Sprite"/> alpha &gt;= <see cref="AlphaCutoff"/>,
/// masking <see cref="SpriteRenderer"/>s and other 2D renderers whose <see cref="SpriteMaskInteraction"/>
/// is <see cref="SpriteMaskInteraction.VisibleInsideMask"/> or <see cref="SpriteMaskInteraction.VisibleOutsideMask"/>.
/// Supports both global masking and custom <c>(BackSortingLayer/Order, FrontSortingLayer/Order]</c> ranges.
/// </summary>
[AddComponentMenu("2D/Sprite Mask")]
[ComponentIcon("\uf21b")]
public sealed class SpriteMask : MonoBehaviour
{
    public AssetRef<Sprite> Sprite;

    /// <summary>Minimum sprite alpha [0, 1] required to write into the stencil buffer.</summary>
    public float AlphaCutoff = 0.2f;

    /// <summary>When true, restricts the mask to renderers in (Back, Front] sorting order range.</summary>
    public bool IsCustomRangeActive = false;

    public int FrontSortingLayer = 0;
    public int FrontSortingOrder = 0;
    public int BackSortingLayer = 0;
    public int BackSortingOrder = 0;

    public string FrontSortingLayerName
    {
        get => SortingLayer.IDToName(FrontSortingLayer);
        set => FrontSortingLayer = SortingLayer.NameToID(value);
    }

    public string BackSortingLayerName
    {
        get => SortingLayer.IDToName(BackSortingLayer);
        set => BackSortingLayer = SortingLayer.NameToID(value);
    }

    private static Material? s_maskMaterial;

    [NonSerialized] private Mesh? _mesh;
    [NonSerialized] private PropertyState? _props;
    [NonSerialized] private SpriteMaskRenderable? _enterRenderable;
    [NonSerialized] private SpriteMaskRenderable? _exitRenderable;
    [NonSerialized] private Sprite? _cachedSprite;
    [NonSerialized] private int _cachedRectX, _cachedRectY, _cachedRectW, _cachedRectH;
    [NonSerialized] private int _cachedTexW, _cachedTexH;
    [NonSerialized] private Float2 _cachedPivot;
    [NonSerialized] private float _cachedPpu;

    internal static Material ResolveMaskMaterial()
    {
        if (s_maskMaterial.IsNotValid())
            s_maskMaterial = new Material(Shader.LoadDefault(DefaultShader.SpriteMask));
        return s_maskMaterial!;
    }

    internal static void DisposeSharedResources()
    {
        s_maskMaterial?.Dispose();
        s_maskMaterial = null;
    }

    public override void OnRenderCollect(Camera camera, List<IRenderable> renderables, List<IRenderableLight> lights)
    {
        Sprite? sprite = Sprite.Res;
        if (sprite == null || sprite.Rect.Width <= 0 || sprite.Rect.Height <= 0)
            return;

        EnsureMesh(sprite);
        if (_mesh == null || _mesh.VertexCount <= 0)
            return;

        _props ??= new PropertyState();
        _props.Clear();
        Texture2D? tex = sprite.Texture.Res;
        if (tex != null)
            _props.SetTexture("_MainTex", tex);
        _props.SetFloat("_AlphaCutoff", Maths.Clamp(AlphaCutoff, 0f, 1f));

        Material mat = ResolveMaskMaterial();
        Float4x4 world = Transform.LocalToWorldMatrix;

        _enterRenderable ??= new SpriteMaskRenderable(isExit: false);

        if (!IsCustomRangeActive)
        {
            // Global mask: runs before all standard 2D sprites.
            var enterKey = RenderableSortKey.From2D(
                sortingLayerOrder: int.MinValue / 2,
                sortingOrder: int.MinValue / 2,
                maskSortBias: -1);
            _enterRenderable.Reset(_mesh, mat, in world, GameObject.LayerIndex, _props, enterKey, GameObject);
            renderables.Add(_enterRenderable);
        }
        else
        {
            int backLayerOrder = SortingLayer.GetLayerValueFromID(BackSortingLayer);
            int frontLayerOrder = SortingLayer.GetLayerValueFromID(FrontSortingLayer);
            // Only emit when range is valid (front >= back).
            if (frontLayerOrder < backLayerOrder || (frontLayerOrder == backLayerOrder && FrontSortingOrder < BackSortingOrder))
                return;

            var enterKey = RenderableSortKey.From2D(
                sortingLayerOrder: backLayerOrder,
                sortingOrder: BackSortingOrder,
                maskSortBias: 1);
            _enterRenderable.Reset(_mesh, mat, in world, GameObject.LayerIndex, _props, enterKey, GameObject);
            renderables.Add(_enterRenderable);

            _exitRenderable ??= new SpriteMaskRenderable(isExit: true);
            var exitKey = RenderableSortKey.From2D(
                sortingLayerOrder: frontLayerOrder,
                sortingOrder: FrontSortingOrder,
                maskSortBias: 2);
            _exitRenderable.Reset(_mesh, mat, in world, GameObject.LayerIndex, _props, exitKey, GameObject);
            renderables.Add(_exitRenderable);
        }
    }

    public override void OnDispose()
    {
        _mesh?.Dispose();
        _mesh = null;
        _cachedSprite = null;
    }

    private void EnsureMesh(Sprite sprite)
    {
        Texture2D? tex = sprite.Texture.Res;
        int texW = tex != null && tex.Width > 0 ? (int)tex.Width : sprite.Rect.MaxX;
        int texH = tex != null && tex.Height > 0 ? (int)tex.Height : sprite.Rect.MaxY;
        if (texW <= 0) texW = sprite.Rect.Width;
        if (texH <= 0) texH = sprite.Rect.Height;

        bool unchanged = _mesh != null
            && ReferenceEquals(_cachedSprite, sprite)
            && _cachedRectX == sprite.Rect.X && _cachedRectY == sprite.Rect.Y
            && _cachedRectW == sprite.Rect.Width && _cachedRectH == sprite.Rect.Height
            && _cachedTexW == texW && _cachedTexH == texH
            && _cachedPivot == sprite.Pivot
            && _cachedPpu == sprite.PixelsPerUnit;
        if (unchanged)
            return;

        var request = new SpriteGeometryRequest
        {
            Mode = SpriteDrawMode.Simple,
            Rect = sprite.Rect,
            TextureWidth = texW,
            TextureHeight = texH,
            Pivot = sprite.Pivot,
            PixelsPerUnit = sprite.PixelsPerUnit,
        };
        SpriteGeometry.Build(request, out Float3[] verts, out Float2[] uvs, out ushort[] indices);

        uint[] idx = new uint[indices.Length];
        for (int i = 0; i < indices.Length; i++)
            idx[i] = indices[i];

        _mesh ??= new Mesh();
        _mesh.Vertices = verts;
        _mesh.UV = uvs;
        _mesh.Indices = idx;
        _mesh.RecalculateBounds();
        _mesh.Upload();

        _cachedSprite = sprite;
        _cachedRectX = sprite.Rect.X;
        _cachedRectY = sprite.Rect.Y;
        _cachedRectW = sprite.Rect.Width;
        _cachedRectH = sprite.Rect.Height;
        _cachedTexW = texW;
        _cachedTexH = texH;
        _cachedPivot = sprite.Pivot;
        _cachedPpu = sprite.PixelsPerUnit;
    }

    private sealed class SpriteMaskRenderable(bool isExit) : IRenderable
    {
        private readonly bool _isExit = isExit;
        private Mesh _mesh = null!;
        private Material _material = null!;
        private Float4x4 _transform;
        private int _layerIndex;
        private PropertyState _properties = null!;
        private RenderableSortKey _sortKey;
        private GameObject? _owner;

        internal void Reset(
            Mesh mesh,
            Material material,
            in Float4x4 transform,
            int layerIndex,
            PropertyState properties,
            RenderableSortKey sortKey,
            GameObject? owner)
        {
            _mesh = mesh;
            _material = material;
            _transform = transform;
            _layerIndex = layerIndex;
            _properties = properties;
            _sortKey = sortKey;
            _owner = owner;
        }

        public Material GetMaterial() => _material;
        public int GetLayer() => _layerIndex;
        public bool UseMeshSkinning => false;
        public bool UseMeshBlendShapes => false;
        public ShadowCastingMode ShadowCastingMode => ShadowCastingMode.Off;
        public bool ReceiveShadows => false;
        public GameObject? GetOwner() => _owner;
        public Float3 GetPosition() => new(_transform[0, 3], _transform[1, 3], _transform[2, 3]);
        public RenderableSortKey GetSortKey() => _sortKey;
        public bool HasRasterStateOverride => true;

        public void ApplyRasterStateOverride(ref RasterizerState state)
        {
            state.ColorMask = RasterizerState.ColorChannels.None;
            state.DepthWrite = false;
            state.CullFace = RasterizerState.PolyFace.None;
            state.StencilEnabled = true;
            state.StencilFunc = RasterizerState.StencilFunction.Always;
            state.StencilRef = 1;
            state.StencilReadMask = 0xFF;
            state.StencilWriteMask = 0xFF;
            state.StencilPassOp = _isExit ? RasterizerState.StencilOp.Decr : RasterizerState.StencilOp.Incr;
            state.StencilFailOp = RasterizerState.StencilOp.Keep;
            state.StencilZFailOp = RasterizerState.StencilOp.Keep;
        }

        public void GetRenderingData(ViewerData viewer, out PropertyState properties, out Mesh mesh, out Float4x4 model, out InstanceData[]? instanceData)
        {
            properties = _properties;
            mesh = _mesh;
            model = _transform;
            instanceData = null;
        }

        public void GetCullingData(out bool isRenderable, out AABB bounds)
        {
            isRenderable = _mesh != null && _mesh.VertexCount > 0;
            bounds = _mesh != null ? _mesh.bounds.TransformBy(_transform) : new AABB(Float3.Zero, Float3.Zero);
        }
    }
}
