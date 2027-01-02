// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;

using XEngine.Runtime.Resources;

namespace XEngine.Editor.Importers;

/// <summary>One frame's rectangle inside a packed Aseprite sheet (bottom-left / UV space).</summary>
public readonly struct AsepritePackedFrame
{
    public AsepritePackedFrame(int index, string spriteId, string displayName, SpriteRect rect, int durationMs)
    {
        Index = index;
        SpriteId = spriteId;
        DisplayName = displayName;
        Rect = rect;
        DurationMs = durationMs;
    }

    public int Index { get; }
    public string SpriteId { get; }
    public string DisplayName { get; }
    public SpriteRect Rect { get; }
    public int DurationMs { get; }
}

/// <summary>Flattened Aseprite frames in row-major order from the top left. CPU only.</summary>
public sealed class AsepritePackedSheet
{
    public int Width { get; init; }
    public int Height { get; init; }
    /// <summary>Top-left RGBA8, length <c>Width * Height * 4</c>.</summary>
    public byte[] RgbaTopLeft { get; init; } = Array.Empty<byte>();
    public IReadOnlyList<AsepritePackedFrame> Frames { get; init; } = Array.Empty<AsepritePackedFrame>();
}

/// <summary>Pack frames into one texture without resizing or removing empty frames.</summary>
public static class AsepriteSpriteSheet
{
    public static AsepritePackedSheet? PackHorizontal(IReadOnlyList<AsepriteFramePixels> frames)
        => Pack(frames, int.MaxValue);

    // Check dimensions from the file header before decoding potentially thousands of canvases.
    internal static (int Columns, int Rows) Layout(int width, int height, int count, int maxTextureSize)
    {
        if (width <= 0 || height <= 0 || count <= 0)
            throw new InvalidDataException($"Invalid Aseprite dimensions: {count} frames of {width}x{height}.");
        if (width > maxTextureSize || height > maxTextureSize)
            throw new InvalidDataException($"Frame size {width}x{height} exceeds the device texture limit " +
                $"{maxTextureSize}x{maxTextureSize}. Reduce the canvas size.");

        int maxColumns = maxTextureSize / width;
        int rows = 1 + (count - 1) / maxColumns;
        if (rows > maxTextureSize / height)
            throw new InvalidDataException($"{count} frames of {width}x{height} cannot fit in a single " +
                $"{maxTextureSize}x{maxTextureSize} device texture. Split the animation or reduce the canvas size.");

        // Preserve the original strip whenever it fits. Balance longer rows to avoid a mostly empty last row.
        int columns = 1 + (count - 1) / rows;
        if ((long)(columns * width) * (rows * height) > Array.MaxLength / 4)
            throw new InvalidDataException($"The {columns * width}x{rows * height} RGBA sheet exceeds the " +
                "maximum pixel buffer size. Split the animation or reduce the canvas size.");
        return (columns, rows);
    }

    public static AsepritePackedSheet? Pack(IReadOnlyList<AsepriteFramePixels> frames, int maxTextureSize)
    {
        if (frames == null || frames.Count == 0)
            return null;

        int cellW = frames[0].Width;
        int cellH = frames[0].Height;
        var (columns, rows) = Layout(cellW, cellH, frames.Count, maxTextureSize);
        int sheetW = cellW * columns;
        int sheetH = cellH * rows;
        var rgba = new byte[sheetW * sheetH * 4];
        var packed = new AsepritePackedFrame[frames.Count];

        for (int i = 0; i < frames.Count; i++)
        {
            AsepriteFramePixels frame = frames[i];
            int x = (i % columns) * cellW;
            int y = (i / columns) * cellH;
            if (frame.Width != cellW || frame.Height != cellH ||
                (frame.Rgba.Length != 0 && frame.Rgba.Length != cellW * cellH * 4))
                throw new InvalidDataException($"Frame {frame.Index} does not match the {cellW}x{cellH} RGBA canvas.");
            if (frame.Rgba.Length != 0)
            {
                for (int line = 0; line < cellH; line++)
                    Buffer.BlockCopy(frame.Rgba, line * cellW * 4, rgba, ((y + line) * sheetW + x) * 4, cellW * 4);
            }
            // Pixels are packed top down, but SpriteRect is measured from the bottom after upload.
            packed[i] = new AsepritePackedFrame(frame.Index, $"sprite:{frame.Index}", $"Sprite {frame.Index}",
                new SpriteRect(x, sheetH - y - cellH, cellW, cellH), frame.DurationMs);
        }

        return new AsepritePackedSheet
        {
            Width = sheetW,
            Height = sheetH,
            RgbaTopLeft = rgba,
            Frames = packed,
        };
    }

    public static bool HasOpaque(AsepritePackedSheet sheet)
    {
        byte[] px = sheet.RgbaTopLeft;
        for (int i = 3; i < px.Length; i += 4)
        {
            if (px[i] > 0)
                return true;
        }

        return false;
    }

    /// <summary>Flips a top-left RGBA buffer to bottom-left (GL / <see cref="Texture2D"/> upload order).</summary>
    public static byte[] FlipVertical(byte[] src, int width, int height)
    {
        int stride = width * 4;
        var dst = new byte[src.Length];
        for (int y = 0; y < height; y++)
            Buffer.BlockCopy(src, y * stride, dst, (height - 1 - y) * stride, stride);
        return dst;
    }
}
