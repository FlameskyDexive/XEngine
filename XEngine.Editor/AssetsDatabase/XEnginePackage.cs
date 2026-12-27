// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

using XEngine.Editor.GUI.Popups;
using XEngine.Editor.Packaging;
using XEngine.Editor.Projects;
using XEngine.Editor.Utils;

namespace XEngine.Editor;

/// <summary>Legacy v1 manifest asset entry retained for backward-compatible reading of v1 packages.</summary>
public class PackageAssetEntry
{
    [JsonPropertyName("path")]
    public string Path { get; set; } = "";

    [JsonPropertyName("guid")]
    public string Guid { get; set; } = "";

    [JsonPropertyName("importerType")]
    public string ImporterType { get; set; } = "";

    [JsonPropertyName("fileSize")]
    public long FileSize { get; set; }

    [JsonPropertyName("mainAssetType")]
    public string MainAssetType { get; set; } = "";
}

/// <summary>Legacy v1 manifest root retained for backward-compatible reading of v1 packages.</summary>
public class PackageManifest
{
    [JsonPropertyName("engineVersion")]
    public string EngineVersion { get; set; } = "0.0.1";

    [JsonPropertyName("exportDate")]
    public string ExportDate { get; set; } = "";

    [JsonPropertyName("containsProjectSettings")]
    public bool ContainsProjectSettings { get; set; }

    [JsonPropertyName("assets")]
    public List<PackageAssetEntry> Assets { get; set; } = new();
}

public enum ImportAction
{
    Add,     // GUID not in project - new asset
    Replace, // GUID exists but content differs
    Skip     // GUID exists and content is identical
}

/// <summary>
/// Public facade for <c>.xenginepackage</c> operations. Delegates to Format v2 services under
/// <c>XEngine.Editor.Packaging</c> while preserving legacy convenience methods.
/// </summary>
public static class XEnginePackage
{
    [AssetDoubleClickHandler(".xenginepackage")]
    private static bool OnDoubleClickPackage(string relativePath, Guid guid)
    {
        var project = Project.Current;
        if (project == null) return false;
        string absPath = Path.Combine(project.AssetsPath, relativePath);
        if (File.Exists(absPath))
            PackageImportDialog.Open(absPath);
        return true;
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    /// <summary>
    /// Export selected assets (and optionally shareable project settings) into a Format v2
    /// <c>.xenginepackage</c> archive.
    /// </summary>
    public static void Export(string outputPath, IEnumerable<string> assetRelativePaths, bool includeProjectSettings, bool includeDependencies)
    {
        var project = Project.Current ?? throw new InvalidOperationException("No project is open.");
        var db = EditorAssetBackend.Instance ?? throw new InvalidOperationException("Asset database not initialized.");

        var report = PackageExporter.Export(project, db, outputPath, assetRelativePaths, new PackageExportOptions
        {
            IncludeDependencies = includeDependencies,
            IncludeScriptDependencies = includeDependencies,
            IncludeAsmDefClosure = includeDependencies,
            IncludeAllShareableProjectSettings = includeProjectSettings
        });

        if (!report.Success)
            throw new IOException(report.Error ?? "Package export failed.");
    }

    /// <summary>Opens any v2 or legacy v1 <c>.xenginepackage</c> for inspection/import.</summary>
    public static IPackageArchiveReader OpenRead(string packagePath) => PackageArchive.OpenRead(packagePath);

    /// <summary>Reads the unified v2 manifest (adapting legacy v1 packages transparently).</summary>
    public static PackageManifestV2 ReadManifestV2(string packagePath)
    {
        using var reader = PackageArchive.OpenRead(packagePath);
        return reader.Manifest;
    }

    /// <summary>Legacy helper: read a v1-shaped manifest view from a package path.</summary>
    public static PackageManifest? ReadManifest(string packagePath)
    {
        using var reader = PackageArchive.OpenRead(packagePath);
        return ToLegacyManifest(reader.Manifest);
    }

    /// <summary>Legacy helper: read a v1-shaped manifest view from an open ZipArchive.</summary>
    public static PackageManifest? ReadManifest(ZipArchive archive)
    {
        var entry = archive.GetEntry(PackageFormatConstants.ManifestEntryName);
        if (entry == null) return null;

        using var sr = new StreamReader(entry.Open());
        string json = sr.ReadToEnd();
        try
        {
            var v2 = JsonSerializer.Deserialize<PackageManifestV2>(json, PackageFormatConstants.JsonOptions);
            if (v2 != null && v2.Entries.Count > 0)
                return ToLegacyManifest(v2);
        }
        catch { }

        return JsonSerializer.Deserialize<PackageManifest>(json, JsonOptions);
    }

    public static byte[]? ReadThumbnail(ZipArchive archive, string assetRelPath)
    {
        string entryPath = "Assets/" + assetRelPath.Replace('\\', '/') + ".thumb";
        var entry = archive.GetEntry(entryPath);
        if (entry == null) return null;

        using var ms = new MemoryStream();
        using (var entryStream = entry.Open())
            entryStream.CopyTo(ms);
        return ms.ToArray();
    }

    public static bool ExtractAsset(ZipArchive archive, string assetRelPath, string destAssetsPath)
    {
        if (!PackagePathSafety.TryResolveSafeChildPath(destAssetsPath, assetRelPath, out string destFile, out _))
            return false;

        string zipAssetPath = "Assets/" + assetRelPath.Replace('\\', '/');
        var assetEntry = archive.GetEntry(zipAssetPath);
        if (assetEntry == null) return false;

        Directory.CreateDirectory(Path.GetDirectoryName(destFile)!);
        using (var src = assetEntry.Open())
        using (var dst = File.Create(destFile))
            src.CopyTo(dst);

        var metaEntry = archive.GetEntry(zipAssetPath + ".meta");
        if (metaEntry != null)
        {
            using var src = metaEntry.Open();
            using var dst = File.Create(MetaFile.GetMetaPath(destFile));
            src.CopyTo(dst);
        }
        return true;
    }

    public static void ExtractProjectSettings(ZipArchive archive, string destProjectSettingsPath)
    {
        Directory.CreateDirectory(destProjectSettingsPath);
        var notes = new List<string>();

        foreach (var entry in archive.Entries)
        {
            string full = entry.FullName.Replace('\\', '/');
            if (!full.StartsWith("ProjectSettings/", StringComparison.OrdinalIgnoreCase)
                && !full.StartsWith(PackageFormatConstants.SettingsPrefix, StringComparison.OrdinalIgnoreCase))
                continue;
            if (string.IsNullOrEmpty(entry.Name)) continue;
            if (!PackagePathSafety.TryNormalizeSettingsFileName(entry.Name, out string safeName, out _)) continue;
            if (ProjectSettingsMerger.IsBlockedSettingsFile(safeName)) continue;

            using var src = entry.Open();
            ProjectSettingsMerger.ApplySettingsFile(
                Path.Combine(destProjectSettingsPath, safeName),
                src,
                ProjectSettingsMerger.GetDefaultMergeMode(safeName),
                notes);
        }
    }

    public static ImportAction DetermineAction(ZipArchive archive, PackageAssetEntry packageAsset, string assetsPath)
    {
        if (!EditorUtils.TryParseNonEmptyGuid(packageAsset.Guid, out var guid))
            return ImportAction.Add;

        var db = EditorAssetBackend.Instance;
        if (db == null) return ImportAction.Add;

        var existing = db.GetEntry(guid);
        if (existing == null) return ImportAction.Add;

        string existingAbsPath = Path.Combine(assetsPath, existing.Path);
        if (!File.Exists(existingAbsPath)) return ImportAction.Add;

        var existingInfo = new FileInfo(existingAbsPath);
        if (existingInfo.Length != packageAsset.FileSize)
            return ImportAction.Replace;

        string zipAssetPath = "Assets/" + packageAsset.Path.Replace('\\', '/');
        var zipEntry = archive.GetEntry(zipAssetPath);
        if (zipEntry == null) return ImportAction.Add;

        string existingHash = PackagePathSafety.ComputeFileSha256Hex(existingAbsPath);
        string packageHash;
        using (var zipStream = zipEntry.Open())
            packageHash = PackagePathSafety.ComputeStreamSha256Hex(zipStream);

        return string.Equals(existingHash, packageHash, StringComparison.OrdinalIgnoreCase)
            ? ImportAction.Skip
            : ImportAction.Replace;
    }

    /// <summary>Collects all tracked non-package asset paths under a folder (recursive).</summary>
    public static List<string> CollectFolderAssets(string folderRelativePath)
    {
        var result = new List<string>();
        var db = EditorAssetBackend.Instance;
        if (db == null) return result;

        string cleanFolder = (folderRelativePath ?? "").Replace('\\', '/').Trim('/');
        string prefix = cleanFolder.Length == 0 ? "" : cleanFolder + "/";
        string[] allPaths = db.GetAllAssetPaths();

        for (int i = 0; i < allPaths.Length; i++)
        {
            string p = allPaths[i].Replace('\\', '/');
            if (p.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase)) continue;
            if (prefix.Length == 0 || p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                AssetEntry? e = db.GetEntry(p);
                if (e != null && !e.IsFolder)
                    result.Add(p);
            }
        }
        return result;
    }

    private static PackageManifest ToLegacyManifest(PackageManifestV2 v2)
    {
        var m = new PackageManifest
        {
            EngineVersion = v2.Engine?.ExportedVersion ?? "0.0.1",
            ExportDate = v2.ExportDateUtc ?? "",
            ContainsProjectSettings = v2.ProjectSettings.Count > 0,
        };
        for (int i = 0; i < v2.Entries.Count; i++)
        {
            var e = v2.Entries[i];
            if (e.IsFolder) continue;
            m.Assets.Add(new PackageAssetEntry
            {
                Path = e.Path,
                Guid = e.Guid,
                ImporterType = e.ImporterType,
                FileSize = e.FileSize,
                MainAssetType = e.MainAssetType
            });
        }
        return m;
    }
}
