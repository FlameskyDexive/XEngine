// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;

using XEngine.Echo;
using XEngine.Editor.Importers;
using XEngine.Editor.Projects;

namespace XEngine.Editor.Packaging;

public sealed class PackageMigrationContext
{
    public required PackageManifestV2 Manifest { get; init; }
    public required PackageEntryV2 Entry { get; init; }
    public bool DryRun { get; init; }
    public EngineVersion? SourceEngineVersion { get; init; }
    public EngineVersion TargetEngineVersion { get; init; } = EngineVersion.Current;
}

/// <summary>
/// Pluggable AST-level asset migrator executed on staged Echo documents during package import
/// when a package's schema version is older than the running engine's schema version.
/// </summary>
public interface IPackageAssetMigrator
{
    string Id { get; }
    string SchemaKey { get; }
    int FromVersion { get; }
    int ToVersion { get; }
    bool AppliesTo(PackageEntryV2 entry);
    bool TryMigrate(EchoObject document, PackageMigrationContext ctx, IList<string> diagnostics);
}

public sealed class PackageEntryMigrationResult
{
    public bool Success { get; set; } = true;
    public bool MetaModified { get; set; }
    public bool AssetModified { get; set; }
    public List<string> AppliedMigrators { get; } = new();
    public List<string> Diagnostics { get; } = new();
    public string? Error { get; set; }
}

/// <summary>
/// Runs ordered importer <c>.meta</c> migrations and Echo AST asset migrations on staged files
/// inside <c>Temp/</c> before atomic publication to <c>Assets/</c>. Supports dry-run previews.
/// </summary>
public sealed class PackageMigrationPipeline
{
    private static readonly HashSet<string> s_echoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".prefab", ".scene", ".mat", ".asset", ".controller", ".overridecontroller",
        ".anim", ".motion", ".mask", ".avatar", ".transition", ".transitionlibrary",
        ".timeline", ".pipeline", ".renderer", ".volumeprofile", ".postprofile",
        ".shadergraph", ".vfx", ".nodeplay", ".buildprofile", ".navmesh",
        ".physicmaterial", ".physicmaterial2d", ".spriteatlas", ".preset"
    };

    public static PackageMigrationPipeline Default { get; } = new();

    private readonly List<IPackageAssetMigrator> _migrators = new();

    public void Register(IPackageAssetMigrator migrator)
    {
        ArgumentNullException.ThrowIfNull(migrator);
        if (migrator.ToVersion <= migrator.FromVersion)
            throw new ArgumentException($"Migrator '{migrator.Id}' must strictly advance schema version ({migrator.FromVersion} -> {migrator.ToVersion}).");
        _migrators.Add(migrator);
    }

    public bool HasMigratorPath(string schemaKey, int fromVersion, int toVersion)
    {
        if (fromVersion >= toVersion) return false;
        int cursor = fromVersion;
        while (cursor < toVersion)
        {
            IPackageAssetMigrator? next = FindNextStep(schemaKey, cursor, toVersion, entry: null);
            if (next == null) return false;
            cursor = next.ToVersion;
        }
        return true;
    }

    /// <summary>
    /// Migrates a staged asset and/or its staged <c>.meta</c> file in place (or previews when
    /// <paramref name="dryRun"/> is true, leaving files untouched).
    /// </summary>
    public PackageEntryMigrationResult MigrateStagedEntry(
        string? stagedAssetPath,
        string? stagedMetaPath,
        PackageEntryV2 entry,
        PackageManifestV2 manifest,
        bool dryRun = false,
        Func<string, AssetImporter?>? importerFactory = null,
        IReadOnlyDictionary<string, int>? targetSchemas = null)
    {
        var result = new PackageEntryMigrationResult();
        importerFactory ??= EditorRegistries.CreateImporterByName;
        targetSchemas ??= PackageSchemaRegistry.CurrentSchemas;

        EngineVersion? sourceEngine = null;
        if (EngineVersion.TryParse(manifest.Engine?.ExportedVersion, out var parsedSrc))
            sourceEngine = parsedSrc;

        var ctx = new PackageMigrationContext
        {
            Manifest = manifest,
            Entry = entry,
            DryRun = dryRun,
            SourceEngineVersion = sourceEngine,
        };

        // 1. Importer .meta settings migration (fromVersion < currentImporter.Version)
        if (!entry.IsFolder && !string.IsNullOrEmpty(stagedMetaPath) && File.Exists(stagedMetaPath)
            && !string.IsNullOrWhiteSpace(entry.ImporterType))
        {
            try
            {
                AssetImporter? importer = importerFactory(entry.ImporterType);
                if (importer != null)
                {
                    MetaFileData meta = MetaFile.Read(stagedMetaPath);
                    int fromVersion = meta.ImporterVersion > 0 ? meta.ImporterVersion : entry.ImporterVersion;
                    if (fromVersion < importer.Version)
                    {
                        EchoObject settings = meta.Settings ?? EchoObject.NewCompound();
                        bool changed = importer.MigrateSettings(fromVersion, settings, result.Diagnostics);
                        if (changed)
                        {
                            result.MetaModified = true;
                            result.AppliedMigrators.Add($"Meta:{entry.ImporterType}:v{fromVersion}->v{importer.Version}");
                            if (!dryRun)
                            {
                                meta.Settings = settings;
                                meta.ImporterVersion = importer.Version;
                                MetaFile.Write(stagedMetaPath, meta);
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.Error = $"Meta migration failed for '{entry.Path}': {ex.Message}";
                return result;
            }
        }

        // 2. Echo document AST schema migrations
        if (!entry.IsFolder && !string.IsNullOrEmpty(stagedAssetPath) && File.Exists(stagedAssetPath)
            && s_echoExtensions.Contains(Path.GetExtension(entry.Path))
            && manifest.Engine?.SchemaVersions != null
            && _migrators.Count > 0)
        {
            // Collect all applicable migration steps before parsing the file.
            var stepsToRun = new List<IPackageAssetMigrator>();
            foreach (var kvp in targetSchemas)
            {
                string schemaKey = kvp.Key;
                int targetVer = kvp.Value;
                int pkgVer = manifest.Engine.SchemaVersions.TryGetValue(schemaKey, out int v) ? v : 1;
                if (pkgVer >= targetVer) continue;

                int cursor = pkgVer;
                int guard = 0;
                while (cursor < targetVer && guard++ < 64)
                {
                    IPackageAssetMigrator? step = FindNextStep(schemaKey, cursor, targetVer, entry);
                    if (step == null) break;
                    stepsToRun.Add(step);
                    cursor = step.ToVersion;
                }
            }

            if (stepsToRun.Count > 0)
            {
                try
                {
                    string text = File.ReadAllText(stagedAssetPath);
                    EchoObject doc = EchoObject.ReadFromString(text);
                    bool anyChanged = false;

                    for (int i = 0; i < stepsToRun.Count; i++)
                    {
                        IPackageAssetMigrator step = stepsToRun[i];
                        if (step.TryMigrate(doc, ctx, result.Diagnostics))
                        {
                            anyChanged = true;
                            result.AppliedMigrators.Add($"{step.Id}({step.SchemaKey}:v{step.FromVersion}->v{step.ToVersion})");
                        }
                    }

                    if (anyChanged)
                    {
                        result.AssetModified = true;
                        if (!dryRun)
                            File.WriteAllText(stagedAssetPath, doc.WriteToString());
                    }
                }
                catch (Exception ex)
                {
                    result.Success = false;
                    result.Error = $"Asset migration failed for '{entry.Path}': {ex.Message}";
                    return result;
                }
            }
        }

        return result;
    }

    private IPackageAssetMigrator? FindNextStep(string schemaKey, int fromVersion, int maxVersion, PackageEntryV2? entry)
    {
        IPackageAssetMigrator? best = null;
        for (int i = 0; i < _migrators.Count; i++)
        {
            IPackageAssetMigrator m = _migrators[i];
            if (!string.Equals(m.SchemaKey, schemaKey, StringComparison.Ordinal)) continue;
            if (m.FromVersion != fromVersion || m.ToVersion > maxVersion) continue;
            if (entry != null && !m.AppliesTo(entry)) continue;
            if (best == null || m.ToVersion > best.ToVersion)
                best = m;
        }
        return best;
    }
}
