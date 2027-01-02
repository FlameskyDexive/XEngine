// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Text;

using XEngine.Vector;

namespace XEngine.Runtime.Resources;

/// <summary>
/// CPU source for an atlas. Both channels are tightly packed RGBA8, bottom row first, matching
/// <see cref="Texture2D.TryGetRawPixels"/>. The pivot is normalized relative to the untrimmed source.
/// </summary>
public readonly struct SpriteAtlasBakeSource
{
    public SpriteAtlasBakeSource(
        string sourceId,
        int width,
        int height,
        Color32[] pixels,
        Float2 pivot,
        float pixelsPerUnit,
        Float4 border,
        Color32[]? secondaryPixels = null,
        string? secondaryName = null)
    {
        SourceId = sourceId;
        Width = width;
        Height = height;
        Pixels = pixels;
        Pivot = pivot;
        PixelsPerUnit = pixelsPerUnit;
        Border = border;
        SecondaryPixels = secondaryPixels;
        SecondaryName = secondaryName;
    }

    public string SourceId { get; }
    public int Width { get; }
    public int Height { get; }
    public Color32[] Pixels { get; }
    public Float2 Pivot { get; }
    public float PixelsPerUnit { get; }
    public Float4 Border { get; }
    public Color32[]? SecondaryPixels { get; }
    public string? SecondaryName { get; }
}

/// <summary>
/// Packed sprite atlas. Bake copies CPU pixels into a shared page, assigns each Sprite a GUID derived
/// from the atlas id + source id, and keeps those Sprite instances across re-packs so references stay valid.
/// </summary>
public sealed partial class SpriteAtlas : EngineObject
{
    public int Padding = 2;
    public int Extrude;
    public int MaxSize = 2048;
    public bool Trim;

    private Dictionary<string, Sprite> _sprites = new(StringComparer.Ordinal);
    private SpriteAtlasPackResult _packed;
    private Color32[] _pixels = Array.Empty<Color32>();
    private Color32[] _secondaryPixels = Array.Empty<Color32>();
    private Texture2D? _atlasTexture;
    private Texture2D? _secondaryAtlasTexture;

    public int PackedWidth => _packed.Width != 0 ? _packed.Width : Page.Width;
    public int PackedHeight => _packed.Height != 0 ? _packed.Height : Page.Height;
    public int SpriteCount => _packed.Width != 0 ? _sprites.Count : Page.Regions.Length;

    /// <summary>RGBA8, bottom row first. Read before the next bake, clear or disposal.</summary>
    public ReadOnlySpan<Color32> PackedPixels => _pixels;
    public ReadOnlySpan<Color32> PackedSecondaryPixels => _secondaryPixels;

    /// <summary>Packed GPU texture. Null for CPU-only bakes and empty atlases.</summary>
    public Texture2D? AtlasTexture => _packed.Width != 0 || Page.Texture == Guid.Empty
        ? _atlasTexture : new AssetRef<Texture2D>(Page.Texture).Res;

    /// <summary>Packed secondary GPU texture (e.g. normal or mask) when sources supply secondary pixels.</summary>
    public Texture2D? SecondaryAtlasTexture => _secondaryAtlasTexture;

    public SpriteAtlas() : base("SpriteAtlas") { }

    public static Guid DeriveSpriteGuid(Guid atlasGuid, string sourceId)
    {
        byte[] parentBytes = atlasGuid.ToByteArray();
        byte[] nameBytes = Encoding.UTF8.GetBytes(sourceId ?? string.Empty);
        byte[] combined = new byte[parentBytes.Length + nameBytes.Length];
        parentBytes.CopyTo(combined, 0);
        nameBytes.CopyTo(combined, parentBytes.Length);
        byte[] hash = PortableSha256.HashData(combined);
        return new Guid(hash.AsSpan(0, 16));
    }

    public Sprite? GetSprite(string sourceId)
    {
        EnsureNotDisposed();
        return _sprites.TryGetValue(sourceId, out Sprite? sprite) ? sprite : null;
    }

    public SpriteAtlasPackedRect FindPackedRect(string sourceId)
    {
        EnsureNotDisposed();
        return _packed.Find(sourceId);
    }

    public Color32 SamplePacked(int x, int y) => Sample(_pixels, PackedWidth, PackedHeight, x, y);

    public Color32 SamplePackedSecondary(int x, int y) => Sample(_secondaryPixels, PackedWidth, PackedHeight, x, y);

    public void Bake(ReadOnlySpan<SpriteAtlasBakeSource> sources) => Bake(sources, uploadTextures: true);

    /// <summary>Pack one page. Pass false for offline builds that consume the packed pixels directly.</summary>
    public void Bake(ReadOnlySpan<SpriteAtlasBakeSource> sources, bool uploadTextures)
    {
        EnsureNotDisposed();
        if (sources.IsEmpty)
        {
            ReleaseBake();
            return;
        }

        var requests = new SpriteAtlasPackRequest[sources.Length];
        var trims = new SpriteRect[sources.Length];
        bool wantsSecondary = false;
        for (int i = 0; i < sources.Length; i++)
        {
            ref readonly var src = ref sources[i];
            long count = (long)src.Width * src.Height;
            if (src.Width <= 0 || src.Height <= 0 || src.Pixels == null || src.Pixels.Length != count)
                throw new InvalidOperationException($"Sprite '{src.SourceId}' needs {src.Width}x{src.Height} RGBA pixels.");
            if (src.SecondaryPixels != null && src.SecondaryPixels.Length != count ||
                src.SecondaryPixels == null && !string.IsNullOrEmpty(src.SecondaryName))
                throw new InvalidOperationException($"Secondary map for '{src.SourceId}' must match its main pixels.");
            if (!float.IsFinite(src.Pivot.X) || !float.IsFinite(src.Pivot.Y) || !float.IsFinite(src.PixelsPerUnit))
                throw new InvalidOperationException($"Sprite '{src.SourceId}' has invalid pivot or pixels per unit.");
            wantsSecondary |= src.SecondaryPixels != null;

            // Nine-slice offsets refer to the original edges. Preserve that canvas and its pivot.
            bool sliced = src.Border.X > 0 || src.Border.Y > 0 || src.Border.Z > 0 || src.Border.W > 0;
            SpriteRect trim = Trim && !sliced
                ? ComputeTrimRect(src.Pixels, src.Width, src.Height)
                : new SpriteRect(0, 0, src.Width, src.Height);
            trims[i] = trim;
            requests[i] = new SpriteAtlasPackRequest(src.SourceId, trim.Width, trim.Height);
        }

        // Stage the next page first. A rejected layout or failed texture upload keeps the old bake usable.
        var packed = SpriteAtlasPacker.Pack(requests, new SpriteAtlasPackSettings
        {
            Padding = Padding,
            Extrude = Extrude,
            MaxSize = MaxSize,
            Trim = Trim,
        });
        bool upload = uploadTextures && !Graphics.IsHeadless;
        if (upload && (packed.Width > Graphics.MaxTextureSize || packed.Height > Graphics.MaxTextureSize))
            throw new InvalidOperationException($"Atlas page {packed.Width}x{packed.Height} exceeds the device texture " +
                $"limit {Graphics.MaxTextureSize}. Lower MaxSize or split the atlas.");

        var pixels = new Color32[checked(packed.Width * packed.Height)];
        var secondary = wantsSecondary ? new Color32[pixels.Length] : Array.Empty<Color32>();
        for (int i = 0; i < sources.Length; i++)
        {
            ref readonly var src = ref sources[i];
            Blit(src.Pixels, src.Width, trims[i], pixels, packed.Width, packed.Rects[i], Extrude);
            if (src.SecondaryPixels != null)
                Blit(src.SecondaryPixels, src.Width, trims[i], secondary, packed.Width, packed.Rects[i], Extrude);
        }

        var sprites = new Dictionary<string, Sprite>(sources.Length, StringComparer.Ordinal);
        Texture2D? page = null, secondaryPage = null;
        try
        {
            if (upload)
            {
                page = CreateUploadedPage(Name + "_Page0", pixels, packed.Width, packed.Height, srgb: true);
                if (wantsSecondary)
                    secondaryPage = CreateUploadedPage(Name + "_Secondary0", secondary, packed.Width, packed.Height, srgb: false);
            }

            if (AssetID == Guid.Empty)
                AssetID = Guid.NewGuid();
            for (int i = 0; i < sources.Length; i++)
            {
                ref readonly var src = ref sources[i];
                var trim = trims[i];
                var rect = packed.Rects[i];
                if (!_sprites.TryGetValue(src.SourceId, out var sprite) || sprite.IsDisposed)
                    sprite = new Sprite { Name = src.SourceId, AssetID = DeriveSpriteGuid(AssetID, src.SourceId) };
                sprites.Add(src.SourceId, sprite);
                sprite.Texture = page;
                sprite.Rect = new SpriteRect(rect.X, rect.Y, rect.Width, rect.Height);
                sprite.Pivot = TrimPivot(src.Pivot, src.Width, src.Height, trim);
                sprite.PixelsPerUnit = src.PixelsPerUnit > 0f ? src.PixelsPerUnit : 100f;
                sprite.Border = src.Border;
                sprite.BuildQuadGeometry(packed.Width, packed.Height);
                sprite.SecondaryTextures.Clear();
                if (secondaryPage != null && !string.IsNullOrEmpty(src.SecondaryName))
                    sprite.SecondaryTextures.Add(src.SecondaryName, secondaryPage);
            }
        }
        catch
        {
            page?.Dispose();
            secondaryPage?.Dispose();
            foreach (var pair in sprites)
                if (!_sprites.ContainsKey(pair.Key)) pair.Value.Dispose();
            throw;
        }

        foreach (var pair in _sprites)
            if (!sprites.ContainsKey(pair.Key)) pair.Value.Dispose();
        _sprites = sprites;
        _atlasTexture?.Dispose();
        _secondaryAtlasTexture?.Dispose();
        _atlasTexture = page;
        _secondaryAtlasTexture = secondaryPage;
        _packed = packed;
        _pixels = pixels;
        _secondaryPixels = secondary;
    }

    private static Texture2D CreateUploadedPage(string name, Color32[] pixels, int width, int height, bool srgb)
    {
        var texture = new Texture2D((uint)width, (uint)height);
        try
        {
            texture.Name = name;
            texture.Srgb = srgb;
            texture.SetTextureFilters(TextureMin.Linear, TextureMag.Linear);
            texture.SetWrapModes(TextureWrap.ClampToEdge, TextureWrap.ClampToEdge);
            texture.SetData<Color32>(pixels);
            return texture;
        }
        catch
        {
            texture.Dispose();
            throw;
        }
    }

    internal static Float2 TrimPivot(Float2 pivot, int width, int height, SpriteRect trim)
        => trim.Width == width && trim.Height == height ? pivot : new Float2(
            (pivot.X * width - trim.X) / trim.Width, (pivot.Y * height - trim.Y) / trim.Height);

    internal static SpriteRect ComputeTrimRect(ReadOnlySpan<Color32> pixels, int width, int height, int stride = 0)
    {
        if (stride == 0) stride = width;
        int minX = width, minY = height, maxX = -1, maxY = -1;
        for (int y = 0; y < height; y++)
        {
            int row = y * stride;
            for (int x = 0; x < width; x++)
            {
                if (pixels[row + x].A != 0)
                {
                    if (x < minX) minX = x;
                    if (y < minY) minY = y;
                    if (x > maxX) maxX = x;
                    if (y > maxY) maxY = y;
                }
            }
        }
        if (maxX < minX || maxY < minY)
            return new SpriteRect(0, 0, 1, 1);
        return new SpriteRect(minX, minY, maxX - minX + 1, maxY - minY + 1);
    }

    internal static void Blit(ReadOnlySpan<Color32> source, int sourceWidth, SpriteRect trim, Color32[] dest,
        int stride, SpriteAtlasPackedRect rect, int extrude)
    {
        // The packer reserves the border on all four sides. Extend each copied row left/right,
        // then reuse the first/last extended rows for the top/bottom edges including all corners.
        int rowLength = rect.Width + 2 * extrude;
        int first = rect.Y * stride + rect.X - extrude;
        for (int y = 0; y < rect.Height; y++)
        {
            var row = dest.AsSpan(first + y * stride, rowLength);
            var src = source.Slice((trim.Y + y) * sourceWidth + trim.X, rect.Width);
            src.CopyTo(row.Slice(extrude));
            if (extrude == 0) continue;
            row.Slice(0, extrude).Fill(src[0]);
            row.Slice(extrude + rect.Width).Fill(src[^1]);
        }
        int last = first + (rect.Height - 1) * stride;
        for (int i = 1; i <= extrude; i++)
        {
            Array.Copy(dest, first, dest, first - i * stride, rowLength);
            Array.Copy(dest, last, dest, last + i * stride, rowLength);
        }
    }

    private static Color32 Sample(Color32[] pixels, int width, int height, int x, int y)
    {
        if (pixels.Length == 0 || (uint)x >= (uint)width || (uint)y >= (uint)height)
            return default;
        return pixels[y * width + x];
    }

    /// <summary>Drop all generated sprites and pages while retaining the atlas settings and ID.</summary>
    public void ClearBake()
    {
        EnsureNotDisposed();
        ReleaseBake();
    }

    private void ReleaseBake()
    {
        _atlasTexture?.Dispose();
        _atlasTexture = null;
        _secondaryAtlasTexture?.Dispose();
        _secondaryAtlasTexture = null;
        foreach (KeyValuePair<string, Sprite> pair in _sprites)
            pair.Value.Dispose();
        _sprites.Clear();
        _packed = default;
        _pixels = _secondaryPixels = Array.Empty<Color32>();
    }

    public override void OnDispose()
    {
        ReleaseBake();
        base.OnDispose();
    }
}
