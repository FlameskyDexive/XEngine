// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;

using XEngine.Editor.Projects;
using XEngine.Editor.Utils;

namespace XEngine.Editor.Packaging;

public enum PackageImportStatus
{
    New,
    Identical,
    UpdateAsset,
    UpdateMetaOnly,
    Moved,
    PathCollision,
    Blocked
}

public enum PackageConflictResolution
{
    Import,
    Skip,
    OverwriteAssetKeepLocalMeta,
    UpdateInPlace,
    UpdateInPlaceKeepLocalMeta,
    MoveToPackagePath,
    ImportAsCopy,
    OverwriteReplaceGuid,
    OverwriteKeepTargetGuid
}

public enum PackageConflictPolicy
{
    Safe,
    Overwrite,
    SkipExisting,
    ImportAllAsCopy
}

public sealed class PackageConflictAnalysisOptions
{
    public PackageConflictPolicy Policy { get; set; } = PackageConflictPolicy.Safe;
    public string ImportRootPrefix { get; set; } = "";
    public bool RemapAllGuids { get; set; }
}

public sealed class PackageSettingsImportChoice
{
    public required PackageSettingsEntry Settings { get; init; }
    public bool Enabled { get; set; }
    public PackageSettingsMergeMode MergeMode { get; set; }
}

public sealed class PackageImportPlanItem
{
    public required PackageEntryV2 Entry { get; init; }
    public PackageImportStatus Status { get; set; }
    public PackageConflictResolution Resolution { get; set; }
    public bool Enabled { get; set; }

    /// <summary>Resolved destination path relative to <c>Assets/</c>.</summary>
    public string TargetPath { get; set; } = "";

    /// <summary>When <see cref="Status"/> is <see cref="PackageImportStatus.Moved"/>, the asset's existing path in target project.</summary>
    public string? ExistingPath { get; set; }

    /// <summary>When <see cref="Status"/> is <see cref="PackageImportStatus.PathCollision"/>, the existing occupant's GUID (if indexed).</summary>
    public Guid? ExistingGuidAtTargetPath { get; set; }

    public bool AssetDiffers { get; set; }
    public bool MetaDiffers { get; set; }
    public bool CompanionsDiffer { get; set; }
    public string? BlockReason { get; set; }

    public IReadOnlyList<PackageConflictResolution> AvailableResolutions { get; set; } = Array.Empty<PackageConflictResolution>();

    public void ApplyResolution(PackageConflictResolution resolution, string packagePrefixedPath, Func<string, string> makeUniquePath)
    {
        if (Status == PackageImportStatus.Blocked)
        {
            Resolution = PackageConflictResolution.Skip;
            Enabled = false;
            return;
        }

        Resolution = resolution;
        Enabled = resolution != PackageConflictResolution.Skip;

        switch (resolution)
        {
            case PackageConflictResolution.UpdateInPlace:
            case PackageConflictResolution.UpdateInPlaceKeepLocalMeta:
                if (!string.IsNullOrEmpty(ExistingPath))
                    TargetPath = ExistingPath;
                break;

            case PackageConflictResolution.MoveToPackagePath:
            case PackageConflictResolution.Import:
            case PackageConflictResolution.OverwriteAssetKeepLocalMeta:
            case PackageConflictResolution.OverwriteReplaceGuid:
            case PackageConflictResolution.OverwriteKeepTargetGuid:
                TargetPath = packagePrefixedPath;
                break;

            case PackageConflictResolution.ImportAsCopy:
                TargetPath = makeUniquePath(packagePrefixedPath);
                break;
        }
    }
}

public sealed class PackageImportPlan
{
    public required PackageManifestV2 Manifest { get; init; }
    public required PackageCompatibilityReport Compatibility { get; init; }
    public string ImportRootPrefix { get; init; } = "";
    public bool RemapAllGuids { get; init; }
    public PackageConflictPolicy Policy { get; init; } = PackageConflictPolicy.Safe;

    public List<PackageImportPlanItem> Items { get; } = new();
    public List<PackageSettingsImportChoice> Settings { get; } = new();

    public int NewCount { get; private set; }
    public int UpdateCount { get; private set; }
    public int MovedCount { get; private set; }
    public int CollisionCount { get; private set; }
    public int IdenticalCount { get; private set; }
    public int BlockedCount { get; private set; }
    public int EnabledCount { get; private set; }

    public void RecomputeCounts()
    {
        int n = 0, u = 0, m = 0, c = 0, id = 0, b = 0, en = 0;
        for (int i = 0; i < Items.Count; i++)
        {
            var item = Items[i];
            if (item.Enabled) en++;
            switch (item.Status)
            {
                case PackageImportStatus.New: n++; break;
                case PackageImportStatus.UpdateAsset:
                case PackageImportStatus.UpdateMetaOnly: u++; break;
                case PackageImportStatus.Moved: m++; break;
                case PackageImportStatus.PathCollision: c++; break;
                case PackageImportStatus.Identical: id++; break;
                case PackageImportStatus.Blocked: b++; break;
            }
        }
        NewCount = n;
        UpdateCount = u;
        MovedCount = m;
        CollisionCount = c;
        IdenticalCount = id;
        BlockedCount = b;
        EnabledCount = en;
    }
}

/// <summary>
/// Seven-state conflict analyzer comparing a package archive against a target project's
/// <see cref="EditorAssetBackend"/> and filesystem using streaming SHA-256 checks.
/// </summary>
public static class PackageConflictAnalyzer
{
    private static readonly PackageConflictResolution[] s_newOptions =
        [PackageConflictResolution.Import, PackageConflictResolution.Skip];

    private static readonly PackageConflictResolution[] s_identicalOptions =
        [PackageConflictResolution.Skip, PackageConflictResolution.Import];

    private static readonly PackageConflictResolution[] s_updateAssetOptions =
        [PackageConflictResolution.Import, PackageConflictResolution.OverwriteAssetKeepLocalMeta, PackageConflictResolution.Skip];

    private static readonly PackageConflictResolution[] s_updateMetaOptions =
        [PackageConflictResolution.Import, PackageConflictResolution.Skip];

    private static readonly PackageConflictResolution[] s_movedOptions =
    [
        PackageConflictResolution.UpdateInPlace,
        PackageConflictResolution.UpdateInPlaceKeepLocalMeta,
        PackageConflictResolution.MoveToPackagePath,
        PackageConflictResolution.ImportAsCopy,
        PackageConflictResolution.Skip
    ];

    private static readonly PackageConflictResolution[] s_pathCollisionOptions =
    [
        PackageConflictResolution.ImportAsCopy,
        PackageConflictResolution.OverwriteReplaceGuid,
        PackageConflictResolution.OverwriteKeepTargetGuid,
        PackageConflictResolution.Skip
    ];

    private static readonly PackageConflictResolution[] s_copyOnlyOptions =
        [PackageConflictResolution.ImportAsCopy, PackageConflictResolution.Skip];

    private static readonly PackageConflictResolution[] s_blockedOptions =
        [PackageConflictResolution.Skip];

    public static PackageImportPlan Analyze(
        IPackageArchiveReader archive,
        Project project,
        EditorAssetBackend db,
        PackageCompatibilityReport compatibility,
        PackageConflictAnalysisOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(archive);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(compatibility);
        options ??= new PackageConflictAnalysisOptions();

        string rootPrefix = "";
        if (!PackagePathSafety.TryNormalizeOptionalRootPrefix(options.ImportRootPrefix, out rootPrefix, out string? prefixErr))
            throw new ArgumentException($"Invalid import root prefix '{options.ImportRootPrefix}': {prefixErr}");

        bool globalCopy = options.RemapAllGuids || options.Policy == PackageConflictPolicy.ImportAllAsCopy;
        var plan = new PackageImportPlan
        {
            Manifest = archive.Manifest,
            Compatibility = compatibility,
            ImportRootPrefix = rootPrefix,
            RemapAllGuids = globalCopy,
            Policy = options.Policy
        };

        // Detect intra-package case-insensitive collisions up front.
        var validPaths = new List<string>(archive.Manifest.Entries.Count);
        for (int i = 0; i < archive.Manifest.Entries.Count; i++)
        {
            if (PackagePathSafety.TryNormalizeAssetPath(archive.Manifest.Entries[i].Path, out string norm, out _))
                validPaths.Add(norm);
        }
        var caseCollisions = PackagePathSafety.FindCaseInsensitivePathCollisions(validPaths);
        var caseCollisionSet = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < caseCollisions.Count; i++)
            caseCollisionSet.Add(caseCollisions[i].ConflictingPath);

        string assetsRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(project.AssetsPath));
        var reservedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string ReserveUniquePath(string candidateRelPath)
        {
            string candidate = candidateRelPath;
            if (!PathOccupied(assetsRoot, db, candidate, reservedPaths))
            {
                reservedPaths.Add(candidate);
                return candidate;
            }

            string dir = Path.GetDirectoryName(candidate)?.Replace('\\', '/') ?? "";
            string fileName = Path.GetFileName(candidate);
            string ext = Path.GetExtension(fileName);
            string stem = fileName[..(fileName.Length - ext.Length)];

            string uniqueStem = UniqueNames.MakeUnique(stem, testStem =>
            {
                string testName = testStem + ext;
                string testRel = dir.Length == 0 ? testName : dir + "/" + testName;
                return PathOccupied(assetsRoot, db, testRel, reservedPaths);
            }, openSeparator: " ", closeSeparator: "", stripExistingSuffix: false);

            string finalRel = dir.Length == 0 ? (uniqueStem + ext) : (dir + "/" + uniqueStem + ext);
            reservedPaths.Add(finalRel);
            return finalRel;
        }

        for (int i = 0; i < archive.Manifest.Entries.Count; i++)
        {
            PackageEntryV2 entry = archive.Manifest.Entries[i];
            var item = AnalyzeSingleEntry(
                archive, entry, assetsRoot, db, compatibility, rootPrefix,
                globalCopy, options.Policy, caseCollisionSet, ReserveUniquePath);
            plan.Items.Add(item);
        }

        // Settings entries (unchecked by default - user must explicitly opt in).
        for (int i = 0; i < archive.Manifest.ProjectSettings.Count; i++)
        {
            var s = archive.Manifest.ProjectSettings[i];
            plan.Settings.Add(new PackageSettingsImportChoice
            {
                Settings = s,
                Enabled = false,
                MergeMode = s.MergeMode
            });
        }

        plan.RecomputeCounts();
        return plan;
    }

    private static PackageImportPlanItem AnalyzeSingleEntry(
        IPackageArchiveReader archive,
        PackageEntryV2 entry,
        string assetsRoot,
        EditorAssetBackend db,
        PackageCompatibilityReport compatibility,
        string rootPrefix,
        bool globalCopy,
        PackageConflictPolicy policy,
        HashSet<string> caseCollisionSet,
        Func<string, string> reserveUniquePath)
    {
        // 1. Path safety & traversal check
        if (!PackagePathSafety.TryNormalizeAssetPath(entry.Path, out string normPath, out string? pathErr))
        {
            return BlockedItem(entry, entry.Path, $"Unsafe path: {pathErr}");
        }

        if (caseCollisionSet.Contains(normPath))
        {
            return BlockedItem(entry, normPath, $"Case-insensitive path collision inside package: '{normPath}'.");
        }

        // 2. Missing importer guard (prevents DefaultImporter from corrupting .meta)
        if (!entry.IsFolder && !string.IsNullOrEmpty(entry.ImporterType)
            && compatibility.MissingImporters.Contains(entry.ImporterType))
        {
            return BlockedItem(entry, CombinePrefix(rootPrefix, normPath),
                $"Required importer '{entry.ImporterType}' is not installed.");
        }

        string prefixedPath = CombinePrefix(rootPrefix, normPath);
        if (!PackagePathSafety.TryResolveSafeChildPath(assetsRoot, prefixedPath, out string destAbs, out string? safeErr))
        {
            return BlockedItem(entry, prefixedPath, $"Unsafe destination path: {safeErr}");
        }

        // 3. Global Copy / Remap GUIDs mode
        if (globalCopy)
        {
            string uniqueTarget = entry.IsFolder
                ? prefixedPath // folders merge safely when prefixing/copying
                : reserveUniquePath(prefixedPath);

            return new PackageImportPlanItem
            {
                Entry = entry,
                Status = PackageImportStatus.New,
                Resolution = PackageConflictResolution.ImportAsCopy,
                Enabled = true,
                TargetPath = uniqueTarget,
                AssetDiffers = !entry.IsFolder,
                MetaDiffers = entry.HasMeta,
                AvailableResolutions = s_copyOnlyOptions
            };
        }

        // 4. Standard GUID-preserving comparison
        bool hasValidGuid = EditorUtils.TryParseNonEmptyGuid(entry.Guid, out Guid pkgGuid);
        AssetEntry? existingByGuid = hasValidGuid ? db.GetEntry(pkgGuid) : null;

        // Guard against colliding with an existing sub-asset GUID.
        if (hasValidGuid && existingByGuid == null && db.TryGetParentGuid(pkgGuid, out Guid parentGuid))
        {
            string parentPath = db.GuidToPath(parentGuid) ?? parentGuid.ToString();
            return BlockedItem(entry, prefixedPath, $"GUID collides with sub-asset of '{parentPath}'.");
        }

        if (existingByGuid != null)
        {
            // Never overwrite read-only UPM package assets!
            if (existingByGuid.Path.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase))
            {
                return BlockedItem(entry, prefixedPath,
                    $"GUID belongs to read-only package asset '{existingByGuid.Path}'.");
            }

            string existingAbs = Path.Combine(assetsRoot, existingByGuid.Path.Replace('/', Path.DirectorySeparatorChar));
            bool assetDiffers = false;
            bool metaDiffers = false;
            bool companionsDiffer = false;

            if (!entry.IsFolder)
            {
                assetDiffers = CheckAssetDiffers(archive, entry, existingAbs);
                companionsDiffer = CheckCompanionsDiffer(archive, entry, assetsRoot, existingByGuid.Path);
            }
            if (entry.HasMeta)
            {
                metaDiffers = CheckMetaDiffers(archive, entry, MetaFile.GetMetaPath(existingAbs));
            }

            bool samePath = existingByGuid.Path.Equals(prefixedPath, StringComparison.OrdinalIgnoreCase);
            if (samePath)
            {
                if (!assetDiffers && !metaDiffers && !companionsDiffer)
                {
                    return new PackageImportPlanItem
                    {
                        Entry = entry,
                        Status = PackageImportStatus.Identical,
                        Resolution = PackageConflictResolution.Skip,
                        Enabled = false,
                        TargetPath = prefixedPath,
                        ExistingPath = existingByGuid.Path,
                        AvailableResolutions = s_identicalOptions
                    };
                }

                if (!assetDiffers && !companionsDiffer && metaDiffers)
                {
                    bool skip = policy == PackageConflictPolicy.SkipExisting;
                    return new PackageImportPlanItem
                    {
                        Entry = entry,
                        Status = PackageImportStatus.UpdateMetaOnly,
                        Resolution = skip ? PackageConflictResolution.Skip : PackageConflictResolution.Import,
                        Enabled = !skip,
                        TargetPath = prefixedPath,
                        ExistingPath = existingByGuid.Path,
                        MetaDiffers = true,
                        AvailableResolutions = s_updateMetaOptions
                    };
                }

                bool skipUpdate = policy == PackageConflictPolicy.SkipExisting;
                return new PackageImportPlanItem
                {
                    Entry = entry,
                    Status = PackageImportStatus.UpdateAsset,
                    Resolution = skipUpdate ? PackageConflictResolution.Skip : PackageConflictResolution.Import,
                    Enabled = !skipUpdate,
                    TargetPath = prefixedPath,
                    ExistingPath = existingByGuid.Path,
                    AssetDiffers = assetDiffers,
                    MetaDiffers = metaDiffers,
                    CompanionsDiffer = companionsDiffer,
                    AvailableResolutions = s_updateAssetOptions
                };
            }
            else
            {
                // Same GUID, DIFFERENT path -> Moved!
                PackageConflictResolution res = policy switch
                {
                    PackageConflictPolicy.Overwrite => PackageConflictResolution.MoveToPackagePath,
                    PackageConflictPolicy.SkipExisting => PackageConflictResolution.Skip,
                    _ => PackageConflictResolution.UpdateInPlace
                };
                string target = res == PackageConflictResolution.MoveToPackagePath ? prefixedPath : existingByGuid.Path;
                return new PackageImportPlanItem
                {
                    Entry = entry,
                    Status = PackageImportStatus.Moved,
                    Resolution = res,
                    Enabled = res != PackageConflictResolution.Skip,
                    TargetPath = target,
                    ExistingPath = existingByGuid.Path,
                    AssetDiffers = assetDiffers,
                    MetaDiffers = metaDiffers,
                    CompanionsDiffer = companionsDiffer,
                    AvailableResolutions = s_movedOptions
                };
            }
        }

        // 5. GUID absent in project: check if target path is occupied by a DIFFERENT asset/file.
        AssetEntry? occupant = db.GetEntry(prefixedPath);
        bool diskOccupied = entry.IsFolder ? Directory.Exists(destAbs) : File.Exists(destAbs);
        if (occupant != null || diskOccupied)
        {
            // Folders occupying the same path with different GUIDs simply reuse the folder unless overwritten.
            if (entry.IsFolder && (occupant == null || occupant.IsFolder))
            {
                return new PackageImportPlanItem
                {
                    Entry = entry,
                    Status = PackageImportStatus.Identical,
                    Resolution = PackageConflictResolution.Skip,
                    Enabled = false,
                    TargetPath = prefixedPath,
                    ExistingGuidAtTargetPath = occupant?.Guid,
                    AvailableResolutions = s_identicalOptions
                };
            }

            PackageConflictResolution res = policy switch
            {
                PackageConflictPolicy.Overwrite => PackageConflictResolution.OverwriteReplaceGuid,
                PackageConflictPolicy.SkipExisting => PackageConflictResolution.Skip,
                _ => PackageConflictResolution.ImportAsCopy
            };
            string target = res == PackageConflictResolution.ImportAsCopy
                ? reserveUniquePath(prefixedPath)
                : prefixedPath;

            return new PackageImportPlanItem
            {
                Entry = entry,
                Status = PackageImportStatus.PathCollision,
                Resolution = res,
                Enabled = res != PackageConflictResolution.Skip,
                TargetPath = target,
                ExistingGuidAtTargetPath = occupant?.Guid,
                AssetDiffers = true,
                MetaDiffers = entry.HasMeta,
                AvailableResolutions = s_pathCollisionOptions
            };
        }

        // 6. Brand new asset
        return new PackageImportPlanItem
        {
            Entry = entry,
            Status = PackageImportStatus.New,
            Resolution = PackageConflictResolution.Import,
            Enabled = true,
            TargetPath = prefixedPath,
            AssetDiffers = !entry.IsFolder,
            MetaDiffers = entry.HasMeta,
            AvailableResolutions = s_newOptions
        };
    }

    private static PackageImportPlanItem BlockedItem(PackageEntryV2 entry, string targetPath, string reason) => new()
    {
        Entry = entry,
        Status = PackageImportStatus.Blocked,
        Resolution = PackageConflictResolution.Skip,
        Enabled = false,
        TargetPath = targetPath,
        BlockReason = reason,
        AvailableResolutions = s_blockedOptions
    };

    private static string CombinePrefix(string prefix, string normalizedPath)
        => string.IsNullOrEmpty(prefix) ? normalizedPath : prefix + "/" + normalizedPath;

    private static bool PathOccupied(string assetsRoot, EditorAssetBackend db, string relPath, HashSet<string> reserved)
    {
        if (reserved.Contains(relPath)) return true;
        if (db.GetEntry(relPath) != null) return true;
        string abs = Path.Combine(assetsRoot, relPath.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(abs) || Directory.Exists(abs) || File.Exists(abs + ".meta");
    }

    private static bool CheckAssetDiffers(IPackageArchiveReader archive, PackageEntryV2 entry, string existingAbs)
    {
        if (!File.Exists(existingAbs)) return true;
        var info = new FileInfo(existingAbs);
        if (entry.FileSize >= 0 && info.Length != entry.FileSize) return true;

        string localHash = PackagePathSafety.ComputeFileSha256Hex(existingAbs);
        string? pkgHash = entry.AssetSha256;
        if (string.IsNullOrEmpty(pkgHash))
        {
            if (!archive.TryOpenAssetStream(entry, out Stream? s) || s == null) return true;
            using (s)
                pkgHash = PackagePathSafety.ComputeStreamSha256Hex(s);
        }

        return !string.Equals(localHash, pkgHash, StringComparison.OrdinalIgnoreCase);
    }

    private static bool CheckMetaDiffers(IPackageArchiveReader archive, PackageEntryV2 entry, string existingMetaAbs)
    {
        if (!File.Exists(existingMetaAbs)) return true;

        string localHash = PackagePathSafety.ComputeFileSha256Hex(existingMetaAbs);
        string? pkgHash = entry.MetaSha256;
        if (string.IsNullOrEmpty(pkgHash))
        {
            if (!archive.TryOpenMetaStream(entry, out Stream? s) || s == null) return false;
            using (s)
                pkgHash = PackagePathSafety.ComputeStreamSha256Hex(s);
        }

        return !string.Equals(localHash, pkgHash, StringComparison.OrdinalIgnoreCase);
    }

    private static bool CheckCompanionsDiffer(IPackageArchiveReader archive, PackageEntryV2 entry, string assetsRoot, string existingRelPath)
    {
        if (entry.Companions.Count == 0) return false;
        string existingDir = Path.GetDirectoryName(existingRelPath)?.Replace('\\', '/') ?? "";

        for (int i = 0; i < entry.Companions.Count; i++)
        {
            var comp = entry.Companions[i];
            string compRel = existingDir.Length == 0 ? comp.ArchiveName : existingDir + "/" + comp.ArchiveName;
            string compAbs = Path.Combine(assetsRoot, compRel.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(compAbs)) return true;

            var info = new FileInfo(compAbs);
            if (comp.FileSize >= 0 && info.Length != comp.FileSize) return true;

            string localHash = PackagePathSafety.ComputeFileSha256Hex(compAbs);
            string? pkgHash = comp.Sha256;
            if (string.IsNullOrEmpty(pkgHash))
            {
                if (!archive.TryOpenCompanionStream(entry, comp, out Stream? s) || s == null) return true;
                using (s)
                    pkgHash = PackagePathSafety.ComputeStreamSha256Hex(s);
            }

            if (!string.Equals(localHash, pkgHash, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
