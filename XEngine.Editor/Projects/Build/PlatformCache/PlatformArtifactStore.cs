// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;

using XEngine.Editor.Projects;

namespace XEngine.Editor.Build.PlatformCache;

/// <summary>Storage kind for a single cached asset entry inside a target index.</summary>
public enum PlatformArtifactEntryKind : byte
{
    /// <summary>No platform transform needed; build reads the base Library/cache/{guid}.asset directly.</summary>
    PassThroughBase = 0,
    /// <summary>Derived payload stored content-addressed under blobs/{BlobSha256}.xblob.</summary>
    Blob = 1,
}

public readonly record struct PlatformArtifactIndexEntry(
    Guid AssetGuid,
    PlatformAssetKind AssetKind,
    PlatformVariantKey VariantKey,
    PlatformArtifactEntryKind EntryKind,
    string BlobSha256,
    long PayloadBytes);

public readonly record struct PlatformCacheGcReport(
    int RemovedIndexes,
    int RemovedBlobs,
    long FreedBytes,
    long RemainingBytes);

/// <summary>
/// Thread-safe, content-addressed multi-platform derived asset store rooted at
/// <c>Library/cache/platforms/</c>. Identical derived outputs across platforms share a single
/// <c>blobs/{sha256}.xblob</c> file; unchanged assets record <see cref="PlatformArtifactEntryKind.PassThroughBase"/>
/// so zero extra disk space is consumed.
/// </summary>
public sealed class PlatformArtifactStore
{
    private static readonly byte[] IndexMagic = "XEPC"u8.ToArray();
    private const byte IndexFormatVersion = 1;
    private const int IoBufferSize = 64 * 1024;
    private const int MaxEntriesPerIndex = 2_000_000;

    private readonly string _rootPath;
    private readonly string _blobsPath;
    private readonly string _targetsPath;
    private readonly object _lock = new();
    private readonly object _publishLock = new();
    private readonly Dictionary<string, Dictionary<Guid, PlatformArtifactIndexEntry>> _indexes = new(StringComparer.Ordinal);
    private readonly HashSet<string> _dirtyTargets = new(StringComparer.Ordinal);

    // The CLI can import before the interactive platform cache manager starts.
    // A single index owner prevents concurrent imports from dropping each other's entries.
    private static readonly ConditionalWeakTable<Project, PlatformArtifactStore> s_stores = new();
    internal static PlatformArtifactStore ForProject(Project project)
        => s_stores.GetValue(project, static p => new PlatformArtifactStore(p.PlatformCachePath));

    public PlatformArtifactStore(string rootPath)
    {
        if (string.IsNullOrWhiteSpace(rootPath))
            throw new ArgumentException("Platform cache root path cannot be empty.", nameof(rootPath));

        _rootPath = Path.GetFullPath(rootPath);
        _blobsPath = Path.Combine(_rootPath, "blobs");
        _targetsPath = Path.Combine(_rootPath, "targets");
    }

    public string RootPath => _rootPath;
    public string BlobsPath => _blobsPath;
    public string TargetsPath => _targetsPath;

    public string GetBlobPath(string blobSha256)
        => Path.Combine(_blobsPath, blobSha256 + ".xblob");

    public string GetIndexPath(string targetKey)
        => Path.Combine(_targetsPath, PlatformCacheTargetSpec.SanitizeFileToken(targetKey) + ".bin");

    public bool TryGetEntry(
        string targetKey,
        Guid assetGuid,
        out PlatformArtifactIndexEntry entry)
    {
        lock (_lock)
        {
            Dictionary<Guid, PlatformArtifactIndexEntry> index = GetOrLoadIndexUnsafe(targetKey);
            return index.TryGetValue(assetGuid, out entry);
        }
    }

    /// <summary>
    /// Lookup a cached artifact for <paramref name="assetGuid"/> matching <paramref name="expectedKey"/>.
    /// Returns true on a valid hit; when <paramref name="isPassThroughBase"/> is true, callers should
    /// read the base <c>Library/cache/{guid}.asset</c> file directly without copying.
    /// </summary>
    public bool TryGetPayload(
        string targetKey,
        Guid assetGuid,
        PlatformVariantKey expectedKey,
        out byte[]? payload,
        out bool isPassThroughBase)
    {
        payload = null;
        isPassThroughBase = false;

        PlatformArtifactIndexEntry entry;
        lock (_lock)
        {
            Dictionary<Guid, PlatformArtifactIndexEntry> index = GetOrLoadIndexUnsafe(targetKey);
            if (!index.TryGetValue(assetGuid, out entry))
                return false;
        }

        if (!expectedKey.IsValid || !string.Equals(entry.VariantKey.Value, expectedKey.Value, StringComparison.Ordinal))
            return false;

        if (entry.EntryKind == PlatformArtifactEntryKind.PassThroughBase)
        {
            isPassThroughBase = true;
            return true;
        }

        string blobPath = GetBlobPath(entry.BlobSha256);
        if (!File.Exists(blobPath))
            return false;

        try
        {
            byte[] bytes = ReadFileShared(blobPath);
            if (bytes.LongLength != entry.PayloadBytes)
                return false;
            payload = bytes;
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    public bool HasValidEntry(
        string targetKey,
        Guid assetGuid,
        PlatformVariantKey expectedKey)
    {
        PlatformArtifactIndexEntry entry;
        lock (_lock)
        {
            Dictionary<Guid, PlatformArtifactIndexEntry> index = GetOrLoadIndexUnsafe(targetKey);
            if (!index.TryGetValue(assetGuid, out entry))
                return false;
        }

        if (!expectedKey.IsValid || !string.Equals(entry.VariantKey.Value, expectedKey.Value, StringComparison.Ordinal))
            return false;

        if (entry.EntryKind == PlatformArtifactEntryKind.PassThroughBase)
            return true;

        return File.Exists(GetBlobPath(entry.BlobSha256));
    }

    public void PutPassThrough(
        string targetKey,
        Guid assetGuid,
        PlatformAssetKind assetKind,
        PlatformVariantKey variantKey)
    {
        lock (_lock)
        {
            Dictionary<Guid, PlatformArtifactIndexEntry> index = GetOrLoadIndexUnsafe(targetKey);
            index[assetGuid] = new PlatformArtifactIndexEntry(
                assetGuid,
                assetKind,
                variantKey,
                PlatformArtifactEntryKind.PassThroughBase,
                string.Empty,
                0);
            _dirtyTargets.Add(targetKey);
        }
    }

    public string PutBlob(
        string targetKey,
        Guid assetGuid,
        PlatformAssetKind assetKind,
        PlatformVariantKey variantKey,
        byte[] payload)
        => PutBlob(targetKey, assetGuid, assetKind, variantKey, payload, repair: false);

    internal string PutBlob(
        string targetKey,
        Guid assetGuid,
        PlatformAssetKind assetKind,
        PlatformVariantKey variantKey,
        byte[] payload,
        bool repair)
    {
        ArgumentNullException.ThrowIfNull(payload);
        string blobSha = PlatformVariantKey.ComputeBytesSha256(payload);
        string blobPath = GetBlobPath(blobSha);

        // Deduplicate unless a reader detected an incomplete or damaged blob.
        if (repair || !File.Exists(blobPath))
        {
            Directory.CreateDirectory(_blobsPath);
            WriteFileAtomically(blobPath, payload);
        }

        lock (_lock)
        {
            Dictionary<Guid, PlatformArtifactIndexEntry> index = GetOrLoadIndexUnsafe(targetKey);
            index[assetGuid] = new PlatformArtifactIndexEntry(
                assetGuid,
                assetKind,
                variantKey,
                PlatformArtifactEntryKind.Blob,
                blobSha,
                payload.LongLength);
            _dirtyTargets.Add(targetKey);
        }

        return blobSha;
    }

    public void RemoveAssetFromAllTargets(Guid assetGuid)
    {
        lock (_lock)
        {
            // Ensure disk indexes are loaded so removals survive restarts.
            if (Directory.Exists(_targetsPath))
            {
                foreach (string file in Directory.EnumerateFiles(_targetsPath, "*.bin"))
                {
                    string key = Path.GetFileNameWithoutExtension(file);
                    GetOrLoadIndexUnsafe(key);
                }
            }

            foreach (KeyValuePair<string, Dictionary<Guid, PlatformArtifactIndexEntry>> pair in _indexes)
            {
                if (pair.Value.Remove(assetGuid))
                    _dirtyTargets.Add(pair.Key);
            }
        }
    }

    public void FlushIndex(string targetKey)
    {
        // Never allow an older snapshot on a slow writer to overwrite a newer
        // one. Readers can continue using the in-memory index during disk IO.
        lock (_publishLock) PublishIndex(targetKey);
    }

    private void PublishIndex(string targetKey)
    {
        List<PlatformArtifactIndexEntry>? snapshot = null;
        string indexPath;
        lock (_lock)
        {
            if (!_dirtyTargets.Contains(targetKey))
                return;
            Dictionary<Guid, PlatformArtifactIndexEntry> index = GetOrLoadIndexUnsafe(targetKey);
            snapshot = new List<PlatformArtifactIndexEntry>(index.Values);
            indexPath = GetIndexPath(targetKey);
            _dirtyTargets.Remove(targetKey);
        }

        snapshot.Sort(static (a, b) => a.AssetGuid.CompareTo(b.AssetGuid));
        try
        {
            Directory.CreateDirectory(_targetsPath);
            WriteIndexAtomically(indexPath, snapshot);
        }
        catch
        {
            lock (_lock) _dirtyTargets.Add(targetKey);
            throw;
        }
    }

    public void FlushAllDirty()
    {
        List<string> dirty;
        lock (_lock)
        {
            if (_dirtyTargets.Count == 0)
                return;
            dirty = new List<string>(_dirtyTargets);
        }

        for (int i = 0; i < dirty.Count; i++)
            FlushIndex(dirty[i]);
    }

    public int GetIndexedAssetCount(string targetKey)
    {
        lock (_lock)
        {
            return GetOrLoadIndexUnsafe(targetKey).Count;
        }
    }

    public long GetTargetBlobBytes(string targetKey)
    {
        var seenBlobs = new HashSet<string>(StringComparer.Ordinal);
        long total = 0;
        lock (_lock)
        {
            Dictionary<Guid, PlatformArtifactIndexEntry> index = GetOrLoadIndexUnsafe(targetKey);
            foreach (PlatformArtifactIndexEntry entry in index.Values)
            {
                if (entry.EntryKind == PlatformArtifactEntryKind.Blob
                    && !string.IsNullOrEmpty(entry.BlobSha256)
                    && seenBlobs.Add(entry.BlobSha256))
                {
                    total += entry.PayloadBytes;
                }
            }
        }
        return total;
    }

    public long GetTotalDiskUsageBytes()
    {
        if (!Directory.Exists(_blobsPath)) return 0;
        long total = 0;
        foreach (string file in Directory.EnumerateFiles(_blobsPath, "*.xblob"))
        {
            try { total += new FileInfo(file).Length; }
            catch { }
        }
        return total;
    }

    /// <summary>
    /// Remove target indexes not present in <paramref name="activeTargetKeys"/> and delete any
    /// unreferenced <c>.xblob</c> files.
    /// </summary>
    public PlatformCacheGcReport CollectGarbage(ISet<string> activeTargetKeys)
    {
        ArgumentNullException.ThrowIfNull(activeTargetKeys);
        FlushAllDirty();

        var sanitizedActive = new HashSet<string>(StringComparer.Ordinal);
        foreach (string key in activeTargetKeys)
            sanitizedActive.Add(PlatformCacheTargetSpec.SanitizeFileToken(key));

        int removedIndexes = 0;
        int removedBlobs = 0;
        long freedBytes = 0;
        var referencedBlobs = new HashSet<string>(StringComparer.Ordinal);

        lock (_lock)
        {
            if (Directory.Exists(_targetsPath))
            {
                foreach (string file in Directory.GetFiles(_targetsPath, "*.bin"))
                {
                    string token = Path.GetFileNameWithoutExtension(file);
                    if (!sanitizedActive.Contains(token))
                    {
                        try
                        {
                            long len = new FileInfo(file).Length;
                            File.Delete(file);
                            freedBytes += len;
                            removedIndexes++;
                            _indexes.Remove(token);
                        }
                        catch { }
                    }
                    else
                    {
                        Dictionary<Guid, PlatformArtifactIndexEntry> index = LoadIndexFromFile(file);
                        _indexes[token] = index;
                        foreach (PlatformArtifactIndexEntry entry in index.Values)
                        {
                            if (entry.EntryKind == PlatformArtifactEntryKind.Blob && !string.IsNullOrEmpty(entry.BlobSha256))
                                referencedBlobs.Add(entry.BlobSha256);
                        }
                    }
                }
            }

            if (Directory.Exists(_blobsPath))
            {
                foreach (string file in Directory.GetFiles(_blobsPath, "*.xblob"))
                {
                    string sha = Path.GetFileNameWithoutExtension(file);
                    if (referencedBlobs.Contains(sha))
                        continue;
                    try
                    {
                        long len = new FileInfo(file).Length;
                        File.Delete(file);
                        freedBytes += len;
                        removedBlobs++;
                    }
                    catch { }
                }
            }
        }

        return new PlatformCacheGcReport(removedIndexes, removedBlobs, freedBytes, GetTotalDiskUsageBytes());
    }

    private Dictionary<Guid, PlatformArtifactIndexEntry> GetOrLoadIndexUnsafe(string targetKey)
    {
        if (_indexes.TryGetValue(targetKey, out Dictionary<Guid, PlatformArtifactIndexEntry>? existing))
            return existing;

        string path = GetIndexPath(targetKey);
        Dictionary<Guid, PlatformArtifactIndexEntry> loaded = File.Exists(path)
            ? LoadIndexFromFile(path)
            : new Dictionary<Guid, PlatformArtifactIndexEntry>();
        _indexes[targetKey] = loaded;
        return loaded;
    }

    private static Dictionary<Guid, PlatformArtifactIndexEntry> LoadIndexFromFile(string path)
    {
        var result = new Dictionary<Guid, PlatformArtifactIndexEntry>();
        try
        {
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read | FileShare.Delete,
                IoBufferSize,
                FileOptions.SequentialScan);
            using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: false);

            if (stream.Length < IndexMagic.Length + 5)
                return result;

            byte[] magic = reader.ReadBytes(IndexMagic.Length);
            for (int i = 0; i < IndexMagic.Length; i++)
                if (magic[i] != IndexMagic[i])
                    return result;

            byte version = reader.ReadByte();
            if (version != IndexFormatVersion)
                return result;

            int count = reader.ReadInt32();
            if (count < 0 || count > MaxEntriesPerIndex)
                return result;

            Span<byte> guidBytes = stackalloc byte[16];
            Span<byte> keyBytes = stackalloc byte[PlatformVariantKey.HashByteLength];
            Span<byte> blobBytes = stackalloc byte[PlatformVariantKey.HashByteLength];

            for (int i = 0; i < count; i++)
            {
                if (reader.Read(guidBytes) != 16) return result;
                var guid = new Guid(guidBytes);
                var assetKind = (PlatformAssetKind)reader.ReadByte();
                if (reader.Read(keyBytes) != PlatformVariantKey.HashByteLength) return result;
                var variantKey = PlatformVariantKey.FromBytes(keyBytes);
                var entryKind = (PlatformArtifactEntryKind)reader.ReadByte();
                string blobSha = string.Empty;
                long payloadBytes = 0;
                if (entryKind == PlatformArtifactEntryKind.Blob)
                {
                    if (reader.Read(blobBytes) != PlatformVariantKey.HashByteLength) return result;
                    blobSha = Convert.ToHexString(blobBytes);
                    payloadBytes = reader.ReadInt64();
                }

                result[guid] = new PlatformArtifactIndexEntry(guid, assetKind, variantKey, entryKind, blobSha, payloadBytes);
            }
        }
        catch
        {
            return new Dictionary<Guid, PlatformArtifactIndexEntry>();
        }

        return result;
    }

    private static void WriteIndexAtomically(string path, List<PlatformArtifactIndexEntry> entries)
    {
        string tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                IoBufferSize,
                FileOptions.SequentialScan))
            using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
            {
                writer.Write(IndexMagic);
                writer.Write(IndexFormatVersion);
                writer.Write(entries.Count);

                Span<byte> guidBytes = stackalloc byte[16];
                for (int i = 0; i < entries.Count; i++)
                {
                    PlatformArtifactIndexEntry entry = entries[i];
                    entry.AssetGuid.TryWriteBytes(guidBytes);
                    writer.Write(guidBytes);
                    writer.Write((byte)entry.AssetKind);
                    writer.Write(entry.VariantKey.ToBytes());
                    writer.Write((byte)entry.EntryKind);
                    if (entry.EntryKind == PlatformArtifactEntryKind.Blob)
                    {
                        byte[] blobBytes = Convert.FromHexString(entry.BlobSha256);
                        writer.Write(blobBytes);
                        writer.Write(entry.PayloadBytes);
                    }
                }

                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            MoveAtomically(tempPath, path);
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    private static void WriteFileAtomically(string path, byte[] content)
    {
        string tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                IoBufferSize,
                FileOptions.SequentialScan))
            {
                stream.Write(content, 0, content.Length);
                stream.Flush(flushToDisk: true);
            }

            MoveAtomically(tempPath, path);
        }
        catch (IOException) when (File.Exists(path))
        {
            // Another writer already published the exact same content-addressed blob.
            TryDelete(tempPath);
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    private static void MoveAtomically(string tempPath, string destinationPath)
    {
        const int maxAttempts = 5;
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(tempPath, destinationPath, overwrite: true);
                return;
            }
            catch (IOException) when (attempt < maxAttempts)
            {
                Thread.Sleep(attempt * 15);
            }
            catch (UnauthorizedAccessException) when (attempt < maxAttempts)
            {
                Thread.Sleep(attempt * 15);
            }
        }
    }

    private static byte[] ReadFileShared(string path)
    {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read | FileShare.Delete,
            IoBufferSize,
            FileOptions.SequentialScan);
        byte[] buffer = new byte[stream.Length];
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = stream.Read(buffer, offset, buffer.Length - offset);
            if (read == 0) break;
            offset += read;
        }
        if (offset != buffer.Length)
            Array.Resize(ref buffer, offset);
        return buffer;
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
