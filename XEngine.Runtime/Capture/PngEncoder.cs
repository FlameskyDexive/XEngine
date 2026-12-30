using System;
using System.IO.Compression;
using System.IO;
using System.Text;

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
        WritePng(destination, rgba, width, height, compressed);
    }

    /// <summary>Encodes top-down 8-bit RGBA pixels as a PNG, unfiltered rows in one zlib stream.</summary>
    internal static byte[] Encode(ReadOnlySpan<byte> rgba, int width, int height)
    {
        using var png = new MemoryStream();
        using var compressed = new MemoryStream();
        WritePng(png, rgba, width, height, compressed);
        return png.ToArray();
    }

    private static void WritePng(Stream png, ReadOnlySpan<byte> rgba, int width, int height, MemoryStream compressed)
    {
        if (width <= 0 || height <= 0 || (long)width * height > rgba.Length / 4)
            throw new ArgumentException("RGBA buffer does not match width/height.");

        // Write scanlines directly to zlib. Large frame sequences need a single
        // reusable compressed buffer, no duplicate raw image or IDAT copies.
        compressed.SetLength(0);
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            for (int y = 0; y < height; y++)
            {
                zlib.WriteByte(0);
                zlib.Write(rgba.Slice(y * width * 4, width * 4));
            }
        }
        png.Write(Signature);
        WriteChunk(png, "IHDR", Header(width, height));
        WriteChunk(png, "IDAT", compressed.GetBuffer().AsSpan(0, (int)compressed.Length));
        WriteChunk(png, "IEND", []);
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
        uint crc = Crc32(typeBytes, data);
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

    private static uint Crc32(byte[] type, ReadOnlySpan<byte> data)
    {
        uint crc = 0xffffffffu;
        for (int i = 0; i < type.Length; i++) crc = Step(crc, type[i]);
        for (int i = 0; i < data.Length; i++) crc = Step(crc, data[i]);
        return crc ^ 0xffffffffu;
    }

    private static readonly uint[] CrcTable = CreateCrcTable();

    private static uint[] CreateCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            uint crc = i;
            for (int bit = 0; bit < 8; bit++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xedb88320u : crc >> 1;
            table[i] = crc;
        }
        return table;
    }

    private static uint Step(uint crc, byte value) => (crc >> 8) ^ CrcTable[(crc ^ value) & 255];
}
