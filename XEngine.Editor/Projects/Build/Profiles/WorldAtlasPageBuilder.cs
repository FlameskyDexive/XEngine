// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using XEngine.Runtime.AssetStreaming;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.Build.Profiles;

/// <summary>Store a compact resident filter of each map. Split the artist's original
/// encoded image at byte boundaries. This avoids another lossy recompression and
/// does not require any GPU block-compression feature on the target device.</summary>
internal static class WorldAtlasPageBuilder
{
    internal static byte[] Cook(byte[] source, bool handheld)
    {
        int fragment = handheld ? 256 << 10 : 1 << 20;
        int preview = handheld ? 256 : 512;
        using var input = new MemoryStream(source, writable: false);
        using var reader = new BinaryReader(input);
        if (!reader.ReadBytes(8).AsSpan().SequenceEqual(WorldTextureAtlas.Signature))
            throw new InvalidDataException("Invalid image set");
        using var metadata = new MemoryStream();
        using var writer = new BinaryWriter(metadata, Encoding.UTF8, leaveOpen: true);
        writer.Write(WorldTextureAtlas.PagedSignature);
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
            using var packed = new MemoryStream();
            using (var zip = new ZLibStream(packed, CompressionLevel.Fastest, leaveOpen: true))
                zip.Write(low);
            writer.Write(checked((int)packed.Length));
            writer.Write(packed.GetBuffer().AsSpan(0, (int)packed.Length));
            input.Position += size;
        }
        writer.Write(source.AsSpan((int)input.Position));
        writer.Flush();
        return WorldPageArchive.Create(metadata.GetBuffer().AsSpan(0, (int)metadata.Length), pages, compress: false);
    }
}
