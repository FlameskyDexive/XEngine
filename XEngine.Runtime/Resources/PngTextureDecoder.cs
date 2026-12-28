// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Numerics;

namespace XEngine.Runtime.Resources;

// The build compressor emits non-interlaced PNG24/PNG32. Inflate those directly
// into the upload buffer, without a second full image for the native-to-managed
// copy. Other PNG variants continue through the general-purpose image loader.
internal static class PngTextureDecoder
{
    // Separate from the shared pool: keep at most one spare per size class
    // (under 32 MiB total). Larger buffers are released instead of cached.
    private static readonly ArrayPool<byte> s_pixels = ArrayPool<byte>.Create(16 << 20, 1);
    internal static void Return(byte[] buffer) => s_pixels.Return(buffer);

    internal static byte[]? TryDecode(byte[] data, uint width, uint height, int length)
    {
        ReadOnlySpan<byte> png = data;
        if (length < 256 * 1024 || png.Length < 33 ||
            png[0] != 137 || !png[1..8].SequenceEqual("PNG\r\n\u001a\n"u8) ||
            !png[8..16].SequenceEqual("\0\0\0\rIHDR"u8) ||
            png[24] != 8 || png[25] is not (2 or 6) ||
            png[26] != 0 || png[27] != 0 || png[28] != 0)
            return null;

        if (BinaryPrimitives.ReadUInt32BigEndian(png[16..]) != width ||
            BinaryPrimitives.ReadUInt32BigEndian(png[20..]) != height ||
            width == 0 || height == 0 || checked((long)width * height * 4) != length)
            throw new InvalidDataException("PNG dimensions do not match texture metadata.");

        // Validate chunk bounds before allocating. RGB with tRNS has a color
        // key, and must not take the opaque RGB expansion path.
        int first = 0, end = 0;
        for (int pos = 33; ; )
        {
            if (png.Length - pos < 12) throw new InvalidDataException("Missing PNG end chunk.");
            int count = BinaryPrimitives.ReadInt32BigEndian(png[pos..]);
            if ((uint)count > png.Length - pos - 12) throw new InvalidDataException("Invalid PNG chunk size.");
            var type = png.Slice(pos + 4, 4);
            int next = pos + count + 12;
            if (type.SequenceEqual("IEND"u8)) break;
            if (type.SequenceEqual("IDAT"u8))
            {
                if (first == 0) first = pos;
                else if (end != pos) return null;
                end = next;
            }
            else if (type.SequenceEqual("tRNS"u8) || (type[0] & 32) == 0) return null;
            pos = next;
        }
        if (first == 0) throw new InvalidDataException("Missing PNG image data.");

        byte[] buffer = s_pixels.Rent(length);
        try
        {
            using var source = new ChunkStream(data, first, end);
            using var zlib = new ZLibStream(source, CompressionMode.Decompress);
            DecodeRows(zlib, buffer.AsSpan(0, length), checked((int)width * 4), png[25] == 6 ? 4 : 3);
            if (zlib.ReadByte() >= 0) throw new InvalidDataException("Excess PNG scanlines.");
            return buffer;
        }
        catch
        {
            Return(buffer);
            throw;
        }
    }

    // Present consecutive IDAT chunks to zlib as one stream. No compressed copy.
    private sealed class ChunkStream(byte[] data, int offset, int end) : Stream
    {
        private int _remaining;
        public override int Read(byte[] buffer, int start, int count) => Read(buffer.AsSpan(start, count));
        public override int Read(Span<byte> destination)
        {
            while (_remaining == 0)
            {
                if (offset >= end) return 0;
                _remaining = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(offset));
                offset += 8;
                if (_remaining == 0) offset += 4;
            }
            int n = Math.Min(_remaining, destination.Length);
            data.AsSpan(offset, n).CopyTo(destination);
            _remaining -= n;
            offset += n;
            if (_remaining == 0) offset += 4;
            return n;
        }
        public override bool CanRead => true;
        public override bool CanWrite => false;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int start, int count) => throw new NotSupportedException();
    }

    private static void DecodeRows(Stream input, Span<byte> rgba, int stride, int channels)
    {
        // Keep RGB rows packed until all predictors have consumed the previous
        // scanline. Expand backwards in the same buffer after the last row.
        int rowBytes = stride / 4 * channels;
        int packed = rgba.Length / 4 * channels;
        Span<byte> filter = stackalloc byte[1];
        for (int pos = 0; pos < packed; pos += rowBytes)
        {
            input.ReadExactly(filter);
            Span<byte> row = rgba.Slice(pos, rowBytes);
            input.ReadExactly(row);
            int kind = filter[0];
            if (kind == 0) continue;
            if (kind > 4) throw new InvalidDataException("Unknown PNG filter.");
            if (pos == 0)
            {
                if (kind == 2) continue;
                if (kind == 4) kind = 1;
            }
            ReadOnlySpan<byte> prev = pos == 0 ? default : rgba.Slice(pos - rowBytes, rowBytes);
            // Hoist the predictor choice and the missing-neighbour cases
            // out of the inner loop, particularly for large flat UI images.
            if (kind == 1)
            {
                for (int i = channels; i < row.Length; i++)
                    row[i] = unchecked((byte)(row[i] + row[i - channels]));
            }
            else if (kind == 2)
            {
                int i = 0;
                for (; i <= row.Length - Vector<byte>.Count; i += Vector<byte>.Count)
                    (new Vector<byte>(row[i..]) + new Vector<byte>(prev[i..])).CopyTo(row[i..]);
                for (; i < row.Length; i++)
                    row[i] = unchecked((byte)(row[i] + prev[i]));
            }
            else if (kind == 3)
            {
                for (int i = 0; i < row.Length; i++)
                {
                    int left = i < channels ? 0 : row[i - channels];
                    int up = pos == 0 ? 0 : prev[i];
                    row[i] = unchecked((byte)(row[i] + ((left + up) >> 1)));
                }
            }
            else
            {
                for (int i = 0; i < channels; i++)
                    row[i] = unchecked((byte)(row[i] + prev[i]));
                for (int i = channels; i < row.Length; i++)
                    row[i] = unchecked((byte)(row[i] + Paeth(row[i - channels], prev[i], prev[i - channels])));
            }
        }
        if (channels == 3)
        {
            for (int i = packed, j = rgba.Length; i > 0;)
            {
                rgba[--j] = 255;
                rgba[--j] = rgba[--i];
                rgba[--j] = rgba[--i];
                rgba[--j] = rgba[--i];
            }
        }
    }

    private static int Paeth(int a, int b, int c)
    {
        if (a == c) return b;
        if (b == c) return a;
        int da = Math.Abs(b - c), db = Math.Abs(a - c), dc = Math.Abs(a + b - 2 * c);
        if (da <= db && da <= dc) return a;
        return db <= dc ? b : c;
    }
}
