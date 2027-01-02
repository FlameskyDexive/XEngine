// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;
using System.IO.Compression;
using System.Text;

using ImageMagick;

using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.Build.Profiles;

/// <summary>
/// Losslessly compresses uncompressed <see cref="Texture2D"/> Echo cache payloads at Player build
/// time so 2D sprites, UI art, and uncompressed RGBA textures do not inflate 5x-30x inside LooseFiles,
/// XEnginePak, AssetBundle, or Embedded packages.
/// <para>
/// <c>Color4b</c> / <c>Color4bSrgb</c> payloads are encoded as lossless 8-bit PNG (<c>DataEncoding="png"</c>)
/// and decoded transparently on load via <c>StbImageSharp</c> on all platforms. Other uncompressed
/// formats (such as HDR float/half or single-channel masks) use Brotli (<c>DataEncoding="brotli"</c>).
/// GPU block-compressed textures (BC7/ETC2/ASTC) and non-texture assets pass through untouched.
/// </para>
/// </summary>
internal static class BuildTexturePayloadCompressor
{
    private const int MinimumRawBytesToCompress = 4096;

    /// <summary>
    /// Transforms an Echo binary asset payload if it represents an uncompressed <see cref="Texture2D"/>
    /// whose pixel buffer benefits from lossless compression; returns <paramref name="payload"/>
    /// unchanged otherwise.
    /// </summary>
    internal static byte[] Transform(byte[] payload)
    {
        if (payload == null || payload.Length < MinimumRawBytesToCompress)
            return payload!;

        EchoObject echo;
        try
        {
            using var stream = new MemoryStream(payload, writable: false);
            using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
            echo = EchoObject.ReadFromBinary(reader);
        }
        catch
        {
            return payload;
        }

        if (echo.TagType != EchoType.Compound ||
            echo.TryGet("DataEncoding", out _) ||
            !echo.TryGet("Width", out EchoObject? widthTag) ||
            !echo.TryGet("Height", out EchoObject? heightTag) ||
            !echo.TryGet("ImageFormat", out EchoObject? formatTag) ||
            !echo.TryGet("Data", out EchoObject? dataTag) ||
            dataTag!.TagType != EchoType.ByteArray)
        {
            return payload;
        }

        var format = (TextureImageFormat)formatTag!.IntValue;
        if (Texture.IsCompressedFormat(format))
            return payload;

        int width = checked((int)widthTag!.UIntValue);
        int height = checked((int)heightTag!.UIntValue);
        if (width <= 0 || height <= 0)
            return payload;

        byte[] raw = dataTag.ByteArrayValue;
        if (raw == null || raw.Length < MinimumRawBytesToCompress)
            return payload;

        string? encoding = null;
        byte[]? compressed = null;

        if (format == TextureImageFormat.Color4b || format == TextureImageFormat.Color4bSrgb)
        {
            long expected = (long)width * height * 4;
            if (raw.Length != expected)
                return payload;

            compressed = EncodeLosslessPng(raw, width, height);
            encoding = "png";
        }
        else
        {
            compressed = EncodeBrotli(raw);
            encoding = "brotli";
        }

        // Only replace raw bytes when compression saves at least 10%.
        if (compressed == null || compressed.Length >= (raw.Length * 9) / 10)
            return payload;

        EchoObject clone = echo.Clone();
        clone["Data"] = new EchoObject(compressed);
        clone["DataEncoding"] = new EchoObject(encoding);

        using var output = new MemoryStream(compressed.Length + 512);
        using (var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true))
            clone.WriteToBinary(writer);
        return output.ToArray();
    }

    private static byte[] EncodeLosslessPng(byte[] rgba, int width, int height)
    {
        bool isOpaque = true;
        for (int i = 3; i < rgba.Length; i += 4)
        {
            if (rgba[i] != 255)
            {
                isOpaque = false;
                break;
            }
        }

        var readSettings = new PixelReadSettings((uint)width, (uint)height, StorageType.Char, PixelMapping.RGBA);
        using var image = new MagickImage();
        image.ReadPixels(rgba, readSettings);
        image.Depth = 8;
        image.Format = isOpaque ? MagickFormat.Png24 : MagickFormat.Png32;
        image.Settings.SetDefine(MagickFormat.Png, "compression-level", "6");
        image.Settings.SetDefine(MagickFormat.Png, "exclude-chunk", "all");

        using var ms = new MemoryStream();
        image.Write(ms);
        return ms.ToArray();
    }

    internal static byte[] EncodeBrotli(byte[] raw)
    {
        int maxLen = BrotliEncoder.GetMaxCompressedLength(raw.Length);
        byte[] buffer = new byte[Math.Max(64, maxLen)];
        if (BrotliEncoder.TryCompress(raw, buffer, out int written, quality: 6, window: 22))
        {
            byte[] exact = new byte[written];
            Buffer.BlockCopy(buffer, 0, exact, 0, written);
            return exact;
        }

        using var ms = new MemoryStream();
        using (var brotli = new BrotliStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            brotli.Write(raw, 0, raw.Length);
        return ms.ToArray();
    }
}
