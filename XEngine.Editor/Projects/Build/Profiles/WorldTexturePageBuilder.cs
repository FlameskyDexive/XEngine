// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Buffers.Binary;
using System.Collections.Generic;

using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Runtime.AssetStreaming;
using XEngine.Runtime.Resources;
using XEngine.Runtime.VirtualGeometry;

namespace XEngine.Editor.Build.Profiles;

/// <summary>Only material maps belonging to models that enabled virtual geometry
/// are candidates. Keep independently addressed and unrelated textures untouched.</summary>
internal static class WorldTexturePageBuilder
{
    internal static HashSet<Guid> Select(IEnumerable<AssetEntry> entries, HashSet<Guid> selected)
    {
        var worldModels = new HashSet<Guid>();
        var materials = new HashSet<Guid>();
        var candidates = new HashSet<Guid>();
        foreach (var entry in entries)
        {
            if (entry.SubAssets == null) continue;
            foreach (var feature in entry.SubAssets)
            {
                if (!selected.Contains(feature.Guid) || feature.Type != typeof(VirtualGeometryData)) continue;
                worldModels.Add(entry.Guid);
                foreach (var sub in entry.SubAssets)
                {
                    if (selected.Contains(sub.Guid) && sub.Type == typeof(Material))
                    {
                        materials.Add(sub.Guid);
                        candidates.UnionWith(sub.Dependencies);
                    }
                }
                foreach (Guid dependency in entry.Dependencies)
                    if (selected.Contains(dependency)) materials.Add(dependency);
                break;
            }
        }
        if (worldModels.Count == 0) return candidates;

        // Externally remapped materials can be separate files. Exclude shared
        // maps if any unrelated player asset also references them directly.
        foreach (var entry in entries)
        {
            if (materials.Contains(entry.Guid) && entry.MainAssetType == typeof(Material))
                candidates.UnionWith(entry.Dependencies);
        }
        candidates.IntersectWith(selected);
        foreach (var entry in entries)
        {
            if (entry.Path.StartsWith("Resources/", StringComparison.OrdinalIgnoreCase)
                || entry.Path.Contains("/Resources/", StringComparison.OrdinalIgnoreCase))
                candidates.Remove(entry.Guid);
            if (worldModels.Contains(entry.Guid)) continue;
            if (selected.Contains(entry.Guid) && !materials.Contains(entry.Guid))
                candidates.ExceptWith(entry.Dependencies);
            if (entry.SubAssets == null) continue;
            foreach (var sub in entry.SubAssets)
                if (selected.Contains(sub.Guid) && !materials.Contains(sub.Guid))
                    candidates.ExceptWith(sub.Dependencies);
        }
        return candidates;
    }

    internal static byte[] Cook(byte[] input, EchoObject echo, string content, bool handheld,
        Action<WorldPageInfo>? pageWritten = null)
    {
        if (!echo.TryGet("ImageFormat", out var f) || !echo.TryGet("Width", out var w)
            || !echo.TryGet("Height", out var h) || !echo.TryGet("Data", out var data)
            || !echo.TryGet("IsMipMapped", out _) || echo.TryGet("DataEncoding", out _)
            || echo.TryGet("TexturePages", out _) || data.TagType != EchoType.ByteArray) return input;
        var format = (TextureImageFormat)f.IntValue;
        if (format is not (TextureImageFormat.Color4b or TextureImageFormat.Color4bSrgb)) return input;

        int width = checked((int)w.UIntValue);
        int height = checked((int)h.UIntValue);
        byte[] pixels = data.ByteArrayValue;
        if (width <= 0 || height <= 0 || width > 32768 || height > 32768 ||
            (long)width * height * 4 != pixels.Length || pixels.Length < 512 * 1024) return input;

        bool srgb = format == TextureImageFormat.Color4bSrgb || !echo.TryGet("Srgb", out var color) || color.BoolValue;
        int coarse = handheld ? 128 : 256;
        var mips = new List<(int Width, int Height, byte[] Pixels)>();
        while (Math.Max(width, height) > coarse)
        {
            mips.Add((width, height, pixels));
            pixels = Reduce(pixels, width, height, srgb);
            width = Math.Max(1, width >> 1);
            height = Math.Max(1, height >> 1);
        }
        if (mips.Count == 0) return input;
        var pages = new List<byte[]>();
        byte[] directory = new byte[8 + 16 * mips.Count];
        "XWT1"u8.CopyTo(directory);
        BinaryPrimitives.WriteInt32LittleEndian(directory.AsSpan(4), mips.Count);
        for (int i = 0; i < mips.Count; i++)
        {
            var mip = mips[mips.Count - 1 - i];
            int pitch = mip.Width * 4;
            int rows = Math.Max(1, (handheld ? 128 : 512) * 1024 / pitch);
            Span<byte> record = directory.AsSpan(8 + 16 * i, 16);
            BinaryPrimitives.WriteInt32LittleEndian(record, mip.Width);
            BinaryPrimitives.WriteInt32LittleEndian(record[4..], mip.Height);
            BinaryPrimitives.WriteInt32LittleEndian(record[8..], pages.Count);
            BinaryPrimitives.WriteInt32LittleEndian(record[12..], rows);
            for (int y = 0; y < mip.Height; y += rows)
                pages.Add(mip.Pixels.AsSpan(y * pitch, Math.Min(rows, mip.Height - y) * pitch).ToArray());
        }
        var archive = new WorldPageArchive(WorldPageArchive.Create(directory, pages));
        echo["TexturePages"] = new EchoObject(BuildWorldPages.Extract(archive, content, pageWritten));
        echo["Width"] = new EchoObject((uint)width);
        echo["Height"] = new EchoObject((uint)height);
        echo["Data"] = new EchoObject(pixels);
        return BuildWorldPages.Write(echo);
    }

    // Box filter in linear light. Odd edges participate in the last sample.
    internal static byte[] Reduce(byte[] source, int width, int height, bool srgb)
    {
        int w = Math.Max(1, width >> 1), h = Math.Max(1, height >> 1);
        byte[] output = new byte[checked(w * h * 4)];
        for (int y = 0; y < h; y++)
        {
            int top = y * height / h, bottom = (y + 1) * height / h;
            for (int x = 0; x < w; x++)
            {
                int left = x * width / w, right = (x + 1) * width / w;
                int count = (bottom - top) * (right - left);
                for (int channel = 0; channel < 4; channel++)
                {
                    bool color = srgb && channel < 3;
                    int total = 0;
                    for (int sy = top; sy < bottom; sy++)
                        for (int sx = left; sx < right; sx++)
                        {
                            byte sample = source[(sy * width + sx) * 4 + channel];
                            total += color ? Linear[sample] : sample;
                        }
                    int average = (total + count / 2) / count;
                    output[(y * w + x) * 4 + channel] = color ? Srgb[average] : (byte)average;
                }
            }
        }
        return output;
    }

    private static readonly int[] Linear = DecodeTable();
    private static readonly byte[] Srgb = EncodeTable();

    private static int[] DecodeTable()
    {
        var table = new int[256];
        for (int i = 0; i < table.Length; i++)
        {
            double v = i / 255.0;
            table[i] = (int)Math.Round((v <= .04045 ? v / 12.92 : Math.Pow((v + .055) / 1.055, 2.4)) * 65535);
        }
        return table;
    }

    private static byte[] EncodeTable()
    {
        var table = new byte[65536];
        for (int i = 0; i < table.Length; i++)
        {
            double v = i / 65535.0;
            table[i] = (byte)Math.Round((v <= .0031308 ? 12.92 * v : 1.055 * Math.Pow(v, 1.0 / 2.4) - .055) * 255);
        }
        return table;
    }
}