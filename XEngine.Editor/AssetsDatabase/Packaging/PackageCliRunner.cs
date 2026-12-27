// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;

using XEngine.Async;
using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Scripting;

namespace XEngine.Editor.Packaging;

public sealed class PackageInspectCliRequest
{
    public required string PackagePath { get; init; }
    public string? ProjectPath { get; init; }
    public PackageConflictPolicy ConflictPolicy { get; init; } = PackageConflictPolicy.Safe;
    public string? ImportRootPrefix { get; init; }
    public bool RemapAllGuids { get; init; }
}

public sealed class PackageExportCliRequest
{
    public required string ProjectPath { get; init; }
    public required string OutputPath { get; init; }
    public IReadOnlyList<string> AssetPaths { get; init; } = Array.Empty<string>();
    public bool IncludeDependencies { get; init; } = true;
    public bool IncludeScriptDependencies { get; init; } = true;
    public bool IncludeAllShareableSettings { get; init; }
    public IReadOnlyList<string>? SettingsFiles { get; init; }
    public string? MinEngineVersion { get; init; }
    public string? PackageId { get; init; }
    public string? DisplayName { get; init; }
    public string? PackageVersion { get; init; }
    public string? Author { get; init; }
    public string? Description { get; init; }
}

public sealed class PackageImportCliRequest
{
    public required string ProjectPath { get; init; }
    public required string PackagePath { get; init; }
    public PackageConflictPolicy ConflictPolicy { get; init; } = PackageConflictPolicy.Safe;
    public string? ImportRootPrefix { get; init; }
    public bool RemapAllGuids { get; init; }
    public bool ImportSettings { get; init; }
    public bool SettingsOverwrite { get; init; }
    public bool AllowNewerEngine { get; init; }
    public bool ForceIncompatible { get; init; }
    public bool DryRun { get; init; }
    public bool VerifyChecksums { get; init; } = true;
}

public sealed record PackageDiagnosticView(
    string Category,
    string Severity,
    string Code,
    string Message,
    string? Target,
    string? ActionHint);

public sealed record PackageDependencyView(
    string Name,
    string? ExportedVersion,
    string? VersionRange,
    string? InstalledVersion,
    string Status,
    IReadOnlyList<string> Reasons);

public sealed record PackageInspectEntryView(
    string Path,
    string Guid,
    bool IsFolder,
    string ImporterType,
    int ImporterVersion,
    string MainAssetType,
    long FileSize,
    string DependencyKind,
    string? Status,
    string? Resolution,
    string? TargetPath,
    string? ExistingPath,
    string? BlockReason);

public sealed record PackageSettingsEntryView(
    string Name,
    string FileName,
    string MergeMode,
    long FileSize);

public sealed record PackagePlanCountsView(
    int New,
    int Update,
    int Moved,
    int Collision,
    int Identical,
    int Blocked,
    int Enabled);

public sealed record PackageCompatibilityView(
    string Level,
    bool CanImportSafely,
    bool RequiresDowngradeConsent,
    bool RequiresExplicitForce,
    bool EngineIsDowngrade,
    bool EngineMajorMismatch,
    bool EngineBelowMinimum,
    bool HasImporterDowngrade,
    bool HasSchemaDowngrade,
    IReadOnlyList<string> MissingPackages,
    IReadOnlyList<string> MissingImporters,
    IReadOnlyList<PackageDiagnosticView> Diagnostics);

public sealed record PackageInspectResult(
    bool Success,
    int ExitCode,
    string PackagePath,
    string? ProjectRoot,
    int FormatVersion,
    bool IsLegacyV1,
    string? PackageId,
    string? DisplayName,
    string? PackageVersion,
    string? Author,
    string? Description,
    string ExportDateUtc,
    string ExportedEngineVersion,
    string ExportedDisplayVersion,
    string? MinEngineVersion,
    string CurrentEngineVersion,
    int EntryCount,
    int AssetCount,
    int FolderCount,
    int SettingsCount,
    int PackageDependencyCount,
    PackageCompatibilityView? Compatibility,
    PackagePlanCountsView? PlanCounts,
    IReadOnlyList<PackageDependencyView> PackageDependencies,
    IReadOnlyList<PackageInspectEntryView> Entries,
    IReadOnlyList<PackageSettingsEntryView> ProjectSettings,
    string? Error);

public sealed record PackageExportCliResult(
    bool Success,
    int ExitCode,
    string OutputPath,
    int AssetCount,
    int FolderCount,
    int SettingsCount,
    int PackageDependencyCount,
    long ArchiveBytes,
    IReadOnlyList<string> Warnings,
    string? Error);

public sealed record PackageImportCliResult(
    bool Success,
    int ExitCode,
    string PackagePath,
    string ProjectRoot,
    bool DryRun,
    bool RolledBack,
    string CompatibilityLevel,
    bool RequiresDowngradeConsent,
    bool RequiresExplicitForce,
    PackagePlanCountsView? PlanCounts,
    int ImportedCount,
    int UpdatedCount,
    int MovedCount,
    int CopiedCount,
    int SkippedCount,
    int FailedCount,
    int SettingsAppliedCount,
    bool ScriptRecompileTriggered,
    IReadOnlyList<string> ImportedPaths,
    IReadOnlyList<string> RemovedPaths,
    IReadOnlyList<string> MigratedAssets,
    IReadOnlyList<string> SettingsNotes,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> Errors,
    IReadOnlyList<PackageDiagnosticView> Diagnostics);

/// <summary>
/// Headless CLI and live-editor MCP execution backend for <c>.xenginepackage</c> inspect,
/// export, and import workflows. Exit codes: <c>0</c> = success, <c>2</c> = compatibility
/// or consent gate blocked, <c>1</c> = invalid input / I/O / rollback error.
/// </summary>
public static class PackageCliRunner
{
    public const int ExitSuccess = 0;
    public const int ExitError = 1;
    public const int ExitCompatibilityBlocked = 2;

    public static readonly JsonSerializerOptions CliJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static PackageConflictPolicy ParseConflictPolicy(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return PackageConflictPolicy.Safe;

        return raw.Trim().ToLowerInvariant() switch
        {
            "safe" => PackageConflictPolicy.Safe,
            "overwrite" or "replace" => PackageConflictPolicy.Overwrite,
            "skip" or "skipexisting" or "skip-existing" or "skip_existing" => PackageConflictPolicy.SkipExisting,
            "copy" or "remap" or "importallascopy" or "import-all-as-copy" or "import_all_as_copy" => PackageConflictPolicy.ImportAllAsCopy,
            _ => throw new ArgumentException(
                $"Unknown conflict policy '{raw}'. Expected safe|overwrite|skip|copy.", nameof(raw)),
        };
    }

    public static List<string> ParsePathList(string? raw)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(raw))
            return result;

        string[] parts = raw.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        for (int i = 0; i < parts.Length; i++)
        {
            string item = parts[i].Trim().Trim('"');
            if (!string.IsNullOrEmpty(item))
                result.Add(item);
        }
        return result;
    }

    public static int RunInspectCli(PackageInspectCliRequest request, TextWriter? stdout = null)
    {
        TextWriter output = stdout ?? Console.Out;
        TextWriter originalOut = Console.Out;
        EditorAssetBackend? db = null;
        bool openedProject = false;
        PackageInspectResult result;

        try
        {
            Console.SetOut(Console.Error);
            Project? project = null;
            if (!string.IsNullOrWhiteSpace(request.ProjectPath))
            {
                (project, db) = OpenHeadlessProject(request.ProjectPath);
                openedProject = true;
            }

            result = InspectWithOpenProject(request, project, db);
        }
        catch (Exception ex)
        {
            result = MakeInspectError(request.PackagePath, request.ProjectPath, ExitError, ex.Message);
        }
        finally
        {
            Console.SetOut(originalOut);
            if (openedProject)
            {
                db?.Dispose();
                Project.CloseCurrent();
            }
        }

        output.WriteLine(JsonSerializer.Serialize(result, CliJsonOptions));
        return result.ExitCode;
    }

    public static int RunExportCli(PackageExportCliRequest request, TextWriter? stdout = null)
    {
        TextWriter output = stdout ?? Console.Out;
        TextWriter originalOut = Console.Out;
        EditorAssetBackend? db = null;
        PackageExportCliResult result;

        try
        {
            Console.SetOut(Console.Error);
            var (project, openedDb) = OpenHeadlessProject(request.ProjectPath);
            db = openedDb;
            result = ExportWithOpenProject(project, db, request);
        }
        catch (Exception ex)
        {
            result = new PackageExportCliResult(
                false, ExitError, request.OutputPath, 0, 0, 0, 0, 0, Array.Empty<string>(), ex.Message);
        }
        finally
        {
            Console.SetOut(originalOut);
            db?.Dispose();
            Project.CloseCurrent();
        }

        output.WriteLine(JsonSerializer.Serialize(result, CliJsonOptions));
        return result.ExitCode;
    }

    public static int RunImportCli(PackageImportCliRequest request, TextWriter? stdout = null)
    {
        TextWriter output = stdout ?? Console.Out;
        TextWriter originalOut = Console.Out;
        EditorAssetBackend? db = null;
        PackageImportCliResult result;

        try
        {
            Console.SetOut(Console.Error);
            var (project, openedDb) = OpenHeadlessProject(request.ProjectPath);
            db = openedDb;
            result = ImportWithOpenProject(project, db, request);
        }
        catch (Exception ex)
        {
            result = MakeImportError(request.PackagePath, request.ProjectPath, request.DryRun, ExitError, "Unknown", ex.Message);
        }
        finally
        {
            Console.SetOut(originalOut);
            db?.Dispose();
            Project.CloseCurrent();
        }

        output.WriteLine(JsonSerializer.Serialize(result, CliJsonOptions));
        return result.ExitCode;
    }

    public static PackageInspectResult InspectWithOpenProject(
        PackageInspectCliRequest request,
        Project? project,
        EditorAssetBackend? db)
    {
        if (string.IsNullOrWhiteSpace(request.PackagePath))
            return MakeInspectError("", project?.RootPath, ExitError, "Package path is required.");
        if (!File.Exists(request.PackagePath))
            return MakeInspectError(request.PackagePath, project?.RootPath, ExitError, $"Package file not found: '{request.PackagePath}'.");

        try
        {
            using IPackageArchiveReader archive = PackageArchive.OpenRead(request.PackagePath);
            PackageManifestV2 manifest = archive.Manifest;
            PackageCompatibilityReport compat = PackageCompatibilityAnalyzer.Analyze(manifest, project);

            PackageImportPlan? plan = null;
            if (project != null && db != null)
            {
                var conflictOpts = new PackageConflictAnalysisOptions
                {
                    Policy = request.ConflictPolicy,
                    ImportRootPrefix = request.ImportRootPrefix ?? "",
                    RemapAllGuids = request.RemapAllGuids,
                };
                plan = PackageConflictAnalyzer.Analyze(archive, project, db, compat, conflictOpts);
            }

            var planByPath = new Dictionary<string, PackageImportPlanItem>(StringComparer.OrdinalIgnoreCase);
            if (plan != null)
            {
                for (int i = 0; i < plan.Items.Count; i++)
                    planByPath[plan.Items[i].Entry.Path] = plan.Items[i];
            }

            int assetCount = 0;
            int folderCount = 0;
            var entries = new List<PackageInspectEntryView>(manifest.Entries.Count);
            for (int i = 0; i < manifest.Entries.Count; i++)
            {
                PackageEntryV2 e = manifest.Entries[i];
                if (e.IsFolder) folderCount++;
                else assetCount++;

                planByPath.TryGetValue(e.Path, out PackageImportPlanItem? planItem);
                entries.Add(new PackageInspectEntryView(
                    e.Path,
                    e.Guid,
                    e.IsFolder,
                    e.ImporterType,
                    e.ImporterVersion,
                    e.MainAssetType,
                    e.FileSize,
                    e.DependencyKind.ToString(),
                    planItem?.Status.ToString(),
                    planItem?.Resolution.ToString(),
                    planItem?.TargetPath,
                    planItem?.ExistingPath,
                    planItem?.BlockReason));
            }

            var deps = new List<PackageDependencyView>(compat.PackageDependencyChecks.Count);
            for (int i = 0; i < compat.PackageDependencyChecks.Count; i++)
            {
                PackageDependencyCheckResult d = compat.PackageDependencyChecks[i];
                deps.Add(new PackageDependencyView(
                    d.PackageName, d.ExportedVersion, d.RequiredRange, d.InstalledVersion,
                    d.Status.ToString(), new List<string>(d.Reasons)));
            }

            var settings = new List<PackageSettingsEntryView>(manifest.ProjectSettings.Count);
            for (int i = 0; i < manifest.ProjectSettings.Count; i++)
            {
                PackageSettingsEntry s = manifest.ProjectSettings[i];
                settings.Add(new PackageSettingsEntryView(s.Name, s.FileName, s.MergeMode.ToString(), s.FileSize));
            }

            return new PackageInspectResult(
                Success: true,
                ExitCode: ExitSuccess,
                PackagePath: Path.GetFullPath(request.PackagePath),
                ProjectRoot: project?.RootPath,
                FormatVersion: manifest.FormatVersion,
                IsLegacyV1: manifest.IsLegacyV1,
                PackageId: manifest.PackageId,
                DisplayName: manifest.DisplayName,
                PackageVersion: manifest.PackageVersion,
                Author: manifest.Author,
                Description: manifest.Description,
                ExportDateUtc: manifest.ExportDateUtc,
                ExportedEngineVersion: manifest.Engine.ExportedVersion,
                ExportedDisplayVersion: manifest.Engine.ExportedDisplayVersion,
                MinEngineVersion: manifest.Engine.MinEngineVersion,
                CurrentEngineVersion: compat.CurrentEngineVersion,
                EntryCount: manifest.Entries.Count,
                AssetCount: assetCount,
                FolderCount: folderCount,
                SettingsCount: manifest.ProjectSettings.Count,
                PackageDependencyCount: manifest.PackageDependencies.Count,
                Compatibility: BuildCompatibilityView(compat),
                PlanCounts: plan == null ? null : BuildPlanCountsView(plan),
                PackageDependencies: deps,
                Entries: entries,
                ProjectSettings: settings,
                Error: null);
        }
        catch (PackageFormatTooNewException ex)
        {
            return MakeInspectError(request.PackagePath, project?.RootPath, ExitCompatibilityBlocked, ex.Message);
        }
        catch (Exception ex)
        {
            return MakeInspectError(request.PackagePath, project?.RootPath, ExitError, ex.Message);
        }
    }

    public static PackageExportCliResult ExportWithOpenProject(
        Project project,
        EditorAssetBackend db,
        PackageExportCliRequest request,
        CancellationToken ct = default)
    {
        if (!TryBuildExportInputs(project, request, out List<string> resolvedPaths, out PackageExportOptions exportOpts, out string? error))
        {
            return new PackageExportCliResult(
                false, ExitError, request.OutputPath, 0, 0, 0, 0, 0, Array.Empty<string>(), error);
        }

        PackageExportReport report = PackageExporter.Export(project, db, request.OutputPath, resolvedPaths, exportOpts, ct: ct);
        return ToExportCliResult(report);
    }

    public static async XTask<PackageExportCliResult> ExportWithOpenProjectAsync(
        Project project,
        EditorAssetBackend db,
        PackageExportCliRequest request,
        CancellationToken ct = default)
    {
        if (!TryBuildExportInputs(project, request, out List<string> resolvedPaths, out PackageExportOptions exportOpts, out string? error))
        {
            return new PackageExportCliResult(
                false, ExitError, request.OutputPath, 0, 0, 0, 0, 0, Array.Empty<string>(), error);
        }

        PackageExportReport report = await PackageExporter.ExportAsync(project, db, request.OutputPath, resolvedPaths, exportOpts, ct: ct);
        return ToExportCliResult(report);
    }

    public static PackageImportCliResult ImportWithOpenProject(
        Project project,
        EditorAssetBackend db,
        PackageImportCliRequest request,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.PackagePath))
            return MakeImportError("", project.RootPath, request.DryRun, ExitError, "Unknown", "Package path is required.");
        if (!File.Exists(request.PackagePath))
            return MakeImportError(request.PackagePath, project.RootPath, request.DryRun, ExitError, "Unknown", $"Package file not found: '{request.PackagePath}'.");

        try
        {
            using IPackageArchiveReader archive = PackageArchive.OpenRead(request.PackagePath);
            PackageImportPlan plan = BuildImportPlan(archive, project, db, request);
            PackageImportExecutionOptions execOpts = BuildExecutionOptions(request);
            PackageImportReport report = PackageImportExecutor.Execute(archive, plan, project, db, execOpts, ct);
            return ToImportCliResult(request, project.RootPath, plan, report);
        }
        catch (PackageFormatTooNewException ex)
        {
            return MakeImportError(request.PackagePath, project.RootPath, request.DryRun, ExitCompatibilityBlocked, CompatibilityLevel.Incompatible.ToString(), ex.Message);
        }
        catch (Exception ex)
        {
            return MakeImportError(request.PackagePath, project.RootPath, request.DryRun, ExitError, "Unknown", ex.Message);
        }
    }

    public static async XTask<PackageImportCliResult> ImportWithOpenProjectAsync(
        Project project,
        EditorAssetBackend db,
        PackageImportCliRequest request,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.PackagePath))
            return MakeImportError("", project.RootPath, request.DryRun, ExitError, "Unknown", "Package path is required.");
        if (!File.Exists(request.PackagePath))
            return MakeImportError(request.PackagePath, project.RootPath, request.DryRun, ExitError, "Unknown", $"Package file not found: '{request.PackagePath}'.");

        try
        {
            using IPackageArchiveReader archive = PackageArchive.OpenRead(request.PackagePath);
            PackageImportPlan plan = BuildImportPlan(archive, project, db, request);
            PackageImportExecutionOptions execOpts = BuildExecutionOptions(request);
            PackageImportReport report = await PackageImportExecutor.ExecuteAsync(archive, plan, project, db, execOpts, ct);
            return ToImportCliResult(request, project.RootPath, plan, report);
        }
        catch (PackageFormatTooNewException ex)
        {
            return MakeImportError(request.PackagePath, project.RootPath, request.DryRun, ExitCompatibilityBlocked, CompatibilityLevel.Incompatible.ToString(), ex.Message);
        }
        catch (Exception ex)
        {
            return MakeImportError(request.PackagePath, project.RootPath, request.DryRun, ExitError, "Unknown", ex.Message);
        }
    }

    private static (Project Project, EditorAssetBackend Db) OpenHeadlessProject(string projectPath)
    {
        var project = Project.Open(projectPath, exclusive: true);
        project.SetActive();

        ScriptAssemblyManager.LoadAssemblies(project);
        EditorRegistries.Reinitialize();

        var db = new EditorAssetBackend(project);
        db.Initialize();
        EditorRegistries.OnProjectOpened();
        return (project, db);
    }

    private static bool TryBuildExportInputs(
        Project project,
        PackageExportCliRequest request,
        out List<string> resolvedPaths,
        out PackageExportOptions exportOpts,
        out string? error)
    {
        resolvedPaths = new List<string>();
        exportOpts = new PackageExportOptions();
        error = null;

        if (string.IsNullOrWhiteSpace(request.OutputPath))
        {
            error = "Output package path is required.";
            return false;
        }

        if (request.AssetPaths.Count == 0)
        {
            error = "At least one asset path is required (pass '*' to export all files under Assets/).";
            return false;
        }

        bool exportAll = false;
        for (int i = 0; i < request.AssetPaths.Count; i++)
        {
            string raw = request.AssetPaths[i].Trim().Replace('\\', '/');
            if (raw == "*" || raw == "." || raw.Equals("Assets", StringComparison.OrdinalIgnoreCase) || raw.Equals("Assets/", StringComparison.OrdinalIgnoreCase))
            {
                exportAll = true;
                break;
            }
            if (raw.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
                raw = raw.Substring("Assets/".Length);
            raw = raw.TrimStart('/');
            if (!string.IsNullOrEmpty(raw))
                resolvedPaths.Add(raw);
        }

        if (exportAll)
        {
            resolvedPaths.Clear();
            string assetsRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(project.AssetsPath));
            if (Directory.Exists(assetsRoot))
            {
                string[] allFiles = Directory.GetFiles(assetsRoot, "*", SearchOption.AllDirectories);
                for (int i = 0; i < allFiles.Length; i++)
                {
                    string file = allFiles[i];
                    if (file.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) continue;
                    string rel = Path.GetRelativePath(assetsRoot, file).Replace('\\', '/');
                    resolvedPaths.Add(rel);
                }
            }
        }

        if (resolvedPaths.Count == 0)
        {
            error = "No exportable asset paths matched under Assets/.";
            return false;
        }

        HashSet<string>? settingsSet = null;
        if (request.SettingsFiles != null && request.SettingsFiles.Count > 0)
        {
            settingsSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < request.SettingsFiles.Count; i++)
            {
                string s = request.SettingsFiles[i].Trim();
                if (!string.IsNullOrEmpty(s))
                    settingsSet.Add(s);
            }
        }

        exportOpts = new PackageExportOptions
        {
            PackageId = request.PackageId,
            DisplayName = request.DisplayName,
            PackageVersion = request.PackageVersion,
            Description = request.Description,
            Author = request.Author,
            MinEngineVersion = request.MinEngineVersion,
            IncludeDependencies = request.IncludeDependencies,
            IncludeScriptDependencies = request.IncludeScriptDependencies,
            IncludeAsmDefClosure = request.IncludeScriptDependencies,
            IncludeAllShareableProjectSettings = request.IncludeAllShareableSettings,
            IncludedSettingsFiles = settingsSet,
        };
        return true;
    }

    private static PackageImportPlan BuildImportPlan(
        IPackageArchiveReader archive,
        Project project,
        EditorAssetBackend db,
        PackageImportCliRequest request)
    {
        PackageCompatibilityReport compat = PackageCompatibilityAnalyzer.Analyze(archive.Manifest, project);
        var conflictOpts = new PackageConflictAnalysisOptions
        {
            Policy = request.ConflictPolicy,
            ImportRootPrefix = request.ImportRootPrefix ?? "",
            RemapAllGuids = request.RemapAllGuids,
        };
        PackageImportPlan plan = PackageConflictAnalyzer.Analyze(archive, project, db, compat, conflictOpts);

        for (int i = 0; i < plan.Settings.Count; i++)
        {
            plan.Settings[i].Enabled = request.ImportSettings;
            if (request.SettingsOverwrite)
                plan.Settings[i].MergeMode = PackageSettingsMergeMode.Overwrite;
        }

        return plan;
    }

    private static PackageImportExecutionOptions BuildExecutionOptions(PackageImportCliRequest request) => new()
    {
        DryRun = request.DryRun,
        AllowNewerEngine = request.AllowNewerEngine,
        ForceIncompatible = request.ForceIncompatible,
        VerifyChecksums = request.VerifyChecksums,
    };

    private static PackageExportCliResult ToExportCliResult(PackageExportReport report) => new(
        Success: report.Success,
        ExitCode: report.Success ? ExitSuccess : ExitError,
        OutputPath: report.OutputPath,
        AssetCount: report.AssetCount,
        FolderCount: report.FolderCount,
        SettingsCount: report.SettingsCount,
        PackageDependencyCount: report.PackageDependencyCount,
        ArchiveBytes: report.ArchiveBytes,
        Warnings: new List<string>(report.Warnings),
        Error: report.Error);

    private static PackageImportCliResult ToImportCliResult(
        PackageImportCliRequest request,
        string projectRoot,
        PackageImportPlan plan,
        PackageImportReport report)
    {
        PackageCompatibilityReport compat = plan.Compatibility;
        int exitCode;
        if (report.Success)
        {
            exitCode = ExitSuccess;
        }
        else if ((compat.RequiresExplicitForce && !request.ForceIncompatible)
            || (compat.RequiresDowngradeConsent && !request.AllowNewerEngine))
        {
            exitCode = ExitCompatibilityBlocked;
        }
        else
        {
            exitCode = ExitError;
        }

        return new PackageImportCliResult(
            Success: report.Success,
            ExitCode: exitCode,
            PackagePath: Path.GetFullPath(request.PackagePath),
            ProjectRoot: projectRoot,
            DryRun: report.DryRun,
            RolledBack: report.RolledBack,
            CompatibilityLevel: compat.Level.ToString(),
            RequiresDowngradeConsent: compat.RequiresDowngradeConsent,
            RequiresExplicitForce: compat.RequiresExplicitForce,
            PlanCounts: BuildPlanCountsView(plan),
            ImportedCount: report.ImportedCount,
            UpdatedCount: report.UpdatedCount,
            MovedCount: report.MovedCount,
            CopiedCount: report.CopiedCount,
            SkippedCount: report.SkippedCount,
            FailedCount: report.FailedCount,
            SettingsAppliedCount: report.SettingsAppliedCount,
            ScriptRecompileTriggered: report.ScriptRecompileTriggered,
            ImportedPaths: new List<string>(report.ImportedPaths),
            RemovedPaths: new List<string>(report.RemovedPaths),
            MigratedAssets: new List<string>(report.MigratedAssets),
            SettingsNotes: new List<string>(report.SettingsNotes),
            Warnings: new List<string>(report.Warnings),
            Errors: new List<string>(report.Errors),
            Diagnostics: BuildDiagnosticViews(compat.Diagnostics));
    }

    private static PackageCompatibilityView BuildCompatibilityView(PackageCompatibilityReport compat)
    {
        var missingImporters = new List<string>(compat.MissingImporters.Count);
        foreach (string imp in compat.MissingImporters)
            missingImporters.Add(imp);
        missingImporters.Sort(StringComparer.Ordinal);

        return new PackageCompatibilityView(
            Level: compat.Level.ToString(),
            CanImportSafely: compat.CanImportSafely,
            RequiresDowngradeConsent: compat.RequiresDowngradeConsent,
            RequiresExplicitForce: compat.RequiresExplicitForce,
            EngineIsDowngrade: compat.EngineIsDowngrade,
            EngineMajorMismatch: compat.EngineMajorMismatch,
            EngineBelowMinimum: compat.EngineBelowMinimum,
            HasImporterDowngrade: compat.HasImporterDowngrade,
            HasSchemaDowngrade: compat.HasSchemaDowngrade,
            MissingPackages: new List<string>(compat.MissingPackages),
            MissingImporters: missingImporters,
            Diagnostics: BuildDiagnosticViews(compat.Diagnostics));
    }

    private static List<PackageDiagnosticView> BuildDiagnosticViews(IReadOnlyList<PackageCompatibilityDiagnostic> diagnostics)
    {
        var list = new List<PackageDiagnosticView>(diagnostics.Count);
        for (int i = 0; i < diagnostics.Count; i++)
        {
            PackageCompatibilityDiagnostic d = diagnostics[i];
            list.Add(new PackageDiagnosticView(
                d.Category.ToString(),
                d.Severity.ToString(),
                d.Code,
                d.Message,
                d.Target,
                d.ActionHint));
        }
        return list;
    }

    private static PackagePlanCountsView BuildPlanCountsView(PackageImportPlan plan) => new(
        New: plan.NewCount,
        Update: plan.UpdateCount,
        Moved: plan.MovedCount,
        Collision: plan.CollisionCount,
        Identical: plan.IdenticalCount,
        Blocked: plan.BlockedCount,
        Enabled: plan.EnabledCount);

    private static PackageInspectResult MakeInspectError(string packagePath, string? projectRoot, int exitCode, string error) => new(
        Success: false,
        ExitCode: exitCode,
        PackagePath: packagePath,
        ProjectRoot: projectRoot,
        FormatVersion: 0,
        IsLegacyV1: false,
        PackageId: null,
        DisplayName: null,
        PackageVersion: null,
        Author: null,
        Description: null,
        ExportDateUtc: "",
        ExportedEngineVersion: "",
        ExportedDisplayVersion: "",
        MinEngineVersion: null,
        CurrentEngineVersion: EngineVersion.Current.ToString(),
        EntryCount: 0,
        AssetCount: 0,
        FolderCount: 0,
        SettingsCount: 0,
        PackageDependencyCount: 0,
        Compatibility: null,
        PlanCounts: null,
        PackageDependencies: Array.Empty<PackageDependencyView>(),
        Entries: Array.Empty<PackageInspectEntryView>(),
        ProjectSettings: Array.Empty<PackageSettingsEntryView>(),
        Error: error);

    private static PackageImportCliResult MakeImportError(
        string packagePath,
        string projectRoot,
        bool dryRun,
        int exitCode,
        string compatibilityLevel,
        string error) => new(
        Success: false,
        ExitCode: exitCode,
        PackagePath: packagePath,
        ProjectRoot: projectRoot,
        DryRun: dryRun,
        RolledBack: false,
        CompatibilityLevel: compatibilityLevel,
        RequiresDowngradeConsent: false,
        RequiresExplicitForce: exitCode == ExitCompatibilityBlocked,
        PlanCounts: null,
        ImportedCount: 0,
        UpdatedCount: 0,
        MovedCount: 0,
        CopiedCount: 0,
        SkippedCount: 0,
        FailedCount: 1,
        SettingsAppliedCount: 0,
        ScriptRecompileTriggered: false,
        ImportedPaths: Array.Empty<string>(),
        RemovedPaths: Array.Empty<string>(),
        MigratedAssets: Array.Empty<string>(),
        SettingsNotes: Array.Empty<string>(),
        Warnings: Array.Empty<string>(),
        Errors: new[] { error },
        Diagnostics: Array.Empty<PackageDiagnosticView>());
}
