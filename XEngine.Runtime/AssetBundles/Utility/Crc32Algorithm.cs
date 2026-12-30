// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.
//
// CRC-32 (IEEE 802.3 polynomial 0xEDB88320) used for AssetBundle file integrity and download
// verification. The algorithm itself is a public-domain standard table-driven implementation
// (informative reference: YooAsset's CRC32Algorithm, Apache-2.0, which itself mirrors zlib).

using System;
using System.Runtime.CompilerServices;
using System.Buffers.Binary;
using System.Runtime.Intrinsics.Arm;

namespace XEngine.Runtime.AssetBundles;

/// <summary>Table-driven CRC-32 (zlib polynomial). Not cryptographic - integrity only.</summary>
public static class Crc32Algorithm
{
    public const uint InitialValue = 0xFFFFFFFFu;

    private static readonly uint[] s_table = BuildTable();

    private static uint[] BuildTable()
    {
        var t = new uint[256 * 8];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++)
                c = (c & 1u) != 0u ? (0xEDB88320u ^ (c >> 1)) : (c >> 1);
            t[i] = c;
        }
        for (int i = 256; i < t.Length; i++)
        {
            uint c = t[i - 256];
            t[i] = t[c & 255] ^ (c >> 8);
        }
        return t;
    }

    /// <summary>Continue a running CRC. Start by passing <see cref="InitialValue"/> as <paramref name="crc"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Update(uint crc, byte b)
    {
        unchecked { return s_table[(crc ^ b) & 0xFF] ^ (crc >> 8); }
    }

    // ARM CRC32 uses the IEEE polynomial (the x86 SSE4.2 instruction uses CRC32C).
    internal static uint Append(uint crc, ReadOnlySpan<byte> data)
    {
        if (Crc32.Arm64.IsSupported)
        {
            while (data.Length >= 8)
            {
                crc = Crc32.Arm64.ComputeCrc32(crc, BinaryPrimitives.ReadUInt64LittleEndian(data));
                data = data[8..];
            }
        }
        else
        {
            // Slicing by eight removes the per-byte dependency chain on desktop and
            // WebAssembly. Keep a byte path for unaligned tails and short metadata.
            var t = s_table;
            while (data.Length >= 8)
            {
                uint a = crc ^ BinaryPrimitives.ReadUInt32LittleEndian(data);
                uint b = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
                crc = t[1792 + (a & 255)] ^ t[1536 + ((a >> 8) & 255)] ^
                    t[1280 + ((a >> 16) & 255)] ^ t[1024 + (a >> 24)] ^
                    t[768 + (b & 255)] ^ t[512 + ((b >> 8) & 255)] ^
                    t[256 + ((b >> 16) & 255)] ^ t[b >> 24];
                data = data[8..];
            }
        }
        foreach (byte b in data) crc = Update(crc, b);
        return crc;
    }

    /// <summary>Compute the CRC-32 of a byte span.</summary>
    public static uint Compute(ReadOnlySpan<byte> data) => ~Append(InitialValue, data);

    /// <summary>Compute the CRC-32 of a byte array segment.</summary>
    public static uint Compute(byte[] data, int offset, int length)
    {
        ArgumentNullException.ThrowIfNull(data);
        return Compute(data.AsSpan(offset, length));
    }

    /// <summary>Stream-friendly: compute CRC-32 over a file in a single sequential pass.</summary>
    public static uint ComputeFile(string path)
    {
        using var stream = new System.IO.FileStream(path, System.IO.FileMode.Open, System.IO.FileAccess.Read,
            System.IO.FileShare.Read, 8192, System.IO.FileOptions.SequentialScan);
        return Compute(stream);
    }

    /// <summary>Read to the end with a bounded buffer, leaving ownership with the caller.</summary>
    public static uint Compute(System.IO.Stream stream)
    {
        uint crc = InitialValue;
        Span<byte> buffer = stackalloc byte[8192];
        int read;
        while ((read = stream.Read(buffer)) > 0)
            crc = Append(crc, buffer[..read]);
        return ~crc;
    }
}
