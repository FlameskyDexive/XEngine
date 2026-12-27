// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace XEngine.Editor.Packaging;

/// <summary>
/// Read-only abstraction over an opened <c>.xenginepackage</c> archive, hiding layout differences
/// between Format v2 (GUID-bucketed ZIP) and Legacy Format v1 (path-keyed ZIP).
/// </summary>
public interface IPackageArchiveReader : IDisposable
{
    int SourceFormatVersion { get; }
    PackageManifestV2 Manifest { get; }

    bool TryOpenAssetStream(PackageEntryV2 entry, out Stream? stream);
    bool TryOpenMetaStream(PackageEntryV2 entry, out Stream? stream);
    bool TryOpenCompanionStream(PackageEntryV2 entry, PackageCompanionRecord companion, out Stream? stream);
    byte[]? ReadThumbnailBytes(PackageEntryV2 entry);
    bool TryOpenSettingsStream(PackageSettingsEntry settings, out Stream? stream);
    bool VerifyEntryChecksums(PackageEntryV2 entry, out string? error);
}

/// <summary>
/// Factory for opening <c>.xenginepackage</c> archives in both v2 and legacy v1 formats.
/// </summary>
public static class PackageArchive
{
    public static IPackageArchiveReader OpenRead(string packagePath)
    {
        if (string.IsNullOrWhiteSpace(packagePath) || !File.Exists(packagePath))
            throw new FileNotFoundException($"Package file not found: '{packagePath}'.", packagePath);

        FileStream stream = new FileStream(packagePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            return OpenRead(stream, leaveOpen: false);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    public static IPackageArchiveReader OpenRead(Stream stream, bool leaveOpen = false)
    {
        ZipArchive archive;
        try
        {
            archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen);
        }
        catch (Exception ex)
        {
            throw new PackageCorruptException($"Invalid ZIP container: {ex.Message}", ex);
        }

        try
        {
            ZipArchiveEntry? manifestEntry = archive.GetEntry(PackageFormatConstants.ManifestEntryName);
            if (manifestEntry == null)
                throw new PackageCorruptException("Invalid .xenginepackage: missing manifest.json.");

            string json;
            using (var reader = new StreamReader(manifestEntry.Open(), Encoding.UTF8))
                json = reader.ReadToEnd();

            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new PackageCorruptException("Invalid manifest.json: root must be a JSON object.");

            int formatVersion = PackageFormatConstants.LegacyV1FormatVersion;
            if (TryGetIntPropertyIgnoreCase(root, "formatVersion", out int parsedFormat))
                formatVersion = parsedFormat;

            int minReaderVersion = formatVersion;
            if (TryGetIntPropertyIgnoreCase(root, "minReaderFormatVersion", out int parsedMinReader))
                minReaderVersion = parsedMinReader;

            if (minReaderVersion > PackageFormatConstants.CurrentFormatVersion)
                throw new PackageFormatTooNewException(formatVersion, minReaderVersion, PackageFormatConstants.CurrentFormatVersion);

            if (formatVersion < PackageFormatConstants.CurrentFormatVersion)
            {
                return LegacyV1ArchiveReader.Create(archive, json);
            }

            PackageManifestV2? manifest = JsonSerializer.Deserialize<PackageManifestV2>(json, PackageFormatConstants.JsonOptions);
            if (manifest == null)
                throw new PackageCorruptException("Failed to deserialize manifest.json.");

            return new PackageArchiveV2Reader(archive, manifest);
        }
        catch
        {
            archive.Dispose();
            throw;
        }
    }

    private static bool TryGetIntPropertyIgnoreCase(JsonElement obj, string name, out int value)
    {
        foreach (JsonProperty prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase) && prop.Value.ValueKind == JsonValueKind.Number)
                return prop.Value.TryGetInt32(out value);
        }
        value = 0;
        return false;
    }
}

/// <summary>
/// Format v2 reader: reads payloads from <c>entries/&lt;bucketKey&gt;/</c> and <c>settings/</c>.
/// </summary>
internal sealed class PackageArchiveV2Reader : IPackageArchiveReader
{
    private readonly ZipArchive _archive;
    private bool _disposed;

    public int SourceFormatVersion => Manifest.FormatVersion;
    public PackageManifestV2 Manifest { get; }

    internal PackageArchiveV2Reader(ZipArchive archive, PackageManifestV2 manifest)
    {
        _archive = archive;
        Manifest = manifest;
    }

    private string BucketPrefix(PackageEntryV2 entry)
        => PackageFormatConstants.EntriesPrefix + entry.ResolveBucketKey() + "/";

    public bool TryOpenAssetStream(PackageEntryV2 entry, out Stream? stream)
    {
        stream = null;
        if (entry.IsFolder) return false;
        ZipArchiveEntry? zipEntry = _archive.GetEntry(BucketPrefix(entry) + "asset");
        if (zipEntry == null) return false;
        stream = zipEntry.Open();
        return true;
    }

    public bool TryOpenMetaStream(PackageEntryV2 entry, out Stream? stream)
    {
        stream = null;
        string metaName = entry.IsFolder ? "folder.meta" : "asset.meta";
        ZipArchiveEntry? zipEntry = _archive.GetEntry(BucketPrefix(entry) + metaName);
        if (zipEntry == null) return false;
        stream = zipEntry.Open();
        return true;
    }

    public bool TryOpenCompanionStream(PackageEntryV2 entry, PackageCompanionRecord companion, out Stream? stream)
    {
        stream = null;
        if (!PackagePathSafety.TryNormalizeAssetPath(companion.ArchiveName, out string safeName, out _, allowMetaSuffix: true))
            return false;
        ZipArchiveEntry? zipEntry = _archive.GetEntry(BucketPrefix(entry) + "companions/" + safeName);
        if (zipEntry == null) return false;
        stream = zipEntry.Open();
        return true;
    }

    public byte[]? ReadThumbnailBytes(PackageEntryV2 entry)
    {
        if (!entry.HasThumbnail) return null;
        ZipArchiveEntry? zipEntry = _archive.GetEntry(BucketPrefix(entry) + "preview.thumb");
        if (zipEntry == null) return null;
        using var src = zipEntry.Open();
        using var ms = new MemoryStream((int)Math.Min(zipEntry.Length, 4 * 1024 * 1024));
        src.CopyTo(ms);
        return ms.ToArray();
    }

    public bool TryOpenSettingsStream(PackageSettingsEntry settings, out Stream? stream)
    {
        stream = null;
        if (!PackagePathSafety.TryNormalizeSettingsFileName(settings.FileName, out string safeFile, out _))
            return false;
        ZipArchiveEntry? zipEntry = _archive.GetEntry(PackageFormatConstants.SettingsPrefix + safeFile);
        if (zipEntry == null) return false;
        stream = zipEntry.Open();
        return true;
    }

    public bool VerifyEntryChecksums(PackageEntryV2 entry, out string? error)
    {
        error = null;
        if (!entry.IsFolder)
        {
            if (!TryOpenAssetStream(entry, out Stream? assetStream) || assetStream == null)
            {
                error = $"Missing asset payload for '{entry.Path}'.";
                return false;
            }
            using (assetStream)
            {
                if (!string.IsNullOrEmpty(entry.AssetSha256))
                {
                    string actual = PackagePathSafety.ComputeStreamSha256Hex(assetStream);
                    if (!string.Equals(actual, entry.AssetSha256, StringComparison.OrdinalIgnoreCase))
                    {
                        error = $"Asset checksum mismatch for '{entry.Path}'.";
                        return false;
                    }
                }
            }
        }

        if (entry.HasMeta)
        {
            if (!TryOpenMetaStream(entry, out Stream? metaStream) || metaStream == null)
            {
                error = $"Missing meta payload for '{entry.Path}'.";
                return false;
            }
            using (metaStream)
            {
                if (!string.IsNullOrEmpty(entry.MetaSha256))
                {
                    string actualMeta = PackagePathSafety.ComputeStreamSha256Hex(metaStream);
                    if (!string.Equals(actualMeta, entry.MetaSha256, StringComparison.OrdinalIgnoreCase))
                    {
                        error = $"Meta checksum mismatch for '{entry.Path}'.";
                        return false;
                    }
                }
            }
        }

        for (int i = 0; i < entry.Companions.Count; i++)
        {
            var companion = entry.Companions[i];
            if (!TryOpenCompanionStream(entry, companion, out Stream? compStream) || compStream == null)
            {
                error = $"Missing companion payload '{companion.RelativePath}' for '{entry.Path}'.";
                return false;
            }
            using (compStream)
            {
                if (!string.IsNullOrEmpty(companion.Sha256))
                {
                    string actualComp = PackagePathSafety.ComputeStreamSha256Hex(compStream);
                    if (!string.Equals(actualComp, companion.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        error = $"Companion checksum mismatch for '{companion.RelativePath}'.";
                        return false;
                    }
                }
            }
        }

        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _archive.Dispose();
    }
}

/// <summary>
/// Legacy Format v1 adapter: transparently adapts historic <c>.xenginepackage</c> archives
/// (<c>Assets/&lt;relPath&gt;</c>, <c>Assets/&lt;relPath&gt;.meta</c>, <c>Assets/&lt;relPath&gt;.thumb</c>,
/// <c>ProjectSettings/&lt;name&gt;.yaml</c>) into the unified <see cref="PackageManifestV2"/> model.
/// </summary>
internal sealed class LegacyV1ArchiveReader : IPackageArchiveReader
{
    private readonly ZipArchive _archive;
    private readonly Dictionary<string, string> _entryPathToZipPath = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    public int SourceFormatVersion => PackageFormatConstants.LegacyV1FormatVersion;
    public PackageManifestV2 Manifest { get; }

    private LegacyV1ArchiveReader(ZipArchive archive, PackageManifestV2 manifest)
    {
        _archive = archive;
        Manifest = manifest;
    }

    internal static LegacyV1ArchiveReader Create(ZipArchive archive, string manifestJson)
    {
        PackageManifest? legacy = JsonSerializer.Deserialize<PackageManifest>(manifestJson, PackageFormatConstants.JsonOptions);
        if (legacy == null)
            throw new PackageCorruptException("Failed to deserialize legacy v1 manifest.json.");

        var v2 = new PackageManifestV2
        {
            FormatVersion = PackageFormatConstants.LegacyV1FormatVersion,
            MinReaderFormatVersion = PackageFormatConstants.LegacyV1FormatVersion,
            ExportDateUtc = legacy.ExportDate ?? "",
            Engine = new PackageEngineInfo
            {
                ExportedVersion = string.IsNullOrWhiteSpace(legacy.EngineVersion) ? "0.0.1" : legacy.EngineVersion,
                ExportedDisplayVersion = string.IsNullOrWhiteSpace(legacy.EngineVersion) ? "0.0.1" : legacy.EngineVersion,
                EchoFormatVersion = 1,
            }
        };

        var reader = new LegacyV1ArchiveReader(archive, v2);
        var importerMap = new Dictionary<string, PackageImporterRecord>(StringComparer.Ordinal);
        var trackedZipPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (legacy.Assets != null)
        {
            for (int i = 0; i < legacy.Assets.Count; i++)
            {
                PackageAssetEntry item = legacy.Assets[i];
                string relPath = (item.Path ?? "").Replace('\\', '/');
                string zipAssetPath = "Assets/" + relPath;
                trackedZipPaths.Add(zipAssetPath);
            }

            for (int i = 0; i < legacy.Assets.Count; i++)
            {
                PackageAssetEntry item = legacy.Assets[i];
                string relPath = (item.Path ?? "").Replace('\\', '/');
                string zipAssetPath = "Assets/" + relPath;
                string zipMetaPath = zipAssetPath + ".meta";
                string zipThumbPath = zipAssetPath + ".thumb";

                bool hasMeta = archive.GetEntry(zipMetaPath) != null;
                bool hasThumb = archive.GetEntry(zipThumbPath) != null;
                int importerVersion = 1;
                if (hasMeta)
                {
                    try
                    {
                        using var ms = archive.GetEntry(zipMetaPath)!.Open();
                        using var sr = new StreamReader(ms, Encoding.UTF8);
                        var echo = XEngine.Echo.EchoObject.ReadFromString(sr.ReadToEnd());
                        var metaData = MetaFile.ReadDocument(echo);
                        if (metaData.ImporterVersion > 0)
                            importerVersion = metaData.ImporterVersion;
                    }
                    catch { /* keep default version 1 */ }
                }

                var entryV2 = new PackageEntryV2
                {
                    Guid = item.Guid ?? "",
                    Path = relPath,
                    IsFolder = false,
                    IsExplicit = true,
                    DependencyKind = PackageDependencyKind.Explicit,
                    ImporterType = item.ImporterType ?? "",
                    ImporterVersion = importerVersion,
                    MainAssetType = item.MainAssetType ?? "",
                    FileSize = item.FileSize,
                    HasMeta = hasMeta,
                    HasThumbnail = hasThumb,
                    BucketKey = Guid.TryParse(item.Guid, out var g) && g != Guid.Empty ? g.ToString("N") : $"legacy_{i}"
                };

                // Attach legacy companion files only for known sidecar extensions in the same directory
                // that are not tracked assets themselves.
                AttachLegacyCompanions(archive, zipAssetPath, trackedZipPaths, entryV2);

                reader._entryPathToZipPath[entryV2.Path] = zipAssetPath;
                v2.Entries.Add(entryV2);

                if (!string.IsNullOrEmpty(entryV2.ImporterType) && !importerMap.ContainsKey(entryV2.ImporterType))
                {
                    var rec = new PackageImporterRecord
                    {
                        ImporterType = entryV2.ImporterType,
                        ImporterVersion = entryV2.ImporterVersion
                    };
                    importerMap[entryV2.ImporterType] = rec;
                    v2.ImportersUsed.Add(rec);
                }
            }
        }

        // Collect legacy ProjectSettings/*.yaml entries.
        foreach (ZipArchiveEntry zipEntry in archive.Entries)
        {
            string fullName = zipEntry.FullName.Replace('\\', '/');
            if (!fullName.StartsWith("ProjectSettings/", StringComparison.OrdinalIgnoreCase))
                continue;
            if (string.IsNullOrEmpty(zipEntry.Name) || !zipEntry.Name.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase))
                continue;
            if (!PackagePathSafety.TryNormalizeSettingsFileName(zipEntry.Name, out string safeName, out _))
                continue;

            string stem = Path.GetFileNameWithoutExtension(safeName);
            v2.ProjectSettings.Add(new PackageSettingsEntry
            {
                Name = stem,
                FileName = safeName,
                MergeMode = string.Equals(stem, "Tags & Layers", StringComparison.OrdinalIgnoreCase)
                    ? PackageSettingsMergeMode.MergeAdditive
                    : PackageSettingsMergeMode.Overwrite,
                FileSize = zipEntry.Length,
                Sha256 = ""
            });
        }

        return reader;
    }

    private static void AttachLegacyCompanions(
        ZipArchive archive,
        string zipAssetPath,
        HashSet<string> trackedZipPaths,
        PackageEntryV2 entryV2)
    {
        string ext = Path.GetExtension(zipAssetPath).ToLowerInvariant();
        if (ext is not (".gltf" or ".obj")) return;

        string baseName = Path.GetFileNameWithoutExtension(zipAssetPath);
        string dir = Path.GetDirectoryName(zipAssetPath)?.Replace('\\', '/') ?? "Assets";
        string expectedSidecar = ext == ".gltf" ? baseName + ".bin" : baseName + ".mtl";
        string candidateZip = dir + "/" + expectedSidecar;

        if (!trackedZipPaths.Contains(candidateZip) && archive.GetEntry(candidateZip) is { } sidecarEntry)
        {
            string relPath = candidateZip.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase)
                ? candidateZip["Assets/".Length..]
                : candidateZip;
            entryV2.Companions.Add(new PackageCompanionRecord
            {
                RelativePath = relPath,
                ArchiveName = expectedSidecar,
                FileSize = sidecarEntry.Length,
                Sha256 = ""
            });
        }
    }

    public bool TryOpenAssetStream(PackageEntryV2 entry, out Stream? stream)
    {
        stream = null;
        if (entry.IsFolder) return false;
        string zipPath = _entryPathToZipPath.TryGetValue(entry.Path, out var mapped) ? mapped : "Assets/" + entry.Path;
        ZipArchiveEntry? zipEntry = _archive.GetEntry(zipPath);
        if (zipEntry == null) return false;
        stream = zipEntry.Open();
        return true;
    }

    public bool TryOpenMetaStream(PackageEntryV2 entry, out Stream? stream)
    {
        stream = null;
        string zipPath = (_entryPathToZipPath.TryGetValue(entry.Path, out var mapped) ? mapped : "Assets/" + entry.Path) + ".meta";
        ZipArchiveEntry? zipEntry = _archive.GetEntry(zipPath);
        if (zipEntry == null) return false;
        stream = zipEntry.Open();
        return true;
    }

    public bool TryOpenCompanionStream(PackageEntryV2 entry, PackageCompanionRecord companion, out Stream? stream)
    {
        stream = null;
        string zipPath = "Assets/" + companion.RelativePath.Replace('\\', '/');
        ZipArchiveEntry? zipEntry = _archive.GetEntry(zipPath);
        if (zipEntry == null) return false;
        stream = zipEntry.Open();
        return true;
    }

    public byte[]? ReadThumbnailBytes(PackageEntryV2 entry)
    {
        string zipPath = (_entryPathToZipPath.TryGetValue(entry.Path, out var mapped) ? mapped : "Assets/" + entry.Path) + ".thumb";
        ZipArchiveEntry? zipEntry = _archive.GetEntry(zipPath);
        if (zipEntry == null) return null;
        using var src = zipEntry.Open();
        using var ms = new MemoryStream((int)Math.Min(zipEntry.Length, 4 * 1024 * 1024));
        src.CopyTo(ms);
        return ms.ToArray();
    }

    public bool TryOpenSettingsStream(PackageSettingsEntry settings, out Stream? stream)
    {
        stream = null;
        if (!PackagePathSafety.TryNormalizeSettingsFileName(settings.FileName, out string safeFile, out _))
            return false;
        ZipArchiveEntry? zipEntry = _archive.GetEntry("ProjectSettings/" + safeFile);
        if (zipEntry == null) return false;
        stream = zipEntry.Open();
        return true;
    }

    public bool VerifyEntryChecksums(PackageEntryV2 entry, out string? error)
    {
        error = null;
        if (!entry.IsFolder)
        {
            if (!TryOpenAssetStream(entry, out Stream? s) || s == null)
            {
                error = $"Missing legacy asset payload for '{entry.Path}'.";
                return false;
            }
            s.Dispose();
        }
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _archive.Dispose();
    }
}

/// <summary>
/// Streaming Format v2 writer. Writes into a temporary file and atomically renames to the destination
/// on <see cref="Complete"/> so failed or cancelled exports never leave corrupt archives.
/// </summary>
public sealed class PackageArchiveWriterV2 : IDisposable
{
    private static readonly HashSet<string> s_precompressedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp", ".gif", ".ktx", ".ktx2",
        ".mp3", ".ogg", ".opus", ".aac", ".m4a", ".flac",
        ".mp4", ".webm", ".mkv", ".mov",
        ".zip", ".gz", ".7z", ".br", ".zst", ".woff2"
    };

    private readonly string _finalOutputPath;
    private readonly string _tempOutputPath;
    private readonly FileStream _fileStream;
    private readonly ZipArchive _archive;
    private readonly HashSet<string> _writtenBuckets = new(StringComparer.OrdinalIgnoreCase);
    private bool _completed;
    private bool _disposed;

    public PackageManifestV2 Manifest { get; }

    public PackageArchiveWriterV2(string outputPath, PackageManifestV2 manifest)
    {
        if (string.IsNullOrWhiteSpace(outputPath))
            throw new ArgumentException("Output path is required.", nameof(outputPath));
        ArgumentNullException.ThrowIfNull(manifest);

        _finalOutputPath = Path.GetFullPath(outputPath);
        string? dir = Path.GetDirectoryName(_finalOutputPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        _tempOutputPath = _finalOutputPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        Manifest = manifest;
        Manifest.FormatVersion = PackageFormatConstants.CurrentFormatVersion;
        if (Manifest.MinReaderFormatVersion <= 0 || Manifest.MinReaderFormatVersion > PackageFormatConstants.CurrentFormatVersion)
            Manifest.MinReaderFormatVersion = PackageFormatConstants.CurrentFormatVersion;

        _fileStream = new FileStream(_tempOutputPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536);
        try
        {
            _archive = new ZipArchive(_fileStream, ZipArchiveMode.Create, leaveOpen: false);
        }
        catch
        {
            _fileStream.Dispose();
            TryDeleteTemp();
            throw;
        }
    }

    /// <summary>
    /// Adds an asset or folder entry along with its optional .meta, thumbnail, and companion files.
    /// Computes SHA-256 and file sizes on the fly in a single streaming pass.
    /// </summary>
    public void AddEntry(
        PackageEntryV2 entry,
        string? absoluteAssetPath,
        string? absoluteMetaPath,
        string? absoluteThumbnailPath,
        IReadOnlyList<(string RelativePath, string ArchiveName, string AbsolutePath)>? companions = null)
    {
        ThrowIfDisposedOrCompleted();

        if (!PackagePathSafety.TryNormalizeAssetPath(entry.Path, out string cleanPath, out string? pathErr))
            throw new InvalidDataException($"Invalid package entry path '{entry.Path}': {pathErr}");
        entry.Path = cleanPath;

        string bucketKey = entry.ResolveBucketKey();
        if (string.IsNullOrWhiteSpace(bucketKey))
        {
            bucketKey = Guid.NewGuid().ToString("N");
            entry.BucketKey = bucketKey;
        }
        if (!_writtenBuckets.Add(bucketKey))
            throw new InvalidDataException($"Duplicate bucket/GUID '{bucketKey}' for entry '{entry.Path}'.");

        string bucketPrefix = PackageFormatConstants.EntriesPrefix + bucketKey + "/";

        // 1. Asset payload (files only)
        if (!entry.IsFolder)
        {
            if (string.IsNullOrWhiteSpace(absoluteAssetPath) || !File.Exists(absoluteAssetPath))
                throw new FileNotFoundException($"Asset source file not found: '{absoluteAssetPath}'.", absoluteAssetPath);

            CompressionLevel level = SelectCompressionLevel(absoluteAssetPath);
            (long bytes, string sha) = WriteFileStreaming(bucketPrefix + "asset", absoluteAssetPath, level);
            entry.FileSize = bytes;
            entry.AssetSha256 = sha;
        }
        else
        {
            entry.FileSize = 0;
            entry.AssetSha256 = null;
        }

        // 2. Meta file
        if (!string.IsNullOrWhiteSpace(absoluteMetaPath) && File.Exists(absoluteMetaPath))
        {
            string metaName = entry.IsFolder ? "folder.meta" : "asset.meta";
            (_, string metaSha) = WriteFileStreaming(bucketPrefix + metaName, absoluteMetaPath, CompressionLevel.Optimal);
            entry.HasMeta = true;
            entry.MetaSha256 = metaSha;
        }
        else
        {
            entry.HasMeta = false;
            entry.MetaSha256 = null;
        }

        // 3. Thumbnail (optional preview)
        if (!string.IsNullOrWhiteSpace(absoluteThumbnailPath) && File.Exists(absoluteThumbnailPath))
        {
            WriteFileStreaming(bucketPrefix + "preview.thumb", absoluteThumbnailPath, CompressionLevel.Fastest);
            entry.HasThumbnail = true;
        }
        else
        {
            entry.HasThumbnail = false;
        }

        // 4. Companions
        entry.Companions.Clear();
        if (companions != null)
        {
            var seenComp = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < companions.Count; i++)
            {
                var comp = companions[i];
                if (!File.Exists(comp.AbsolutePath)) continue;
                if (!PackagePathSafety.TryNormalizeAssetPath(comp.RelativePath, out string cleanRel, out _)) continue;
                if (!PackagePathSafety.TryNormalizeAssetPath(comp.ArchiveName, out string cleanArchive, out _, allowMetaSuffix: true)) continue;
                if (!seenComp.Add(cleanArchive)) continue;

                CompressionLevel compLevel = SelectCompressionLevel(comp.AbsolutePath);
                (long compSize, string compSha) = WriteFileStreaming(bucketPrefix + "companions/" + cleanArchive, comp.AbsolutePath, compLevel);
                entry.Companions.Add(new PackageCompanionRecord
                {
                    RelativePath = cleanRel,
                    ArchiveName = cleanArchive,
                    FileSize = compSize,
                    Sha256 = compSha
                });
            }
        }

        Manifest.Entries.Add(entry);
    }

    /// <summary>Adds a whitelisted ProjectSettings YAML file.</summary>
    public void AddProjectSettings(string settingsName, string fileName, string absolutePath, PackageSettingsMergeMode mergeMode)
    {
        ThrowIfDisposedOrCompleted();

        if (!PackagePathSafety.TryNormalizeSettingsFileName(fileName, out string cleanFile, out string? err))
            throw new InvalidDataException($"Invalid settings file '{fileName}': {err}");
        if (!File.Exists(absolutePath))
            throw new FileNotFoundException($"Settings file not found: '{absolutePath}'.", absolutePath);

        (long size, string sha) = WriteFileStreaming(PackageFormatConstants.SettingsPrefix + cleanFile, absolutePath, CompressionLevel.Optimal);
        Manifest.ProjectSettings.Add(new PackageSettingsEntry
        {
            Name = settingsName,
            FileName = cleanFile,
            MergeMode = mergeMode,
            FileSize = size,
            Sha256 = sha
        });
    }

    /// <summary>Finalizes manifest.json, closes the archive, and atomically moves it into place.</summary>
    public void Complete()
    {
        ThrowIfDisposedOrCompleted();

        // Check cross-platform case-insensitive collisions before publishing.
        var allPaths = new List<string>(Manifest.Entries.Count);
        for (int i = 0; i < Manifest.Entries.Count; i++)
            allPaths.Add(Manifest.Entries[i].Path);
        var collisions = PackagePathSafety.FindCaseInsensitivePathCollisions(allPaths);
        if (collisions.Count > 0)
            throw new InvalidDataException($"Case-insensitive path collision inside package: '{collisions[0].FirstPath}' vs '{collisions[0].ConflictingPath}'.");

        string manifestJson = JsonSerializer.Serialize(Manifest, PackageFormatConstants.JsonOptions);
        ZipArchiveEntry manifestEntry = _archive.CreateEntry(PackageFormatConstants.ManifestEntryName, CompressionLevel.Optimal);
        using (var writer = new StreamWriter(manifestEntry.Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
            writer.Write(manifestJson);

        _archive.Dispose();
        _completed = true;
        _disposed = true;

        File.Move(_tempOutputPath, _finalOutputPath, overwrite: true);
    }

    private (long BytesWritten, string Sha256Hex) WriteFileStreaming(string entryName, string sourceAbsolutePath, CompressionLevel level)
    {
        ZipArchiveEntry zipEntry = _archive.CreateEntry(entryName, level);
        using var src = new FileStream(sourceAbsolutePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536, FileOptions.SequentialScan);
        using var dst = zipEntry.Open();
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        byte[] buffer = new byte[65536];
        long total = 0;
        int read;
        while ((read = src.Read(buffer, 0, buffer.Length)) > 0)
        {
            hasher.AppendData(buffer, 0, read);
            dst.Write(buffer, 0, read);
            total += read;
        }

        byte[] hash = hasher.GetCurrentHash();
        return (total, Convert.ToHexStringLower(hash));
    }

    private static CompressionLevel SelectCompressionLevel(string filePath)
    {
        string ext = Path.GetExtension(filePath);
        return s_precompressedExtensions.Contains(ext)
            ? CompressionLevel.NoCompression
            : CompressionLevel.Optimal;
    }

    private void ThrowIfDisposedOrCompleted()
    {
        if (_disposed || _completed)
            throw new ObjectDisposedException(nameof(PackageArchiveWriterV2));
    }

    private void TryDeleteTemp()
    {
        try
        {
            if (File.Exists(_tempOutputPath))
                File.Delete(_tempOutputPath);
        }
        catch { /* best effort cleanup */ }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _archive.Dispose(); } catch { }
        if (!_completed)
            TryDeleteTemp();
    }
}
