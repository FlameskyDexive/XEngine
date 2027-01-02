// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Echo;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Runtime.UI;
using XEngine.Scribe;
using XEngine.Vector;
using XEngine.Vector.Geometry;

using ScribeAlign = XEngine.Scribe.TextAlignment;
using TAlignment = XEngine.Runtime.UI.TextAlignment;

namespace XEngine.Runtime;

/// <summary>
/// TMP-style link span over rich text. Character indices refer to Scribe's visible text
/// (tags stripped), matching <see cref="RichStyleSpan"/> ranges.
/// </summary>
public readonly struct TextLinkInfo
{
    public readonly string LinkId;
    public readonly int LinkTextFirstCharacterIndex;
    public readonly int LinkTextLength;

    public TextLinkInfo(string linkId, int firstCharacterIndex, int length)
    {
        LinkId = linkId ?? string.Empty;
        LinkTextFirstCharacterIndex = firstCharacterIndex;
        LinkTextLength = length;
    }

    public string GetLinkID() => LinkId;
}

/// <summary>Minimal TMP-like character info for rich/plain laid-out glyphs.</summary>
public readonly struct TextCharacterInfo
{
    public readonly char Character;
    public readonly int Index;
    public readonly int LineIndex;
    public readonly Float2 BottomLeft;
    public readonly Float2 TopRight;
    public readonly string? LinkId;

    public TextCharacterInfo(char character, int index, int lineIndex, Float2 bottomLeft, Float2 topRight, string? linkId)
    {
        Character = character;
        Index = index;
        LineIndex = lineIndex;
        BottomLeft = bottomLeft;
        TopRight = topRight;
        LinkId = linkId;
    }
}

/// <summary>Subset of TMP textInfo: character + link tables for the current rich layout.</summary>
public sealed class TextInfo
{
    public TextCharacterInfo[] characterInfo = Array.Empty<TextCharacterInfo>();
    public TextLinkInfo[] linkInfo = Array.Empty<TextLinkInfo>();
    public int characterCount;
    public int linkCount;
}

/// <summary>
/// Retained-mode text element. Produces one textured quad per glyph using Scribe's
/// <see cref="FontSystem"/> for shaping/atlas allocation; the resulting mesh is drawn
/// through the standard UI pipeline (the <c>Default/DefaultText</c> shader sampling the
/// shared glyph atlas owned by <see cref="UIFontSystem"/>).
/// </summary>
[AddComponentMenu("UI/Text")]
[ComponentIcon("T")] // Text
public class TextComponent : UIBehaviour, IUILayoutElement, IPointerClickHandler
{
    public TextComponent()
    {
        // Begin the lookup during scene construction. A player without UI
        // text should not read or retain a system font collection.
        if (Application.IsPlaying && !Application.IsHeadless)
            FontAsset.PrepareSystemCjkFallback();
    }

    public override bool IsGraphic => true;

    [SerializeField] private AssetRef<FontAsset> _font;
    public AssetRef<FontAsset> Font
    {
        get => _font;
        set => SetField(ref _font, value, UIDirtyFlags.Vertices | UIDirtyFlags.Material);
    }

    [SerializeField] private AssetRef<FontAsset> _boldFont;
    public AssetRef<FontAsset> BoldFont
    {
        get => _boldFont;
        set => SetField(ref _boldFont, value, UIDirtyFlags.Vertices | UIDirtyFlags.Material);
    }

    [SerializeField] private AssetRef<FontAsset> _italicFont;
    public AssetRef<FontAsset> ItalicFont
    {
        get => _italicFont;
        set => SetField(ref _italicFont, value, UIDirtyFlags.Vertices | UIDirtyFlags.Material);
    }

    [SerializeField] private AssetRef<FontAsset> _boldItalicFont;
    public AssetRef<FontAsset> BoldItalicFont
    {
        get => _boldItalicFont;
        set => SetField(ref _boldItalicFont, value, UIDirtyFlags.Vertices | UIDirtyFlags.Material);
    }

    [SerializeField] private AssetRef<FontAsset> _monoFont;
    public AssetRef<FontAsset> MonoFont
    {
        get => _monoFont;
        set => SetField(ref _monoFont, value, UIDirtyFlags.Vertices | UIDirtyFlags.Material);
    }

    /// <summary>The assigned font, or the engine's embedded default font when none is set.</summary>
    public FontAsset? ResolvedFont => _font.ResWeak ?? _font.Res ?? FontAsset.LoadDefault();

    [SerializeField] private bool _maskable = true;
    /// <summary>When false, this text opts out of parent RectMask and Stencil Mask clipping.</summary>
    public bool Maskable
    {
        get => _maskable;
        set => SetField(ref _maskable, value, UIDirtyFlags.Hierarchy | UIDirtyFlags.Clip);
    }

    public override bool IsMaskable => _maskable;

    [SerializeField] private Color _textColor = Color.White;
    public Color TextColor
    {
        get => _textColor;
        set
        {
            UIDirtyFlags flags = (!_richText && !HasActiveMeshModifiers())
                ? UIDirtyFlags.Material
                : UIDirtyFlags.Vertices;
            SetField(ref _textColor, value, flags);
        }
    }

    [SerializeField] private string _text = string.Empty;
    public string Text
    {
        get => _text;
        set => SetField(ref _text, value ?? string.Empty, UIDirtyFlags.Vertices | UIDirtyFlags.Layout);
    }

    [SerializeField] private bool _rightToLeft;
    /// <summary>When true, lays out lines with right-to-left base direction (keeping embedded digits and English runs LTR).</summary>
    public bool RightToLeft
    {
        get => _rightToLeft;
        set => SetField(ref _rightToLeft, value, UIDirtyFlags.Vertices | UIDirtyFlags.Layout);
    }

    [SerializeField] private TAlignment _alignment = TAlignment.CenterMiddle;
    public TAlignment Alignment
    {
        get => _alignment;
        set => SetField(ref _alignment, value, UIDirtyFlags.Vertices);
    }

    [SerializeField] private int _size = 20;
    public int Size
    {
        get => _size;
        set => SetField(ref _size, Maths.Max(1, value), UIDirtyFlags.Vertices | UIDirtyFlags.Layout);
    }

    [SerializeField] private float _lineSpacing = 1.0f;
    /// <summary>Multiplier on the distance between lines. Has no effect on a single line.</summary>
    public float LineSpacing
    {
        get => _lineSpacing;
        set => SetField(ref _lineSpacing, Maths.Max(0.1f, value), UIDirtyFlags.Vertices | UIDirtyFlags.Layout);
    }

    [SerializeField] private float _characterSpacing;
    /// <summary>Additional horizontal spacing in design pixels between consecutive glyphs.</summary>
    public float CharacterSpacing
    {
        get => _characterSpacing;
        set => SetField(ref _characterSpacing, value, UIDirtyFlags.Vertices | UIDirtyFlags.Layout);
    }

    [SerializeField] private float _wordSpacing;
    /// <summary>Additional horizontal spacing in design pixels added to word spaces.</summary>
    public float WordSpacing
    {
        get => _wordSpacing;
        set => SetField(ref _wordSpacing, value, UIDirtyFlags.Vertices | UIDirtyFlags.Layout);
    }

    [SerializeField] private HorizontalWrapMode _horizontalOverflow = HorizontalWrapMode.Wrap;
    public HorizontalWrapMode HorizontalOverflow
    {
        get => _horizontalOverflow;
        set => SetField(ref _horizontalOverflow, value, UIDirtyFlags.Vertices | UIDirtyFlags.Layout);
    }

    [SerializeField] private VerticalWrapMode _verticalOverflow = VerticalWrapMode.Truncate;
    public VerticalWrapMode VerticalOverflow
    {
        get => _verticalOverflow;
        set => SetField(ref _verticalOverflow, value, UIDirtyFlags.Vertices | UIDirtyFlags.Layout);
    }

    [SerializeField] private bool _bestFit;
    public bool BestFit
    {
        get => _bestFit;
        set => SetField(ref _bestFit, value, UIDirtyFlags.Vertices | UIDirtyFlags.Layout);
    }

    [SerializeField] private int _bestFitMinSize = 10;
    public int BestFitMinSize
    {
        get => _bestFitMinSize;
        set => SetField(ref _bestFitMinSize, Maths.Max(1, value), UIDirtyFlags.Vertices | UIDirtyFlags.Layout);
    }

    [SerializeField] private int _bestFitMaxSize = 40;
    public int BestFitMaxSize
    {
        get => _bestFitMaxSize;
        set => SetField(ref _bestFitMaxSize, Maths.Max(1, value), UIDirtyFlags.Vertices | UIDirtyFlags.Layout);
    }

    /// <summary>Resolution the glyph SDF is rasterized at (see <see cref="FontQuality"/>). Higher
    /// quality keeps large text crisp at the cost of atlas space; the default is fine for body text.</summary>
    [SerializeField] private FontQuality _quality = FontQuality.Normal;
    public FontQuality Quality
    {
        get => _quality;
        set => SetField(ref _quality, value, UIDirtyFlags.Vertices | UIDirtyFlags.Material);
    }

    /// <summary>When true, <see cref="Text"/> is parsed for rich-text tags (color, size, bold/italic,
    /// etc.). The assigned <see cref="Font"/> is used for every style variant.</summary>
    [SerializeField] private bool _richText;
    public bool RichTextEnabled
    {
        get => _richText;
        set => SetField(ref _richText, value, UIDirtyFlags.Vertices);
    }

    /// <summary>Sprite table for rich-text <c>&lt;sprite name=...&gt;</c> / <c>&lt;sprite index=...&gt;</c>.</summary>
    [SerializeField] private AssetRef<TextSpriteAsset> _spriteAsset;
    public AssetRef<TextSpriteAsset> SpriteAsset
    {
        get => _spriteAsset;
        set => SetField(ref _spriteAsset, value, UIDirtyFlags.Vertices | UIDirtyFlags.Material);
    }

    // ---- Material override ----
    [SerializeField] private AssetRef<Material> _material;
    public AssetRef<Material> Material
    {
        get => _material;
        set => SetField(ref _material, value, UIDirtyFlags.Material);
    }

    public override Material? GetMaterial()
    {
        Material mat;
        if (!_material.IsExplicitNull)
        {
            if (_material.Res is not { } resolved) return null;
            mat = resolved;
        }
        else
        {
            bool worldSpace = GetCanvas()?.UseWorldSpace == true;
            bool isBitmap = ResolvedFont?.IsBitmapFont == true;
            mat = isBitmap
                ? (worldSpace ? GameCanvas.SharedUIWorldMaterial : GameCanvas.SharedUIMaterial)
                : (worldSpace ? GameCanvas.SharedTextWorldMaterial : GameCanvas.SharedTextMaterial);
        }

        if (GameObject != null)
        {
            foreach (MonoBehaviour comp in GameObject.GetComponents<MonoBehaviour>())
            {
                if (comp is IUIMaterialModifierHost mod && comp.EnabledInHierarchy)
                    mat = mod.GetModifiedUIMaterial(mat) ?? mat;
            }
        }
        return mat;
    }

    public override Material? GetSecondaryMaterial()
    {
        if (_spriteAtlasTexture == null) return null;
        return GetCanvas()?.UseWorldSpace == true
            ? GameCanvas.SharedUIWorldMaterial
            : GameCanvas.SharedUIMaterial;
    }

    public override void PopulateSecondaryProperties(PropertyState p, in UIContext context)
    {
        Texture2D atlas = _spriteAtlasTexture ?? Texture2D.LoadDefault(DefaultTexture.White);
        p.SetTexture("_MainTex", atlas);
        p.SetColor("_MainColor", new Color(1f, 1f, 1f, context.Alpha));
        p.SetVector("_Tiling", new Float2(1, 1));
        p.SetVector("_Offset", Float2.Zero);
    }

    public override void GenerateSecondaryMesh(UIMeshBuilder builder, in UIContext context)
    {
        _spriteAtlasTexture = null;
        if (!_richText || _richLayout == null) return;

        Texture2D? atlas = null;
        Float2 pivot = GameObject.RectTransform?.Pivot ?? new Float2(0.5f, 0.5f);
        float w = GameObject.RectTransform?.ComputedRect.Size.X ?? 0f;
        float h = GameObject.RectTransform?.ComputedRect.Size.Y ?? 0f;
        float minX = -pivot.X * w;
        float maxX = (1f - pivot.X) * w;
        float minY = -pivot.Y * h;
        float maxY = (1f - pivot.Y) * h;
        bool clipX = _horizontalOverflow == HorizontalWrapMode.Wrap;
        bool clipY = _verticalOverflow == VerticalWrapMode.Truncate
            || _verticalOverflow == VerticalWrapMode.Ellipsis;

        var glyphs = _richLayout.Glyphs;
        for (int i = 0; i < glyphs.Count; i++)
        {
            RichGlyph g = glyphs[i];
            if (!g.IsSprite || g.SpriteTextureKey is not Texture2D tex) continue;
            if (atlas == null) atlas = tex;
            else if (!ReferenceEquals(atlas, tex)) continue; // v1: single atlas page

            float invScale = 1f / Maths.Max(_richLayoutScale, 0.001f);
            float x0 = _captureOriginX + g.Position.X * invScale;
            float yTopLayout = g.Position.Y * invScale;
            float yBotLayout = (g.Position.Y + g.SpriteSize.Y) * invScale;
            float spriteW = g.SpriteSize.X * invScale;
            float y0 = _captureBaseY - yBotLayout;
            float y1 = _captureBaseY - yTopLayout;
            if (clipX && (x0 > maxX || x0 + spriteW < minX)) continue;
            if (clipY && (y1 < minY || y0 > maxY)) continue;

            // PopulateSecondaryProperties supplies `_MainColor.a = context.Alpha` once; do NOT square alpha here.
            Color tint = new Color(
                g.Color.R / 255f, g.Color.G / 255f, g.Color.B / 255f, g.Color.A / 255f);
            builder.AddQuad(
                new Rect(x0, y0, x0 + spriteW, y1),
                tint,
                g.SpriteUvMin,
                g.SpriteUvMax);
        }

        _spriteAtlasTexture = atlas;
    }

    /// <summary>
    /// Atlas version recorded at the last successful bake. When Scribe grows the atlas
    /// (e.g. a new glyph or pixel-size variant is introduced) all existing AtlasGlyph
    /// UVs are recomputed against the new texture dimensions, so any cached glyph mesh
    /// is now pointing at the wrong region. We catch that in <see cref="Update"/> and
    /// force a rebake.
    /// </summary>
    [SerializeIgnore] private int _lastAtlasVersion = -1;

    // Resolved font instances observed by the last Update() poll. An AssetRef resolves to null
    // while its asset streams in (async loading), so the bake that runs meanwhile falls back to
    // the embedded default font and clears its dirty flag - with a CJK string that shows as
    // blank text, because the fallback has no CJK glyphs. The ref's value (the GUID) never
    // changes again, so no property setter fires when the real font arrives; these fields are
    // how Update() notices the arrival (or a reimport swap) and rebakes.
    [SerializeIgnore] private FontAsset? _seenFont;
    [SerializeIgnore] private FontAsset? _seenBoldFont;
    [SerializeIgnore] private FontAsset? _seenItalicFont;
    [SerializeIgnore] private FontAsset? _seenBoldItalicFont;
    [SerializeIgnore] private FontAsset? _seenMonoFont;
    [SerializeIgnore] private bool _fontSlotsChecked;
    [SerializeIgnore] private bool _hasPendingFontSlot;
    [SerializeIgnore] private bool _bakedWithMaterialTint;

    private bool HasActiveMeshModifiers()
    {
        if (GameObject == null) return false;
        foreach (MonoBehaviour comp in GameObject.GetComponents<MonoBehaviour>())
        {
            if (comp is IUIMeshModifierHost && comp.EnabledInHierarchy)
                return true;
        }
        return false;
    }

    public override void NotifyModifiersChanged()
    {
        MarkDirty(UIDirtyFlags.Vertices | UIDirtyFlags.Material);
    }

    private bool RefreshResolvedFonts()
    {
        if (_fontSlotsChecked && !_hasPendingFontSlot)
            return false;

        FontAsset? f = _font.ResWeak ?? _font.Res;
        FontAsset? b = _boldFont.ResWeak ?? _boldFont.Res;
        FontAsset? i = _italicFont.ResWeak ?? _italicFont.Res;
        FontAsset? bi = _boldItalicFont.ResWeak ?? _boldItalicFont.Res;
        FontAsset? m = _monoFont.ResWeak ?? _monoFont.Res;

        _fontSlotsChecked = true;
        _hasPendingFontSlot =
            (_font.AssetID != Guid.Empty && f == null) ||
            (_boldFont.AssetID != Guid.Empty && b == null) ||
            (_italicFont.AssetID != Guid.Empty && i == null) ||
            (_boldItalicFont.AssetID != Guid.Empty && bi == null) ||
            (_monoFont.AssetID != Guid.Empty && m == null);

        if (ReferenceEquals(f, _seenFont) && ReferenceEquals(b, _seenBoldFont)
            && ReferenceEquals(i, _seenItalicFont) && ReferenceEquals(bi, _seenBoldItalicFont)
            && ReferenceEquals(m, _seenMonoFont))
            return false;
        _seenFont = f;
        _seenBoldFont = b;
        _seenItalicFont = i;
        _seenBoldItalicFont = bi;
        _seenMonoFont = m;
        return true;
    }

    public override void OnDirtyFlagsChanged(UIDirtyFlags flags)
    {
        base.OnDirtyFlagsChanged(flags);
        if ((flags & (UIDirtyFlags.Material | UIDirtyFlags.Vertices)) != 0)
            _fontSlotsChecked = false;
    }

    // Cached rich-text layout. Reused across frames so its animation start-time survives (a fresh
    // layout each rebuild would re-anchor to "now" and freeze animated effects). Rebuilt only when the
    // text or layout-affecting settings change.
    [SerializeIgnore] private RichTextLayout? _richLayout;
    [SerializeIgnore] private int _richSig;
    [SerializeIgnore] private bool _richAnimated;
    [SerializeIgnore] private float _richVerticalOffset;
    [SerializeIgnore] private float _richLayoutScale = 1f;
    [SerializeIgnore] private TextLinkInfo[] _linkInfos = Array.Empty<TextLinkInfo>();
    [SerializeIgnore] private float _captureOriginX;
    [SerializeIgnore] private float _captureBaseY;
    [SerializeIgnore] private Texture2D? _spriteAtlasTexture;
    [SerializeIgnore] private readonly SpriteProviderAdapter _spriteProvider = new();

    /// <summary>Fires when a rich-text link is clicked. Argument is the link id / href.</summary>
    public event Action<string>? OnLinkClicked;

    /// <summary>Rich-text link spans for the current text (empty when rich text is off or there are none).</summary>
    public TextLinkInfo[] linkInfo
    {
        get
        {
            TryEnsureRichLayout();
            return _linkInfos;
        }
    }

    /// <summary>TMP-style textInfo subset (characterInfo + linkInfo) for the current rich layout.</summary>
    public TextInfo textInfo
    {
        get
        {
            TryEnsureRichLayout();
            return BuildTextInfo();
        }
    }

    public override void Update()
    {
        int v = UIFontSystem.Default.System.AtlasVersion;
        if (v != _lastAtlasVersion)
        {
            _lastAtlasVersion = v;
            MarkDirty(UIDirtyFlags.Vertices);
        }

        // Rebake (and relayout: preferred size depends on font metrics) when any font slot's
        // resolved instance changed - typically an async-loaded font streaming in after the
        // first bake used the embedded fallback. Polling .Res also touches the assets, keeping
        // in-use fonts out of the idle eviction sweep.
        if (RefreshResolvedFonts())
            MarkDirty(UIDirtyFlags.Vertices | UIDirtyFlags.Layout | UIDirtyFlags.Material);

        // Animated rich-text effects (wave, shake, rainbow, typewriter, ...) are time-driven, so the
        // mesh has to be rebuilt every frame to advance them.
        if (_richText && _richAnimated)
            MarkDirty(UIDirtyFlags.Vertices);
    }

    // ============================================================
    // Mesh generation
    // ============================================================

    public override void GenerateMesh(UIMeshBuilder builder, in UIContext context)
    {
        FontAsset? font = ResolvedFont;
        if (font is null || string.IsNullOrEmpty(Text)) return;

        var rt = GameObject.RectTransform;
        if (rt is null) return;
        Rect r = rt.ComputedRect;
        if (r.Size.X <= 0 || r.Size.Y <= 0) return;

        bool hasModifiers = HasActiveMeshModifiers();
        bool useMaterialTint = !_richText && !hasModifiers;
        _bakedWithMaterialTint = useMaterialTint;
        Color bakeColor = useMaterialTint ? Color.White : TextColor;

        if (font.IsBitmapFont && font.BitmapData is { } bmp)
        {
            GenerateBitmapMesh(builder, bmp, r, rt.Pivot, bakeColor);
            ApplyMeshModifiers(builder);
            return;
        }

        if (font.FontFile is null) return;

        UIFontSystem fs = UIFontSystem.Default;
        FontFile fontFile = font.FontFile;
        float w = r.Size.X;
        float h = r.Size.Y;
        float pixelSize = ResolvePixelSize(Text, w, h, fontFile);

        Float2 pivot = rt.Pivot;
        float originX = -pivot.X * w;
        float originY = (1f - pivot.Y) * h;

        FontColor color = new FontColor(bakeColor.R, bakeColor.G, bakeColor.B, bakeColor.A);
        FontQuality rasterQuality = ResolveRasterQuality(pixelSize);
        GameCanvas? canvas = GetCanvas();
        bool usePixelGrid = CanUsePixelGrid(canvas, rt, pixelSize, out float pixelScale);
        float layoutScale = usePixelGrid ? pixelScale : 1f;

        bool prevPixelGrid = fs.System.EnablePixelGridRasterization;
        float prevMaxPx = fs.System.MaxPixelGridFontSize;
        fs.System.EnablePixelGridRasterization = usePixelGrid;
        fs.System.MaxPixelGridFontSize = UIFontSystem.PixelGridMaxSize;
        try
        {
            if (_richText)
            {
                float physPixelSize = pixelSize * layoutScale;
                float physMaxWidth = ResolveMaxWidth(w) * layoutScale;
                RichTextLayoutSettings rich = CreateRichSettings(fontFile, physPixelSize, physMaxWidth, bakeColor, rasterQuality, layoutScale);
                int sig = ComputeRichSignature(fontFile, physPixelSize, w, bakeColor, rasterQuality, usePixelGrid, layoutScale);
                if (_richLayout == null || sig != _richSig)
                {
                    if (_richLayout == null) _richLayout = new RichTextLayout(_text, rich);
                    else { _richLayout.SetSource(_text); _richLayout.SetSettings(rich); }
                    _richLayout.Update(fs.System);
                    _richAnimated = _richLayout.Effects.Count > 0;
                    _richSig = sig;
                    _richLayoutScale = layoutScale;
                    RebuildLinkInfos(_richLayout);
                }

                if (_verticalOverflow == VerticalWrapMode.Ellipsis)
                    _richLayout.ApplyEllipsis(h * layoutScale, fs.System);

                float verticalOffset = ComputeVerticalOffset(_alignment, h, _richLayout.Size.Y / layoutScale);
                _richVerticalOffset = verticalOffset;
                _captureOriginX = originX;
                _captureBaseY = originY - verticalOffset;
                BeginClippedCapture(fs, builder, canvas, r, rt.Pivot, originX, originY - verticalOffset, w, h, pixelSize, rasterQuality, usePixelGrid, layoutScale);
                try { _richLayout.Draw(fs.System, fs, Float2.Zero, (double)Time.TimeSinceStartup); }
                finally { fs.EndCapture(); }
            }
            else
            {
                float physPixelSize = pixelSize * layoutScale;
                float physMaxWidth = ResolveMaxWidth(w) * layoutScale;
                TextLayoutSettings settings = CreatePlainSettings(fontFile, physPixelSize, physMaxWidth, rasterQuality, layoutScale);
                TextLayout layout = fs.System.CreateLayout(_text, settings);

                float verticalOffset = ComputeVerticalOffset(_alignment, h, layout.Size.Y / layoutScale);
                BeginClippedCapture(fs, builder, canvas, r, rt.Pivot, originX, originY - verticalOffset, w, h, pixelSize, rasterQuality, usePixelGrid, layoutScale);
                try { fs.System.DrawLayout(layout, Float2.Zero, color); }
                finally { fs.EndCapture(); }
            }
        }
        finally
        {
            fs.System.EnablePixelGridRasterization = prevPixelGrid;
            fs.System.MaxPixelGridFontSize = prevMaxPx;
        }

        ApplyMeshModifiers(builder);
    }

    private void ApplyMeshModifiers(UIMeshBuilder builder)
    {
        if (builder.IsEmpty || GameObject == null) return;
        foreach (MonoBehaviour comp in GameObject.GetComponents<MonoBehaviour>())
        {
            if (comp is IUIMeshModifierHost mod && comp.EnabledInHierarchy)
                mod.ModifyUIMesh(builder);
        }
    }

    private FontQuality ResolveRasterQuality(float pixelSize)
    {
        GameCanvas? canvas = GetCanvas();
        if (canvas == null || canvas.UseWorldSpace)
            return _quality;
        float effectivePx = pixelSize * Maths.Max(canvas.ScaleFactor, 0.001f);
        FontQuality picked = _quality.PickBucket(effectivePx);
        // Never downgrade SDF fallback below Normal (32) unless the author explicitly chose Low;
        // 16px single-channel SDF collapses CJK strokes and Latin counters into blurry blobs.
        if (_quality >= FontQuality.Normal && picked < FontQuality.Normal)
            picked = FontQuality.Normal;
        return picked;
    }

    private bool CanUsePixelGrid(GameCanvas? canvas, RectTransform rt, float pixelSize, out float pixelScale)
    {
        pixelScale = 1f;
        if (canvas == null || canvas.UseWorldSpace)
            return false;

        Material? customMat = _material.Res;
        if (customMat != null)
        {
            string? shaderName = customMat.Shader?.Name;
            if (shaderName != "Default/DefaultText" && shaderName != "Default/DefaultTextWorld")
                return false;
            PropertyState props = customMat._properties;
            if (props.GetFloat("_OutlineWidth") > 0.0001f
                || props.GetFloat("_GlowPower") > 0.0001f
                || props.GetFloat("_UnderlaySoftness") > 0.0001f)
                return false;
            Float2 underOff = props.GetVector2("_UnderlayOffset");
            if (underOff.X * underOff.X + underOff.Y * underOff.Y > 1e-8f)
                return false;
        }

        if (!IsAxisAlignedUnitChain(rt, canvas))
            return false;

        float scale = Maths.Max(canvas.ScaleFactor, 0.001f);
        float effectivePx = pixelSize * scale;
        if (!_richText && (effectivePx < 5f || effectivePx > UIFontSystem.PixelGridMaxSize))
            return false;
        if (_richText && effectivePx < 5f)
            return false;

        pixelScale = scale;
        return true;
    }

    private static bool IsAxisAlignedUnitChain(RectTransform rt, GameCanvas canvas)
    {
        RectTransform? canvasRt = canvas.GameObject.RectTransform;
        GameObject? cur = rt.GameObject;
        while (cur != null)
        {
            RectTransform? curRt = cur.RectTransform;
            if (curRt == null || ReferenceEquals(curRt, canvasRt)) break;
            Quaternion q = curRt.LocalRotation;
            if (Maths.Abs(q.X) > 1e-4f || Maths.Abs(q.Y) > 1e-4f || Maths.Abs(q.Z) > 1e-4f)
                return false;
            Float3 s = curRt.LocalScale;
            if (Maths.Abs(s.X - 1f) > 1e-4f || Maths.Abs(s.Y - 1f) > 1e-4f)
                return false;
            cur = cur.Parent;
        }
        return true;
    }

    private void GenerateBitmapMesh(UIMeshBuilder builder, BitmapFontData bmp, Rect rect, Float2 pivot, Color tint)
    {
        float w = rect.Size.X;
        float h = rect.Size.Y;
        float pixelSize = ResolveBitmapPixelSize(_text, w, h, bmp);
        float scale = pixelSize / Maths.Max(bmp.Size, 1f);
        float invScaleW = 1f / Maths.Max(bmp.ScaleW, 1f);
        float invScaleH = 1f / Maths.Max(bmp.ScaleH, 1f);

        List<(int start, int length, float width)> lines = BuildBitmapLines(_text, bmp, scale, ResolveMaxWidth(w));
        float totalHeight = BitmapLayoutHeight(bmp, scale, lines.Count, out float lineHeight, out float lineAdvance);
        float verticalOffset = ComputeVerticalOffset(_alignment, h, totalHeight);

        float originX = -pivot.X * w;
        float originY = (1f - pivot.Y) * h;
        float minX = -pivot.X * w;
        float maxX = (1f - pivot.X) * w;
        float minY = -pivot.Y * h;
        float maxY = (1f - pivot.Y) * h;
        bool clipX = _horizontalOverflow == HorizontalWrapMode.Wrap;
        bool clipY = _verticalOverflow == VerticalWrapMode.Truncate || _verticalOverflow == VerticalWrapMode.Ellipsis;

        builder.SetUVRect(Float2.Zero, Float2.One);

        for (int lineIdx = 0; lineIdx < lines.Count; lineIdx++)
        {
            (int start, int length, float lineWidth) = lines[lineIdx];
            float lineTop = originY - verticalOffset - lineIdx * lineAdvance;
            float lineBot = lineTop - lineHeight;
            if (clipY && lineBot < minY - 0.5f)
                break;

            float penX = originX;
            if ((_alignment & TAlignment.Right) != 0)
                penX = originX + (w - lineWidth);
            else if ((_alignment & TAlignment.Middle) != 0)
                penX = originX + (w - lineWidth) * 0.5f;

            int prevId = -1;
            for (int c = 0; c < length; c++)
            {
                int ch = _text[start + c];
                if (prevId >= 0)
                    penX += bmp.GetKerning(prevId, ch) * scale;

                if (bmp.TryGetGlyph(ch, out BitmapGlyph g))
                {
                    if (g.Width > 0f && g.Height > 0f)
                    {
                        float gx0 = penX + g.XOffset * scale;
                        float gx1 = gx0 + g.Width * scale;
                        float gyTop = lineTop - g.YOffset * scale;
                        float gyBot = gyTop - g.Height * scale;

                        bool outside = (clipX && (gx0 > maxX || gx1 < minX)) || (clipY && (gyTop < minY || gyBot > maxY));
                        if (!outside)
                        {
                            // Texture2D.LoadFromFile flips images vertically so texture top is v = 1, bottom is v = 0.
                            float u0 = g.X * invScaleW;
                            float u1 = (g.X + g.Width) * invScaleW;
                            float vBot = 1f - (g.Y + g.Height) * invScaleH;
                            float vTop = 1f - g.Y * invScaleH;
                            builder.AddQuad(new Rect(gx0, gyBot, gx1, gyTop), tint, new Float2(u0, vBot), new Float2(u1, vTop));
                        }
                    }

                    penX += g.XAdvance * scale + _characterSpacing;
                    if (ch == ' ') penX += _wordSpacing;
                }
                else if (ch == ' ')
                {
                    penX += pixelSize * 0.33f + _wordSpacing + _characterSpacing;
                }
                prevId = ch;
            }
        }
    }

    private float ResolveBitmapPixelSize(string text, float width, float height, BitmapFontData bmp)
    {
        int requested = Maths.Max(1, _size);
        if (!_bestFit || string.IsNullOrEmpty(text) || width <= 0f || height <= 0f)
            return requested;
        int min = Maths.Max(1, _bestFitMinSize);
        int max = Maths.Max(min, _bestFitMaxSize);
        int lo = min, hi = max, best = min;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            Float2 measured = MeasureBitmapLayout(text, mid, ResolveMaxWidth(width), bmp);
            if (measured.X <= width + 0.01f && measured.Y <= height + 0.01f)
            {
                best = mid;
                lo = mid + 1;
            }
            else hi = mid - 1;
        }
        return best;
    }

    private float BitmapLayoutHeight(BitmapFontData bmp, float scale, int lineCount,
        out float lineHeight, out float lineAdvance)
    {
        // BMFont has no separate descent. Use the nominal size for the row and lineHeight for the advance.
        lineHeight = (bmp.Size > 0f ? bmp.Size : bmp.LineHeight) * scale;
        lineAdvance = Maths.Max(bmp.LineHeight, bmp.Size) * scale * _lineSpacing;
        return lineCount == 0 ? 0f : lineHeight + (lineCount - 1) * lineAdvance;
    }

    private Float2 MeasureBitmapLayout(string text, float pixelSize, float maxWidth, BitmapFontData bmp)
    {
        float scale = pixelSize / Maths.Max(bmp.Size, 1f);
        List<(int start, int length, float width)> lines = BuildBitmapLines(text, bmp, scale, maxWidth);
        float maxW = 0f;
        for (int i = 0; i < lines.Count; i++)
            if (lines[i].width > maxW) maxW = lines[i].width;
        return new Float2(maxW, BitmapLayoutHeight(bmp, scale, lines.Count, out _, out _));
    }

    private List<(int start, int length, float width)> BuildBitmapLines(string text, BitmapFontData bmp, float scale, float maxWidth)
    {
        var lines = new List<(int start, int length, float width)>(4);
        bool wrap = maxWidth > 0f && _horizontalOverflow == HorizontalWrapMode.Wrap;
        int lineStart = 0;
        float lineWidth = 0f;
        int lastSpaceIdx = -1;
        float widthAtLastSpace = 0f;
        int prevId = -1;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\r') continue;
            if (c == '\n')
            {
                lines.Add((lineStart, i - lineStart, lineWidth));
                lineStart = i + 1;
                lineWidth = 0f;
                lastSpaceIdx = -1;
                prevId = -1;
                continue;
            }

            float adv = prevId >= 0 ? bmp.GetKerning(prevId, c) * scale : 0f;
            if (bmp.TryGetGlyph(c, out BitmapGlyph g))
                adv += g.XAdvance * scale + _characterSpacing + (c == ' ' ? _wordSpacing : 0f);
            else if (c == ' ')
                adv += bmp.Size * scale * 0.33f + _wordSpacing + _characterSpacing;

            if (wrap && lineWidth + adv > maxWidth && i > lineStart)
            {
                if (lastSpaceIdx > lineStart)
                {
                    lines.Add((lineStart, lastSpaceIdx - lineStart, widthAtLastSpace));
                    i = lastSpaceIdx;
                    lineStart = lastSpaceIdx + 1;
                }
                else
                {
                    lines.Add((lineStart, i - lineStart, lineWidth));
                    lineStart = i;
                    i--;
                }
                lineWidth = 0f;
                lastSpaceIdx = -1;
                prevId = -1;
                continue;
            }

            if (c == ' ')
            {
                lastSpaceIdx = i;
                widthAtLastSpace = lineWidth;
            }
            lineWidth += adv;
            prevId = c;
        }

        if (lineStart <= text.Length)
            lines.Add((lineStart, text.Length - lineStart, lineWidth));
        return lines;
    }


    public bool IgnoreLayout => false;
    public float MinWidth => 0f;
    public float MinHeight => 0f;
    public float FlexibleWidth => 0f;
    public float FlexibleHeight => 0f;
    public float PreferredWidth => GetPreferredValues().X;
    public float PreferredHeight
    {
        get
        {
            float width = CurrentLayoutWidth();
            return width > 0f ? GetPreferredValues(width, float.PositiveInfinity).Y : GetPreferredValues().Y;
        }
    }

    private float CurrentLayoutWidth()
    {
        RectTransform? rt = GameObject.RectTransform;
        if (rt is null) return 0f;
        float computed = rt.ComputedRect.Size.X;
        return computed > 0f ? computed : rt.SizeDelta.X;
    }

    public Float2 GetPreferredValues() => GetPreferredValues(Text, float.PositiveInfinity, float.PositiveInfinity);

    public Float2 GetPreferredValues(string? text) => GetPreferredValues(text, float.PositiveInfinity, float.PositiveInfinity);

    public Float2 GetPreferredValues(float maxWidth, float maxHeight)
        => GetPreferredValues(Text, maxWidth, maxHeight);

    public Float2 GetPreferredValues(string? text, float maxWidth, float maxHeight)
    {
        FontAsset? resolved = ResolvedFont;
        if (resolved is null || string.IsNullOrEmpty(text)) return Float2.Zero;
        float width = float.IsFinite(maxWidth) ? Maths.Max(0f, maxWidth) : 0f;
        if (resolved.IsBitmapFont && resolved.BitmapData is { } bmp)
        {
            float bmpPx = _bestFit && float.IsFinite(maxWidth) && float.IsFinite(maxHeight)
                ? ResolveBitmapPixelSize(text, maxWidth, maxHeight, bmp)
                : Maths.Max(1, _size);
            return MeasureBitmapLayout(text, bmpPx, width, bmp);
        }
        if (resolved.FontFile is null) return Float2.Zero;
        float pixelSize = _bestFit && float.IsFinite(maxWidth) && float.IsFinite(maxHeight)
            ? ResolvePixelSize(text, maxWidth, maxHeight, resolved.FontFile)
            : Maths.Max(1, _size);
        return MeasureLayout(text, pixelSize, width, resolved.FontFile);
    }

    private TextWrapMode CurrentWrapMode()
        => _horizontalOverflow == HorizontalWrapMode.Wrap ? TextWrapMode.Wrap : TextWrapMode.NoWrap;

    private float ResolveMaxWidth(float rectWidth)
        => _horizontalOverflow == HorizontalWrapMode.Wrap ? rectWidth : 0f;

    private float ResolvePixelSize(string text, float width, float height, FontFile fontFile)
    {
        int requested = Maths.Max(1, _size);
        if (!_bestFit || string.IsNullOrEmpty(text) || width <= 0f || height <= 0f)
            return requested;

        int min = Maths.Max(1, _bestFitMinSize);
        int max = Maths.Max(min, _bestFitMaxSize);
        int lo = min, hi = max, best = min;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            Float2 size = MeasureLayout(text, mid, ResolveMaxWidth(width), fontFile);
            if (size.X <= width + 0.01f && size.Y <= height + 0.01f)
            {
                best = mid;
                lo = mid + 1;
            }
            else hi = mid - 1;
        }
        return best;
    }

    private Float2 MeasureLayout(string text, float pixelSize, float maxWidth, FontFile fontFile)
    {
        if (_richText)
        {
            var layout = new RichTextLayout(text, CreateRichSettings(fontFile, pixelSize, maxWidth, Color.White, _quality));
            layout.Update(UIFontSystem.Default.System);
            return layout.Size;
        }

        TextLayout layoutPlain = UIFontSystem.Default.System.CreateLayout(text, CreatePlainSettings(fontFile, pixelSize, maxWidth));
        return new Float2((float)layoutPlain.Size.X, (float)layoutPlain.Size.Y);
    }

    private RichTextLayoutSettings CreateRichSettings(FontFile fontFile, float pixelSize, float maxWidth, Color tinted, FontQuality rasterQuality, float spacingScale = 1f)
    {
        FontColor color = new FontColor(tinted.R, tinted.G, tinted.B, tinted.A);
        return new RichTextLayoutSettings
        {
            RegularFont = fontFile,
            BoldFont = ResolveStyleFont(_boldFont, fontFile),
            ItalicFont = ResolveStyleFont(_italicFont, fontFile),
            BoldItalicFont = ResolveStyleFont(_boldItalicFont, fontFile),
            MonoFont = ResolveStyleFont(_monoFont, fontFile),
            PixelSize = pixelSize,
            Quality = rasterQuality,
            MaxWidth = maxWidth,
            WrapMode = CurrentWrapMode(),
            Alignment = ToScribeAlignment(_alignment),
            DefaultColor = color,
            LineHeight = _lineSpacing,
            LetterSpacing = _characterSpacing * spacingScale,
            WordSpacing = _wordSpacing * spacingScale,
            SpriteProvider = BindSpriteProvider(),
        };
    }

    private static FontFile ResolveStyleFont(AssetRef<FontAsset> slot, FontFile fallback)
        => slot.Res?.FontFile ?? fallback;

    private int ComputeRichSignature(FontFile fontFile, float pixelSize, float w, Color tinted, FontQuality rasterQuality, bool usePixelGrid = false, float layoutScale = 1f)
        => HashCode.Combine(_text, pixelSize, (int)rasterQuality, w,
            HashCode.Combine(usePixelGrid, layoutScale, _lineSpacing, _characterSpacing, _wordSpacing),
            HashCode.Combine((int)_alignment, (int)_horizontalOverflow, (int)_verticalOverflow, _bestFit, tinted, _rightToLeft),
            HashCode.Combine(
                System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(fontFile),
                System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(ResolveStyleFont(_boldFont, fontFile)),
                System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(ResolveStyleFont(_italicFont, fontFile)),
                System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(ResolveStyleFont(_boldItalicFont, fontFile)),
                System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(ResolveStyleFont(_monoFont, fontFile))));

    private IRichSpriteProvider? BindSpriteProvider()
    {
        TextSpriteAsset? asset = _spriteAsset.Res;
        if (asset == null) return null;
        _spriteProvider.Asset = asset;
        return _spriteProvider;
    }

    private sealed class SpriteProviderAdapter : IRichSpriteProvider
    {
        public TextSpriteAsset? Asset;
        public bool TryGetMetrics(in RichInlineSprite sprite, float pixelSize, out RichSpriteMetrics metrics)
        {
            metrics = default;
            return Asset != null && Asset.TryGetMetrics(sprite, pixelSize, out metrics);
        }
    }

    private TextLayoutSettings CreatePlainSettings(FontFile fontFile, float pixelSize, float maxWidth, FontQuality? qualityOverride = null, float spacingScale = 1f)
        => new TextLayoutSettings
        {
            Font          = fontFile,
            PixelSize     = pixelSize,
            Quality       = qualityOverride ?? _quality,
            Alignment     = ToScribeAlignment(_alignment),
            MaxWidth      = maxWidth,
            WrapMode      = CurrentWrapMode(),
            LineHeight    = _lineSpacing,
            TabSize       = 4,
            LetterSpacing = _characterSpacing * spacingScale,
            WordSpacing   = _wordSpacing * spacingScale,
            RightToLeft   = _rightToLeft,
        };

    private void BeginClippedCapture(UIFontSystem fs, UIMeshBuilder builder, GameCanvas? canvas, Rect computedRect, Float2 pivot,
        float originX, float baseY, float width, float height, float pixelSize, FontQuality rasterQuality, bool usePixelGrid, float layoutScale)
    {
        // Glyph quad extends past its ink by the distance-field margin (transparent pixels).
        // Expand the cull rect by that margin so an edge glyph is not dropped for its padding
        // alone - the capture culls whole triangles, so without this the first character of a
        // left-aligned line ("Account" -> "ccount") or a full-height CJK glyph disappears. Real
        // overflow (a wrapped-away column, a truncated line) sits at least a glyph beyond the
        // rect and is still culled. Rich text can scale glyphs above pixelSize via <size> tags;
        // the base-size margin is the accepted approximation there. The margin must follow the
        // raster bucket actually used (margin em-fraction = padPx / rasterEm), not the authored
        // quality, or glyphs baked at a coarser bucket get over-culled.
        float quality = (int)rasterQuality > 0 ? (int)rasterQuality : (int)FontQuality.Normal;
        float pad = (fs.System.DistanceRange * 0.5f + 1f) * pixelSize / quality;
        float minX = -pivot.X * width - pad;
        float maxX = (1f - pivot.X) * width + pad;
        float minY = -pivot.Y * height - pad;
        float maxY = (1f - pivot.Y) * height + pad;
        bool clipX = _horizontalOverflow == HorizontalWrapMode.Wrap;
        bool clipY = _verticalOverflow == VerticalWrapMode.Truncate
            || _verticalOverflow == VerticalWrapMode.Ellipsis;
        if (usePixelGrid && canvas != null)
        {
            // Snap the layout origin into physical pixels while compensating for the element's
            // pivot offset so (effectivePivot + localVertex) * layoutScale lands on exact integer
            // physical pixels regardless of ScaleFactor or fractional RectTransform positions.
            float pivotX = computedRect.Min.X + pivot.X * width;
            float pivotY = computedRect.Min.Y + pivot.Y * height;
            float effectivePivotX = canvas.PixelPerfectActive ? CanvasPixelSnap.Snap(pivotX, layoutScale) : pivotX;
            float effectivePivotY = canvas.PixelPerfectActive ? CanvasPixelSnap.Snap(pivotY, layoutScale) : pivotY;
            float snappedOriginPhysX = MathF.Round((effectivePivotX + originX) * layoutScale);
            float snappedBasePhysY = MathF.Round((effectivePivotY + baseY) * layoutScale);
            fs.BeginCapture(builder, snappedOriginPhysX, snappedBasePhysY, 1f / layoutScale,
                minX, maxX, minY, maxY, clipX, clipY, -effectivePivotX, -effectivePivotY);
        }
        else
        {
            fs.BeginCapture(builder, originX, baseY, 1f, minX, maxX, minY, maxY, clipX, clipY);
        }
    }

    /// <summary>
    /// Measures the width, in design pixels, of <paramref name="s"/> laid out on a single line with this
    /// component's current font, size and quality. Input fields use this to place the caret and selection
    /// box relative to the text. Returns 0 for empty text or when no font is available.
    /// </summary>
    public float MeasureWidth(string? s)
    {
        FontAsset? font = ResolvedFont;
        if (font is null || string.IsNullOrEmpty(s)) return 0f;
        if (font.IsBitmapFont && font.BitmapData is { } bmp)
            return MeasureBitmapLayout(s, Maths.Max(1, _size), 0f, bmp).X;
        if (font.FontFile is null) return 0f;

        TextLayoutSettings settings = new TextLayoutSettings
        {
            Font          = font.FontFile,
            PixelSize     = Maths.Max(1, _size),
            Quality       = _quality,
            Alignment     = ScribeAlign.Left,
            MaxWidth      = float.MaxValue,
            WrapMode      = TextWrapMode.NoWrap,
            LineHeight    = _lineSpacing,
            TabSize       = 4,
            LetterSpacing = _characterSpacing,
            WordSpacing   = _wordSpacing,
        };
        TextLayout layout = UIFontSystem.Default.System.CreateLayout(s, settings);
        return (float)layout.Size.X;
    }

    public override void PopulateProperties(PropertyState p, in UIContext context)
    {
        FontAsset? font = ResolvedFont;
        Texture2D atlas = font is { IsBitmapFont: true }
            ? (font.GetBitmapPage(0) ?? Texture2D.LoadDefault(DefaultTexture.White))
            : (UIFontSystem.Default.Atlas ?? Texture2D.LoadDefault(DefaultTexture.White));
        p.SetTexture("_MainTex", atlas);
        Color mainColor = _bakedWithMaterialTint
            ? new Color(_textColor.R, _textColor.G, _textColor.B, _textColor.A * context.Alpha)
            : new Color(1f, 1f, 1f, context.Alpha);
        p.SetColor("_MainColor", mainColor);
        p.SetVector("_Tiling", new Float2(1, 1));
        p.SetVector("_Offset", Float2.Zero);
    }

    // ============================================================
    // Rich-text link hit testing (TMP-style)
    // ============================================================

    /// <summary>Returns the link href under <paramref name="designPosition"/>, or null.</summary>
    public string? HitLink(Float2 designPosition)
    {
        if (!TryMapDesignToLayoutLocal(designPosition, out Float2 local) || _richLayout == null)
            return null;
        return _richLayout.HitLink(local);
    }

    /// <summary>
    /// Returns the index into <see cref="linkInfo"/> for the link under
    /// <paramref name="designPosition"/>, or -1 when none.
    /// </summary>
    public int FindIntersectingLink(Float2 designPosition)
    {
        if (!TryMapDesignToLayoutLocal(designPosition, out Float2 local) || _richLayout == null)
            return -1;

        int glyphIndex = _richLayout.HitGlyph(local);
        if (glyphIndex < 0) return -1;

        int charIndex = _richLayout.Glyphs[glyphIndex].CharIndex;
        TextLinkInfo[] links = _linkInfos;
        for (int i = 0; i < links.Length; i++)
        {
            int start = links[i].LinkTextFirstCharacterIndex;
            int end = start + links[i].LinkTextLength;
            if (charIndex >= start && charIndex < end)
                return i;
        }
        return -1;
    }

    public void OnPointerClick(PointerEventData e)
    {
        if (e.Button != MouseButton.Left || !_richText) return;

        int index = FindIntersectingLink(e.DesignPosition);
        if (index < 0) return;

        string id = _linkInfos[index].GetLinkID();
        try { OnLinkClicked?.Invoke(id); }
        catch (Exception ex)
        {
            Debug.LogError($"[TextComponent] OnLinkClicked handler on '{Name}' threw: {ex.Message}\n{ex.StackTrace}");
        }
        e.Use();
    }

    private bool TryEnsureRichLayout()
    {
        if (!_richText) { _linkInfos = Array.Empty<TextLinkInfo>(); return false; }

        FontAsset? font = ResolvedFont;
        if (font is null || font.FontFile is null || string.IsNullOrEmpty(_text))
        {
            _linkInfos = Array.Empty<TextLinkInfo>();
            return false;
        }

        RectTransform? rt = GameObject.RectTransform;
        if (rt is null) return false;

        Rect r = rt.ComputedRect;
        float w = Maths.Max(0f, r.Size.X);
        float h = Maths.Max(0f, r.Size.Y);
        UIFontSystem fs = UIFontSystem.Default;
        FontFile fontFile = font.FontFile;
        float pixelSize = w > 0f && h > 0f
            ? ResolvePixelSize(_text, w, h, fontFile)
            : Maths.Max(1, _size);
        Color tinted = TextColor;
        FontQuality rasterQuality = ResolveRasterQuality(pixelSize);
        GameCanvas? canvas = GetCanvas();
        bool usePixelGrid = CanUsePixelGrid(canvas, rt, pixelSize, out float pixelScale);
        float layoutScale = usePixelGrid ? pixelScale : 1f;
        float physPixelSize = pixelSize * layoutScale;
        float physMaxWidth = ResolveMaxWidth(w) * layoutScale;

        RichTextLayoutSettings rich = CreateRichSettings(fontFile, physPixelSize, physMaxWidth, tinted, rasterQuality, layoutScale);
        int sig = ComputeRichSignature(fontFile, physPixelSize, w, tinted, rasterQuality, usePixelGrid, layoutScale);
        if (_richLayout == null || sig != _richSig)
        {
            bool prevPixelGrid = fs.System.EnablePixelGridRasterization;
            float prevMaxPx = fs.System.MaxPixelGridFontSize;
            fs.System.EnablePixelGridRasterization = usePixelGrid;
            fs.System.MaxPixelGridFontSize = UIFontSystem.PixelGridMaxSize;
            try
            {
                if (_richLayout == null) _richLayout = new RichTextLayout(_text, rich);
                else { _richLayout.SetSource(_text); _richLayout.SetSettings(rich); }
                _richLayout.Update(fs.System);
            }
            finally
            {
                fs.System.EnablePixelGridRasterization = prevPixelGrid;
                fs.System.MaxPixelGridFontSize = prevMaxPx;
            }
            _richAnimated = _richLayout.Effects.Count > 0;
            _richSig = sig;
            _richLayoutScale = layoutScale;
            RebuildLinkInfos(_richLayout);
        }

        _richVerticalOffset = ComputeVerticalOffset(_alignment, h, _richLayout.Size.Y / layoutScale);
        return true;
    }

    private bool TryMapDesignToLayoutLocal(Float2 designPosition, out Float2 layoutLocal)
    {
        layoutLocal = default;
        if (!TryEnsureRichLayout() || _richLayout == null) return false;

        RectTransform? rt = GameObject.RectTransform;
        if (rt is null) return false;

        Rect r = rt.ComputedRect;
        float h = r.Size.Y;
        Float2 fromBl = designPosition - r.Min;
        // Layout origin is the top-left of the text block (after vertical alignment offset).
        // X grows right from the left edge; Y grows down from the top of the text block.
        layoutLocal = new Float2(fromBl.X * _richLayoutScale, ((h - fromBl.Y) - _richVerticalOffset) * _richLayoutScale);
        return true;
    }

    private void RebuildLinkInfos(RichTextLayout layout)
    {
        var styles = layout.Styles;
        int count = 0;
        for (int i = 0; i < styles.Count; i++)
        {
            if ((styles[i].Flags & RichStyleFlags.Link) != 0 && !string.IsNullOrEmpty(styles[i].LinkHref))
                count++;
        }

        if (count == 0)
        {
            _linkInfos = Array.Empty<TextLinkInfo>();
            return;
        }

        var infos = new TextLinkInfo[count];
        int write = 0;
        for (int i = 0; i < styles.Count; i++)
        {
            RichStyleSpan s = styles[i];
            if ((s.Flags & RichStyleFlags.Link) == 0 || string.IsNullOrEmpty(s.LinkHref)) continue;
            infos[write++] = new TextLinkInfo(s.LinkHref, s.Start, Maths.Max(0, s.End - s.Start));
        }
        _linkInfos = infos;
    }

    private TextInfo BuildTextInfo()
    {
        var info = new TextInfo { linkInfo = _linkInfos, linkCount = _linkInfos.Length };
        if (_richLayout == null)
        {
            info.characterInfo = Array.Empty<TextCharacterInfo>();
            return info;
        }

        float invScale = 1f / Maths.Max(_richLayoutScale, 0.001f);
        var glyphs = _richLayout.Glyphs;
        var chars = new TextCharacterInfo[glyphs.Count];
        for (int i = 0; i < glyphs.Count; i++)
        {
            RichGlyph g = glyphs[i];
            float x0 = g.Position.X * invScale;
            float y0 = g.Position.Y * invScale;
            float x1 = x0 + (g.IsSprite ? g.SpriteSize.X : g.Advance) * invScale;
            float y1 = y0 + (g.IsSprite ? g.SpriteSize.Y : g.PixelSize) * invScale;
            // Layout is +Y down; expose bottom-left / top-right in that space for TMP-like queries.
            chars[i] = new TextCharacterInfo(g.Character, g.CharIndex, g.LineIndex,
                new Float2(x0, y1), new Float2(x1, y0), g.LinkHref);
        }
        info.characterInfo = chars;
        info.characterCount = chars.Length;
        return info;
    }

    // ============================================================
    // Alignment helpers
    // ============================================================

    // TAlignment is a [Flags] enum with one bit per axis position, so both helpers test the
    // individual axis flags rather than switching on the nine named combinations - that way
    // every combination (including TopCenter / TopRight) resolves correctly.

    private static ScribeAlign ToScribeAlignment(TAlignment a)
    {
        if ((a & TAlignment.Right)  != 0) return ScribeAlign.Right;
        if ((a & TAlignment.Middle) != 0) return ScribeAlign.Center;
        return ScribeAlign.Left;
    }

    private static float ComputeVerticalOffset(TAlignment a, float boxHeight, float layoutHeight)
    {
        if ((a & TAlignment.Bottom) != 0) return Maths.Max(0f, boxHeight - layoutHeight);
        if ((a & TAlignment.Center) != 0) return Maths.Max(0f, (boxHeight - layoutHeight) * 0.5f);
        return 0f; // Top (default)
    }
}
