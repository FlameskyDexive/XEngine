// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using RectpackSharp;

namespace XEngine.Runtime.Resources;

/// <summary>One source rectangle to pack. <see cref="SourceId"/> is the stable Sprite GUID/sub-asset id.</summary>
public readonly struct SpriteAtlasPackRequest
{
    public SpriteAtlasPackRequest(string sourceId, int width, int height)
    {
        SourceId = sourceId;
        Width = width;
        Height = height;
    }

    public string SourceId { get; }
    public int Width { get; }
    public int Height { get; }
}

public readonly struct SpriteAtlasPackSettings
{
    public int Padding { get; init; }
    public int Extrude { get; init; }
    public int MaxSize { get; init; }
    public bool Trim { get; init; }

    public static SpriteAtlasPackSettings Default => new() { Padding = 2, MaxSize = 2048 };
}

public readonly struct SpriteAtlasPackedRect
{
    public string SourceId { get; init; }
    public int X { get; init; }
    public int Y { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public bool Rotated { get; init; }
}

public readonly struct SpriteAtlasPackResult
{
    public int Width { get; init; }
    public int Height { get; init; }
    public SpriteAtlasPackedRect[] Rects { get; init; }

    public SpriteAtlasPackedRect Find(string sourceId)
    {
        SpriteAtlasPackedRect[] rects = Rects ?? Array.Empty<SpriteAtlasPackedRect>();
        for (int i = 0; i < rects.Length; i++)
        {
            if (rects[i].SourceId == sourceId)
                return rects[i];
        }

        throw new InvalidOperationException($"Sprite '{sourceId}' was not packed into the atlas.");
    }
}

/// <summary>
/// Deterministic rectangle packer for <see cref="SpriteAtlas"/>. Uses MIT RectpackSharp and never
/// rotates sprites (nine-slice, normals, and pixel-perfect sampling stay axis-aligned).
/// </summary>
public static class SpriteAtlasPacker
{
    // Keep even a full RGBA8 page within the signed byte-count range of the texture APIs.
    public const int MaxPageSize = 16384;

    public static SpriteAtlasPackResult Pack(ReadOnlySpan<SpriteAtlasPackRequest> sources, SpriteAtlasPackSettings settings)
    {
        if (sources.Length == 0)
            return new SpriteAtlasPackResult { Width = 0, Height = 0, Rects = Array.Empty<SpriteAtlasPackedRect>() };

        int maxSize = settings.MaxSize == 0 ? SpriteAtlasPackSettings.Default.MaxSize : settings.MaxSize;
        if (maxSize < 1 || maxSize > MaxPageSize)
            throw new InvalidOperationException($"Atlas MaxSize must be between 1 and {MaxPageSize}.");
        if (settings.Padding < 0 || settings.Extrude < 0)
            throw new InvalidOperationException("Atlas Padding and Extrude cannot be negative.");
        int extrude = settings.Extrude;
        long margin = settings.Padding + 2L * extrude;
        long remaining = (long)maxSize * maxSize;
        var ids = new HashSet<string>(sources.Length, StringComparer.Ordinal);
        var working = new PackingRectangle[sources.Length];
        for (int i = 0; i < sources.Length; i++)
        {
            SpriteAtlasPackRequest src = sources[i];
            if (string.IsNullOrWhiteSpace(src.SourceId))
                throw new InvalidOperationException($"Sprite at index {i} has no source ID.");
            if (!ids.Add(src.SourceId))
                throw new InvalidOperationException($"Duplicate sprite source ID '{src.SourceId}'.");
            if (src.Width <= 0 || src.Height <= 0)
                throw new InvalidOperationException($"Sprite '{src.SourceId}' has a non-positive size.");

            long packedW = src.Width + margin;
            long packedH = src.Height + margin;
            if (packedW > maxSize || packedH > maxSize)
                throw new InvalidOperationException($"Sprite '{src.SourceId}' needs {packedW}x{packedH} with padding " +
                    $"and extrusion, exceeding atlas MaxSize {maxSize}. Reduce the sprite size or margins.");
            remaining -= packedW * packedH;
            if (remaining < 0)
                throw PageFull(sources.Length, maxSize);

            working[i] = new PackingRectangle
            {
                Id = i,
                Width = (uint)packedW,
                Height = (uint)packedH,
            };
        }

        PackingRectangle bounds;
        try
        {
            RectanglePacker.Pack(
                working,
                out bounds,
                PackingHints.FindBest,
                acceptableDensity: 1,
                stepSize: 1,
                maxBoundsWidth: (uint)maxSize,
                maxBoundsHeight: (uint)maxSize);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw PageFull(sources.Length, maxSize, ex);
        }

        if (bounds.Width == 0 || bounds.Height == 0 || bounds.Width > maxSize || bounds.Height > maxSize)
            throw PageFull(sources.Length, maxSize);
        var rects = new SpriteAtlasPackedRect[sources.Length];
        for (int i = 0; i < working.Length; i++)
        {
            int id = (int)working[i].Id;
            if ((uint)id >= (uint)sources.Length || rects[id].Width != 0 ||
                (long)working[i].X + working[i].Width > bounds.Width ||
                (long)working[i].Y + working[i].Height > bounds.Height)
                throw new InvalidOperationException("Atlas packing produced an invalid rectangle.");
            SpriteAtlasPackRequest src = sources[id];
            rects[id] = new SpriteAtlasPackedRect
            {
                SourceId = src.SourceId,
                X = (int)working[i].X + extrude,
                Y = (int)working[i].Y + extrude,
                Width = src.Width,
                Height = src.Height,
                Rotated = false,
            };
        }

        return new SpriteAtlasPackResult
        {
            Width = (int)bounds.Width,
            Height = (int)bounds.Height,
            Rects = rects,
        };
    }

    private static InvalidOperationException PageFull(int count, int maxSize, Exception? inner = null)
        => new($"Could not pack {count} sprites on one {maxSize}x{maxSize} atlas page. " +
            "Increase MaxSize, reduce padding or split the sprites across atlases.", inner);
}
