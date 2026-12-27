// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Echo;
using XEngine.Editor.Importers;
using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Packages;
using XEngine.Runtime;

namespace XEngine.Editor.Packaging;

public enum CompatibilityLevel
{
    Compatible,
    Warning,
    Incompatible
}

public enum CompatibilityDiagnosticSeverity
{
    Info,
    Warning,
    Error
}

public enum CompatibilityCategory
{
    ContainerFormat,
    EngineVersion,
    PackageDependency,
    Importer,
    AssetSchema,
    ScriptType
}

public enum PackageDepStatus
{
    Satisfied,
    Missing,
    VersionMismatch
}

public enum ImporterCompatibilityStatus
{
    Compatible,
    WillUpgrade,
    DowngradeRisk,
    MissingImporter
}

public sealed record PackageCompatibilityDiagnostic(
    CompatibilityCategory Category,
    CompatibilityDiagnosticSeverity Severity,
    string Code,
    string Message,
    string? Target = null,
    string? ActionHint = null);

public sealed class PackageDependencyCheckResult
{
    public string PackageName { get; init; } = "";
    public string? ExportedVersion { get; init; }
    public string? RequiredRange { get; init; }
    public string? InstalledVersion { get; init; }
    public PackageDepStatus Status { get; init; }
    public List<string> Reasons { get; init; } = new();
}

public sealed class ImporterCheckResult
{
    public string ImporterType { get; init; } = "";
    public int PackageVersion { get; init; }
    public int? CurrentVersion { get; init; }
    public string? OwnerPackage { get; init; }
    public ImporterCompatibilityStatus Status { get; init; }
}

public sealed class PackageCompatibilityReport
{
    public CompatibilityLevel Level { get; set; } = CompatibilityLevel.Compatible;
    public bool IsLegacyV1 { get; init; }
    public string ExportedEngineVersion { get; init; } = "";
    public string CurrentEngineVersion { get; init; } = "";
    public string? MinEngineVersion { get; init; }
    public bool EngineIsDowngrade { get; set; }
    public bool EngineMajorMismatch { get; set; }
    public bool EngineBelowMinimum { get; set; }
    public bool HasImporterDowngrade { get; set; }
    public bool HasSchemaDowngrade { get; set; }

    public List<PackageCompatibilityDiagnostic> Diagnostics { get; } = new();
    public List<PackageDependencyCheckResult> PackageDependencyChecks { get; } = new();
    public List<ImporterCheckResult> ImporterChecks { get; } = new();
    public HashSet<string> MissingImporters { get; } = new(StringComparer.Ordinal);
    public List<string> MissingPackages { get; } = new();

    public bool CanImportSafely => Level != CompatibilityLevel.Incompatible;
    public bool RequiresExplicitForce => Level == CompatibilityLevel.Incompatible;
    public bool RequiresDowngradeConsent => EngineIsDowngrade || HasImporterDowngrade || HasSchemaDowngrade;
}

/// <summary>
/// Injectable environment snapshot used by <see cref="PackageCompatibilityAnalyzer"/> so both
/// live editor workflows and deterministic cross-version tests share identical logic.
/// </summary>
public sealed class PackageCompatibilityContext
{
    public EngineVersion CurrentEngineVersion { get; init; } = EngineVersion.Current;
    public int SupportedFormatVersion { get; init; } = PackageFormatConstants.CurrentFormatVersion;
    public int CurrentEchoFormatVersion { get; init; } = PackageSchemaRegistry.CurrentEchoFormatVersion;
    public IReadOnlyDictionary<string, int> CurrentSchemas { get; init; } = PackageSchemaRegistry.CurrentSchemas;

    /// <summary>Installed UPM package map: package name -> installed version string.</summary>
    public IReadOnlyDictionary<string, string> InstalledPackages { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Resolves current importer version by type name, or null when not registered.</summary>
    public Func<string, int?> ImporterVersionLookup { get; init; } = DefaultImporterVersionLookup;

    /// <summary>Resolves whether a serialized managed type name is available in the current environment.</summary>
    public Func<string, bool> TypeExistsLookup { get; init; } = DefaultTypeExistsLookup;

    /// <summary>Optional migration pipeline to check whether older schemas have registered migrators.</summary>
    public PackageMigrationPipeline? MigrationPipeline { get; init; }

    public static PackageCompatibilityContext FromProject(Project? project, PackageMigrationPipeline? migrationPipeline = null)
    {
        var installed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (project != null)
        {
            IReadOnlyList<ResolvedPackage> resolved = PackageManager.Resolve(project);
            for (int i = 0; i < resolved.Count; i++)
                installed[resolved[i].Name] = resolved[i].Version;
        }

        return new PackageCompatibilityContext
        {
            CurrentEngineVersion = EngineVersion.Current,
            InstalledPackages = installed,
            MigrationPipeline = migrationPipeline ?? PackageMigrationPipeline.Default
        };
    }

    private static int? DefaultImporterVersionLookup(string importerType)
    {
        if (string.IsNullOrWhiteSpace(importerType)) return null;
        if (string.Equals(importerType, "FolderImporter", StringComparison.OrdinalIgnoreCase))
            return 1;
        if (string.Equals(importerType, nameof(DefaultImporter), StringComparison.OrdinalIgnoreCase))
            return new DefaultImporter().Version;
        EditorRegistries.Initialize();
        AssetImporter? importer = EditorRegistries.CreateImporterByName(importerType);
        return importer?.Version;
    }

    private static bool DefaultTypeExistsLookup(string fullName)
    {
        if (string.IsNullOrWhiteSpace(fullName)) return true;
        if (TypeNameRegistry.ResolveFullTypeName(fullName) != null) return true;
        return RuntimeUtils.ResolveType(fullName) != null;
    }
}

/// <summary>
/// Five-layer preflight compatibility analyzer for <c>.xenginepackage</c> imports:
/// (1) Container/Manifest format version, (2) Engine version, (3) UPM package dependencies,
/// (4) Importer registration &amp; version compatibility, and (5) Echo schema &amp; managed type availability.
/// </summary>
public static class PackageCompatibilityAnalyzer
{
    public static PackageCompatibilityReport Analyze(
        PackageManifestV2 manifest,
        Project? targetProject,
        PackageCompatibilityContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        context ??= PackageCompatibilityContext.FromProject(targetProject);

        var report = new PackageCompatibilityReport
        {
            IsLegacyV1 = manifest.IsLegacyV1,
            ExportedEngineVersion = manifest.Engine?.ExportedVersion ?? "",
            CurrentEngineVersion = context.CurrentEngineVersion.Canonical,
            MinEngineVersion = manifest.Engine?.MinEngineVersion,
        };

        void Escalate(CompatibilityLevel target)
        {
            if (target > report.Level)
                report.Level = target;
        }

        // ============================================================
        //  Layer 1: Container & Manifest Format Version
        // ============================================================
        if (manifest.MinReaderFormatVersion > context.SupportedFormatVersion)
        {
            Escalate(CompatibilityLevel.Incompatible);
            report.Diagnostics.Add(new PackageCompatibilityDiagnostic(
                CompatibilityCategory.ContainerFormat,
                CompatibilityDiagnosticSeverity.Error,
                "PKG_FMT_TOO_NEW",
                $"Package requires reader format v{manifest.MinReaderFormatVersion} (package format v{manifest.FormatVersion}), " +
                $"but this editor supports up to v{context.SupportedFormatVersion}.",
                ActionHint: "Upgrade XEngine to a newer version before importing this package."));
        }
        else if (manifest.FormatVersion > context.SupportedFormatVersion)
        {
            Escalate(CompatibilityLevel.Warning);
            report.Diagnostics.Add(new PackageCompatibilityDiagnostic(
                CompatibilityCategory.ContainerFormat,
                CompatibilityDiagnosticSeverity.Warning,
                "PKG_FMT_NEWER_MINOR",
                $"Package uses newer format v{manifest.FormatVersion} (min reader v{manifest.MinReaderFormatVersion}). " +
                "Optional metadata added by newer editors will be ignored."));
        }
        else if (manifest.IsLegacyV1)
        {
            report.Diagnostics.Add(new PackageCompatibilityDiagnostic(
                CompatibilityCategory.ContainerFormat,
                CompatibilityDiagnosticSeverity.Info,
                "PKG_FMT_LEGACY_V1",
                "Legacy v1 .xenginepackage detected. Opened via backward-compatibility adapter (no manifest checksums or UPM dependency metadata)."));
        }

        // ============================================================
        //  Layer 2: Engine Version (SemVer + a/b/f Lifecycle Ordering)
        // ============================================================
        PackageEngineInfo engine = manifest.Engine ?? new PackageEngineInfo();
        bool hasExportedVer = EngineVersion.TryParse(engine.ExportedVersion, out EngineVersion exportedVer);
        bool hasMinVer = EngineVersion.TryParse(engine.MinEngineVersion, out EngineVersion minVer);
        EngineVersion currentVer = context.CurrentEngineVersion;

        // Legacy v1 packages hardcoded "0.0.1" - treat as unspecified engine version rather than major mismatch.
        bool isLegacyPlaceholderVersion = manifest.IsLegacyV1 && hasExportedVer
            && exportedVer.Major == 0 && exportedVer.Minor == 0 && exportedVer.Patch == 1;

        if (hasMinVer && currentVer < minVer)
        {
            report.EngineBelowMinimum = true;
            Escalate(CompatibilityLevel.Incompatible);
            report.Diagnostics.Add(new PackageCompatibilityDiagnostic(
                CompatibilityCategory.EngineVersion,
                CompatibilityDiagnosticSeverity.Error,
                "PKG_ENG_BELOW_MIN",
                $"Package requires XEngine >= {minVer.Canonical}, but current engine is {currentVer.Canonical}.",
                ActionHint: $"Upgrade to XEngine {minVer.Canonical} or newer."));
        }

        if (hasExportedVer && !isLegacyPlaceholderVersion)
        {
            if (exportedVer.Major != currentVer.Major)
            {
                report.EngineMajorMismatch = true;
                Escalate(CompatibilityLevel.Incompatible);
                report.Diagnostics.Add(new PackageCompatibilityDiagnostic(
                    CompatibilityCategory.EngineVersion,
                    CompatibilityDiagnosticSeverity.Error,
                    "PKG_ENG_MAJOR_MISMATCH",
                    $"Major engine version mismatch: package exported with XEngine {exportedVer.Canonical}, " +
                    $"current engine is {currentVer.Canonical}."));
            }
            else if (EngineVersion.IsDowngrade(exportedVer, currentVer))
            {
                report.EngineIsDowngrade = true;
                Escalate(CompatibilityLevel.Warning);
                report.Diagnostics.Add(new PackageCompatibilityDiagnostic(
                    CompatibilityCategory.EngineVersion,
                    CompatibilityDiagnosticSeverity.Warning,
                    "PKG_ENG_NEWER_PACKAGE",
                    $"Package was exported from a newer engine ({exportedVer.Canonical} > {currentVer.Canonical}). " +
                    "Newer serialized fields, importer settings, or shader features may be ignored or fail to import."));
            }
            else if (currentVer > exportedVer)
            {
                report.Diagnostics.Add(new PackageCompatibilityDiagnostic(
                    CompatibilityCategory.EngineVersion,
                    CompatibilityDiagnosticSeverity.Info,
                    "PKG_ENG_OLDER_PACKAGE",
                    $"Package was exported from an older engine ({exportedVer.Canonical} -> {currentVer.Canonical}). " +
                    "Imported assets will be reimported and upgraded automatically."));
            }
        }

        // ============================================================
        //  Layer 3: UPM Package Dependencies (com.xengine.*)
        // ============================================================
        for (int i = 0; i < manifest.PackageDependencies.Count; i++)
        {
            PackageDependencyRecord dep = manifest.PackageDependencies[i];
            if (string.IsNullOrWhiteSpace(dep.Name)) continue;

            if (!context.InstalledPackages.TryGetValue(dep.Name, out string? installedVersion))
            {
                report.MissingPackages.Add(dep.Name);
                report.PackageDependencyChecks.Add(new PackageDependencyCheckResult
                {
                    PackageName = dep.Name,
                    ExportedVersion = dep.ExportedVersion,
                    RequiredRange = dep.VersionRange,
                    InstalledVersion = null,
                    Status = PackageDepStatus.Missing,
                    Reasons = new List<string>(dep.Reasons)
                });

                Escalate(CompatibilityLevel.Warning);
                report.Diagnostics.Add(new PackageCompatibilityDiagnostic(
                    CompatibilityCategory.PackageDependency,
                    CompatibilityDiagnosticSeverity.Warning,
                    "PKG_UPM_MISSING",
                    $"Required package '{dep.Name}' ({dep.VersionRange ?? dep.ExportedVersion ?? "any"}) is not installed in this project.",
                    Target: dep.Name,
                    ActionHint: $"Install '{dep.Name}' via Package Manager before importing."));
                continue;
            }

            bool rangeSatisfied = true;
            if (!string.IsNullOrWhiteSpace(dep.VersionRange)
                && VersionRange.TryParse(dep.VersionRange) is { } range
                && SemanticVersion.TryParse(installedVersion, out SemanticVersion installedSem))
            {
                rangeSatisfied = range.Satisfies(installedSem);
            }

            report.PackageDependencyChecks.Add(new PackageDependencyCheckResult
            {
                PackageName = dep.Name,
                ExportedVersion = dep.ExportedVersion,
                RequiredRange = dep.VersionRange,
                InstalledVersion = installedVersion,
                Status = rangeSatisfied ? PackageDepStatus.Satisfied : PackageDepStatus.VersionMismatch,
                Reasons = new List<string>(dep.Reasons)
            });

            if (!rangeSatisfied)
            {
                Escalate(CompatibilityLevel.Warning);
                report.Diagnostics.Add(new PackageCompatibilityDiagnostic(
                    CompatibilityCategory.PackageDependency,
                    CompatibilityDiagnosticSeverity.Warning,
                    "PKG_UPM_VERSION_MISMATCH",
                    $"Package '{dep.Name}' version mismatch: requires {dep.VersionRange}, installed {installedVersion}.",
                    Target: dep.Name,
                    ActionHint: $"Update '{dep.Name}' to satisfy {dep.VersionRange}."));
            }
        }

        // ============================================================
        //  Layer 4: Importer Registration & Version Compatibility
        // ============================================================
        var importerRecords = CollectImporterRecords(manifest);
        for (int i = 0; i < importerRecords.Count; i++)
        {
            PackageImporterRecord rec = importerRecords[i];
            int? currentImpVersion = context.ImporterVersionLookup(rec.ImporterType);

            if (currentImpVersion == null)
            {
                report.MissingImporters.Add(rec.ImporterType);
                report.ImporterChecks.Add(new ImporterCheckResult
                {
                    ImporterType = rec.ImporterType,
                    PackageVersion = rec.ImporterVersion,
                    CurrentVersion = null,
                    OwnerPackage = rec.OwnerPackage,
                    Status = ImporterCompatibilityStatus.MissingImporter
                });

                Escalate(CompatibilityLevel.Warning);
                string ownerHint = !string.IsNullOrEmpty(rec.OwnerPackage)
                    ? $" Install package '{rec.OwnerPackage}'."
                    : "";
                report.Diagnostics.Add(new PackageCompatibilityDiagnostic(
                    CompatibilityCategory.Importer,
                    CompatibilityDiagnosticSeverity.Error,
                    "PKG_IMP_MISSING",
                    $"Importer '{rec.ImporterType}' is not available in this project; dependent assets will be blocked to prevent meta corruption.{ownerHint}",
                    Target: rec.ImporterType,
                    ActionHint: !string.IsNullOrEmpty(rec.OwnerPackage) ? $"Install '{rec.OwnerPackage}'" : null));
            }
            else if (rec.ImporterVersion < currentImpVersion.Value)
            {
                report.ImporterChecks.Add(new ImporterCheckResult
                {
                    ImporterType = rec.ImporterType,
                    PackageVersion = rec.ImporterVersion,
                    CurrentVersion = currentImpVersion.Value,
                    OwnerPackage = rec.OwnerPackage,
                    Status = ImporterCompatibilityStatus.WillUpgrade
                });

                report.Diagnostics.Add(new PackageCompatibilityDiagnostic(
                    CompatibilityCategory.Importer,
                    CompatibilityDiagnosticSeverity.Info,
                    "PKG_IMP_UPGRADE",
                    $"Importer '{rec.ImporterType}' will auto-upgrade imported assets from v{rec.ImporterVersion} to v{currentImpVersion.Value}.",
                    Target: rec.ImporterType));
            }
            else if (rec.ImporterVersion > currentImpVersion.Value)
            {
                report.HasImporterDowngrade = true;
                report.ImporterChecks.Add(new ImporterCheckResult
                {
                    ImporterType = rec.ImporterType,
                    PackageVersion = rec.ImporterVersion,
                    CurrentVersion = currentImpVersion.Value,
                    OwnerPackage = rec.OwnerPackage,
                    Status = ImporterCompatibilityStatus.DowngradeRisk
                });

                Escalate(CompatibilityLevel.Warning);
                report.Diagnostics.Add(new PackageCompatibilityDiagnostic(
                    CompatibilityCategory.Importer,
                    CompatibilityDiagnosticSeverity.Warning,
                    "PKG_IMP_DOWNGRADE",
                    $"Package assets use newer importer '{rec.ImporterType}' v{rec.ImporterVersion} (current editor has v{currentImpVersion.Value}). " +
                    "Newer import settings may be ignored.",
                    Target: rec.ImporterType));
            }
            else
            {
                report.ImporterChecks.Add(new ImporterCheckResult
                {
                    ImporterType = rec.ImporterType,
                    PackageVersion = rec.ImporterVersion,
                    CurrentVersion = currentImpVersion.Value,
                    OwnerPackage = rec.OwnerPackage,
                    Status = ImporterCompatibilityStatus.Compatible
                });
            }
        }

        // ============================================================
        //  Layer 5: Echo Format, Asset Schema Versions & Script Types
        // ============================================================
        if (engine.EchoFormatVersion > context.CurrentEchoFormatVersion)
        {
            report.HasSchemaDowngrade = true;
            Escalate(CompatibilityLevel.Incompatible);
            report.Diagnostics.Add(new PackageCompatibilityDiagnostic(
                CompatibilityCategory.AssetSchema,
                CompatibilityDiagnosticSeverity.Error,
                "PKG_ECHO_TOO_NEW",
                $"Package uses Echo format v{engine.EchoFormatVersion}, but current engine supports v{context.CurrentEchoFormatVersion}."));
        }

        if (engine.SchemaVersions != null)
        {
            foreach (var kvp in engine.SchemaVersions)
            {
                string key = kvp.Key;
                int pkgVer = kvp.Value;
                if (!context.CurrentSchemas.TryGetValue(key, out int curVer))
                {
                    report.HasSchemaDowngrade = true;
                    Escalate(CompatibilityLevel.Warning);
                    report.Diagnostics.Add(new PackageCompatibilityDiagnostic(
                        CompatibilityCategory.AssetSchema,
                        CompatibilityDiagnosticSeverity.Warning,
                        "PKG_SCHEMA_UNKNOWN",
                        $"Package declares unknown asset schema '{key}' v{pkgVer}.",
                        Target: key));
                }
                else if (pkgVer > curVer)
                {
                    report.HasSchemaDowngrade = true;
                    Escalate(CompatibilityLevel.Warning);
                    report.Diagnostics.Add(new PackageCompatibilityDiagnostic(
                        CompatibilityCategory.AssetSchema,
                        CompatibilityDiagnosticSeverity.Warning,
                        "PKG_SCHEMA_NEWER",
                        $"Asset schema '{key}' is newer than this engine (v{pkgVer} > v{curVer}).",
                        Target: key));
                }
                else if (pkgVer < curVer)
                {
                    bool hasMigrator = context.MigrationPipeline?.HasMigratorPath(key, pkgVer, curVer) ?? false;
                    report.Diagnostics.Add(new PackageCompatibilityDiagnostic(
                        CompatibilityCategory.AssetSchema,
                        CompatibilityDiagnosticSeverity.Info,
                        "PKG_SCHEMA_MIGRATE",
                        hasMigrator
                            ? $"Asset schema '{key}' will be migrated automatically (v{pkgVer} -> v{curVer})."
                            : $"Asset schema '{key}' is older (v{pkgVer} < v{curVer}); Echo defaults/[FormerlySerializedAs] will handle compatibility.",
                        Target: key));
                }
            }
        }

        // Check referenced external managed types that are neither bundled in the package nor from a missing UPM package.
        for (int i = 0; i < manifest.ReferencedTypes.Count; i++)
        {
            PackageTypeReference tref = manifest.ReferencedTypes[i];
            if (tref.DefinedInPackage) continue;
            if (!string.IsNullOrEmpty(tref.OwnerUpmPackage) && report.MissingPackages.Contains(tref.OwnerUpmPackage))
                continue; // Already reported as missing UPM package.

            if (!context.TypeExistsLookup(tref.FullName))
            {
                Escalate(CompatibilityLevel.Warning);
                report.Diagnostics.Add(new PackageCompatibilityDiagnostic(
                    CompatibilityCategory.ScriptType,
                    CompatibilityDiagnosticSeverity.Warning,
                    "PKG_TYPE_MISSING",
                    $"Referenced script/component type '{tref.FullName}' is not bundled in this package and was not found in the target project.",
                    Target: tref.FullName));
            }
        }

        return report;
    }

    private static List<PackageImporterRecord> CollectImporterRecords(PackageManifestV2 manifest)
    {
        var byName = new Dictionary<string, PackageImporterRecord>(StringComparer.Ordinal);
        for (int i = 0; i < manifest.ImportersUsed.Count; i++)
        {
            var r = manifest.ImportersUsed[i];
            if (string.IsNullOrWhiteSpace(r.ImporterType)) continue;
            byName[r.ImporterType] = r;
        }

        // Also scan entries in case a hand-crafted or legacy manifest omitted importersUsed.
        for (int i = 0; i < manifest.Entries.Count; i++)
        {
            var e = manifest.Entries[i];
            if (e.IsFolder || string.IsNullOrWhiteSpace(e.ImporterType)) continue;
            if (!byName.TryGetValue(e.ImporterType, out var existing))
            {
                byName[e.ImporterType] = new PackageImporterRecord
                {
                    ImporterType = e.ImporterType,
                    ImporterVersion = e.ImporterVersion > 0 ? e.ImporterVersion : 1
                };
            }
            else if (e.ImporterVersion > existing.ImporterVersion)
            {
                existing.ImporterVersion = e.ImporterVersion;
            }
        }

        var list = new List<PackageImporterRecord>(byName.Values);
        list.Sort((a, b) => string.Compare(a.ImporterType, b.ImporterType, StringComparison.OrdinalIgnoreCase));
        return list;
    }
}
