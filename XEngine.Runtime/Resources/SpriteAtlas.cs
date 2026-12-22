// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

using XEngine.Runtime.RHI;
using XEngine.Vector;

namespace XEngine.Runtime.Resources;

/// <summary>CPU pixel source for <see cref="SpriteAtlas.Bake"/>. <see cref="SourceId"/> is the stable Sprite GUID/sub-asset id.</summary>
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
public sealed class SpriteAtlas : EngineObject
{
    public int Padding = 2;
    public int Extrude;
    public int MaxSize = 2048;
    public bool Trim;

    private readonly Dictionary<string, Sprite> _sprites = new();
    private SpriteAtlasPackResult _packed;
    private Color32[] _pixels = Array.Empty<Color32>();
    private Color32[] _secondaryPixels = Array.Empty<Color32>();
    private Texture2D? _atlasTexture;
    private Texture2D? _secondaryAtlasTexture;

    public int PackedWidth { get; private set; }
    public int PackedHeight { get; private set; }

    /// <summary>Packed main GPU texture created during <see cref="Bake"/> (null when no GPU device is active or atlas is empty).</summary>
    public Texture2D? AtlasTexture => _atlasTexture;

    /// <summary>Packed secondary GPU texture (e.g., normal/mask map) created during <see cref="Bake"/> when sources supply secondary pixels.</summary>
    public Texture2D? SecondaryAtlasTexture => _secondaryAtlasTexture;

    public SpriteAtlas() : base("SpriteAtlas") { }

    public static Guid DeriveSpriteGuid(Guid atlasGuid, string sourceId)
    {
        byte[] parentBytes = atlasGuid.ToByteArray();
        byte[] nameBytes = Encoding.UTF8.GetBytes(sourceId ?? string.Empty);
        byte[] combined = new byte[parentBytes.Length + nameBytes.Length];
        parentBytes.CopyTo(combined, 0);
        nameBytes.CopyTo(combined, parentBytes.Length);
        byte[] hash = SHA256.HashData(combined);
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

    public void Bake(ReadOnlySpan<SpriteAtlasBakeSource> sources)
    {
        EnsureNotDisposed();
        if (AssetID == Guid.Empty)
            AssetID = Guid.NewGuid();

        var requests = new SpriteAtlasPackRequest[sources.Length];
        var trimBounds = new SpriteRect[sources.Length];
        bool wantsSecondary = false;
        for (int i = 0; i < sources.Length; i++)
        {
            SpriteAtlasBakeSource src = sources[i];
            SpriteRect trim = Trim
                ? ComputeTrimRect(src.Pixels, src.Width, src.Height)
                : new SpriteRect(0, 0, src.Width, src.Height);
            trimBounds[i] = trim;
            requests[i] = new SpriteAtlasPackRequest(src.SourceId, trim.Width, trim.Height);
            if (src.SecondaryPixels != null && src.SecondaryPixels.Length > 0)
                wantsSecondary = true;
        }

        int extrude = Math.Max(0, Extrude);
        _packed = SpriteAtlasPacker.Pack(requests, new SpriteAtlasPackSettings
        {
            Padding = Padding,
            Extrude = extrude,
            MaxSize = MaxSize,
            Trim = Trim,
        });
        PackedWidth = _packed.Width;
        PackedHeight = _packed.Height;

        int pixelCount = PackedWidth * PackedHeight;
        _pixels = pixelCount == 0 ? Array.Empty<Color32>() : new Color32[pixelCount];
        _secondaryPixels = wantsSecondary && pixelCount > 0 ? new Color32[pixelCount] : Array.Empty<Color32>();

        for (int i = 0; i < sources.Length; i++)
        {
            SpriteAtlasBakeSource src = sources[i];
            SpriteRect trim = trimBounds[i];
            SpriteAtlasPackedRect rect = _packed.Find(src.SourceId);
            BlitSubRect(src.Pixels, src.Width, src.Height, trim.X, trim.Y, trim.Width, trim.Height, _pixels, PackedWidth, PackedHeight, rect.X, rect.Y);
            if (extrude > 0)
                ExtrudeBorder(_pixels, PackedWidth, PackedHeight, rect.X, rect.Y, trim.Width, trim.Height, extrude);
            if (wantsSecondary && src.SecondaryPixels != null)
            {
                BlitSubRect(src.SecondaryPixels, src.Width, src.Height, trim.X, trim.Y, trim.Width, trim.Height, _secondaryPixels, PackedWidth, PackedHeight, rect.X, rect.Y);
                if (extrude > 0)
                    ExtrudeBorder(_secondaryPixels, PackedWidth, PackedHeight, rect.X, rect.Y, trim.Width, trim.Height, extrude);
            }
        }

        UploadAtlasTextures(wantsSecondary);

        for (int i = 0; i < sources.Length; i++)
        {
            SpriteAtlasBakeSource src = sources[i];
            SpriteRect trim = trimBounds[i];
            SpriteAtlasPackedRect rect = _packed.Find(src.SourceId);

            if (!_sprites.TryGetValue(src.SourceId, out Sprite? sprite))
            {
                sprite = new Sprite { Name = src.SourceId };
                sprite.AssetID = DeriveSpriteGuid(AssetID, src.SourceId);
                _sprites[src.SourceId] = sprite;
            }

            sprite.Texture = _atlasTexture != null ? new AssetRef<Texture2D>(_atlasTexture) : default;
            sprite.Rect = new SpriteRect(rect.X, rect.Y, trim.Width, trim.Height);
            // Adjust pivot when transparent margins were trimmed so world placement stays identical.
            Float2 pivot = src.Pivot;
            if (Trim && (trim.Width != src.Width || trim.Height != src.Height))
            {
                float origPivotPxX = src.Pivot.X * src.Width;
                float origPivotPxY = src.Pivot.Y * src.Height;
                pivot = new Float2(
                    (origPivotPxX - trim.X) / Math.Max(1, trim.Width),
                    (origPivotPxY - trim.Y) / Math.Max(1, trim.Height));
            }
            sprite.Pivot = pivot;
            sprite.PixelsPerUnit = src.PixelsPerUnit > 0f ? src.PixelsPerUnit : 100f;
            sprite.Border = src.Border;
            sprite.BuildQuadGeometry(Math.Max(1, PackedWidth), Math.Max(1, PackedHeight));

            if (!string.IsNullOrEmpty(src.SecondaryName))
                sprite.SecondaryTextures[src.SecondaryName] = _secondaryAtlasTexture != null
                    ? new AssetRef<Texture2D>(_secondaryAtlasTexture)
                    : default;
        }
    }

    private void UploadAtlasTextures(bool wantsSecondary)
    {
        _atlasTexture?.Dispose();
        _atlasTexture = null;
        _secondaryAtlasTexture?.Dispose();
        _secondaryAtlasTexture = null;

        if (PackedWidth <= 0 || PackedHeight <= 0 || Graphics.Device == null)
            return;

        _atlasTexture = CreateUploadedPage(Name + "_Page0", _pixels, PackedWidth, PackedHeight, srgb: true);
        if (wantsSecondary && _secondaryPixels.Length == PackedWidth * PackedHeight)
            _secondaryAtlasTexture = CreateUploadedPage(Name + "_Secondary0", _secondaryPixels, PackedWidth, PackedHeight, srgb: false);
    }

    private static Texture2D CreateUploadedPage(string name, Color32[] pixels, int width, int height, bool srgb)
    {
        var tex = new Texture2D((uint)width, (uint)height, generateMipmaps: false, TextureImageFormat.Color4b)
        {
            Name = name,
            Srgb = srgb,
        };
        tex.SetTextureFilters(TextureMin.Linear, TextureMag.Linear);
        tex.SetWrapModes(TextureWrap.ClampToEdge, TextureWrap.ClampToEdge);
        byte[] bytes = MemoryMarshal.AsBytes(pixels.AsSpan()).ToArray();
        tex.SetData<byte>(bytes);
        return tex;
    }

    private static SpriteRect ComputeTrimRect(Color32[] pixels, int width, int height)
    {
        if (pixels == null || width <= 0 || height <= 0 || pixels.Length < width * height)
            return new SpriteRect(0, 0, Math.Max(1, width), Math.Max(1, height));

        int minX = width, minY = height, maxX = -1, maxY = -1;
        for (int y = 0; y < height; y++)
        {
            int row = y * width;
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

    private static void BlitSubRect(Color32[] source, int srcW, int srcH, int srcX, int srcY, int copyW, int copyH,
        Color32[] dest, int destW, int destH, int destX, int destY)
    {
        if (source == null || dest == null || srcW <= 0 || srcH <= 0 || copyW <= 0 || copyH <= 0 || destW <= 0 || destH <= 0)
            return;
        for (int y = 0; y < copyH; y++)
        {
            int sy = srcY + y;
            int dy = destY + y;
            if ((uint)sy >= (uint)srcH || (uint)dy >= (uint)destH)
                continue;
            int srcRow = sy * srcW;
            int destRow = dy * destW;
            for (int x = 0; x < copyW; x++)
            {
                int sx = srcX + x;
                int dx = destX + x;
                if ((uint)sx >= (uint)srcW || (uint)dx >= (uint)destW)
                    continue;
                int srcIndex = srcRow + sx;
                if ((uint)srcIndex >= (uint)source.Length)
                    continue;
                dest[destRow + dx] = source[srcIndex];
            }
        }
    }

    private static void ExtrudeBorder(Color32[] dest, int destW, int destH, int rx, int ry, int rw, int rh, int extrude)
    {
        if (rw <= 0 || rh <= 0 || extrude <= 0)
            return;
        for (int dy = ry - extrude; dy < ry + rh + extrude; dy++)
        {
            if ((uint)dy >= (uint)destH) continue;
            int cy = Math.Clamp(dy, ry, ry + rh - 1);
            for (int dx = rx - extrude; dx < rx + rw + extrude; dx++)
            {
                if ((uint)dx >= (uint)destW) continue;
                if (dx >= rx && dx < rx + rw && dy >= ry && dy < ry + rh) continue;
                int cx = Math.Clamp(dx, rx, rx + rw - 1);
                dest[dy * destW + dx] = dest[cy * destW + cx];
            }
        }
    }

    private static Color32 Sample(Color32[] pixels, int width, int height, int x, int y)
    {
        if (pixels.Length == 0 || (uint)x >= (uint)width || (uint)y >= (uint)height)
            return default;
        return pixels[y * width + x];
    }

    public override void OnDispose()
    {
        _atlasTexture?.Dispose();
        _atlasTexture = null;
        _secondaryAtlasTexture?.Dispose();
        _secondaryAtlasTexture = null;
        foreach (KeyValuePair<string, Sprite> pair in _sprites)
            pair.Value.Dispose();
        _sprites.Clear();
        base.OnDispose();
    }
}
