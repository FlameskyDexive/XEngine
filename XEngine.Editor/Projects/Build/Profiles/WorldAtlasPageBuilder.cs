// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using XEngine.Editor.Build.Android;
using XEngine.Runtime;
using XEngine.Runtime.AssetStreaming;
using XEngine.Runtime.Capture;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.Build.Profiles;

/// <summary>Store a compact resident filter of each map. Split the artist's original
/// encoded image at byte boundaries. This avoids another lossy recompression and
/// does not require any GPU block-compression feature on the target device.</summary>
internal static class WorldAtlasPageBuilder
{
    internal static byte[] Cook(byte[] source, bool handheld, AndroidTextureEncoderDescriptor? etc = null)
        => Cook(source, handheld, etc, out _);

    internal static byte[] Cook(byte[] source, bool handheld, AndroidTextureEncoderDescriptor? etc, out bool cacheable)
    {
        cacheable = true;
        // Even with a configured tool the desktop build keeps original pixels.
        if (!handheld) etc = null;
        int fragment = handheld ? 256 << 10 : 1 << 20;
        int preview = handheld ? 256 : 512;
        using var input = new MemoryStream(source, writable: false);
        using var reader = new BinaryReader(input);
        if (!reader.ReadBytes(8).AsSpan().SequenceEqual(WorldTextureAtlas.Signature))
            throw new InvalidDataException("Invalid image set");
        using var metadata = new MemoryStream();
        using var writer = new BinaryWriter(metadata, Encoding.UTF8, leaveOpen: true);
        writer.Write(etc != null ? WorldTextureAtlas.VariantSignature : WorldTextureAtlas.PagedSignature);
        int sets = reader.ReadInt32(), channels = reader.ReadInt32(), srgb = reader.ReadInt32();
        WorldTextureAtlas.Validate(sets, channels, srgb);
        writer.Write(sets);
        writer.Write(channels);
        writer.Write(srgb);

        var pages = new List<byte[]>();
        for (int index = 0; index < sets * channels; index++)
        {
            int size = reader.ReadInt32();
            if (size is <= 0 or > 256 << 20 || size > input.Length - input.Position)
                throw new InvalidDataException("Invalid atlas image length");
            int offset = (int)input.Position;
            using var image = new MemoryStream(source, offset, size, writable: false);
            var decoded = Texture2D.DecodeForUpload(image);
            int width = (int)decoded.Width, height = (int)decoded.Height;
            WorldTextureAtlas.ValidateMap(width, height);
            writer.Write(width);
            writer.Write(height);
            byte[] low = decoded.Pixels;
            bool color = ((srgb >> (index % channels)) & 1) != 0;
            while (Math.Max(width, height) > preview)
            {
                low = WorldTexturePageBuilder.Reduce(low, width, height, color);
                width = Math.Max(1, width >> 1);
                height = Math.Max(1, height >> 1);
            }
            writer.Write(width);
            writer.Write(height);
            int first = pages.Count;
            if (width < decoded.Width || height < decoded.Height)
            {
                for (int i = 0; i < size; i += fragment)
                    pages.Add(source.AsSpan(offset + i, Math.Min(size - i, fragment)).ToArray());
            }
            writer.Write(pages.Count - first);
            if (etc != null)
            {
                int start = pages.Count;
                byte format = 0;
                int originalWidth = (int)decoded.Width, originalHeight = (int)decoded.Height;
                if (start > first && ((originalWidth | originalHeight) & 3) == 0)
                {
                    try
                    {
                        format = AppendEtc2(etc, pages, decoded.Pixels, originalWidth, originalHeight, color, fragment);
                    }
                    catch (Exception ex) when (ex is InvalidDataException or IOException or TimeoutException or System.ComponentModel.Win32Exception)
                    {
                        pages.RemoveRange(start, pages.Count - start);
                        cacheable = false;
                        Debug.LogWarning($"[Atlas] ETC2 failed for image {index}, keeping original pages: {ex.Message}");
                    }
                }
                writer.Write(pages.Count - start);
                writer.Write(format);
            }
            using var packed = new MemoryStream();
            using (var zip = new ZLibStream(packed, CompressionLevel.Fastest, leaveOpen: true))
                zip.Write(low);
            writer.Write(checked((int)packed.Length));
            writer.Write(packed.GetBuffer().AsSpan(0, (int)packed.Length));
            input.Position += size;
        }
        writer.Write(source.AsSpan((int)input.Position));
        writer.Flush();
        return WorldPageArchive.Create(metadata.GetBuffer().AsSpan(0, (int)metadata.Length), pages, compress: etc != null);
    }

    // Pack whole block rows. Each page can go straight from the page cache
    // into the command queue. Several small tail mips may fit in one page.
    private static byte AppendEtc2(AndroidTextureEncoderDescriptor encoder, List<byte[]> pages, byte[] pixels,
        int width, int height, bool srgb, int fragment)
    {
        bool alpha = false;
        for (int i = 3; i < pixels.Length; i += 4)
            if (pixels[i] != 255) { alpha = true; break; }
        byte kind = alpha ? (byte)2 : (byte)1;
        var format = WorldTextureAtlas.Etc2Format(kind, srgb);
        string encoding = alpha ? (srgb ? "SRGBA8" : "RGBA8") : (srgb ? "SRGB8" : "RGB8");
        var temp = Directory.CreateTempSubdirectory("xe-atlas-etc-");
        try
        {
            int jobs = Math.Clamp(Environment.ProcessorCount / 2, 1, 8);
            using var page = new MemoryStream(fragment);
            for (int mip = 0; ; mip++)
            {
                string input = Path.Combine(temp.FullName, $"{mip}.png");
                string output = Path.Combine(temp.FullName, $"{mip}.ktx");
                // DecodeForUpload already established the GPU row order.
                PngEncoder.Write(input, pixels, width, height);
                byte[] bytes = AndroidTexturePayloadEncoder.EncodeEtcLevel(encoder, input, output,
                    format, width, height, encoding, srgb && !alpha ? "rec709" : "numeric", 55, jobs);
                int rowBytes = Texture.GetDataSize(format, (uint)width, 1);
                for (int start = 0; start < bytes.Length;)
                {
                    int remaining = fragment - (int)page.Length;
                    if (remaining < rowBytes)
                    {
                        pages.Add(page.ToArray());
                        page.SetLength(0);
                        remaining = fragment;
                    }
                    int n = Math.Min(remaining / rowBytes * rowBytes, bytes.Length - start);
                    page.Write(bytes.AsSpan(start, n));
                    start += n;
                }
                if (width == 1 && height == 1) break;
                pixels = WorldTexturePageBuilder.Reduce(pixels, width, height, srgb);
                width = Math.Max(1, width >> 1);
                height = Math.Max(1, height >> 1);
            }
            if (page.Length != 0) pages.Add(page.ToArray());
            return kind;
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }
}
