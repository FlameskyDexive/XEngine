// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.GUI;

/// <summary>
/// Caches a CPU-transformed preview <see cref="Texture2D"/> when the Inspector's Texture2D preview
/// displays an isolated channel (R/G/B/A), grayscale channel view, non-zero mip level, or unpacked
/// normal map visualization. On the default RGB / Mip 0 path it returns the original texture with
/// zero readback and zero allocations.
/// </summary>
internal sealed class TexturePreviewSurfaceCache : IDisposable
{
    private readonly record struct CacheKey(
        Guid AssetId,
        uint Width,
        uint Height,
        TextureImageFormat Format,
        bool IsMipmapped,
        int MipLevel,
        TexturePreviewChannel Channel,
        bool Grayscale,
        bool NormalVisualization);

    private CacheKey _key;
    private bool _hasKey;
    private Texture2D? _cached;
    private byte[]? _srcBuffer;
    private byte[]? _dstBuffer;

    internal Texture2D Resolve(Texture2D source, TexturePreviewState state)
    {
        if (source == null || source.IsDisposed || !state.NeedsTransformedSurface)
            return source!;

        if (source.ImageFormat is not (TextureImageFormat.Color4b or TextureImageFormat.Color4bSrgb))
            return source;

        int mip = Math.Clamp(state.MipLevel, 0, state.MaxMipLevel);
        var key = new CacheKey(
            source.AssetID,
            source.Width,
            source.Height,
            source.ImageFormat,
            source.IsMipmapped,
            mip,
            state.Channel,
            state.Grayscale,
            state.NormalVisualization);

        if (_hasKey && _key == key && _cached is { IsDisposed: false })
            return _cached;

        try
        {
            (uint mipW, uint mipH) = TexturePreviewState.GetMipDimensions(source.Width, source.Height, mip);
            int byteCount = checked((int)(mipW * mipH * 4u));
            if (byteCount <= 0) return source;

            if (_srcBuffer == null || _srcBuffer.Length < byteCount) _srcBuffer = new byte[byteCount];
            if (_dstBuffer == null || _dstBuffer.Length < byteCount) _dstBuffer = new byte[byteCount];

            source.GetData(_srcBuffer.AsMemory(0, byteCount), mip);
            TexturePreviewState.TransformPreviewPixels(
                _srcBuffer.AsSpan(0, byteCount),
                _dstBuffer.AsSpan(0, byteCount),
                state.Channel,
                state.Grayscale,
                state.NormalVisualization);

            bool recreate = _cached == null || _cached.IsDisposed
                || _cached.Width != mipW || _cached.Height != mipH;
            if (recreate)
            {
                _cached?.Dispose();
                _cached = new Texture2D(mipW, mipH, generateMipmaps: false, imageFormat: TextureImageFormat.Color4b);
                _cached.SetTextureFilters(TextureMin.Nearest, TextureMag.Nearest);
                _cached.SetWrapModes(TextureWrap.ClampToEdge, TextureWrap.ClampToEdge);
            }

            _cached!.SetData<byte>(_dstBuffer.AsMemory(0, byteCount));
            _key = key;
            _hasKey = true;
            return _cached;
        }
        catch
        {
            // Headless / no-GPU test hosts or unreadable textures fall back cleanly to the source texture.
            return source;
        }
    }

    public void Dispose()
    {
        _cached?.Dispose();
        _cached = null;
        _hasKey = false;
    }
}
