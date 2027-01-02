using System;
using System.Buffers;
using System.IO;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using XEngine.Runtime.AssetBundles;

namespace XEngine.Runtime.Capture;

internal static class PngEncoder
{
    private static readonly byte[] Signature = [137, 80, 78, 71, 13, 10, 26, 10];

    public static void Write(string path, ReadOnlySpan<byte> rgba, int width, int height)
    {
        using var compressed = new MemoryStream();
        Write(path, rgba, width, height, compressed);
    }

    internal static void Write(string path, ReadOnlySpan<byte> rgba, int width, int height, MemoryStream compressed)
    {
        using var destination = File.Create(path);
        WritePng(destination, rgba, width, height, compressed, filter: width >= 64);
    }

    /// <summary>Encodes top-down 8-bit RGBA pixels as a PNG, unfiltered rows in one zlib stream.</summary>
    internal static byte[] Encode(ReadOnlySpan<byte> rgba, int width, int height)
    {
        using var png = new MemoryStream();
        using var compressed = new MemoryStream();
        WritePng(png, rgba, width, height, compressed, filter: false);
        return png.ToArray();
    }

    private static void WritePng(Stream png, ReadOnlySpan<byte> rgba, int width, int height, MemoryStream compressed, bool filter)
    {
        if (width <= 0 || height <= 0 || (long)width * height > rgba.Length / 4)
            throw new ArgumentException("RGBA buffer does not match width/height.");

        // Write scanlines directly to zlib. Large frame sequences need a single
        // reusable compressed buffer, no duplicate raw image or IDAT copies.
        compressed.SetLength(0);
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            int stride = width * 4;
            byte[]? rented = filter ? ArrayPool<byte>.Shared.Rent(stride + 1) : null;
            try
            {
                for (int y = 0; y < height; y++)
                {
                    ReadOnlySpan<byte> row = rgba.Slice(y * stride, stride);
                    if (rented == null)
                    {
                        zlib.WriteByte(0);
                        zlib.Write(row);
                        continue;
                    }
                    Span<byte> packed = rented.AsSpan(0, stride + 1);
                    packed[0] = 1; // PNG Sub filter, four bytes per pixel.
                    SubtractLeft(row, packed[1..]);
                    zlib.Write(packed);
                }
            }
            finally
            {
                if (rented != null) ArrayPool<byte>.Shared.Return(rented);
            }
        }
        png.Write(Signature);
        WriteChunk(png, "IHDR", Header(width, height));
        WriteChunk(png, "IDAT", compressed.GetBuffer().AsSpan(0, (int)compressed.Length));
        WriteChunk(png, "IEND", []);
    }

    // Subtract the adjacent pixel in the source row, leaving the input intact
    // for its RGBA digest. The first pixel has a zero-valued left neighbour.
    private static void SubtractLeft(ReadOnlySpan<byte> row, Span<byte> result)
    {
        row[..4].CopyTo(result);
        int i = 4;
        if (System.Numerics.Vector.IsHardwareAccelerated)
        {
            for (; i <= row.Length - Vector<byte>.Count; i += Vector<byte>.Count)
            {
                var pixels = new Vector<byte>(row[i..]);
                var left = new Vector<byte>(row[(i - 4)..]);
                (pixels - left).CopyTo(result[i..]);
            }
        }
        for (; i < row.Length; i++)
            result[i] = unchecked((byte)(row[i] - row[i - 4]));
    }

    private static byte[] Header(int width, int height)
    {
        byte[] header = new byte[13];
        WriteInt(header, 0, width);
        WriteInt(header, 4, height);
        header[8] = 8;
        header[9] = 6;
        return header;
    }

    private static void WriteChunk(Stream stream, string type, ReadOnlySpan<byte> data)
    {
        WriteInt(stream, data.Length);
        byte[] typeBytes = Encoding.ASCII.GetBytes(type);
        stream.Write(typeBytes);
        stream.Write(data);
        uint crc = ~Crc32Algorithm.Append(Crc32Algorithm.Append(Crc32Algorithm.InitialValue, typeBytes), data);
        WriteInt(stream, unchecked((int)crc));
    }

    private static void WriteInt(Stream stream, int value)
    {
        stream.WriteByte((byte)(value >> 24));
        stream.WriteByte((byte)(value >> 16));
        stream.WriteByte((byte)(value >> 8));
        stream.WriteByte((byte)value);
    }

    private static void WriteInt(byte[] data, int offset, int value)
    {
        data[offset] = (byte)(value >> 24);
        data[offset + 1] = (byte)(value >> 16);
        data[offset + 2] = (byte)(value >> 8);
        data[offset + 3] = (byte)value;
    }
}
