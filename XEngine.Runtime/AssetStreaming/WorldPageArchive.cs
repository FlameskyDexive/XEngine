// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;

using XEngine.Runtime.AssetBundles;
using XEngine.Runtime.Resources;

namespace XEngine.Runtime.AssetStreaming;

/// <summary>Optional host support for previewing source assets through the player page reader.</summary>
internal interface IWorldPagePreview
{
    WorldPageArchive? PreviewWorldAsset(TextAsset source);
}

/// <summary>Content identity, transfer size, decoded size, and checksum of one independent page.</summary>
public readonly record struct WorldPageInfo(Guid Id, int StoredBytes, int DecodedBytes, uint Checksum, bool Compressed)
{
    public string Path => $"WorldPages/{Id:N}.bin";
}

/// <summary>
/// A compact, always-available directory and optional resident data, followed by independent
/// payloads in the editor. A player build moves the payloads out of its startup archive. File
/// names are derived from the payload, so identical pages can be shared across resources.
/// </summary>
public sealed class WorldPageArchive
{
    public const int MaxPageBytes = 16 * 1024 * 1024;
    private const int HeaderBytes = 24;
    private const int RecordBytes = 32;
    private static ReadOnlySpan<byte> Signature => "XWPAGE1\0"u8;

    private readonly WorldPageInfo[] _pages;
    private readonly int[]? _offsets;
    private readonly byte[] _storage;
    private readonly IAssetStreamProvider? _provider;
    private readonly string[] _roots;
    private readonly string? _artifact;
    public int Count => _pages.Length;
    public bool External => _offsets == null;
    public ReadOnlyMemory<byte> Metadata { get; }
    public WorldPageInfo this[int index] => _pages[index];

    public static bool HasSignature(ReadOnlySpan<byte> bytes) => bytes.StartsWith(Signature);

    /// <summary>By default external pages are served by the player that loaded this asset.
    /// An explicit provider, if supplied, is owned by the caller and rooted at Content.</summary>
    public WorldPageArchive(byte[] bytes, IAssetStreamProvider? provider = null)
        : this(bytes, provider, null, bytes?.Length ?? 0) { }

    internal static WorldPageArchive? Preview(TextAsset source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return !HasSignature(source.AsSpan()) && AssetDatabase.Current is IWorldPagePreview host
            ? host.PreviewWorldAsset(source) : null;
    }

    // Preview a content-addressed inline artifact without loading its detail pages.
    // The host controls this path. No filename is ever taken from asset metadata.
    internal static WorldPageArchive OpenArtifact(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length is < HeaderBytes or > int.MaxValue) throw new InvalidDataException("Invalid artifact length");
        Span<byte> header = stackalloc byte[HeaderBytes];
        file.ReadExactly(header);
        if (!HasSignature(header) || BinaryPrimitives.ReadInt32LittleEndian(header[8..]) != 0)
            throw new InvalidDataException("Expected an inline world artifact");
        int count = BinaryPrimitives.ReadInt32LittleEndian(header[12..]);
        int length = BinaryPrimitives.ReadInt32LittleEndian(header[16..]);
        long size = HeaderBytes + (long)length + count * (long)RecordBytes;
        if (count < 0 || length < 0 || size > file.Length)
            throw new InvalidDataException("Invalid artifact directory");
        byte[] directory = GC.AllocateUninitializedArray<byte>((int)size);
        header.CopyTo(directory);
        file.ReadExactly(directory.AsSpan(HeaderBytes));
        return new WorldPageArchive(directory, null, path, (int)file.Length);
    }

    private WorldPageArchive(byte[] bytes, IAssetStreamProvider? provider, string? artifact, int storageLength)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        _artifact = artifact;
        _storage = bytes;
        _roots = [string.Empty];
        if (bytes.Length < HeaderBytes || !HasSignature(bytes))
            throw new InvalidDataException("Missing world page directory");
        int external = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(8));
        int count = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(12));
        int metaLength = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(16));
        long start = HeaderBytes + (long)metaLength + (long)RecordBytes * count;
        if ((uint)external > 1 || count < 0 || metaLength < 0 || start > bytes.Length
            || BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(20)) != RecordBytes)
            throw new InvalidDataException("Invalid world page directory size");
        Metadata = bytes.AsMemory(HeaderBytes, metaLength);
        _pages = new WorldPageInfo[count];
        if (external == 0)
            _offsets = new int[count];
        else
        {
            if (provider == null && AssetDatabase.Current is PlayerAssetBackendBase player)
            {
                (provider, _roots) = player.WorldPageSource();
                // In browser players the boot VFS contains only the startup
                // package. HTTP is already rooted at the selected Content.
                if (OperatingSystem.IsBrowser() && provider is MiniGamePackageFileProvider &&
                    Platforms.Browser.BrowserAssetHost.Content is { } http)
                {
                    provider = http;
                    _roots = [string.Empty];
                }
            }
            _provider = provider;
        }

        int cursor = (int)start;
        for (int i = 0; i < count; i++)
        {
            var record = bytes.AsSpan(HeaderBytes + metaLength + RecordBytes * i, RecordBytes);
            int stored = BinaryPrimitives.ReadInt32LittleEndian(record[16..]);
            int decoded = BinaryPrimitives.ReadInt32LittleEndian(record[20..]);
            uint checksum = BinaryPrimitives.ReadUInt32LittleEndian(record[24..]);
            int codec = BinaryPrimitives.ReadInt32LittleEndian(record[28..]);
            if (stored is <= 0 or > MaxPageBytes || decoded is <= 0 or > MaxPageBytes ||
                (uint)codec > 1 || (codec == 0 && stored != decoded))
                throw new InvalidDataException($"Invalid page sizes or codec at {i}");
            _pages[i] = new(new Guid(record[..16]), stored, decoded, checksum, codec == 1);
            if (_offsets == null) continue;
            if (stored > storageLength - cursor) throw new InvalidDataException($"Missing world page {i}");
            _offsets[i] = cursor;
            cursor += stored;
        }
        if (cursor != storageLength) throw new InvalidDataException("Unexpected trailing world page data");
    }

    /// <summary>Emit the same portable inline archive from an importer or a runtime tool.</summary>
    public static byte[] Create(ReadOnlySpan<byte> metadata, IReadOnlyList<byte[]> pages, bool compress = true)
    {
        ArgumentNullException.ThrowIfNull(pages);
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        writer.Write(Signature);
        writer.Write(0);
        writer.Write(pages.Count);
        writer.Write(metadata.Length);
        writer.Write(RecordBytes);
        writer.Write(metadata);
        long records = buffer.Position;
        buffer.SetLength(records + checked(pages.Count * RecordBytes));
        buffer.Position = buffer.Length;
        for (int i = 0; i < pages.Count; i++)
        {
            var raw = pages[i];
            if (raw == null || raw.Length is <= 0 or > MaxPageBytes)
                throw new ArgumentOutOfRangeException(nameof(pages));
            byte[] encoded = raw;
            if (compress)
            {
                using var zip = new MemoryStream();
                using (var encoder = new ZLibStream(zip, CompressionLevel.Fastest, leaveOpen: true))
                    encoder.Write(raw);
                if (zip.Length < raw.Length) encoded = zip.ToArray();
            }

            buffer.Position = records + i * RecordBytes;
            writer.Write(PortableSha256.HashData(encoded).AsSpan(0, 16));
            writer.Write(encoded.Length);
            writer.Write(raw.Length);
            writer.Write(Crc32Algorithm.Compute(encoded));
            writer.Write(ReferenceEquals(raw, encoded) ? 0 : 1);
            buffer.Position = buffer.Length;
            writer.Write(encoded);
        }
        return buffer.ToArray();
    }

    /// <summary>Called by the platform packer. Validate data before publishing any page.</summary>
    public byte[] Extract(Action<WorldPageInfo, ReadOnlyMemory<byte>> emit)
    {
        ArgumentNullException.ThrowIfNull(emit);
        if (_offsets == null || _artifact != null) throw new InvalidOperationException("Expected an in-memory inline archive");
        for (int i = 0; i < Count; i++)
        {
            var info = _pages[i];
            var encoded = _storage.AsMemory(_offsets[i], info.StoredBytes);
            if (Crc32Algorithm.Compute(encoded.Span) != info.Checksum ||
                new Guid(PortableSha256.HashData(encoded.Span).AsSpan(0, 16)) != info.Id)
                throw new InvalidDataException($"Invalid payload for {info.Id}");
            emit(info, encoded);
        }
        byte[] directory = _storage.AsSpan(0, HeaderBytes + Metadata.Length + RecordBytes * Count).ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(directory.AsSpan(8), 1);
        return directory;
    }

    /// <summary>Reads one page. Native packages may use synchronous opens, so both IO and
    /// decoding run off the render thread. Browser fetches always use the asynchronous provider.</summary>
    public Task<byte[]> ReadAsync(int index, CancellationToken token = default)
    {
        if ((uint)index >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(index));
        if (OperatingSystem.IsBrowser()) return ReadCore(index, token);
        return Task.Run(() => ReadCore(index, token), token);
    }

    private async Task<byte[]> ReadCore(int index, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var info = _pages[index];
        byte[] input;
        int offset;
        if (_artifact != null)
        {
            using var file = File.OpenRead(_artifact);
            file.Position = _offsets![index];
            input = GC.AllocateUninitializedArray<byte>(info.StoredBytes);
            file.ReadExactly(input);
            offset = 0;
        }
        else if (_offsets != null)
        {
            input = _storage;
            offset = _offsets[index];
        }
        else
        {
            if (_provider == null) throw new InvalidOperationException("No world page provider mounted");
            Stream? result = null;
            string path = info.Path;
            foreach (string root in _roots)
            {
                result = await _provider.OpenReadAsync(AssetStreamPath.Combine(root, path), token);
                if (result != null) break;
            }
            using var source = result ?? throw new FileNotFoundException(path);
            if (source.CanSeek && source.Length - source.Position != info.StoredBytes)
                throw new InvalidDataException($"Truncated world page {info.Id}");
            if (source is HttpAssetStreamProvider.ResponseBuffer response && response.Position == 0)
                input = response.Payload;
            else
            {
                input = GC.AllocateUninitializedArray<byte>(info.StoredBytes);
                await source.ReadExactlyAsync(input, token);
            }
            offset = 0;
        }
        token.ThrowIfCancellationRequested();
        if (Crc32Algorithm.Compute(input, offset, info.StoredBytes) != info.Checksum)
            throw new InvalidDataException($"Corrupt world page {info.Id}");
        if (!info.Compressed)
            return _offsets == null || _artifact != null ? input : input.AsSpan(offset, info.StoredBytes).ToArray();
        byte[] output = GC.AllocateUninitializedArray<byte>(info.DecodedBytes);
        using var encoded = new MemoryStream(input, offset, info.StoredBytes, writable: false);
        using var decoder = new ZLibStream(encoded, CompressionMode.Decompress);
        decoder.ReadExactly(output);
        if (decoder.ReadByte() != -1) throw new InvalidDataException("Unexpected decoded page length");
        return output;
    }
}