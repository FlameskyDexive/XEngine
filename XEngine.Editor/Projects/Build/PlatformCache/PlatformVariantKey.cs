// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;

using XEngine.Editor.Projects.Settings;

namespace XEngine.Editor.Build.PlatformCache;

/// <summary>Asset categories tracked in the multi-platform derived cache.</summary>
public enum PlatformAssetKind : byte
{
    Unknown = 0,
    Texture = 1,
    Mesh = 2,
    Audio = 3,
}

/// <summary>
/// Deterministic 256-bit content-addressed key for a single platform-derived asset artifact.
/// Stored as a 64-character uppercase hex string for index/logging readability.
/// </summary>
public readonly record struct PlatformVariantKey(string Value)
{
    public const int SchemaVersion = 1;
    public const int HashByteLength = 32;

    public bool IsValid => !string.IsNullOrEmpty(Value) && Value.Length == HashByteLength * 2;

    public static PlatformVariantKey Create(
        Guid assetGuid,
        PlatformAssetKind kind,
        string sourceCacheSha256,
        string sourceMetaFingerprint,
        BuildTarget targetPlatform,
        string effectiveSettingsHash,
        string encoderIdentity)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        Span<byte> intBuf = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(intBuf, SchemaVersion);
        hash.AppendData(intBuf);

        Span<byte> guidBuf = stackalloc byte[16];
        assetGuid.TryWriteBytes(guidBuf);
        hash.AppendData(guidBuf);

        Span<byte> kindBuf = stackalloc byte[1] { (byte)kind };
        hash.AppendData(kindBuf);

        AppendLengthPrefixedUtf8(hash, sourceCacheSha256 ?? string.Empty);
        AppendLengthPrefixedUtf8(hash, sourceMetaFingerprint ?? string.Empty);

        BinaryPrimitives.WriteInt32LittleEndian(intBuf, (int)targetPlatform);
        hash.AppendData(intBuf);

        AppendLengthPrefixedUtf8(hash, effectiveSettingsHash ?? string.Empty);
        AppendLengthPrefixedUtf8(hash, encoderIdentity ?? string.Empty);

        Span<byte> digest = stackalloc byte[HashByteLength];
        hash.GetHashAndReset(digest);
        return new PlatformVariantKey(Convert.ToHexString(digest));
    }

    public static string ComputeBytesSha256(ReadOnlySpan<byte> data)
    {
        Span<byte> digest = stackalloc byte[HashByteLength];
        SHA256.HashData(data, digest);
        return Convert.ToHexString(digest);
    }

    public static string ComputeFileSha256(string filePath)
    {
        using var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read | FileShare.Delete,
            bufferSize: 64 * 1024,
            FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[64 * 1024];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            hash.AppendData(buffer.AsSpan(0, read));
        Span<byte> digest = stackalloc byte[HashByteLength];
        hash.GetHashAndReset(digest);
        return Convert.ToHexString(digest);
    }

    public static string ComputeStringSha256(string text)
        => ComputeBytesSha256(Encoding.UTF8.GetBytes(text ?? string.Empty));

    public byte[] ToBytes() => IsValid ? Convert.FromHexString(Value) : new byte[HashByteLength];

    public static PlatformVariantKey FromBytes(ReadOnlySpan<byte> bytes)
        => bytes.Length == HashByteLength ? new PlatformVariantKey(Convert.ToHexString(bytes)) : default;

    private static void AppendLengthPrefixedUtf8(IncrementalHash hash, string value)
    {
        int byteCount = Encoding.UTF8.GetByteCount(value);
        Span<byte> lenBuf = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(lenBuf, byteCount);
        hash.AppendData(lenBuf);
        if (byteCount == 0) return;

        if (byteCount <= 256)
        {
            Span<byte> stack = stackalloc byte[byteCount];
            Encoding.UTF8.GetBytes(value, stack);
            hash.AppendData(stack);
        }
        else
        {
            hash.AppendData(Encoding.UTF8.GetBytes(value));
        }
    }

    public override string ToString() => Value ?? string.Empty;
}
