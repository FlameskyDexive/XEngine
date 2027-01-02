// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Echo;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>
/// Draws a <see cref="Sprite"/> in world space on the XY plane. <see cref="SpriteDrawMode.Simple"/>
/// uses the sprite's own geometry (tight mesh when present). Sliced and Tiled generate quads from
/// <see cref="Size"/> and the sprite border.
/// </summary>
[AddComponentMenu("Rendering/Sprite Renderer")]
[ComponentIcon("")] // Image
[GenerateSerializer]
public partial class SpriteRenderer : MonoBehaviour
{
    public AssetRef<Sprite> Sprite;

    // An inspector may submit one frame per editor repaint. Expire automatically if the
    // inspector closes or changes selection. Never touch the serialized Sprite reference.
    [NonSerialized] private long _previewUntil = -1;
    [NonSerialized] private AssetRef<Sprite> _preview;

    public void PreviewSprite(AssetRef<Sprite> frame)
    {
        if (Application.IsPlaying) return;
        _preview = frame;
        _previewUntil = Time.FrameCount + 1;
    }

    public void ClearSpritePreview()
    {
        _previewUntil = -1;
        _preview = default;
    }

    public Sprite? DisplayedSprite
    {
        get
        {
            if (_previewUntil >= 0)
            {
                if (!Application.IsPlaying && Time.FrameCount <= _previewUntil) return _preview.Res;
                ClearSpritePreview();
            }
            return Sprite.Res;
        }
    }

    internal Sprite? RenderSprite => DrawMode == SpriteDrawMode.Simple && Material.IsExplicitNull && !HasPropertyBlock()
        ? SpriteAtlas.GetRenderSprite(DisplayedSprite, Skin == null && Size.X <= 0 && Size.Y <= 0 && !FlipX && !FlipY)
        : DisplayedSprite;

    /// <summary>Tint multiplied into the sprite. Baked into vertex color.</summary>
    public Color Color = Color.White;

    /// <summary>Simple keeps native/tight geometry. Sliced and Tiled use <see cref="Size"/>.</summary>
    public SpriteDrawMode DrawMode = SpriteDrawMode.Simple;

    /// <summary>Explicit draw size in world units. (0,0) means the sprite's native size.</summary>
    public Float2 Size;

    public bool FlipX;
    public bool FlipY;

    /// <summary>Optional material override. Defaults to the built-in unlit alpha-blended sprite material.</summary>
    public AssetRef<Material> Material;

    /// <summary>Named sorting bucket ID. Combined with <see cref="SortingOrder"/> for transparent ordering.</summary>
    public int SortingLayer;

    /// <summary>Higher values render in front of lower ones within the same <see cref="SortingLayer"/>.</summary>
    public int SortingOrder;

    /// <summary>Named sorting layer convenience accessor backed by <see cref="SortingLayer"/>.</summary>
    public string SortingLayerName
    {
        get => Rendering.SortingLayer.IDToName(SortingLayer);
        set => SortingLayer = Rendering.SortingLayer.NameToID(value);
    }

    /// <summary>Controls how this sprite interacts with active <see cref="SpriteMask"/> stencil regions.</summary>
    public SpriteMaskInteraction MaskInteraction = SpriteMaskInteraction.None;

    /// <summary>Which rendering layers this renderer belongs to. Independent of <see cref="GameObject.LayerIndex"/>.</summary>
    public RenderingLayerMask RenderingLayers = RenderingLayerMask.Everything;

    [System.NonSerialized] private Mesh? _mesh;
    [System.NonSerialized] private MeshRenderable? _meshRenderable;
    [System.NonSerialized] private PropertyState? _props;
    [System.NonSerialized] private PropertyState? _propertyBlock;

    /// <summary>Assigns a per-renderer <see cref="MaterialPropertyBlock"/> snapshot. Pass null or an empty block to clear.</summary>
    public void SetPropertyBlock(MaterialPropertyBlock? properties)
    {
        _propertyBlock = properties == null || properties.IsEmpty
            ? null
            : MaterialPropertyBlock.CloneDeep(properties.State);
    }

    /// <summary>Copies the current renderer-level property block into <paramref name="properties"/>.</summary>
    public void GetPropertyBlock(MaterialPropertyBlock properties)
    {
        ArgumentNullException.ThrowIfNull(properties);
        properties.CopyFrom(_propertyBlock);
    }

    /// <summary>True when a non-empty <see cref="MaterialPropertyBlock"/> is active on this sprite renderer.</summary>
    public bool HasPropertyBlock() => _propertyBlock != null && !_propertyBlock.IsEmpty;

    internal PropertyState GetOrCreatePropertyBlockState() => _propertyBlock ??= new PropertyState();

    internal Float2 GetDrawSize(Sprite sprite)
    {
        float ppu = sprite.PixelsPerUnit > 0f ? sprite.PixelsPerUnit : 100f;
        return new(Size.X > 0f ? Size.X : sprite.Rect.Width / ppu,
                   Size.Y > 0f ? Size.Y : sprite.Rect.Height / ppu);
    }

    /// <summary>World-space axis-aligned bounding box of this sprite (for ray/overlap checks such as foreground fade).</summary>
    public AABB WorldBounds
    {
        get
        {
            Sprite? sprite = DisplayedSprite;
            if (sprite == null || sprite.Rect.Width <= 0 || sprite.Rect.Height <= 0)
                return new AABB(Transform.Position, Transform.Position);

            if (PreparedSkin is { } skin) return Transform.TransformAABB(skin.LocalBounds);
            Float2 size = GetDrawSize(sprite);
            float w = size.X, h = size.Y;
            Float2 pivot = sprite.Pivot;
            float x0 = -pivot.X * w, y0 = -pivot.Y * h;
            float x1 = (1f - pivot.X) * w, y1 = (1f - pivot.Y) * h;

            Float4x4 world = Transform.LocalToWorldMatrix;
            Float3 a = Float4x4.TransformPoint(new Float3(x0, y0, 0f), world);
            Float3 b = Float4x4.TransformPoint(new Float3(x1, y0, 0f), world);
            Float3 c = Float4x4.TransformPoint(new Float3(x1, y1, 0f), world);
            Float3 d = Float4x4.TransformPoint(new Float3(x0, y1, 0f), world);

            Float3 min = new(
                Maths.Min(Maths.Min(a.X, b.X), Maths.Min(c.X, d.X)),
                Maths.Min(Maths.Min(a.Y, b.Y), Maths.Min(c.Y, d.Y)),
                Maths.Min(Maths.Min(a.Z, b.Z), Maths.Min(c.Z, d.Z)));
            Float3 max = new(
                Maths.Max(Maths.Max(a.X, b.X), Maths.Max(c.X, d.X)),
                Maths.Max(Maths.Max(a.Y, b.Y), Maths.Max(c.Y, d.Y)),
                Maths.Max(Maths.Max(a.Z, b.Z), Maths.Max(c.Z, d.Z)));
            return new AABB(min, max);
        }
    }

    // Snapshot of the inputs the baked mesh was built from, so we only rebuild when something changes.
    [System.NonSerialized] private Sprite? _bakedSprite;
    [System.NonSerialized] private bool _bakedFlipX, _bakedFlipY;
    [System.NonSerialized] private Color _bakedColor;
    [System.NonSerialized] private SpriteDrawMode _bakedDrawMode;
    [System.NonSerialized] private Float2 _bakedSize;

    private static Material? s_defaultMaterial;

    /// <summary>The shared built-in unlit, alpha-blended, tinted sprite material.</summary>
    public static Material DefaultSpriteMaterial =>
        s_defaultMaterial ??= new Material(Shader.LoadDefault(DefaultShader.Sprite));

    private static Material? s_defaultLitMaterial;

    /// <summary>Sprite material that multiplies <c>_LightTexture2D</c> (Renderer2D).</summary>
    public static Material DefaultSpriteLitMaterial =>
        s_defaultLitMaterial ??= new Material(Shader.LoadDefault(DefaultShader.SpriteLit));

    internal static Material ResolveDefaultMaterial()
        => StandardRenderPipeline.ActiveRendererKind == RendererKind.Renderer2D
            ? DefaultSpriteLitMaterial
            : DefaultSpriteMaterial;

    public override void OnRenderCollect(Camera camera, List<IRenderable> renderables, List<IRenderableLight> lights)
    {
        var skin = PreparedSkin;
        if (skin == null && SpriteRendererRegistry.TrySubmit(this, camera))
            return;

        Sprite? sprite = RenderSprite;
        if (sprite == null) return;

        Texture2D? tex = sprite.Texture.Res;
        if (tex == null || tex.Width == 0 || tex.Height == 0) return;
        if (sprite.Rect.Width <= 0 || sprite.Rect.Height <= 0) return;

        if (skin != null) EnsureSkinnedMesh(skin, sprite, tex);
        else
        {
            if (_bakedSkin != null) { _bakedSprite = null; _bakedSkin = null; }
            EnsureMesh(sprite, tex);
        }
        if (_mesh == null) return;

        Material? mat = Material.IsExplicitNull ? ResolveDefaultMaterial() : Material.Res;
        if (mat == null) return;

        _props ??= new PropertyState();
        _props.Clear();
        _props.SetTexture("_MainTex", tex);

        // Bind any secondary maps (e.g. "_NormalMap", "_MaskMap") so custom sprite materials can sample them.
        if (sprite.SecondaryTextures.Count > 0)
        {
            foreach (var key in sprite.SecondaryTextures.Keys)
            {
                _props.SetTexture(key, sprite.SecondaryTextures[key]);
            }
        }

        if (_propertyBlock != null && !_propertyBlock.IsEmpty)
            _props.ApplyOverride(_propertyBlock);

        BindLitMaps(_props, mat);
        RenderableSortKey sortKey = SpriteSorting.ResolveSortKey(this, SortingLayer, SortingOrder);
        Float4x4 world = Transform.LocalToWorldMatrix;

        // Same lifetime as _props. Sliced, tiled and tight sprites retain their draw proxy too.
        if (_meshRenderable == null)
        {
            _meshRenderable = new MeshRenderable(_mesh, mat, world, GameObject.LayerIndex, _props,
                renderingLayerMask: RenderingLayers.Mask, sortKey: sortKey, maskInteraction: MaskInteraction);
            _meshRenderable.SetOwner(GameObject);
        }
        else
        {
            _meshRenderable.Reset(_mesh, mat, world, GameObject.LayerIndex, _props,
                subMeshIndex: -1, staticForShadows: false, shadowCasterVersion: 0,
                renderingLayerMask: RenderingLayers.Mask, sortKey: sortKey, maskInteraction: MaskInteraction);
        }
        renderables.Add(_meshRenderable);
    }

    // Bind only ready maps. A streaming fallback must not turn into a tilted normal
    // or a full-bright white emission. Explicit instance slots override material slots.
    internal static void BindLitMaps(PropertyState props, Material? material)
    {
        if (material?.Shader is not { } shader || shader.GetPassIndex("SpriteLit") < 0) return;
        float Ready(string name) => props.HasTexture(name)
            ? props.GetTexture(name) != null ? 1f : 0f
            : material.IsOverridden(name) && material._properties.GetTexture(name) != null ? 1f : 0f;
        var flags = new Float4(Ready("_NormalMap"), Ready("_EmissionMap"), Ready("_MaskMap"), 0);
        if (flags != Float4.Zero) props.SetVector("_SpriteMaps", flags);
    }

    private void EnsureMesh(Sprite sprite, Texture2D tex)
    {
        if (!NeedsRebuild(sprite)) return;

        bool useGenerated = DrawMode != SpriteDrawMode.Simple || Size.X > 0f || Size.Y > 0f;
        Float3[] verts;
        Float2[] uvs;
        uint[] idx;
        if (useGenerated)
        {
            SpriteGeometry.Build(new SpriteGeometryRequest
            {
                Mode = DrawMode,
                Rect = sprite.Rect,
                TextureWidth = (int)tex.Width,
                TextureHeight = (int)tex.Height,
                Pivot = sprite.Pivot,
                PixelsPerUnit = sprite.PixelsPerUnit,
                Border = sprite.Border,
                Size = Size,
                FlipX = FlipX,
                FlipY = FlipY,
            }, out verts, out Float2[] builtUvs, out ushort[] builtIdx);
            if (verts.Length < 3 || builtIdx.Length < 3)
                return;
            uvs = builtUvs;
            idx = new uint[builtIdx.Length];
            for (int i = 0; i < builtIdx.Length; i++) idx[i] = builtIdx[i];
        }
        else
        {
            Float2[] srcVerts = sprite.Vertices;
            Float2[] srcUV = sprite.UV;
            ushort[] srcIdx = sprite.Indices;
            int n = srcVerts.Length;
            if (n < 3 || srcIdx.Length < 3 || srcUV.Length != n)
                return; // nothing valid to draw; keep the previous mesh (if any)

            float u0 = sprite.Rect.X / (float)tex.Width, u1 = sprite.Rect.MaxX / (float)tex.Width;
            float v0 = sprite.Rect.Y / (float)tex.Height, v1 = sprite.Rect.MaxY / (float)tex.Height;

            verts = new Float3[n];
            uvs = new Float2[n];
            idx = new uint[srcIdx.Length];
            for (int i = 0; i < n; i++)
            {
                verts[i] = new Float3(srcVerts[i].X, srcVerts[i].Y, 0f);
                Float2 uv = srcUV[i];
                if (FlipX) uv.X = u0 + u1 - uv.X;
                if (FlipY) uv.Y = v0 + v1 - uv.Y;
                uvs[i] = uv;
            }
            for (int i = 0; i < srcIdx.Length; i++) idx[i] = srcIdx[i];
        }

        _mesh ??= new Mesh();
        var colors = new Color32[verts.Length];
        var normals = new Float3[verts.Length];
        var tangents = new Float4[verts.Length];
        Color32 tint = (Color32)Color;
        var defaultNormal = new Float3(0f, 0f, -1f);
        var defaultTangent = new Float4(1f, 0f, 0f, 1f);
        for (int i = 0; i < verts.Length; i++)
        {
            colors[i] = tint;
            normals[i] = defaultNormal;
            tangents[i] = defaultTangent;
        }

        _mesh.Vertices = verts;
        _mesh.UV = uvs;
        _mesh.Normals = normals;
        _mesh.Tangents = tangents;
        _mesh.Colors32 = colors;
        _mesh.Indices = idx;
        _mesh.RecalculateBounds();
        _mesh.Upload();

        Snapshot(sprite);
    }

    private bool NeedsRebuild(Sprite sprite) =>
        _mesh == null ||
        !ReferenceEquals(_bakedSprite, sprite) ||
        _bakedFlipX != FlipX || _bakedFlipY != FlipY ||
        !_bakedColor.Equals(Color) ||
        _bakedDrawMode != DrawMode ||
        !_bakedSize.Equals(Size);

    private void Snapshot(Sprite sprite)
    {
        _bakedSprite = sprite;
        _bakedFlipX = FlipX; _bakedFlipY = FlipY;
        _bakedColor = Color;
        _bakedDrawMode = DrawMode;
        _bakedSize = Size;
    }

    public override void DrawGizmosSelected()
    {
        Sprite? sprite = DisplayedSprite;
        if (sprite == null) return;

        Float2 size = GetDrawSize(sprite);
        float w = size.X, h = size.Y;
        Float2 pivot = sprite.Pivot;
        float x0 = -pivot.X * w, y0 = -pivot.Y * h, x1 = (1f - pivot.X) * w, y1 = (1f - pivot.Y) * h;

        // Rect outline, following the GameObject's transform (so rotation/scale are respected).
        Float4x4 world = Transform.LocalToWorldMatrix;
        Float3 a = Float4x4.TransformPoint(new Float3(x0, y0, 0f), world);
        Float3 b = Float4x4.TransformPoint(new Float3(x1, y0, 0f), world);
        Float3 c = Float4x4.TransformPoint(new Float3(x1, y1, 0f), world);
        Float3 d = Float4x4.TransformPoint(new Float3(x0, y1, 0f), world);

        var outline = new Color(0.4f, 1f, 0.55f, 1f);
        Debug.DrawLine(a, b, outline);
        Debug.DrawLine(b, c, outline);
        Debug.DrawLine(c, d, outline);
        Debug.DrawLine(d, a, outline);

        // Pivot cross at the sprite's origin (the GameObject position).
        Float3 p = Transform.Position;
        Float3 right = Transform.Right * 0.08f;
        Float3 up = Transform.Up * 0.08f;
        var pivotColor = new Color(1f, 0.85f, 0.2f, 1f);
        Debug.DrawLine(p - right, p + right, pivotColor);
        Debug.DrawLine(p - up, p + up, pivotColor);
    }

    public override void OnDispose()
    {
        _mesh?.Dispose();
        _mesh = null;
        _meshRenderable = null;
        _props = null;
    }
}
