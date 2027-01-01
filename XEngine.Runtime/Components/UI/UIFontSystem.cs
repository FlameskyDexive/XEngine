// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Runtime.Resources;
using XEngine.Scribe;
using XEngine.Vector;

namespace XEngine.Runtime.UI;

/// <summary>
/// Owns the Scribe <see cref="FontSystem"/> and its glyph atlas <see cref="Texture2D"/>
/// for the retained-mode UI framework. There is one instance per process - UI text from
/// every <see cref="GameCanvas"/> shares it (matching how most engines treat font
/// atlases).
/// </summary>
/// <remarks>
/// Implements <see cref="IFontRenderer"/>.
///
/// The retained-mode pipeline does NOT call <see cref="DrawQuads"/>; instead,
/// <see cref="TextComponent.GenerateMesh"/> walks <see cref="TextLayout"/> and emits
/// per-glyph quads via <see cref="UIMeshBuilder"/>, sampling the atlas texture in the
/// fragment shader.
///
/// Atlas growth: when Scribe runs out of room it allocates a new (larger) texture via
/// <see cref="CreateTexture"/>. The previous texture is released by Scribe; consumers
/// must re-read <see cref="Atlas"/> every frame and not cache the reference past a
/// possible re-allocation. <see cref="System"/>.<c>AtlasVersion</c> increments on any
/// mutation (new glyph or grow), giving consumers a cheap way to detect staleness.
/// </remarks>
internal sealed class UIFontSystem : IFontRenderer
{
    private static UIFontSystem? s_default;
    private readonly RHI.IGraphicsDevice? _device;
    private bool _fallbackResolved;

    public static UIFontSystem Default
    {
        get
        {
            RHI.IGraphicsDevice? current = Graphics.Device;
            if (s_default == null || (current != null && !ReferenceEquals(s_default._device, current)))
                s_default = new UIFontSystem();
            if (!s_default._fallbackResolved && !FontAsset.SystemCjkFallbackPending)
                s_default.RegisterSystemFallback();
            return s_default;
        }
    }

    /// <summary>Resets the shared SDF glyph atlas after GPU device loss or backend recreation.</summary>
    public static void Reset() => s_default = null;

    /// <summary>Maximum physical pixel size (inclusive) routed to pixel-grid coverage rasterization
    /// for screen-space XGUI <see cref="TextComponent"/> elements. Larger sizes use SDF.</summary>
    internal const float PixelGridMaxSize = 32f;

    /// <summary>The Scribe font system.</summary>
    public FontSystem System { get; }

    /// <summary>The current glyph atlas texture. May be replaced when the atlas grows;
    /// always read this freshly through <see cref="System"/>.</summary>
    public Texture2D Atlas => (Texture2D)System.Texture;



    private UIFontSystem(int initialWidth = 1024, int initialHeight = 1024)
    {
        _device = Graphics.Device;
        // FontSystem will call back into our IFontRenderer.CreateTexture during construction
        // (because includeWhiteRect: true forces an immediate atlas allocation + write).
        System = new FontSystem(this, initialWidth, initialHeight, includeWhiteRect: true);
    }

    private void RegisterSystemFallback()
    {
        // Only the UI thread modifies the atlas. AddFallbackFont invalidates
        // layout caches and increments AtlasVersion if the worker finished late.
        _fallbackResolved = true;
        FontAsset? cjkFallback = FontAsset.TryLoadSystemCjkFallback();
        if (cjkFallback != null)
            System.AddFallbackFont(cjkFallback.FontFile);
    }

    /// <summary>Registers an additional runtime fallback font on the shared UI FontSystem.</summary>
    public static void RegisterFallbackFont(FontAsset? font)
    {
        if (font?.FontFile != null)
            Default.System.AddFallbackFont(font.FontFile);
    }

    /// <summary>
    /// Atomically replaces the active locale fallback font chain ahead of the platform CJK fallback.
    /// </summary>
    public static void ApplyLocaleFallbackFonts(System.Collections.Generic.IReadOnlyList<FontAsset> localeFallbacks)
    {
        var ordered = new System.Collections.Generic.List<FontFile>((localeFallbacks?.Count ?? 0) + 1);
        if (localeFallbacks != null)
        {
            for (int i = 0; i < localeFallbacks.Count; i++)
            {
                FontFile? f = localeFallbacks[i]?.FontFile;
                if (f != null && !ordered.Contains(f))
                    ordered.Add(f);
            }
        }

        FontAsset? sysCjk = FontAsset.TryLoadSystemCjkFallback();
        if (sysCjk?.FontFile != null && !ordered.Contains(sysCjk.FontFile))
            ordered.Add(sysCjk.FontFile);

        Default.System.SetFallbackFonts(ordered);
    }

    // ============================================================
    // IFontRenderer implementation
    // ============================================================

    /// <summary>Scribe asks for a fresh atlas backing texture. Called once at startup
    /// and again every time the atlas grows past <see cref="FontSystem"/>.<c>MaxAtlasSize</c>.
    /// </summary>
    public object CreateTexture(int width, int height)
    {
        var tex = new Texture2D((uint)width, (uint)height, false, TextureImageFormat.Color4b);

        // Bilinear filtering hides single-pixel jaggies on diagonal glyph strokes; clamp
        // wrapping prevents UV bleed between adjacent atlas cells when the GPU samples at
        // tile boundaries.
        Graphics.SetTextureFilters(tex.Handle, TextureMin.Linear, TextureMag.Linear);
        Graphics.SetWrapS(tex.Handle, TextureWrap.ClampToEdge);
        Graphics.SetWrapT(tex.Handle, TextureWrap.ClampToEdge);

        return tex;
    }

    public void UpdateTextureRegion(object texture, AtlasRect bounds, byte[] data)
    {
        if (texture is not Texture2D tex) return;

        // Scribe hands us RGBA data (4 bytes/pixel - the single-channel SDF replicated across the
        // channels, matching the Color4b atlas), so write it straight in like the Quill PaperRenderer
        // does. The old per-pixel repack treated `data` as one byte/pixel and read only the first
        // quarter of it, scattering garbage into the alpha channel - which is why nothing rendered.
        tex.SetData(new Memory<byte>(data), bounds.X, bounds.Y, (uint)bounds.Width, (uint)bounds.Height);
    }

    // ---- Mesh capture -------------------------------------------------------------------------
    // A text component sets a capture target + coordinate mapping, calls Scribe's DrawLayout /
    // RichTextLayout.Draw (which drive DrawQuads below), then clears it. Single-threaded UI build,
    // so a single set of fields is fine.
    private UIMeshBuilder? _target;
    private float _originX;
    private float _baseY;
    private float _scale = 1f;
    private float _localOffsetX;
    private float _localOffsetY;
    private float _clipMinX;
    private float _clipMaxX;
    private float _clipMinY;
    private float _clipMaxY;
    private bool _clipX;
    private bool _clipY;

    /// <summary>
    /// Route the next <see cref="System"/>.<c>DrawLayout</c> / rich-text draw into <paramref name="builder"/>,
    /// mapping Scribe's +Y-down layout space (origin passed as (0,0)) into element-local +Y-up space:
    /// <c>x -> (originX + x) * scale + localOffsetX</c>, <c>y -> (baseY - y) * scale + localOffsetY</c>.
    /// UI text uses the default unit scale (or <c>1 / pixelScale</c> with physical-pixel origin snapping);
    /// the 3D <c>TextMeshComponent</c> passes a world-units-per-pixel scale so the same pixel-space layout
    /// bakes into a world-space mesh. Always pair with <see cref="EndCapture"/>.
    /// </summary>
    public void BeginCapture(UIMeshBuilder builder, float originX, float baseY, float scale = 1f)
        => BeginCapture(builder, originX, baseY, scale, 0f, 0f, 0f, 0f, clipX: false, clipY: false);

    public void BeginCapture(UIMeshBuilder builder, float originX, float baseY, float scale,
        float clipMinX, float clipMaxX, float clipMinY, float clipMaxY, bool clipX, bool clipY,
        float localOffsetX = 0f, float localOffsetY = 0f)
    {
        _target = builder;
        _originX = originX;
        _baseY = baseY;
        _scale = scale;
        _localOffsetX = localOffsetX;
        _localOffsetY = localOffsetY;
        _clipMinX = clipMinX;
        _clipMaxX = clipMaxX;
        _clipMinY = clipMinY;
        _clipMaxY = clipMaxY;
        _clipX = clipX;
        _clipY = clipY;
    }

    public void EndCapture()
    {
        _target = null;
        _scale = 1f;
        _localOffsetX = 0f;
        _localOffsetY = 0f;
        _clipX = false;
        _clipY = false;
    }

    /// <summary>
    /// Scribe's draw callback: append its generated glyph triangles to the active capture target,
    /// transformed into element-local space, keeping per-vertex colour (so rich text works).
    /// </summary>
    public void DrawQuads(object texture, ReadOnlySpan<IFontRenderer.Vertex> vertices, ReadOnlySpan<int> indices)
    {
        UIMeshBuilder? b = _target;
        if (b is null) return;

        if (!_clipX && !_clipY)
        {
            uint baseIdx = b.NextVertex;
            for (int i = 0; i < vertices.Length; i++)
                AddCapturedVertex(b, vertices[i]);
            for (int i = 0; i < indices.Length; i++)
                b.AddIndex(baseIdx + (uint)indices[i]);
            return;
        }

        for (int i = 0; i + 2 < indices.Length; i += 3)
        {
            IFontRenderer.Vertex a = vertices[indices[i]];
            IFontRenderer.Vertex c = vertices[indices[i + 1]];
            IFontRenderer.Vertex d = vertices[indices[i + 2]];
            if (IsOutside(MapCaptured(a.Position)) || IsOutside(MapCaptured(c.Position)) || IsOutside(MapCaptured(d.Position)))
                continue;
            uint baseIdx = b.NextVertex;
            AddCapturedVertex(b, a);
            AddCapturedVertex(b, c);
            AddCapturedVertex(b, d);
            b.AddIndex(baseIdx);
            b.AddIndex(baseIdx + 1);
            b.AddIndex(baseIdx + 2);
        }
    }

    private Float2 MapCaptured(Float3 position)
        => new((_originX + position.X) * _scale + _localOffsetX, (_baseY - position.Y) * _scale + _localOffsetY);

    private bool IsOutside(Float2 position)
        => (_clipX && (position.X < _clipMinX || position.X > _clipMaxX))
        || (_clipY && (position.Y < _clipMinY || position.Y > _clipMaxY));

    private void AddCapturedVertex(UIMeshBuilder builder, IFontRenderer.Vertex vertex)
    {
        Float2 position = MapCaptured(vertex.Position);
        builder.AddVertex(
            new Float3(position.X, position.Y, 0f),
            vertex.TextureCoordinate,
            Color32.FromArgb(vertex.Color.A, vertex.Color.R, vertex.Color.G, vertex.Color.B));
    }
}
