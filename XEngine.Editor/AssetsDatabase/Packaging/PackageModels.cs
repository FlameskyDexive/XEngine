// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace XEngine.Editor.Packaging;

public static class PackageFormatConstants
{
    public const int LegacyV1FormatVersion = 1;
    public const int CurrentFormatVersion = 2;
    public const string DefaultExtension = ".xenginepackage";
    public const string ManifestEntryName = "manifest.json";
    public const string EntriesPrefix = "entries/";
    public const string SettingsPrefix = "settings/";

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip,
        Converters = { new JsonStringEnumConverter() }
    };
}

public enum PackageDependencyKind
{
    Explicit,
    AssetDependency,
    SubAssetDependency,
    MetaDependency,
    ScriptDependency,
    FolderMeta
}

public enum PackageSettingsMergeMode
{
    MergeAdditive,
    Overwrite
}

public sealed class PackageEngineInfo
{
    [JsonPropertyName("exportedVersion")]
    public string ExportedVersion { get; set; } = "";

    [JsonPropertyName("exportedDisplayVersion")]
    public string ExportedDisplayVersion { get; set; } = "";

    [JsonPropertyName("minEngineVersion")]
    public string? MinEngineVersion { get; set; }

    [JsonPropertyName("echoFormatVersion")]
    public int EchoFormatVersion { get; set; } = 1;

    [JsonPropertyName("schemaVersions")]
    public Dictionary<string, int> SchemaVersions { get; set; } = new(StringComparer.Ordinal);
}

public sealed class PackageDependencyRecord
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("exportedVersion")]
    public string? ExportedVersion { get; set; }

    [JsonPropertyName("versionRange")]
    public string? VersionRange { get; set; }

    [JsonPropertyName("reasons")]
    public List<string> Reasons { get; set; } = new();
}

public sealed class PackageImporterRecord
{
    [JsonPropertyName("importerType")]
    public string ImporterType { get; set; } = "";

    [JsonPropertyName("importerVersion")]
    public int ImporterVersion { get; set; } = 1;

    [JsonPropertyName("ownerPackage")]
    public string? OwnerPackage { get; set; }
}

public sealed class PackageTypeReference
{
    [JsonPropertyName("fullName")]
    public string FullName { get; set; } = "";

    [JsonPropertyName("definedInPackage")]
    public bool DefinedInPackage { get; set; }

    [JsonPropertyName("ownerUpmPackage")]
    public string? OwnerUpmPackage { get; set; }
}

public sealed class PackageSubAssetRecord
{
    [JsonPropertyName("guid")]
    public string Guid { get; set; } = "";

    [JsonPropertyName("stableSourceId")]
    public string StableSourceId { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("typeName")]
    public string TypeName { get; set; } = "";
}

public sealed class PackageCompanionRecord
{
    [JsonPropertyName("relativePath")]
    public string RelativePath { get; set; } = "";

    [JsonPropertyName("archiveName")]
    public string ArchiveName { get; set; } = "";

    [JsonPropertyName("fileSize")]
    public long FileSize { get; set; }

    [JsonPropertyName("sha256")]
    public string Sha256 { get; set; } = "";
}

public sealed class PackageEntryV2
{
    [JsonPropertyName("guid")]
    public string Guid { get; set; } = "";

    [JsonPropertyName("path")]
    public string Path { get; set; } = "";

    [JsonPropertyName("isFolder")]
    public bool IsFolder { get; set; }

    [JsonPropertyName("isExplicit")]
    public bool IsExplicit { get; set; }

    [JsonPropertyName("dependencyKind")]
    public PackageDependencyKind DependencyKind { get; set; } = PackageDependencyKind.Explicit;

    [JsonPropertyName("importerType")]
    public string ImporterType { get; set; } = "";

    [JsonPropertyName("importerVersion")]
    public int ImporterVersion { get; set; } = 1;

    [JsonPropertyName("mainAssetType")]
    public string MainAssetType { get; set; } = "";

    [JsonPropertyName("fileSize")]
    public long FileSize { get; set; }

    [JsonPropertyName("assetSha256")]
    public string? AssetSha256 { get; set; }

    [JsonPropertyName("metaSha256")]
    public string? MetaSha256 { get; set; }

    [JsonPropertyName("hasMeta")]
    public bool HasMeta { get; set; }

    [JsonPropertyName("hasThumbnail")]
    public bool HasThumbnail { get; set; }

    [JsonPropertyName("dependencies")]
    public List<string> Dependencies { get; set; } = new();

    [JsonPropertyName("subAssets")]
    public List<PackageSubAssetRecord> SubAssets { get; set; } = new();

    [JsonPropertyName("companions")]
    public List<PackageCompanionRecord> Companions { get; set; } = new();

    [JsonPropertyName("labels")]
    public List<string>? Labels { get; set; }

    /// <summary>Bucket key inside v2 ZIP archives (32-char lowercase N-format GUID, or synthetic key for GUID-less legacy entries).</summary>
    [JsonPropertyName("bucketKey")]
    public string? BucketKey { get; set; }

    public string ResolveBucketKey()
    {
        if (!string.IsNullOrWhiteSpace(BucketKey))
            return BucketKey;
        if (System.Guid.TryParse(Guid, out var parsed) && parsed != System.Guid.Empty)
            return parsed.ToString("N");
        return "";
    }
}

public sealed class PackageSettingsEntry
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("fileName")]
    public string FileName { get; set; } = "";

    [JsonPropertyName("mergeMode")]
    public PackageSettingsMergeMode MergeMode { get; set; } = PackageSettingsMergeMode.Overwrite;

    [JsonPropertyName("fileSize")]
    public long FileSize { get; set; }

    [JsonPropertyName("sha256")]
    public string Sha256 { get; set; } = "";
}

public sealed class PackageManifestV2
{
    [JsonPropertyName("formatVersion")]
    public int FormatVersion { get; set; } = PackageFormatConstants.CurrentFormatVersion;

    [JsonPropertyName("minReaderFormatVersion")]
    public int MinReaderFormatVersion { get; set; } = PackageFormatConstants.CurrentFormatVersion;

    [JsonPropertyName("packageId")]
    public string? PackageId { get; set; }

    [JsonPropertyName("displayName")]
    public string? DisplayName { get; set; }

    [JsonPropertyName("packageVersion")]
    public string? PackageVersion { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }

    [JsonPropertyName("author")]
    public string? Author { get; set; }

    [JsonPropertyName("exportDateUtc")]
    public string ExportDateUtc { get; set; } = "";

    [JsonPropertyName("engine")]
    public PackageEngineInfo Engine { get; set; } = new();

    [JsonPropertyName("packageDependencies")]
    public List<PackageDependencyRecord> PackageDependencies { get; set; } = new();

    [JsonPropertyName("importersUsed")]
    public List<PackageImporterRecord> ImportersUsed { get; set; } = new();

    [JsonPropertyName("referencedTypes")]
    public List<PackageTypeReference> ReferencedTypes { get; set; } = new();

    [JsonPropertyName("entries")]
    public List<PackageEntryV2> Entries { get; set; } = new();

    [JsonPropertyName("projectSettings")]
    public List<PackageSettingsEntry> ProjectSettings { get; set; } = new();

    [JsonPropertyName("extensions")]
    public Dictionary<string, JsonElement>? Extensions { get; set; }

    [JsonIgnore]
    public bool IsLegacyV1 => FormatVersion < PackageFormatConstants.CurrentFormatVersion;

    [JsonIgnore]
    public bool ContainsProjectSettings => ProjectSettings.Count > 0;
}

public sealed class PackageFormatTooNewException : IOException
{
    public int PackageFormatVersion { get; }
    public int MinReaderFormatVersion { get; }
    public int SupportedFormatVersion { get; }

    public PackageFormatTooNewException(int packageFormatVersion, int minReaderFormatVersion, int supportedFormatVersion)
        : base($"Package requires reader format version {minReaderFormatVersion} (package format v{packageFormatVersion}), " +
               $"but this editor supports up to format version {supportedFormatVersion}. Please upgrade XEngine.")
    {
        PackageFormatVersion = packageFormatVersion;
        MinReaderFormatVersion = minReaderFormatVersion;
        SupportedFormatVersion = supportedFormatVersion;
    }
}

public sealed class PackageCorruptException : IOException
{
    public PackageCorruptException(string message) : base(message) { }
    public PackageCorruptException(string message, Exception innerException) : base(message, innerException) { }
}
