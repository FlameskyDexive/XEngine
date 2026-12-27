// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

using XEngine.Async;
using XEngine.Editor.Core.Progress;
using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Scripting;
using XEngine.Runtime;

namespace XEngine.Editor.Packaging;

public sealed class PackageImportExecutionOptions
{
    public bool DryRun { get; set; }
    public bool AllowNewerEngine { get; set; }
    public bool ForceIncompatible { get; set; }
    public bool VerifyChecksums { get; set; } = true;
    public bool RecompileScriptsBeforeDependentImport { get; set; } = true;
    public PackageMigrationPipeline? MigrationPipeline { get; set; }

    /// <summary>Test hook: throws an IOException after committing N entries to verify atomic rollback.</summary>
    internal int? SimulateCommitFailureAfterCount { get; set; }
}

public sealed class PackageImportReport
{
    public bool Success { get; set; }
    public bool Cancelled { get; set; }
    public bool RolledBack { get; set; }
    public bool DryRun { get; set; }

    public int ImportedCount { get; set; }
    public int UpdatedCount { get; set; }
    public int MovedCount { get; set; }
    public int CopiedCount { get; set; }
    public int SkippedCount { get; set; }
    public int FailedCount { get; set; }
    public int SettingsAppliedCount { get; set; }
    public bool ScriptRecompileTriggered { get; set; }

    public List<string> ImportedPaths { get; } = new();
    public List<string> RemovedPaths { get; } = new();
    public List<string> MigratedAssets { get; } = new();
    public List<string> SettingsNotes { get; } = new();
    public List<string> Warnings { get; } = new();
    public List<string> Errors { get; } = new();
}

/// <summary>
/// Transactional <c>.xenginepackage</c> import executor:
/// (1) Extracts &amp; SHA-256 verifies into <c>Temp/PackageImport/&lt;id&gt;</c>,
/// (2) Runs Meta &amp; Echo AST migrations + optional GUID remapping in stage,
/// (3) Suspends <see cref="AssetWatcher"/>, backs up overwritten/moved targets, and atomically publishes
/// (rolling back cleanly on any failure),
/// (4) Triggers two-phase script compilation before importing dependent assets when scripts are included,
/// (5) Incrementally refreshes affected paths in <see cref="EditorAssetBackend"/> and reloads
/// <see cref="EditorRegistries"/> settings.
/// </summary>
public static class PackageImportExecutor
{
    private sealed class StagedItem
    {
        public required PackageImportPlanItem PlanItem { get; init; }
        public string? StagedAssetPath { get; set; }
        public string? StagedMetaPath { get; set; }
        public List<(string RelativeTargetPath, string StagedPath)> StagedCompanions { get; } = new();
    }

    private sealed class CommitJournal
    {
        private readonly string _backupRoot;
        private readonly List<(string DestinationPath, string? BackupPath, bool WasDirectory)> _ops = new();
        private int _backupIndex;

        public CommitJournal(string backupRoot)
        {
            _backupRoot = backupRoot;
            Directory.CreateDirectory(_backupRoot);
        }

        public void BackupAndWriteFile(string destinationPath, string sourceStagedPath)
        {
            string? dir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            string? backupPath = BackupIfExists(destinationPath);
            _ops.Add((destinationPath, backupPath, false));
            File.Copy(sourceStagedPath, destinationPath, overwrite: true);
        }

        public void BackupAndDeleteFile(string targetPath)
        {
            if (!File.Exists(targetPath)) return;
            string? backupPath = BackupIfExists(targetPath);
            _ops.Add((targetPath, backupPath, false));
            File.Delete(targetPath);
        }

        public void EnsureDirectory(string directoryPath)
        {
            if (Directory.Exists(directoryPath)) return;
            Directory.CreateDirectory(directoryPath);
            _ops.Add((directoryPath, null, true));
        }

        public void BackupFileBeforeModify(string targetPath)
        {
            string? backupPath = BackupIfExists(targetPath);
            _ops.Add((targetPath, backupPath, false));
        }

        private string? BackupIfExists(string targetPath)
        {
            if (!File.Exists(targetPath)) return null;
            string backupPath = Path.Combine(_backupRoot, $"b{_backupIndex++}.bak");
            File.Copy(targetPath, backupPath, overwrite: true);
            return backupPath;
        }

        public void Rollback()
        {
            for (int i = _ops.Count - 1; i >= 0; i--)
            {
                var (dest, backup, wasDir) = _ops[i];
                try
                {
                    if (wasDir)
                    {
                        if (Directory.Exists(dest) && Directory.GetFileSystemEntries(dest).Length == 0)
                            Directory.Delete(dest);
                    }
                    else if (backup != null && File.Exists(backup))
                    {
                        string? dir = Path.GetDirectoryName(dest);
                        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                        File.Copy(backup, dest, overwrite: true);
                    }
                    else if (File.Exists(dest))
                    {
                        File.Delete(dest);
                    }
                }
                catch { /* best-effort rollback */ }
            }
        }
    }

    public static PackageImportReport Execute(
        IPackageArchiveReader archive,
        PackageImportPlan plan,
        Project project,
        EditorAssetBackend db,
        PackageImportExecutionOptions? options = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(archive);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(db);
        options ??= new PackageImportExecutionOptions();

        var report = new PackageImportReport { DryRun = options.DryRun };
        if (!CheckCompatibilityGates(plan, options, report))
            return report;

        string txRoot = Path.Combine(project.TempPath, "PackageImport", Guid.NewGuid().ToString("N"));
        string stageRoot = Path.Combine(txRoot, "stage");
        string backupRoot = Path.Combine(txRoot, "backup");

        try
        {
            Directory.CreateDirectory(stageRoot);

            // 1-2. Stage, verify checksums, migrate, and remap GUIDs.
            List<StagedItem> staged = StageAndTransform(archive, plan, db, stageRoot, options, report, progress: default, ct);
            if (!report.Success && report.Errors.Count > 0)
                return report;

            if (options.DryRun)
            {
                report.Success = true;
                return report;
            }

            // 3. Atomic commit with AssetWatcher suppressed.
            bool committed = CommitStagedItems(archive, plan, project, staged, backupRoot, options, report, ct);
            if (!committed)
                return report;

            // 4. Refresh AssetDatabase (scripts first if present) & reload ProjectSettings.
            bool hasScripts = ContainsScriptPaths(report.ImportedPaths);
            if (hasScripts && options.RecompileScriptsBeforeDependentImport)
            {
                PartitionScriptAndDependentPaths(report.ImportedPaths, out var scriptPaths, out var otherPaths);
                if (scriptPaths.Count > 0)
                {
                    var (_, scriptFailed) = db.RefreshTargetedPaths(scriptPaths, report.RemovedPaths, default, ct);
                    report.Errors.AddRange(scriptFailed);
                    report.FailedCount += scriptFailed.Count;
                    ScriptAssemblyManager.RequestRecompile();
                    report.ScriptRecompileTriggered = true;
                }
                if (otherPaths.Count > 0)
                {
                    var (_, otherFailed) = db.RefreshTargetedPaths(otherPaths, null, default, ct);
                    report.Errors.AddRange(otherFailed);
                    report.FailedCount += otherFailed.Count;
                }
            }
            else if (report.ImportedPaths.Count > 0 || report.RemovedPaths.Count > 0)
            {
                var (_, failed) = db.RefreshTargetedPaths(report.ImportedPaths, report.RemovedPaths, default, ct);
                report.Errors.AddRange(failed);
                report.FailedCount += failed.Count;
            }

            if (report.SettingsAppliedCount > 0)
                EditorRegistries.ReloadSettings();

            report.Success = report.Errors.Count == 0 && !report.RolledBack;
        }
        catch (OperationCanceledException)
        {
            report.Cancelled = true;
            report.Success = false;
        }
        catch (Exception ex)
        {
            report.Errors.Add(ex.Message);
            report.FailedCount++;
            report.Success = false;
        }
        finally
        {
            TryDeleteDirectory(txRoot);
        }

        return report;
    }

    public static async XTask<PackageImportReport> ExecuteAsync(
        IPackageArchiveReader archive,
        PackageImportPlan plan,
        Project project,
        EditorAssetBackend db,
        PackageImportExecutionOptions? options = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(archive);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(db);
        options ??= new PackageImportExecutionOptions();

        var report = new PackageImportReport { DryRun = options.DryRun };
        if (!CheckCompatibilityGates(plan, options, report))
            return report;

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var progress = EditorProgress.Start(
            EditorProgressKind.Import,
            "Importing XEnginePackage",
            total: Math.Max(1, plan.EnabledCount),
            EditorProgressVisibility.AutoPopup);
        EditorProgress.RegisterCancel(progress, () => linkedCts.Cancel());

        string txRoot = Path.Combine(project.TempPath, "PackageImport", Guid.NewGuid().ToString("N"));
        string stageRoot = Path.Combine(txRoot, "stage");
        string backupRoot = Path.Combine(txRoot, "backup");

        try
        {
            Directory.CreateDirectory(stageRoot);

            // Prepare GUID remap table on main thread (reads EditorAssetBackend).
            PackageGuidRemapTable remapTable = PackageGuidRemapper.BuildRemapTable(plan, db);
            bool hasMainLoop = XTaskLoopHelper.IsInitialized;

            List<StagedItem> staged;
            if (hasMainLoop)
                await XTask.SwitchToThreadPool();

            try
            {
                staged = StageAndTransform(archive, plan, db, stageRoot, options, report, progress, linkedCts.Token, remapTable);
            }
            finally
            {
                if (hasMainLoop)
                    await XTask.SwitchToMainThread();
            }

            if (report.Errors.Count > 0)
            {
                EditorProgress.Finish(progress, false, report.Errors[0]);
                return report;
            }

            if (options.DryRun)
            {
                report.Success = true;
                EditorProgress.Finish(progress, true, "Dry-run complete");
                return report;
            }

            bool committed = CommitStagedItems(archive, plan, project, staged, backupRoot, options, report, linkedCts.Token);
            if (!committed)
            {
                EditorProgress.Finish(progress, false, report.Errors.Count > 0 ? report.Errors[0] : "Import rolled back");
                return report;
            }

            // Two-phase script compile & incremental frame-sliced import.
            bool hasScripts = ContainsScriptPaths(report.ImportedPaths);
            if (hasScripts && options.RecompileScriptsBeforeDependentImport)
            {
                PartitionScriptAndDependentPaths(report.ImportedPaths, out var scriptPaths, out var otherPaths);
                if (scriptPaths.Count > 0)
                {
                    var (_, scriptFailed) = await db.RefreshTargetedPathsAsync(scriptPaths, report.RemovedPaths, progress, linkedCts.Token);
                    report.Errors.AddRange(scriptFailed);
                    report.FailedCount += scriptFailed.Count;

                    ScriptAssemblyManager.RequestRecompile();
                    report.ScriptRecompileTriggered = true;

                    // In live editor mode, wait for compilation & reload before importing dependent prefabs/scenes.
                    if (hasMainLoop)
                    {
                        EditorProgress.SetDetail(progress, "Waiting for script compilation...");
                        long waitStart = Environment.TickCount64;
                        // Give ScriptAssemblyManager debounce window a couple frames to kick off compile.
                        while (Environment.TickCount64 - waitStart < 1500 && !ScriptAssemblyManager.IsCompiling && !ScriptAssemblyManager.IsReloadPending)
                            await XTask.NextFrame(cancellationToken: linkedCts.Token);

                        long compileDeadline = Environment.TickCount64 + 120_000;
                        while ((ScriptAssemblyManager.IsCompiling || ScriptAssemblyManager.IsReloadPending)
                            && Environment.TickCount64 < compileDeadline)
                        {
                            await XTask.NextFrame(cancellationToken: linkedCts.Token);
                        }
                    }
                }

                if (otherPaths.Count > 0)
                {
                    var (_, otherFailed) = await db.RefreshTargetedPathsAsync(otherPaths, null, progress, linkedCts.Token);
                    report.Errors.AddRange(otherFailed);
                    report.FailedCount += otherFailed.Count;
                }
            }
            else if (report.ImportedPaths.Count > 0 || report.RemovedPaths.Count > 0)
            {
                var (_, failed) = await db.RefreshTargetedPathsAsync(report.ImportedPaths, report.RemovedPaths, progress, linkedCts.Token);
                report.Errors.AddRange(failed);
                report.FailedCount += failed.Count;
            }

            if (report.SettingsAppliedCount > 0)
                EditorRegistries.ReloadSettings();

            report.Success = report.Errors.Count == 0 && !report.RolledBack;
            EditorProgress.Finish(progress, report.Success,
                report.Success
                    ? $"Imported {report.ImportedCount + report.UpdatedCount + report.MovedCount + report.CopiedCount} assets"
                    : (report.Errors.Count > 0 ? report.Errors[0] : "Import completed with errors"));
        }
        catch (OperationCanceledException)
        {
            report.Cancelled = true;
            report.Success = false;
            EditorProgress.Finish(progress, false, "Import cancelled");
        }
        catch (Exception ex)
        {
            report.Errors.Add(ex.Message);
            report.FailedCount++;
            report.Success = false;
            EditorProgress.Finish(progress, false, ex.Message);
        }
        finally
        {
            TryDeleteDirectory(txRoot);
        }

        return report;
    }

    private static bool CheckCompatibilityGates(
        PackageImportPlan plan,
        PackageImportExecutionOptions options,
        PackageImportReport report)
    {
        if (plan.Compatibility.RequiresExplicitForce && !options.ForceIncompatible)
        {
            report.Errors.Add("Package is incompatible with this engine version/format. Enable ForceIncompatible to override.");
            report.Success = false;
            return false;
        }

        if (plan.Compatibility.RequiresDowngradeConsent && !options.AllowNewerEngine && !options.ForceIncompatible)
        {
            report.Errors.Add("Package was authored with a newer engine/importer/schema version. Enable AllowNewerEngine to proceed.");
            report.Success = false;
            return false;
        }

        return true;
    }

    private static List<StagedItem> StageAndTransform(
        IPackageArchiveReader archive,
        PackageImportPlan plan,
        EditorAssetBackend db,
        string stageRoot,
        PackageImportExecutionOptions options,
        PackageImportReport report,
        ProgressHandle progress,
        CancellationToken ct,
        PackageGuidRemapTable? prebuiltRemapTable = null)
    {
        PackageMigrationPipeline migrationPipeline = options.MigrationPipeline ?? PackageMigrationPipeline.Default;
        PackageGuidRemapTable remapTable = prebuiltRemapTable ?? PackageGuidRemapper.BuildRemapTable(plan, db);

        var stagedList = new List<StagedItem>();
        int totalEnabled = Math.Max(1, plan.EnabledCount);
        if (progress.IsValid)
            EditorProgress.SetTotal(progress, totalEnabled);
        int processed = 0;

        for (int i = 0; i < plan.Items.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            PackageImportPlanItem item = plan.Items[i];
            if (!item.Enabled || item.Resolution == PackageConflictResolution.Skip || item.Status == PackageImportStatus.Blocked)
            {
                report.SkippedCount++;
                continue;
            }

            if (progress.IsValid)
                EditorProgress.Report(progress, processed, "Staging " + item.TargetPath);

            if (options.VerifyChecksums && !archive.VerifyEntryChecksums(item.Entry, out string? hashErr))
            {
                report.Errors.Add(hashErr ?? $"Checksum verification failed for '{item.Entry.Path}'.");
                report.FailedCount++;
                return stagedList;
            }

            string itemStageDir = Path.Combine(stageRoot, $"item_{i}");
            Directory.CreateDirectory(itemStageDir);

            var staged = new StagedItem { PlanItem = item };

            // Extract main asset
            if (!item.Entry.IsFolder)
            {
                if (!archive.TryOpenAssetStream(item.Entry, out Stream? assetStream) || assetStream == null)
                {
                    report.Errors.Add($"Missing asset payload in package: '{item.Entry.Path}'.");
                    report.FailedCount++;
                    return stagedList;
                }
                string stagedAsset = Path.Combine(itemStageDir, "asset");
                using (assetStream)
                using (var dst = File.Create(stagedAsset))
                    assetStream.CopyTo(dst);
                staged.StagedAssetPath = stagedAsset;
            }

            // Extract .meta unless keeping local .meta
            bool keepLocalMeta = item.Resolution is PackageConflictResolution.OverwriteAssetKeepLocalMeta
                or PackageConflictResolution.UpdateInPlaceKeepLocalMeta;

            if (!keepLocalMeta && item.Entry.HasMeta && archive.TryOpenMetaStream(item.Entry, out Stream? metaStream) && metaStream != null)
            {
                string stagedMeta = Path.Combine(itemStageDir, "asset.meta");
                using (metaStream)
                using (var dst = File.Create(stagedMeta))
                    metaStream.CopyTo(dst);
                staged.StagedMetaPath = stagedMeta;
            }

            // Extract companions
            if (!item.Entry.IsFolder && item.Entry.Companions.Count > 0)
            {
                string targetDir = Path.GetDirectoryName(item.TargetPath)?.Replace('\\', '/') ?? "";
                for (int c = 0; c < item.Entry.Companions.Count; c++)
                {
                    var comp = item.Entry.Companions[c];
                    if (!archive.TryOpenCompanionStream(item.Entry, comp, out Stream? compStream) || compStream == null)
                    {
                        report.Warnings.Add($"Missing companion '{comp.RelativePath}' for '{item.Entry.Path}'.");
                        continue;
                    }
                    string compRelTarget = targetDir.Length == 0 ? comp.ArchiveName : targetDir + "/" + comp.ArchiveName;
                    if (!PackagePathSafety.TryNormalizeAssetPath(compRelTarget, out string safeCompRel, out _))
                        continue;

                    string stagedComp = Path.Combine(itemStageDir, $"comp_{c}");
                    using (compStream)
                    using (var dst = File.Create(stagedComp))
                        compStream.CopyTo(dst);
                    staged.StagedCompanions.Add((safeCompRel, stagedComp));
                }
            }

            // Run meta + Echo AST migrations in stage
            var migResult = migrationPipeline.MigrateStagedEntry(
                staged.StagedAssetPath,
                staged.StagedMetaPath,
                item.Entry,
                plan.Manifest,
                dryRun: options.DryRun);

            if (!migResult.Success)
            {
                report.Errors.Add(migResult.Error ?? $"Migration failed for '{item.Entry.Path}'.");
                report.FailedCount++;
                return stagedList;
            }
            if (migResult.MetaModified || migResult.AssetModified)
                report.MigratedAssets.Add($"{item.TargetPath}: {string.Join(", ", migResult.AppliedMigrators)}");

            // Run GUID remapping in stage (for ImportAsCopy / OverwriteKeepTargetGuid)
            if (!remapTable.IsEmpty && !options.DryRun)
            {
                if (staged.StagedMetaPath != null)
                    PackageGuidRemapper.RewriteStagedMeta(staged.StagedMetaPath, remapTable);
                if (staged.StagedAssetPath != null)
                    PackageGuidRemapper.RewriteStagedEchoAsset(staged.StagedAssetPath, item.Entry.Path, remapTable);
            }

            stagedList.Add(staged);
            processed++;
        }

        return stagedList;
    }

    private static bool CommitStagedItems(
        IPackageArchiveReader archive,
        PackageImportPlan plan,
        Project project,
        List<StagedItem> stagedItems,
        string backupRoot,
        PackageImportExecutionOptions options,
        PackageImportReport report,
        CancellationToken ct)
    {
        string assetsRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(project.AssetsPath));
        string settingsRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(project.ProjectSettingsPath));
        var journal = new CommitJournal(backupRoot);

        using var watcherScope = EditorAssetBackend.Instance?.BeginBulkExternalWriteScope();
        try
        {
            int committedCount = 0;
            for (int i = 0; i < stagedItems.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (options.SimulateCommitFailureAfterCount is { } failAfter && committedCount >= failAfter)
                    throw new IOException("Simulated mid-commit I/O failure for rollback verification.");

                StagedItem staged = stagedItems[i];
                PackageImportPlanItem item = staged.PlanItem;

                if (!PackagePathSafety.TryResolveSafeChildPath(assetsRoot, item.TargetPath, out string destAbs, out string? safeErr))
                    throw new IOException($"Refused unsafe destination path '{item.TargetPath}': {safeErr}");

                // Handle MoveToPackagePath: remove old source + old meta so no duplicate GUID exists!
                if (item.Status == PackageImportStatus.Moved
                    && item.Resolution == PackageConflictResolution.MoveToPackagePath
                    && !string.IsNullOrEmpty(item.ExistingPath)
                    && !item.ExistingPath.Equals(item.TargetPath, StringComparison.OrdinalIgnoreCase))
                {
                    if (PackagePathSafety.TryResolveSafeChildPath(assetsRoot, item.ExistingPath, out string oldAbs, out _))
                    {
                        journal.BackupAndDeleteFile(oldAbs);
                        journal.BackupAndDeleteFile(MetaFile.GetMetaPath(oldAbs));
                        report.RemovedPaths.Add(item.ExistingPath);
                    }
                }

                if (item.Entry.IsFolder)
                {
                    journal.EnsureDirectory(destAbs);
                    if (staged.StagedMetaPath != null)
                        journal.BackupAndWriteFile(MetaFile.GetMetaPath(destAbs), staged.StagedMetaPath);
                }
                else
                {
                    if (staged.StagedAssetPath != null)
                        journal.BackupAndWriteFile(destAbs, staged.StagedAssetPath);

                    if (staged.StagedMetaPath != null)
                        journal.BackupAndWriteFile(MetaFile.GetMetaPath(destAbs), staged.StagedMetaPath);

                    for (int c = 0; c < staged.StagedCompanions.Count; c++)
                    {
                        var (compRel, compStage) = staged.StagedCompanions[c];
                        if (!PackagePathSafety.TryResolveSafeChildPath(assetsRoot, compRel, out string compDestAbs, out _))
                            continue;
                        journal.BackupAndWriteFile(compDestAbs, compStage);
                    }
                }

                report.ImportedPaths.Add(item.TargetPath);
                switch (item.Resolution)
                {
                    case PackageConflictResolution.ImportAsCopy:
                        report.CopiedCount++;
                        break;
                    case PackageConflictResolution.MoveToPackagePath:
                        report.MovedCount++;
                        break;
                    default:
                        if (item.Status == PackageImportStatus.New) report.ImportedCount++;
                        else report.UpdatedCount++;
                        break;
                }

                committedCount++;
            }

            // Apply selected ProjectSettings
            for (int i = 0; i < plan.Settings.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                PackageSettingsImportChoice choice = plan.Settings[i];
                if (!choice.Enabled) continue;
                if (!PackagePathSafety.TryNormalizeSettingsFileName(choice.Settings.FileName, out string safeFile, out _))
                    continue;
                if (ProjectSettingsMerger.IsBlockedSettingsFile(safeFile))
                    continue;

                if (!archive.TryOpenSettingsStream(choice.Settings, out Stream? s) || s == null)
                {
                    report.Warnings.Add($"Missing settings payload '{safeFile}'.");
                    continue;
                }

                string destSettings = Path.Combine(settingsRoot, safeFile);
                journal.BackupFileBeforeModify(destSettings);
                using (s)
                    ProjectSettingsMerger.ApplySettingsFile(destSettings, s, choice.MergeMode, report.SettingsNotes);
                report.SettingsAppliedCount++;
            }

            return true;
        }
        catch (OperationCanceledException)
        {
            journal.Rollback();
            report.RolledBack = true;
            report.Cancelled = true;
            report.Success = false;
            return false;
        }
        catch (Exception ex)
        {
            journal.Rollback();
            report.RolledBack = true;
            report.Errors.Add($"Commit failed and rolled back: {ex.Message}");
            report.FailedCount++;
            report.Success = false;
            return false;
        }
    }

    private static bool ContainsScriptPaths(List<string> paths)
    {
        for (int i = 0; i < paths.Count; i++)
            if (IsScriptOrAssemblyPath(paths[i]))
                return true;
        return false;
    }

    private static bool IsScriptOrAssemblyPath(string path)
    {
        string ext = Path.GetExtension(path);
        return ext.Equals(".cs", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".asmdef", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".dll", StringComparison.OrdinalIgnoreCase);
    }

    private static void PartitionScriptAndDependentPaths(List<string> allPaths, out List<string> scriptPaths, out List<string> otherPaths)
    {
        scriptPaths = new List<string>();
        otherPaths = new List<string>();
        for (int i = 0; i < allPaths.Count; i++)
        {
            if (IsScriptOrAssemblyPath(allPaths[i]))
                scriptPaths.Add(allPaths[i]);
            else
                otherPaths.Add(allPaths[i]);
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch { /* best effort cleanup */ }
    }
}
