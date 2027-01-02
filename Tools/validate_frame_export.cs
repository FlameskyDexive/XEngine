#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_frame_export.cs
// Decode the on-disk PNG separately, including chunk CRCs, alpha and the first pixel of every row.
using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using XEngine.Runtime.AssetBundles;
using XEngine.Runtime.Capture;

static void Check(bool ok, string label)
{
    if (!ok) throw new InvalidDataException(label);
}

static void CheckPng(byte[] file, int width, int height, byte[] pixels, bool unfiltered)
{
    ReadOnlySpan<byte> png = file;
    Check(png[..8].SequenceEqual(new byte[] {137,80,78,71,13,10,26,10}), "PNG signature");
    int count = 0, position = 8;
    using var compressed = new MemoryStream();
    while (position < png.Length)
    {
        int n = BinaryPrimitives.ReadInt32BigEndian(png.Slice(position));
        var chunk = png.Slice(position + 4, checked(n + 4));
        var tag = chunk[..4];
        uint crc = 0xffffffffu;
        foreach (byte value in chunk) crc = Crc32Algorithm.Update(crc, value);
        Check(BinaryPrimitives.ReadUInt32BigEndian(png[(position+8+n)..]) == ~crc, "Wrong chunk CRC");
        if (count == 0)
        {
            Check(tag.SequenceEqual("IHDR"u8) && n == 13, "Missing header");
            Check(BinaryPrimitives.ReadInt32BigEndian(chunk[4..]) == width &&
                  BinaryPrimitives.ReadInt32BigEndian(chunk[8..]) == height &&
                  chunk[12..].SequenceEqual(new byte[] {8,6,0,0,0}), "Expected RGBA8");
        }
        else if (tag.SequenceEqual("IDAT"u8)) compressed.Write(chunk[4..]);
        else Check(tag.SequenceEqual("IEND"u8) && n == 0 && position + 12 == png.Length, "Invalid final chunk");
        position += n + 12;
        count++;
    }
    Check(count >= 3 && png[^8..^4].SequenceEqual("IEND"u8), "Incomplete PNG");
    compressed.Position = 0;
    using var reader = new ZLibStream(compressed, CompressionMode.Decompress);
    var row = new byte[width * 4];
    for (int y = 0; y < height; y++)
    {
        int method = reader.ReadByte();
        Check(method == 0 || (!unfiltered && method == 1), "Unexpected filter");
        reader.ReadExactly(row);
        if (method == 1)
            for (int i = 4; i < row.Length; i++)
                row[i] = unchecked((byte)(row[i] + row[i-4]));
        Check(row.AsSpan().SequenceEqual(pixels.AsSpan(y * row.Length, row.Length)), $"Row {y} differs");
    }
    Check(reader.ReadByte() == -1, "Unexpected bytes at the end of image");
}

var directory = Directory.CreateTempSubdirectory("xengine-capture-");
try
{
    using var reuse = new MemoryStream();
    string path = Path.Join(directory.FullName, "frame.png");
    var random = new Random(559);
    foreach (int width in new[] {1, 3, 63, 64, 65, 71, 72, 73, 1025, 3840, 19})
    {
        const int height = 19;
        byte[] input = new byte[width * height * 4];
        random.NextBytes(input);
        input[0] = 255;
        input[3] = 0;
        input[^1] = 255;
        string expected = Convert.ToHexStringLower(SHA256.HashData(input));
        PngEncoder.Write(path, input, width, height, reuse);
        CheckPng(File.ReadAllBytes(path), width, height, input, false);
        CheckPng(PngEncoder.Encode(input, width, height), width, height, input, true);
        Check(CaptureColorSpace.PixelDigest(input) == expected, "Input was modified or digest changed");
    }
    using var output = new MemoryStream();
    var options = new XEngine.Runtime.CaptureOptions
    {
        Width = 3, Height = 7, OutputDirectory = directory.FullName, RawFrameStream = output
    };
    MemoryStream? compression = null;
    byte[] first = new byte[options.Width * options.Height * 4];
    random.NextBytes(first);
    byte[] second = (byte[])first.Clone();
    Array.Reverse(second);
    options.WriteFrame(0, first, ref compression);
    options.WriteFrame(1, second, ref compression);
    Check(compression == null && !File.Exists(Path.Join(directory.FullName, "frame-000000.png")),
        "Streaming created a PNG or allocated compression state");
    var bytes = output.ToArray().AsSpan();
    Check(output.CanWrite && bytes[..first.Length].SequenceEqual(first) && bytes[first.Length..].SequenceEqual(second),
        "Invalid raw frames");
    try
    {
        options.WriteFrame(2, first[..^1], ref compression);
        throw new InvalidDataException("Partial streamed frame accepted");
    }
    catch (ArgumentException) { }
    Check(output.Length == first.Length * 2, "Partial frame reached output");
    options.RawFrameStream = null;
    options.WriteFrame(0, first, ref compression);
    compression?.Dispose();
    CheckPng(File.ReadAllBytes(Path.Join(directory.FullName, "frame-000000.png")), 3, 7, first, false);
    Console.WriteLine("PASS PNG round trips, CRCs, buffer reuse, ordered RGBA streaming and partial-frame rejection.");
}
finally
{
    directory.Delete(recursive: true);
}
