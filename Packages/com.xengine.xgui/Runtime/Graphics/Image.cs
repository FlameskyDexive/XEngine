using System;
using XEngine.Echo;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;
using XEngine.Vector.Geometry;

namespace XEngine.Runtime.UI;

/// <summary>Package Image; the existing UIImage remains the serialization compatibility type.</summary>
[AddComponentMenu("UI/Image")]
public class Image : MaskableGraphic, ISelectableSpriteGraphic
{
    [SerializeField] private AssetRef<Sprite> _sprite = new(XguiDefaultResources.ResolveDefaultSpriteGuid());
    [SerializeField] private bool _preserveAspect;
    [SerializeField] private ImageType _type = ImageType.Sliced;
    [SerializeField] private bool _fillCenter = true;
    [SerializeField] private float _pixelsPerUnitMultiplier = 1f;
    [SerializeField] private FillMethod _fillMethod = FillMethod.Radial360;
    [SerializeField] private int _fillOrigin;
    [SerializeField] private float _fillAmount = 1f;
    [SerializeField] private bool _fillClockwise;
    [SerializeField] private float _alphaHitTestMinimumThreshold;

    [SerializeIgnore] private Sprite? _overrideSprite;
    [SerializeIgnore] private Texture2D? _cachedAlphaTex;
    [SerializeIgnore] private byte[]? _cachedAlphaChannel;

    public AssetRef<Sprite> Sprite { get => _sprite; set => SetField(ref _sprite, value, UIDirtyFlags.Vertices | UIDirtyFlags.Material); }

    /// <summary>Runtime non-serialized sprite override (used by Selectable sprite swap &amp; dynamic UI icons).</summary>
    public Sprite? OverrideSprite
    {
        get => _overrideSprite;
        set
        {
            if (ReferenceEquals(_overrideSprite, value)) return;
            _overrideSprite = value;
            MarkDirty(UIDirtyFlags.Vertices | UIDirtyFlags.Material);
        }
    }

    /// <summary>Effective sprite rendered by this Image (<see cref="OverrideSprite"/> ?? <see cref="Sprite"/>).</summary>
    public Sprite? ActiveSprite => _overrideSprite ?? _sprite.ResWeak ?? _sprite.Res;

    public bool PreserveAspect { get => _preserveAspect; set => SetField(ref _preserveAspect, value, UIDirtyFlags.Vertices); }
    public ImageType Type { get => _type; set => SetField(ref _type, value, UIDirtyFlags.Vertices); }
    public bool FillCenter { get => _fillCenter; set => SetField(ref _fillCenter, value, UIDirtyFlags.Vertices); }
    public float PixelsPerUnitMultiplier
    {
        get => _pixelsPerUnitMultiplier;
        set => SetField(ref _pixelsPerUnitMultiplier, Maths.Max(0.0001f, value), UIDirtyFlags.Vertices);
    }
    public FillMethod FillMethod { get => _fillMethod; set => SetField(ref _fillMethod, value, UIDirtyFlags.Vertices); }
    public int FillOrigin { get => _fillOrigin; set => SetField(ref _fillOrigin, value, UIDirtyFlags.Vertices); }
    public float FillAmount { get => _fillAmount; set => SetField(ref _fillAmount, Maths.Clamp(value, 0f, 1f), UIDirtyFlags.Vertices); }
    public bool FillClockwise { get => _fillClockwise; set => SetField(ref _fillClockwise, value, UIDirtyFlags.Vertices); }

    /// <summary>Minimum sprite texture alpha required for a raycast hit to succeed (0 disables alpha hit-testing).</summary>
    public float AlphaHitTestMinimumThreshold
    {
        get => _alphaHitTestMinimumThreshold;
        set => _alphaHitTestMinimumThreshold = Maths.Clamp(value, 0f, 1f);
    }

    /// <summary>Effective pixels-per-unit scale aligning Sprite.PixelsPerUnit with CanvasScaler.ReferencePixelsPerUnit.</summary>
    public float EffectivePixelsPerUnitScale
    {
        get
        {
            Sprite? sprite = ActiveSprite;
            float spritePpu = sprite != null && sprite.PixelsPerUnit > 0f ? sprite.PixelsPerUnit : 100f;
            float refPpu = 100f;
            GameCanvas? canvas = GetCanvas();
            if (canvas != null)
            {
                CanvasScaler? scaler = canvas.GameObject.GetComponent<CanvasScaler>();
                if (scaler != null && scaler.EnabledInHierarchy)
                    refPpu = Maths.Max(scaler.ReferencePixelsPerUnit, 0.001f);
            }
            return (refPpu / spritePpu) * _pixelsPerUnitMultiplier;
        }
    }

    public override void SetNativeSize()
    {
        RectTransform? rt = GameObject.RectTransform;
        if (rt == null) return;
        if (!GraphicNativeSize.TryFromSprite(ActiveSprite, EffectivePixelsPerUnitScale, out Float2 size))
            return;
        GraphicNativeSize.Apply(rt, size);
    }

    public override bool IsRaycastLocationValid(Float2 localDesignPoint)
    {
        if (_alphaHitTestMinimumThreshold <= 0f)
            return true;

        Sprite? sprite = ActiveSprite;
        Texture2D? tex = sprite?.Texture.ResWeak ?? sprite?.Texture.Res;
        RectTransform? rt = GameObject.RectTransform;
        if (sprite == null || tex == null || rt == null || tex.Width == 0 || tex.Height == 0)
            return true;

        Rect r = rt.LocalRect;
        if (r.Size.X <= 0f || r.Size.Y <= 0f) return false;

        float nx = (localDesignPoint.X - r.Min.X) / r.Size.X;
        float ny = (localDesignPoint.Y - r.Min.Y) / r.Size.Y;
        if (nx < 0f || nx > 1f || ny < 0f || ny > 1f)
            return false;

        float u = (sprite.Rect.X + nx * sprite.Rect.Width) / tex.Width;
        float v = (sprite.Rect.Y + ny * sprite.Rect.Height) / tex.Height;
        if (!TrySampleCachedAlpha(tex, u, v, out float alpha))
            return true;

        return alpha >= _alphaHitTestMinimumThreshold;
    }

    private bool TrySampleCachedAlpha(Texture2D tex, float u, float v, out float alpha)
    {
        alpha = 1f;
        if (tex.ImageFormat != TextureImageFormat.Color4b && tex.ImageFormat != TextureImageFormat.Color4bSrgb)
            return false;
        if (Graphics.Device == null || Graphics.Device.Backend == RHI.GraphicsBackend.Null)
            return false;

        if (!ReferenceEquals(_cachedAlphaTex, tex) || _cachedAlphaChannel == null)
        {
            int pixelCount = (int)(tex.Width * tex.Height);
            if (pixelCount <= 0) return false;
            try
            {
                byte[] rgba = new byte[pixelCount * 4];
                tex.GetData<byte>(rgba);
                byte[] alphas = new byte[pixelCount];
                for (int i = 0; i < pixelCount; i++)
                    alphas[i] = rgba[i * 4 + 3];
                _cachedAlphaTex = tex;
                _cachedAlphaChannel = alphas;
            }
            catch
            {
                return false;
            }
        }

        int px = Math.Clamp((int)(u * tex.Width), 0, (int)tex.Width - 1);
        int py = Math.Clamp((int)(v * tex.Height), 0, (int)tex.Height - 1);
        alpha = _cachedAlphaChannel[py * (int)tex.Width + px] / 255f;
        return true;
    }

    protected override void OnPopulateMesh(VertexHelper vertices)
    {
        UIMeshBuilder builder = vertices.Builder;
        UIContext context = PopulateContext;
        RectTransform? rt = GameObject.RectTransform;
        if (rt == null) return;
        Rect rect = new(-rt.Pivot.X * rt.ComputedRect.Size.X, -rt.Pivot.Y * rt.ComputedRect.Size.Y,
            (1f - rt.Pivot.X) * rt.ComputedRect.Size.X, (1f - rt.Pivot.Y) * rt.ComputedRect.Size.Y);
        Color tint = Color.White;
        Sprite? sprite = ActiveSprite;
        if (sprite == null && !_sprite.IsExplicitNull) return;
        Texture2D? texture = sprite?.Texture.Res;
        // Leave geometry empty until atlas UVs can be computed. The canvas retries empty meshes.
        if (sprite != null && !sprite.Texture.IsExplicitNull && texture == null) return;
        if (sprite != null && texture != null && texture.Width > 0 && texture.Height > 0)
        {
            float u0 = sprite.Rect.X / (float)texture.Width;
            float v0 = sprite.Rect.Y / (float)texture.Height;
            builder.SetUVRect(new Float2(u0, v0), new Float2(sprite.Rect.Width / (float)texture.Width, sprite.Rect.Height / (float)texture.Height));
        }
        else builder.SetUVRect(Float2.Zero, Float2.One);

        if (_preserveAspect && sprite != null && Type != ImageType.Sliced)
            rect = FitAspect(rect, sprite.Rect.Width, sprite.Rect.Height);

        float ppuScale = EffectivePixelsPerUnitScale;

        switch (Type)
        {
            case ImageType.Filled:
                builder.AddFilled(rect, tint, FillMethod, FillOrigin, FillAmount, FillClockwise);
                break;
            case ImageType.Tiled:
            {
                if (sprite != null && HasBorder(sprite.Border))
                {
                    Float4 border = sprite.Border * ppuScale;
                    ScaleBordersToFit(ref border, rect.Size);
                    Float4 uvBorders = ComputeUvBorders(sprite);
                    Float2 innerTile = new Float2(
                        Maths.Max((sprite.Rect.Width - sprite.Border.X - sprite.Border.Z) * ppuScale, 1f),
                        Maths.Max((sprite.Rect.Height - sprite.Border.Y - sprite.Border.W) * ppuScale, 1f));
                    builder.AddTiledNineSlice(rect, border, uvBorders, innerTile, tint, _fillCenter);
                }
                else
                {
                    Float2 tileSize = sprite == null
                        ? new Float2(32f, 32f)
                        : new Float2(sprite.Rect.Width * ppuScale, sprite.Rect.Height * ppuScale);
                    builder.AddTiled(rect, tileSize, tint);
                }
                break;
            }
            case ImageType.Sliced when sprite != null && HasBorder(sprite.Border):
            {
                Float4 border = sprite.Border * ppuScale;
                Float4 uvBorders = ComputeUvBorders(sprite);
                builder.AddNineSlice(rect, border, uvBorders, tint, _fillCenter);
                break;
            }
            default:
                builder.AddQuad(rect, tint, Float2.Zero, Float2.One);
                break;
        }
        PublishMesh(builder, context);
    }

    public override void PopulateProperties(PropertyState props, in UIContext context)
    {
        base.PopulateProperties(props, context);
        Sprite? sprite = ActiveSprite;
        if (sprite != null && !sprite.Texture.IsExplicitNull)
            props.SetTexture("_MainTex", sprite.Texture);
        else if (sprite != null || _sprite.IsExplicitNull)
            props.SetTexture("_MainTex", Texture2D.LoadDefault(DefaultTexture.White));
        props.SetVector("_Tiling", new Float2(1f, 1f));
        props.SetVector("_Offset", Float2.Zero);
    }

    private static bool HasBorder(in Float4 b)
        => b.X > 0f || b.Y > 0f || b.Z > 0f || b.W > 0f;

    private static Float4 ComputeUvBorders(Sprite sprite)
    {
        Float4 uvBorders = new(
            sprite.Border.X / Maths.Max(sprite.Rect.Width, 1),
            sprite.Border.Y / Maths.Max(sprite.Rect.Height, 1),
            sprite.Border.Z / Maths.Max(sprite.Rect.Width, 1),
            sprite.Border.W / Maths.Max(sprite.Rect.Height, 1));
        ClampUvBorders(ref uvBorders);
        return uvBorders;
    }

    private static Rect FitAspect(Rect rect, float sourceWidth, float sourceHeight)
    {
        if (sourceWidth <= 0f || sourceHeight <= 0f || rect.Size.X <= 0f || rect.Size.Y <= 0f)
            return rect;

        float sourceAspect = sourceWidth / sourceHeight;
        float width = rect.Size.X;
        float height = rect.Size.Y;
        if (width / height > sourceAspect) width = height * sourceAspect;
        else height = width / sourceAspect;
        float centerX = (rect.Min.X + rect.Max.X) * 0.5f;
        float centerY = (rect.Min.Y + rect.Max.Y) * 0.5f;
        return new Rect(centerX - width * 0.5f, centerY - height * 0.5f,
            centerX + width * 0.5f, centerY + height * 0.5f);
    }

    private static void ScaleBordersToFit(ref Float4 border, Float2 size)
    {
        float scale = 1f;
        float horizontal = border.X + border.Z;
        float vertical = border.Y + border.W;
        if (horizontal > size.X && horizontal > 0f) scale = Maths.Min(scale, size.X / horizontal);
        if (vertical > size.Y && vertical > 0f) scale = Maths.Min(scale, size.Y / vertical);
        if (scale < 1f) border *= scale;
    }

    private static void ClampUvBorders(ref Float4 border)
    {
        float horizontal = border.X + border.Z;
        if (horizontal > 1f)
        {
            border.X /= horizontal;
            border.Z /= horizontal;
        }

        float vertical = border.Y + border.W;
        if (vertical > 1f)
        {
            border.Y /= vertical;
            border.W /= vertical;
        }
    }
}
