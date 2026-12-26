// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace XEngine.Runtime;

/// <summary>
/// Pure-managed FIPS 180-4 SHA-256 implementation with zero native OpenSSL/libcrypto dependency.
/// Required for workload-free NativeAOT mobile targets (<c>linux-bionic-*</c> on Android and
/// <c>linux-ohos-*</c> on HarmonyOS) where <c>System.Security.Cryptography.SHA256</c> invokes
/// <c>InitializeOpenSSLShim</c> and aborts the process when <c>libssl</c> is unavailable.
/// </summary>
public static class PortableSha256
{
    public const int DigestLength = 32;

    private static ReadOnlySpan<uint> RoundConstants =>
    [
        0x428a2f98u, 0x71374491u, 0xb5c0fbcfu, 0xe9b5dba5u, 0x3956c25bu, 0x59f111f1u, 0x923f82a4u, 0xab1c5ed5u,
        0xd807aa98u, 0x12835b01u, 0x243185beu, 0x550c7dc3u, 0x72be5d74u, 0x80deb1feu, 0x9bdc06a7u, 0xc19bf174u,
        0xe49b69c1u, 0xefbe4786u, 0x0fc19dc6u, 0x240ca1ccu, 0x2de92c6fu, 0x4a7484aau, 0x5cb0a9dcu, 0x76f988dau,
        0x983e5152u, 0xa831c66du, 0xb00327c8u, 0xbf597fc7u, 0xc6e00bf3u, 0xd5a79147u, 0x06ca6351u, 0x14292967u,
        0x27b70a85u, 0x2e1b2138u, 0x4d2c6dfcu, 0x53380d13u, 0x650a7354u, 0x766a0abbu, 0x81c2c92eu, 0x92722c85u,
        0xa2bfe8a1u, 0xa81a664bu, 0xc24b8b70u, 0xc76c51a3u, 0xd192e819u, 0xd6990624u, 0xf40e3585u, 0x106aa070u,
        0x19a4c116u, 0x1e376c08u, 0x2748774cu, 0x34b0bcb5u, 0x391c0cb3u, 0x4ed8aa4au, 0x5b9cca4fu, 0x682e6ff3u,
        0x748f82eeu, 0x78a5636fu, 0x84c87814u, 0x8cc70208u, 0x90befffau, 0xa4506cebu, 0xbef9a3f7u, 0xc67178f2u,
    ];

    public static byte[] HashData(ReadOnlySpan<byte> source)
    {
        var digest = new byte[DigestLength];
        HashData(source, digest);
        return digest;
    }

    public static int HashData(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        if (destination.Length < DigestLength)
            throw new ArgumentException($"Destination must be at least {DigestLength} bytes.", nameof(destination));

        var hasher = Incremental.Create();
        hasher.AppendData(source);
        hasher.TryGetHashAndReset(destination, out int written);
        return written;
    }

    public static byte[] HashData(Stream source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var hasher = Incremental.Create();
        byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            while (true)
            {
                int read = source.Read(buffer, 0, buffer.Length);
                if (read == 0)
                    break;
                hasher.AppendData(buffer.AsSpan(0, read));
            }
            return hasher.GetHashAndReset();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public static async ValueTask<byte[]> HashDataAsync(Stream source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        var hasher = Incremental.Create();
        byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            while (true)
            {
                int read = await source.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                    break;
                hasher.AppendData(buffer.AsSpan(0, read));
            }
            return hasher.GetHashAndReset();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.NoOptimization)]
    public static bool FixedTimeEquals(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right)
    {
        if (left.Length != right.Length)
            return false;

        int accumulator = 0;
        for (int i = 0; i < left.Length; i++)
            accumulator |= left[i] ^ right[i];
        return accumulator == 0;
    }

    [InlineArray(64)]
    private struct Block64
    {
        private byte _element0;
    }

    public struct Incremental
    {
        private uint _h0, _h1, _h2, _h3, _h4, _h5, _h6, _h7;
        private ulong _totalBytes;
        private int _bufferedBytes;
        private Block64 _block;
        private bool _initialized;

        public static Incremental Create()
        {
            var hasher = new Incremental();
            hasher.Reset();
            return hasher;
        }

        public void Reset()
        {
            _h0 = 0x6a09e667u;
            _h1 = 0xbb67ae85u;
            _h2 = 0x3c6ef372u;
            _h3 = 0xa54ff53au;
            _h4 = 0x510e527fu;
            _h5 = 0x9b05688cu;
            _h6 = 0x1f83d9abu;
            _h7 = 0x5be0cd19u;
            _totalBytes = 0;
            _bufferedBytes = 0;
            _initialized = true;
        }

        public void AppendData(ReadOnlySpan<byte> data)
        {
            if (!_initialized)
                Reset();
            if (data.IsEmpty)
                return;

            _totalBytes += (ulong)data.Length;
            Span<byte> block = _block;

            if (_bufferedBytes > 0)
            {
                int needed = 64 - _bufferedBytes;
                if (data.Length < needed)
                {
                    data.CopyTo(block.Slice(_bufferedBytes));
                    _bufferedBytes += data.Length;
                    return;
                }

                data.Slice(0, needed).CopyTo(block.Slice(_bufferedBytes));
                CompressBlock(block);
                _bufferedBytes = 0;
                data = data.Slice(needed);
            }

            while (data.Length >= 64)
            {
                CompressBlock(data.Slice(0, 64));
                data = data.Slice(64);
            }

            if (!data.IsEmpty)
            {
                data.CopyTo(block);
                _bufferedBytes = data.Length;
            }
        }

        public byte[] GetHashAndReset()
        {
            var digest = new byte[DigestLength];
            TryGetHashAndReset(digest, out _);
            return digest;
        }

        public bool TryGetHashAndReset(Span<byte> destination, out int bytesWritten)
        {
            if (!_initialized)
                Reset();
            if (destination.Length < DigestLength)
            {
                bytesWritten = 0;
                return false;
            }

            Span<byte> block = _block;
            ulong totalBits = _totalBytes << 3;

            block[_bufferedBytes++] = 0x80;
            if (_bufferedBytes > 56)
            {
                block.Slice(_bufferedBytes).Clear();
                CompressBlock(block);
                _bufferedBytes = 0;
            }

            block.Slice(_bufferedBytes, 56 - _bufferedBytes).Clear();
            BinaryPrimitives.WriteUInt64BigEndian(block.Slice(56, 8), totalBits);
            CompressBlock(block);

            BinaryPrimitives.WriteUInt32BigEndian(destination.Slice(0, 4), _h0);
            BinaryPrimitives.WriteUInt32BigEndian(destination.Slice(4, 4), _h1);
            BinaryPrimitives.WriteUInt32BigEndian(destination.Slice(8, 4), _h2);
            BinaryPrimitives.WriteUInt32BigEndian(destination.Slice(12, 4), _h3);
            BinaryPrimitives.WriteUInt32BigEndian(destination.Slice(16, 4), _h4);
            BinaryPrimitives.WriteUInt32BigEndian(destination.Slice(20, 4), _h5);
            BinaryPrimitives.WriteUInt32BigEndian(destination.Slice(24, 4), _h6);
            BinaryPrimitives.WriteUInt32BigEndian(destination.Slice(28, 4), _h7);

            Reset();
            bytesWritten = DigestLength;
            return true;
        }

        private void CompressBlock(ReadOnlySpan<byte> block)
        {
            Span<uint> w = stackalloc uint[64];
            for (int i = 0; i < 16; i++)
                w[i] = BinaryPrimitives.ReadUInt32BigEndian(block.Slice(i * 4, 4));

            for (int i = 16; i < 64; i++)
            {
                uint w15 = w[i - 15];
                uint s0 = BitOperations.RotateRight(w15, 7) ^ BitOperations.RotateRight(w15, 18) ^ (w15 >> 3);
                uint w2 = w[i - 2];
                uint s1 = BitOperations.RotateRight(w2, 17) ^ BitOperations.RotateRight(w2, 19) ^ (w2 >> 10);
                w[i] = w[i - 16] + s0 + w[i - 7] + s1;
            }

            uint a = _h0;
            uint b = _h1;
            uint c = _h2;
            uint d = _h3;
            uint e = _h4;
            uint f = _h5;
            uint g = _h6;
            uint h = _h7;

            ReadOnlySpan<uint> k = RoundConstants;
            for (int i = 0; i < 64; i++)
            {
                uint s1 = BitOperations.RotateRight(e, 6) ^ BitOperations.RotateRight(e, 11) ^ BitOperations.RotateRight(e, 25);
                uint ch = (e & f) ^ (~e & g);
                uint temp1 = h + s1 + ch + k[i] + w[i];
                uint s0 = BitOperations.RotateRight(a, 2) ^ BitOperations.RotateRight(a, 13) ^ BitOperations.RotateRight(a, 22);
                uint maj = (a & b) ^ (a & c) ^ (b & c);
                uint temp2 = s0 + maj;

                h = g;
                g = f;
                f = e;
                e = d + temp1;
                d = c;
                c = b;
                b = a;
                a = temp1 + temp2;
            }

            _h0 += a;
            _h1 += b;
            _h2 += c;
            _h3 += d;
            _h4 += e;
            _h5 += f;
            _h6 += g;
            _h7 += h;
        }
    }
}
