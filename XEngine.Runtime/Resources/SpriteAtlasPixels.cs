// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;

using XEngine.Echo;

namespace XEngine.Runtime.Resources;

/// <summary>
/// A packed source still has its own GUID and sampler. Only explicit loads of that Texture2D
/// need the original pixels. Read immutable page bytes without resolving assets, re-entering
/// the loader, forcing a GPU readback or keeping a CPU copy of every resident atlas.
/// </summary>
internal static class SpriteAtlasPixels
{
    // One little-endian record per region, grouped by page: Guid + six UInt16s.
    internal const string Key = "$atlasCopiesV1";
    internal const int RecordSize = 16 + 6 * sizeof(ushort);

    internal static void Write(Span<byte> dst, Guid page, int x, int y, SpriteRect rect)
    {
        page.TryWriteBytes(dst);
        BinaryPrimitives.WriteUInt16LittleEndian(dst[16..], checked((ushort)x));
        BinaryPrimitives.WriteUInt16LittleEndian(dst[18..], checked((ushort)y));
        BinaryPrimitives.WriteUInt16LittleEndian(dst[20..], checked((ushort)rect.X));
        BinaryPrimitives.WriteUInt16LittleEndian(dst[22..], checked((ushort)rect.Y));
        BinaryPrimitives.WriteUInt16LittleEndian(dst[24..], checked((ushort)rect.Width));
        BinaryPrimitives.WriteUInt16LittleEndian(dst[26..], checked((ushort)rect.Height));
    }

    internal static void Restore(EchoObject source, ReadOnlySpan<byte> copies, Func<Guid, EchoObject?> read)
    {
        if (copies.Length == 0 || copies.Length % RecordSize != 0)
            throw new InvalidDataException("Invalid Sprite Atlas region table.");
        int width = checked((int)source["Width"].UIntValue);
        int height = checked((int)source["Height"].UIntValue);
        if (width == 0 || height == 0 || (TextureImageFormat)source["ImageFormat"].IntValue is not
            (TextureImageFormat.Color4b or TextureImageFormat.Color4bSrgb))
            throw new InvalidDataException("Invalid Sprite Atlas source texture.");
        byte[] pixels = new byte[checked(width * height * 4)];
        byte[] residual = source["Data"].ByteArrayValue;
        if (residual.Length != 0 && (!BrotliDecoder.TryDecompress(residual, pixels, out int count) || count != pixels.Length))
            throw new InvalidDataException("Invalid Sprite Atlas residual pixels.");

        while (!copies.IsEmpty)
        {
            var id = new Guid(copies[..16]);
            var page = read(id) ?? throw new InvalidDataException($"Missing Sprite Atlas page {id}.");
            var format = (TextureImageFormat)page["ImageFormat"].IntValue;
            if (format is not (TextureImageFormat.Color4b or TextureImageFormat.Color4bSrgb) || page.TryGet(Key, out _))
                throw new InvalidDataException($"Invalid Sprite Atlas page {id}.");
            uint w = page["Width"].UIntValue, h = page["Height"].UIntValue;
            if (w == 0 || h == 0 || w > SpriteAtlasPacker.MaxPageSize || h > SpriteAtlasPacker.MaxPageSize)
                throw new InvalidDataException($"Invalid Sprite Atlas dimensions on {id}.");
            int size = checked((int)(w * h * 4));
            byte[] data = page["Data"].ByteArrayValue;
            byte[]? rented = null;
            try
            {
                if (page.TryGet("DataEncoding", out var encoding))
                    data = Texture2D.DecodeEncodedPixels(encoding.StringValue, data, w, h, format, size, out rented);
                if (data.Length < size) throw new InvalidDataException($"Truncated Sprite Atlas page {id}.");
                do
                {
                    int x = BinaryPrimitives.ReadUInt16LittleEndian(copies[16..]);
                    int y = BinaryPrimitives.ReadUInt16LittleEndian(copies[18..]);
                    int u = BinaryPrimitives.ReadUInt16LittleEndian(copies[20..]);
                    int v = BinaryPrimitives.ReadUInt16LittleEndian(copies[22..]);
                    int cols = BinaryPrimitives.ReadUInt16LittleEndian(copies[24..]);
                    int rows = BinaryPrimitives.ReadUInt16LittleEndian(copies[26..]);
                    copies = copies[RecordSize..];
                    if (cols == 0 || rows == 0 || x + cols > width || y + rows > height || u + cols > w || v + rows > h)
                        throw new InvalidDataException($"Out-of-bounds Sprite Atlas region on {id}.");
                    for (int row = 0; row < rows; row++)
                        data.AsSpan(((v + row) * (int)w + u) * 4, cols * 4)
                            .CopyTo(pixels.AsSpan(((y + row) * width + x) * 4));
                }
                while (!copies.IsEmpty && new Guid(copies[..16]) == id);
            }
            finally
            {
                if (rented != null) PngTextureDecoder.Return(rented);
            }
        }
        source["Data"] = new EchoObject(pixels);
        source.Remove(Key);
    }
}
