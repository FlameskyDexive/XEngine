// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Globalization;
using System.Numerics;

using XEngine.Editor.Importers;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Editor.GUI;

/// <summary>Channel display filter for the Unity 7 Texture2D Inspector preview toolbar.</summary>
internal enum TexturePreviewChannel
{
    RGB = 0,
    R = 1,
    G = 2,
    B = 3,
    A = 4,
}

/// <summary>Pixel layout of a texture inside the Inspector preview viewport.</summary>
internal readonly record struct TexturePreviewLayout(float X, float Y, float Width, float Height)
{
    internal float Right => X + Width;
    internal float Bottom => Y + Height;
}

/// <summary>
/// Persistent navigation and display state for a 2D texture preview.
///
/// Unity's TextureImporter preview keeps the image aspect-fitted at home, lets the user zoom and
/// pan without changing the imported asset, and provides channel isolation (RGB/R/G/B/A),
/// single-channel grayscale toggle, mip-level inspection, and normal-map visualization.
/// </summary>
internal sealed class TexturePreviewState
{
    internal const float PreviewMargin = 8f;
    internal const float MinZoom = 1f;
    internal const float MaxZoom = 16f;

    private float _viewportWidth;
    private float _viewportHeight;
    private float _textureWidth;
    private float _textureHeight;

    internal float Zoom { get; private set; } = MinZoom;
    internal Float2 Pan { get; private set; } = Float2.Zero;
    internal TexturePreviewChannel Channel { get; private set; } = TexturePreviewChannel.RGB;
    internal bool Grayscale { get; private set; }
    internal int MipLevel { get; private set; }
    internal int MaxMipLevel { get; private set; }
    internal bool NormalVisualization { get; private set; }
    internal bool IsNormalMapTexture { get; private set; }

    /// <summary>Unity enables the Color/Grayscale toggle only for single RGB channels.</summary>
    internal bool CanUseGrayscale => !NormalVisualization
        && Channel is TexturePreviewChannel.R or TexturePreviewChannel.G or TexturePreviewChannel.B;

    internal bool NeedsTransformedSurface => NormalVisualization
        || Channel != TexturePreviewChannel.RGB
        || MipLevel > 0;

    internal void SetTextureCapabilities(uint width, uint height, bool isMipmapped, bool isNormalMap, bool resetDefaults)
    {
        uint maxDim = Math.Max(width, height);
        MaxMipLevel = isMipmapped && maxDim > 1 ? BitOperations.Log2(maxDim) : 0;
        IsNormalMapTexture = isNormalMap;
        if (resetDefaults)
        {
            Channel = TexturePreviewChannel.RGB;
            Grayscale = false;
            MipLevel = 0;
            NormalVisualization = isNormalMap;
        }
        else
        {
            MipLevel = Math.Clamp(MipLevel, 0, MaxMipLevel);
            if (!isNormalMap && NormalVisualization)
                NormalVisualization = false;
        }
    }

    internal void SetChannel(TexturePreviewChannel channel)
    {
        if (channel < TexturePreviewChannel.RGB || channel > TexturePreviewChannel.A)
            channel = TexturePreviewChannel.RGB;
        Channel = channel;
        if (channel != TexturePreviewChannel.RGB)
            NormalVisualization = false;
    }

    internal void CycleChannel(bool hasAlpha = true)
    {
        TexturePreviewChannel next = Channel switch
        {
            TexturePreviewChannel.RGB => TexturePreviewChannel.R,
            TexturePreviewChannel.R => TexturePreviewChannel.G,
            TexturePreviewChannel.G => TexturePreviewChannel.B,
            TexturePreviewChannel.B => hasAlpha ? TexturePreviewChannel.A : TexturePreviewChannel.RGB,
            _ => TexturePreviewChannel.RGB,
        };
        SetChannel(next);
    }

    internal void SetGrayscale(bool grayscale) => Grayscale = grayscale;

    internal void SetMipLevel(int level) => MipLevel = Math.Clamp(level, 0, MaxMipLevel);

    internal void SetNormalVisualization(bool enabled)
    {
        NormalVisualization = enabled;
        if (enabled)
            Channel = TexturePreviewChannel.RGB;
    }

    internal void SetViewport(float width, float height, float textureWidth, float textureHeight)
    {
        _viewportWidth = FiniteNonnegative(width);
        _viewportHeight = FiniteNonnegative(height);
        _textureWidth = FinitePositive(textureWidth);
        _textureHeight = FinitePositive(textureHeight);
        Pan = ClampPan(Pan);
    }

    internal TexturePreviewLayout GetLayout(float originX, float originY)
    {
        if (_viewportWidth <= 0f || _viewportHeight <= 0f || _textureWidth <= 0f || _textureHeight <= 0f)
            return new(originX, originY, 0f, 0f);

        float maxWidth = MathF.Max(0f, _viewportWidth - PreviewMargin * 2f);
        float maxHeight = MathF.Max(0f, _viewportHeight - PreviewMargin * 2f);
        float scale = MathF.Min(maxWidth / _textureWidth, maxHeight / _textureHeight);
        if (!float.IsFinite(scale) || scale <= 0f) return new(originX, originY, 0f, 0f);

        float drawWidth = _textureWidth * scale * Zoom;
        float drawHeight = _textureHeight * scale * Zoom;
        float drawX = originX + (_viewportWidth - drawWidth) * .5f + Pan.X;
        float drawY = originY + (_viewportHeight - drawHeight) * .5f + Pan.Y;
        return new(drawX, drawY, drawWidth, drawHeight);
    }

    internal void ZoomBy(float delta)
    {
        if (!float.IsFinite(delta)) return;
        float exponent = Math.Clamp(delta, -100f, 100f);
        float next = Zoom * MathF.Pow(1.1f, exponent);
        Zoom = float.IsFinite(next) ? Math.Clamp(next, MinZoom, MaxZoom) : Zoom;
        Pan = ClampPan(Pan);
    }

    internal void PanBy(Float2 delta)
    {
        if (!float.IsFinite(delta.X) || !float.IsFinite(delta.Y)) return;
        Pan = ClampPan(Pan + new Float2(
            Math.Clamp(delta.X, -10000f, 10000f),
            Math.Clamp(delta.Y, -10000f, 10000f)));
    }

    internal void Reset()
    {
        Zoom = MinZoom;
        Pan = Float2.Zero;
    }

    internal void ResetAll()
    {
        Reset();
        Channel = TexturePreviewChannel.RGB;
        Grayscale = false;
        MipLevel = 0;
        MaxMipLevel = 0;
        NormalVisualization = false;
        IsNormalMapTexture = false;
    }

    internal static (uint Width, uint Height) GetMipDimensions(uint width, uint height, int mipLevel)
    {
        int shift = Math.Clamp(mipLevel, 0, 30);
        return (Math.Max(1u, width >> shift), Math.Max(1u, height >> shift));
    }

    /// <summary>Transforms RGBA8 pixels for channel isolation, grayscale inspection, or unpacked
    /// tangent-space normal visualization. Pure CPU helper so all backends render identically.</summary>
    internal static void TransformPreviewPixels(ReadOnlySpan<byte> srcRgba, Span<byte> dstRgba,
        TexturePreviewChannel channel, bool grayscale, bool normalVisualization)
    {
        int len = Math.Min(srcRgba.Length, dstRgba.Length) & ~3;
        for (int i = 0; i < len; i += 4)
        {
            byte r = srcRgba[i];
            byte g = srcRgba[i + 1];
            byte b = srcRgba[i + 2];
            byte a = srcRgba[i + 3];

            if (normalVisualization)
            {
                float nx = r * (2f / 255f) - 1f;
                float ny = g * (2f / 255f) - 1f;
                float nzSq = 1f - nx * nx - ny * ny;
                float nz = nzSq > 0f ? MathF.Sqrt(nzSq) : 0f;
                float invLen = MathF.Sqrt(nx * nx + ny * ny + nz * nz);
                if (invLen > 1e-5f)
                {
                    nx /= invLen;
                    ny /= invLen;
                    nz /= invLen;
                }
                dstRgba[i] = (byte)Math.Clamp((int)MathF.Round((nx * 0.5f + 0.5f) * 255f), 0, 255);
                dstRgba[i + 1] = (byte)Math.Clamp((int)MathF.Round((ny * 0.5f + 0.5f) * 255f), 0, 255);
                dstRgba[i + 2] = (byte)Math.Clamp((int)MathF.Round((nz * 0.5f + 0.5f) * 255f), 0, 255);
                dstRgba[i + 3] = 255;
                continue;
            }

            switch (channel)
            {
                case TexturePreviewChannel.R:
                    dstRgba[i] = r;
                    dstRgba[i + 1] = grayscale ? r : (byte)0;
                    dstRgba[i + 2] = grayscale ? r : (byte)0;
                    dstRgba[i + 3] = 255;
                    break;
                case TexturePreviewChannel.G:
                    dstRgba[i] = grayscale ? g : (byte)0;
                    dstRgba[i + 1] = g;
                    dstRgba[i + 2] = grayscale ? g : (byte)0;
                    dstRgba[i + 3] = 255;
                    break;
                case TexturePreviewChannel.B:
                    dstRgba[i] = grayscale ? b : (byte)0;
                    dstRgba[i + 1] = grayscale ? b : (byte)0;
                    dstRgba[i + 2] = b;
                    dstRgba[i + 3] = 255;
                    break;
                case TexturePreviewChannel.A:
                    dstRgba[i] = a;
                    dstRgba[i + 1] = a;
                    dstRgba[i + 2] = a;
                    dstRgba[i + 3] = 255;
                    break;
                default:
                    dstRgba[i] = r;
                    dstRgba[i + 1] = g;
                    dstRgba[i + 2] = b;
                    dstRgba[i + 3] = a;
                    break;
            }
        }
    }

    internal static string FormatMipBadge(uint width, uint height, int mipLevel)
    {
        (uint mw, uint mh) = GetMipDimensions(width, height, mipLevel);
        return string.Create(CultureInfo.InvariantCulture, $"Mip {mipLevel} ({mw}×{mh})");
    }

    internal static string FormatInfoString(uint width, uint height, TextureImageFormat format,
        bool isMipmapped, int sizeBytes, TextureImportType? importType = null)
    {
        bool npot = width > 0 && height > 0 && !TextureSourceSize.IsPowerOfTwo(width, height);
        long totalBytes = isMipmapped ? (long)sizeBytes * 4L / 3L : Math.Max(0L, sizeBytes);
        string formatName = importType == TextureImportType.NormalMap ? $"{format} (Normal)" : format.ToString();
        string npotTag = npot ? " (NPOT)" : string.Empty;
        return string.Create(CultureInfo.InvariantCulture,
            $"{width}×{height}{npotTag}  {formatName}  {FormatMemory(totalBytes)}");
    }

    internal static string FormatMemory(long bytes)
    {
        if (bytes < 1024) return string.Create(CultureInfo.InvariantCulture, $"{bytes} B");
        if (bytes < 1024L * 1024L) return string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:0.0} KB");
        return string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024.0):0.0} MB");
    }

    internal static string ChannelLabel(TexturePreviewChannel channel) => channel switch
    {
        TexturePreviewChannel.R => "R",
        TexturePreviewChannel.G => "G",
        TexturePreviewChannel.B => "B",
        TexturePreviewChannel.A => "A",
        _ => "RGB",
    };

    private Float2 ClampPan(Float2 value)
    {
        if (_viewportWidth <= 0f || _viewportHeight <= 0f || _textureWidth <= 0f || _textureHeight <= 0f)
            return Float2.Zero;

        float maxWidth = MathF.Max(0f, _viewportWidth - PreviewMargin * 2f);
        float maxHeight = MathF.Max(0f, _viewportHeight - PreviewMargin * 2f);
        float scale = MathF.Min(maxWidth / _textureWidth, maxHeight / _textureHeight);
        if (!float.IsFinite(scale) || scale <= 0f) return Float2.Zero;

        float drawWidth = _textureWidth * scale * Zoom;
        float drawHeight = _textureHeight * scale * Zoom;
        float maxX = MathF.Max(0f, (drawWidth - maxWidth) * .5f);
        float maxY = MathF.Max(0f, (drawHeight - maxHeight) * .5f);
        return new Float2(
            Math.Clamp(float.IsFinite(value.X) ? value.X : 0f, -maxX, maxX),
            Math.Clamp(float.IsFinite(value.Y) ? value.Y : 0f, -maxY, maxY));
    }

    private static float FiniteNonnegative(float value)
        => float.IsFinite(value) ? MathF.Max(0f, value) : 0f;

    private static float FinitePositive(float value)
        => float.IsFinite(value) && value > 0f ? value : 0f;
}
