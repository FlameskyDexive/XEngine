// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

using XEngine.Runtime.AssetStreaming;

namespace XEngine.Runtime.RHI.Shaders;

/// <summary>
/// Compact grouped-solid shader archive (<c>XSPK</c>) for offline Player shader packages.
/// Variants of the same shader share most of their bytecode and reflection metadata, so grouping
/// entries by shader into bounded blocks reduces duplicated data while keeping startup
/// indexing (&lt;1 ms, reading only block 0 for <c>catalog.xshadercatalog</c>) and on-demand shader
/// decompression fast and memory-bounded.
/// </summary>
public static class ShaderPackArchive
{
    public const string DefaultFileName = "shaders.xshaderpack";
    internal const uint Magic = 0x4B505358; // "XSPK" little-endian
    internal const ushort FormatVersion = 1; // Original Brotli blocks.
    internal const ushort ZLibVersion = 2; // Same index with zlib blocks, supported on browser-wasm.
    private const int WebBlockBytes = 256 * 1024;
    private const int DefaultMaxUncompressedBlockBytes = 2 * 1024 * 1024;
    private const int DefaultMergeSmallGroupThresholdBytes = 128 * 1024;
    private const int DefaultBrotliQuality = 8;
    private const int DefaultBrotliWindow = 22;

    /// <summary>
    /// Opens a read-only <see cref="IAssetStreamProvider"/> over a shader pack stream.
    /// Automatically detects <c>XSPK</c> Brotli and zlib archives and falls back to legacy
    /// ZIP-formatted <c>.xshaderpack</c> archives. Takes ownership of <paramref name="packageStream"/>.
    /// </summary>
    public static IAssetStreamProvider OpenProvider(Stream packageStream, string description)
    {
        ArgumentNullException.ThrowIfNull(packageStream);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);

        Stream seekable = EnsureSeekable(packageStream);
        try
        {
            long start = seekable.Position;
            Span<byte> header = stackalloc byte[4];
            int read = ReadUpTo(seekable, header);
            seekable.Position = start;
            if (read == 4 && BitConverter.ToUInt32(header) == Magic)
                return new ShaderPackStreamProvider(seekable, description);
            return new ZipAssetStreamProvider(seekable, description);
        }
        catch
        {
            seekable.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Writes an <c>XSPK</c> grouped-Brotli shader pack from a prepared shader directory containing
    /// <c>catalog.xshadercatalog</c> and <c>*.xshader</c> files. Returns the total bytes written.
    /// </summary>
    public static long WriteFromDirectory(string sourceDirectory, string destinationFilePath)
        => WriteFromDirectory(sourceDirectory, destinationFilePath, useZLib: false);

    /// <summary>Group related shader variants into independently readable zlib
    /// blocks for hosts without a native Brotli decoder.</summary>
    public static long WriteZLibFromDirectory(string sourceDirectory, string destinationFilePath)
        => WriteFromDirectory(sourceDirectory, destinationFilePath, useZLib: true);

    private static long WriteFromDirectory(string sourceDirectory, string destinationFilePath, bool useZLib)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationFilePath);

        string source = Path.GetFullPath(sourceDirectory);
        if (!Directory.Exists(source))
            throw new DirectoryNotFoundException($"Shader package directory is missing: {source}");

        string[] files = Directory.GetFiles(source, "*", SearchOption.TopDirectoryOnly);
        Array.Sort(files, StringComparer.Ordinal);
        if (files.Length == 0)
            throw new InvalidDataException($"Shader package directory is empty: {source}");

        // Map artifact filenames to their logical shader group via catalog.xshadercatalog so
        // variants of the same shader sit adjacent inside the same compression block.
        var groupByFile = new Dictionary<string, (string ShaderGroup, string SortKey)>(StringComparer.Ordinal);
        string? catalogFile = null;
        var entries = new List<(string FileName, string FullPath, string ShaderGroup, string SortKey)>(files.Length);

        for (int i = 0; i < files.Length; i++)
        {
            string fileName = Path.GetFileName(files[i]);
            if (string.Equals(fileName, "catalog.xshadercatalog", StringComparison.Ordinal))
            {
                catalogFile = files[i];
                break;
            }
        }

        if (catalogFile != null)
        {
            try
            {
                using var stream = File.OpenRead(catalogFile);
                ShaderArtifactCatalog catalog = ShaderArtifactCatalog.Read(stream);
                if (catalog.HasStableEntries)
                {
                    for (int i = 0; i < catalog.StableEntries.Count; i++)
                    {
                        ShaderArtifactCatalogEntry entry = catalog.StableEntries[i];
                        string? keyValue = entry.ArtifactKey.Value;
                        if (string.IsNullOrEmpty(keyValue))
                            continue;
                        string artifactFile = keyValue + ".xshader";
                        if (!groupByFile.ContainsKey(artifactFile))
                        {
                            string sortKey = $"{entry.ShaderName}|{entry.PassStableId}|{(int)entry.Backend}|{entry.CanonicalKeywordSet}|{artifactFile}";
                            groupByFile[artifactFile] = (entry.ShaderName, sortKey);
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
            {
                // Unit tests may feed synthetic catalog bytes; fall back cleanly to filename order.
            }
        }

        for (int i = 0; i < files.Length; i++)
        {
            string fileName = Path.GetFileName(files[i]);
            if (string.Equals(fileName, "catalog.xshadercatalog", StringComparison.Ordinal))
            {
                entries.Add((fileName, files[i], "\0__catalog__", "\0__catalog__"));
            }
            else if (groupByFile.TryGetValue(fileName, out (string ShaderGroup, string SortKey) info))
            {
                entries.Add((fileName, files[i], info.ShaderGroup, info.SortKey));
            }
            else
            {
                entries.Add((fileName, files[i], string.Empty, fileName));
            }
        }

        entries.Sort(static (a, b) => StringComparer.Ordinal.Compare(a.SortKey, b.SortKey));

        var rawEntries = new List<PackInputEntry>(entries.Count);
        for (int i = 0; i < entries.Count; i++)
        {
            byte[] bytes = File.ReadAllBytes(entries[i].FullPath);
            rawEntries.Add(new PackInputEntry(entries[i].FileName, entries[i].ShaderGroup, bytes));
        }

        string destination = Path.GetFullPath(destinationFilePath);
        string? directory = Path.GetDirectoryName(destination);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        string tempPath = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            long writtenBytes;
            using (var output = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                WriteEntries(output, rawEntries, useZLib);
                output.Flush();
                writtenBytes = output.Length;
            }
            File.Move(tempPath, destination, overwrite: true);
            return writtenBytes;
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch (IOException)
            {
            }
        }
    }

    internal static void WriteEntries(Stream destination, IReadOnlyList<PackInputEntry> inputEntries, bool useZLib = false)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(inputEntries);
        if (inputEntries.Count == 0)
            throw new InvalidDataException("Shader pack cannot be empty.");

        // Partition entries into solid blocks: block 0 holds catalog alone for <1 ms startup;
        // Use smaller web blocks to limit transient memory and main-thread work.
        // Keep a single oversized shader intact even if it exceeds this target.
        int blockBytes = useZLib ? WebBlockBytes : DefaultMaxUncompressedBlockBytes;
        var blocks = new List<BlockBuild>();
        BlockBuild? current = null;
        string? currentGroup = null;

        for (int i = 0; i < inputEntries.Count; i++)
        {
            PackInputEntry item = inputEntries[i];
            string normalizedPath = AssetStreamPath.Normalize(item.Path);
            bool isCatalog = string.Equals(normalizedPath, "catalog.xshadercatalog", StringComparison.Ordinal);

            bool startNewBlock = current == null
                || isCatalog
                || current.IsCatalogBlock
                || (current.UncompressedBytes > 0 && current.UncompressedBytes + item.Bytes.Length > blockBytes)
                || (currentGroup != null
                    && !string.Equals(currentGroup, item.Group, StringComparison.Ordinal)
                    && current.UncompressedBytes >= DefaultMergeSmallGroupThresholdBytes);

            if (startNewBlock)
            {
                current = new BlockBuild(isCatalog);
                blocks.Add(current);
                currentGroup = item.Group;
            }

            int offset = current!.UncompressedBytes;
            current.Entries.Add((normalizedPath, offset, item.Bytes));
            current.UncompressedBytes += item.Bytes.Length;
        }

        // Record one codec per archive. Each block is independently readable.
        var compressedBlocks = new byte[blocks.Count][];
        var entryRecords = new List<EntryRecord>(inputEntries.Count);

        for (int blockIndex = 0; blockIndex < blocks.Count; blockIndex++)
        {
            BlockBuild block = blocks[blockIndex];
            byte[] rawBuffer = ArrayPool<byte>.Shared.Rent(Math.Max(1, block.UncompressedBytes));
            try
            {
                for (int j = 0; j < block.Entries.Count; j++)
                {
                    var (path, offset, bytes) = block.Entries[j];
                    if (bytes.Length > 0)
                        Buffer.BlockCopy(bytes, 0, rawBuffer, offset, bytes.Length);
                    entryRecords.Add(new EntryRecord(path, blockIndex, offset, bytes.Length));
                }

                var input = rawBuffer.AsSpan(0, block.UncompressedBytes);
                compressedBlocks[blockIndex] = useZLib ? CompressZLib(input) : CompressBrotli(input);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rawBuffer);
            }
        }

        // Sort entry table ordinally so output is deterministic and searchable.
        entryRecords.Sort(static (a, b) => StringComparer.Ordinal.Compare(a.Path, b.Path));
        for (int i = 1; i < entryRecords.Count; i++)
        {
            if (string.Equals(entryRecords[i - 1].Path, entryRecords[i].Path, StringComparison.Ordinal))
                throw new InvalidDataException($"Shader pack contains duplicate entry '{entryRecords[i].Path}'.");
        }

        // Compute header size so block offsets are exact before streaming out.
        byte[][] encodedPaths = new byte[entryRecords.Count][];
        long headerBytes = 4 + 2 + 2 + 4 + 4 + (long)blocks.Count * 16;
        for (int i = 0; i < entryRecords.Count; i++)
        {
            encodedPaths[i] = Encoding.UTF8.GetBytes(entryRecords[i].Path);
            headerBytes += 4 + encodedPaths[i].Length + 12;
        }

        using var writer = new BinaryWriter(destination, Encoding.UTF8, leaveOpen: true);
        writer.Write(Magic);
        writer.Write(useZLib ? ZLibVersion : FormatVersion);
        writer.Write((ushort)0); // flags
        writer.Write(blocks.Count);
        writer.Write(entryRecords.Count);

        long nextOffset = headerBytes;
        for (int i = 0; i < blocks.Count; i++)
        {
            writer.Write(nextOffset);
            writer.Write(compressedBlocks[i].Length);
            writer.Write(blocks[i].UncompressedBytes);
            nextOffset += compressedBlocks[i].Length;
        }

        for (int i = 0; i < entryRecords.Count; i++)
        {
            EntryRecord rec = entryRecords[i];
            byte[] pathBytes = encodedPaths[i];
            writer.Write(pathBytes.Length);
            writer.Write(pathBytes);
            writer.Write(rec.BlockIndex);
            writer.Write(rec.OffsetInBlock);
            writer.Write(rec.Length);
        }

        for (int i = 0; i < blocks.Count; i++)
            writer.Write(compressedBlocks[i]);
    }

    private static byte[] CompressZLib(ReadOnlySpan<byte> input)
    {
        using var result = new MemoryStream();
        using (var codec = new ZLibStream(result, CompressionLevel.SmallestSize, leaveOpen: true))
            codec.Write(input);
        return result.ToArray();
    }

    private static byte[] CompressBrotli(ReadOnlySpan<byte> input)
    {
        if (input.IsEmpty)
            return Array.Empty<byte>();

        int maxLength = BrotliEncoder.GetMaxCompressedLength(input.Length);
        byte[] rented = ArrayPool<byte>.Shared.Rent(Math.Max(64, maxLength));
        try
        {
            if (BrotliEncoder.TryCompress(input, rented, out int bytesWritten, DefaultBrotliQuality, DefaultBrotliWindow))
            {
                byte[] result = new byte[bytesWritten];
                Buffer.BlockCopy(rented, 0, result, 0, bytesWritten);
                return result;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }

        // Fallback via BrotliStream if TryCompress needed a larger output buffer.
        using var ms = new MemoryStream();
        using (var brotli = new BrotliStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            brotli.Write(input);
        return ms.ToArray();
    }

    private static Stream EnsureSeekable(Stream stream)
    {
        if (stream.CanSeek)
            return stream;

        var copy = new MemoryStream();
        try
        {
            stream.CopyTo(copy);
            copy.Position = 0;
            return copy;
        }
        catch
        {
            copy.Dispose();
            throw;
        }
        finally
        {
            stream.Dispose();
        }
    }

    private static int ReadUpTo(Stream stream, Span<byte> buffer)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int n = stream.Read(buffer[total..]);
            if (n == 0)
                break;
            total += n;
        }
        return total;
    }

    internal readonly record struct PackInputEntry(string Path, string Group, byte[] Bytes);

    private sealed class BlockBuild(bool isCatalogBlock)
    {
        public bool IsCatalogBlock { get; } = isCatalogBlock;
        public List<(string Path, int Offset, byte[] Bytes)> Entries { get; } = [];
        public int UncompressedBytes;
    }

    private readonly record struct EntryRecord(string Path, int BlockIndex, int OffsetInBlock, int Length);
}

/// <summary>
/// Read-only <see cref="IAssetStreamProvider"/> backed by an <c>XSPK</c> shader pack.
/// Decompresses blocks lazily on demand and caches the most recently accessed block so sequential
/// lookups within the same shader family avoid redundant decompression.
/// </summary>
public sealed class ShaderPackStreamProvider : IAssetStreamProvider
{
    private const int MaximumBlockCount = 1_048_576;
    private const int MaximumEntryCount = 1_048_576;
    private const int MaximumUncompressedBlockBytes = 64 * 1024 * 1024;

    private readonly object _gate = new();
    private readonly Stream _stream;
    private readonly long _baseOffset;
    private readonly bool _useZLib;
    private readonly BlockDescriptor[] _blocks;
    private readonly Dictionary<string, EntryDescriptor> _entries;
    private readonly string[] _paths;
    private int _cachedBlockIndex = -1;
    private byte[]? _cachedBlockBytes;
    private bool _disposed;

    internal ShaderPackStreamProvider(Stream seekableStream, string description)
    {
        ArgumentNullException.ThrowIfNull(seekableStream);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        if (!seekableStream.CanSeek)
            throw new ArgumentException("ShaderPackStreamProvider requires a seekable stream.", nameof(seekableStream));

        Description = description;
        _stream = seekableStream;
        _baseOffset = seekableStream.Position;

        try
        {
            using var reader = new BinaryReader(_stream, Encoding.UTF8, leaveOpen: true);
            uint magic = reader.ReadUInt32();
            if (magic != ShaderPackArchive.Magic)
                throw new InvalidDataException("Shader pack magic header does not match XSPK.");
            ushort version = reader.ReadUInt16();
            _useZLib = version == ShaderPackArchive.ZLibVersion;
            if (!_useZLib && version != ShaderPackArchive.FormatVersion)
                throw new InvalidDataException($"Unsupported shader pack version {version}.");
            ushort flags = reader.ReadUInt16();
            if (_useZLib && flags != 0)
                throw new InvalidDataException($"Unsupported shader pack flags {flags}.");

            int blockCount = reader.ReadInt32();
            int entryCount = reader.ReadInt32();
            if (blockCount < 0 || blockCount > MaximumBlockCount ||
                entryCount < 0 || entryCount > MaximumEntryCount)
            {
                throw new InvalidDataException("Shader pack header counts are out of range.");
            }

            long streamLength = _stream.Length - _baseOffset;
            _blocks = new BlockDescriptor[blockCount];
            for (int i = 0; i < blockCount; i++)
            {
                long dataOffset = reader.ReadInt64();
                int compressedSize = reader.ReadInt32();
                int uncompressedSize = reader.ReadInt32();
                if (dataOffset < 0 || compressedSize < 0 || uncompressedSize < 0 ||
                    uncompressedSize > MaximumUncompressedBlockBytes ||
                    dataOffset + compressedSize > streamLength)
                {
                    throw new InvalidDataException($"Shader pack block {i} descriptor is invalid.");
                }
                _blocks[i] = new BlockDescriptor(dataOffset, compressedSize, uncompressedSize);
            }

            _entries = new Dictionary<string, EntryDescriptor>(entryCount, StringComparer.Ordinal);
            _paths = new string[entryCount];
            for (int i = 0; i < entryCount; i++)
            {
                int pathLen = reader.ReadInt32();
                if (pathLen <= 0 || pathLen > 4096)
                    throw new InvalidDataException("Shader pack entry path length is invalid.");
                byte[] pathBytes = reader.ReadBytes(pathLen);
                if (pathBytes.Length != pathLen)
                    throw new EndOfStreamException();
                string path = AssetStreamPath.Normalize(Encoding.UTF8.GetString(pathBytes));

                int blockIndex = reader.ReadInt32();
                int offsetInBlock = reader.ReadInt32();
                int length = reader.ReadInt32();
                if (blockIndex < 0 || blockIndex >= blockCount)
                    throw new InvalidDataException($"Shader pack entry '{path}' references invalid block {blockIndex}.");
                BlockDescriptor block = _blocks[blockIndex];
                if (offsetInBlock < 0 || length < 0 || (long)offsetInBlock + length > block.UncompressedSize)
                    throw new InvalidDataException($"Shader pack entry '{path}' range exceeds its block bounds.");

                if (!_entries.TryAdd(path, new EntryDescriptor(blockIndex, offsetInBlock, length)))
                    throw new InvalidDataException($"Shader pack contains duplicate entry '{path}'.");
                _paths[i] = path;
            }
            Array.Sort(_paths, StringComparer.Ordinal);
        }
        catch
        {
            _stream.Dispose();
            throw;
        }
    }

    public string Description { get; }

    public Stream? OpenRead(string path)
    {
        string normalized = AssetStreamPath.Normalize(path);
        lock (_gate)
        {
            ThrowIfDisposed();
            if (!_entries.TryGetValue(normalized, out EntryDescriptor entry))
                return null;
            if (entry.Length == 0)
                return new MemoryStream(Array.Empty<byte>(), writable: false);

            byte[] blockBytes = GetOrDecompressBlockLocked(entry.BlockIndex);
            // The cached block array is never mutated after decompression, so returning a read-only
            // MemoryStream slice avoids copying while remaining safe across cache eviction.
            return new MemoryStream(blockBytes, entry.OffsetInBlock, entry.Length, writable: false);
        }
    }

    public IReadOnlyList<string> GetFiles(string directory, string extension)
    {
        string normalizedDirectory = AssetStreamPath.Normalize(directory, allowEmpty: true);
        string normalizedExtension = AssetStreamPath.NormalizeExtension(extension);
        string prefix = normalizedDirectory.Length == 0 ? string.Empty : normalizedDirectory + "/";
        lock (_gate)
        {
            ThrowIfDisposed();
            var result = new List<string>();
            for (int i = 0; i < _paths.Length; i++)
            {
                string path = _paths[i];
                if (!path.StartsWith(prefix, StringComparison.Ordinal) ||
                    !path.EndsWith(normalizedExtension, StringComparison.Ordinal))
                {
                    continue;
                }
                string remainder = path[prefix.Length..];
                if (!remainder.Contains('/'))
                    result.Add(path);
            }
            return result;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _cachedBlockIndex = -1;
            _cachedBlockBytes = null;
            _stream.Dispose();
        }
    }

    private byte[] GetOrDecompressBlockLocked(int blockIndex)
    {
        if (_cachedBlockIndex == blockIndex && _cachedBlockBytes != null)
            return _cachedBlockBytes;

        BlockDescriptor block = _blocks[blockIndex];
        if (block.UncompressedSize == 0)
        {
            _cachedBlockIndex = blockIndex;
            _cachedBlockBytes = Array.Empty<byte>();
            return _cachedBlockBytes;
        }

        byte[] compressed = ArrayPool<byte>.Shared.Rent(Math.Max(1, block.CompressedSize));
        try
        {
            _stream.Position = _baseOffset + block.DataOffset;
            int remaining = block.CompressedSize;
            int offset = 0;
            while (remaining > 0)
            {
                int read = _stream.Read(compressed, offset, remaining);
                if (read == 0)
                    throw new EndOfStreamException($"Unexpected end of shader pack while reading block {blockIndex}.");
                offset += read;
                remaining -= read;
            }

            byte[] output = new byte[block.UncompressedSize];
            if (_useZLib)
            {
                using var data = new MemoryStream(compressed, 0, block.CompressedSize, writable: false);
                using var decoder = new ZLibStream(data, CompressionMode.Decompress);
                decoder.ReadExactly(output);
                if (decoder.ReadByte() != -1)
                    throw new InvalidDataException($"Shader pack block {blockIndex} exceeds its declared length.");
            }
            else if (!BrotliDecoder.TryDecompress(
                    compressed.AsSpan(0, block.CompressedSize),
                    output.AsSpan(),
                    out int bytesWritten) ||
                bytesWritten != block.UncompressedSize)
            {
                // Stream fallback in case multi-frame Brotli needs incremental decoding.
                using var ms = new MemoryStream(compressed, 0, block.CompressedSize, writable: false);
                using var brotli = new BrotliStream(ms, CompressionMode.Decompress);
                int total = 0;
                while (total < output.Length)
                {
                    int n = brotli.Read(output, total, output.Length - total);
                    if (n == 0)
                        break;
                    total += n;
                }
                if (total != block.UncompressedSize)
                    throw new InvalidDataException($"Shader pack block {blockIndex} decompressed to {total} bytes, expected {block.UncompressedSize}.");
            }

            _cachedBlockIndex = blockIndex;
            _cachedBlockBytes = output;
            return output;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(compressed);
        }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    private readonly record struct BlockDescriptor(long DataOffset, int CompressedSize, int UncompressedSize);
    private readonly record struct EntryDescriptor(int BlockIndex, int OffsetInBlock, int Length);
}
