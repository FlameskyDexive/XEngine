// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

using XEngine.Async;
using XEngine.Editor.Core.Progress;
using XEngine.Editor.Projects;
using XEngine.Editor.Thumbnails;
using XEngine.Runtime;

namespace XEngine.Editor.Packaging;

public sealed class PackageExportOptions
{
    public string? PackageId { get; set; }
    public string? DisplayName { get; set; }
    public string? PackageVersion { get; set; }
    public string? Description { get; set; }
    public string? Author { get; set; }
    public string? MinEngineVersion { get; set; }

    public bool IncludeDependencies { get; set; } = true;
    public bool IncludeScriptDependencies { get; set; } = true;
    public bool IncludeAsmDefClosure { get; set; } = true;
    public bool IncludeFolderMetas { get; set; } = true;
    public bool IncludeThumbnails { get; set; } = true;

    /// <summary>When non-null, exports only these ProjectSettings YAML file names (whitelist filtered).</summary>
    public HashSet<string>? IncludedSettingsFiles { get; set; }

    /// <summary>Convenience flag for exporting all non-blocked ProjectSettings/*.yaml files.</summary>
    public bool IncludeAllShareableProjectSettings { get; set; }
}

public sealed class PackageExportReport
{
    public bool Success { get; set; }
    public bool Cancelled { get; set; }
    public string OutputPath { get; set; } = "";
    public int AssetCount { get; set; }
    public int FolderCount { get; set; }
    public int SettingsCount { get; set; }
    public int PackageDependencyCount { get; set; }
    public long ArchiveBytes { get; set; }
    public List<string> Warnings { get; } = new();
    public string? Error { get; set; }
}

/// <summary>
/// High-level Format v2 <c>.xenginepackage</c> exporter with complete dependency closure,
/// version/schema stamping, atomic archive publishing, and <see cref="XTask"/> +
/// <see cref="EditorProgress"/> async execution.
/// </summary>
public static class PackageExporter
{
    /// <summary>
    /// Exports a pre-collected &amp; user-filtered <see cref="PackageDependencyCollection"/> (or explicit
    /// path set) synchronously into a Format v2 <c>.xenginepackage</c>.
    /// </summary>
    public static PackageExportReport Export(
        Project project,
        EditorAssetBackend db,
        string outputPath,
        IEnumerable<string> selectedRelativePaths,
        PackageExportOptions? options = null,
        PackageDependencyCollection? precomputedCollection = null,
        HashSet<string>? enabledPathsFilter = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(db);
        options ??= new PackageExportOptions();

        var report = new PackageExportReport { OutputPath = outputPath };
        try
        {
            var depOptions = new PackageDependencyOptions
            {
                IncludeDependencies = options.IncludeDependencies,
                IncludeScriptDependencies = options.IncludeScriptDependencies,
                IncludeAsmDefClosure = options.IncludeAsmDefClosure,
                IncludeFolderMetas = options.IncludeFolderMetas,
            };

            PackageDependencyCollection collection = precomputedCollection
                ?? PackageDependencyCollector.Collect(project, db, selectedRelativePaths, depOptions);

            WriteArchiveFromCollection(project, outputPath, collection, options, enabledPathsFilter, report, progress: default, ct);
            report.Success = !report.Cancelled && report.Error == null;
        }
        catch (OperationCanceledException)
        {
            report.Cancelled = true;
            report.Success = false;
        }
        catch (Exception ex)
        {
            report.Success = false;
            report.Error = ex.Message;
        }
        return report;
    }

    /// <summary>
    /// Asynchronous export using <see cref="XTask"/> + <see cref="EditorProgress"/>: performs
    /// dependency collection on the main thread, streams ZIP compression on the thread pool, and
    /// returns on the main thread without stalling the UI.
    /// </summary>
    public static async XTask<PackageExportReport> ExportAsync(
        Project project,
        EditorAssetBackend db,
        string outputPath,
        IEnumerable<string> selectedRelativePaths,
        PackageExportOptions? options = null,
        PackageDependencyCollection? precomputedCollection = null,
        HashSet<string>? enabledPathsFilter = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(db);
        options ??= new PackageExportOptions();

        var report = new PackageExportReport { OutputPath = outputPath };
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var progress = EditorProgress.Start(
            EditorProgressKind.Custom,
            "Exporting XEnginePackage",
            total: 1,
            EditorProgressVisibility.AutoPopup);
        EditorProgress.RegisterCancel(progress, () => linkedCts.Cancel());

        try
        {
            var depOptions = new PackageDependencyOptions
            {
                IncludeDependencies = options.IncludeDependencies,
                IncludeScriptDependencies = options.IncludeScriptDependencies,
                IncludeAsmDefClosure = options.IncludeAsmDefClosure,
                IncludeFolderMetas = options.IncludeFolderMetas,
            };

            // Collect on the main thread (touches EditorAssetBackend).
            PackageDependencyCollection collection = precomputedCollection
                ?? PackageDependencyCollector.Collect(project, db, selectedRelativePaths, depOptions);

            bool hasMainLoop = XTaskLoopHelper.IsInitialized;
            if (hasMainLoop)
                await XTask.SwitchToThreadPool();

            try
            {
                WriteArchiveFromCollection(project, outputPath, collection, options, enabledPathsFilter, report, progress, linkedCts.Token);
                report.Success = !report.Cancelled && report.Error == null;
            }
            finally
            {
                if (hasMainLoop)
                    await XTask.SwitchToMainThread();
            }

            EditorProgress.Finish(progress, report.Success,
                report.Success
                    ? $"Exported {report.AssetCount} assets to {Path.GetFileName(outputPath)}"
                    : (report.Error ?? "Export cancelled"));
        }
        catch (OperationCanceledException)
        {
            report.Cancelled = true;
            report.Success = false;
            EditorProgress.Finish(progress, false, "Export cancelled");
        }
        catch (Exception ex)
        {
            report.Success = false;
            report.Error = ex.Message;
            EditorProgress.Finish(progress, false, ex.Message);
        }

        return report;
    }

    private static void WriteArchiveFromCollection(
        Project project,
        string outputPath,
        PackageDependencyCollection collection,
        PackageExportOptions options,
        HashSet<string>? enabledPathsFilter,
        PackageExportReport report,
        ProgressHandle progress,
        CancellationToken ct)
    {
        // Filter nodes if the UI passed an explicit enabled-paths set.
        var activeNodes = new List<PackageDependencyNode>(collection.Nodes.Count);
        var activeAssetFolderAncestors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (enabledPathsFilter != null)
        {
            for (int i = 0; i < collection.Nodes.Count; i++)
            {
                var n = collection.Nodes[i];
                if (!n.IsFolder && enabledPathsFilter.Contains(n.Path))
                {
                    string? dir = Path.GetDirectoryName(n.Path)?.Replace('\\', '/');
                    while (!string.IsNullOrEmpty(dir))
                    {
                        if (!activeAssetFolderAncestors.Add(dir)) break;
                        dir = Path.GetDirectoryName(dir)?.Replace('\\', '/');
                    }
                }
            }
        }

        for (int i = 0; i < collection.Nodes.Count; i++)
        {
            var n = collection.Nodes[i];
            if (enabledPathsFilter == null
                || enabledPathsFilter.Contains(n.Path)
                || (n.IsFolder && activeAssetFolderAncestors.Contains(n.Path)))
            {
                activeNodes.Add(n);
            }
        }

        var manifest = new PackageManifestV2
        {
            FormatVersion = PackageFormatConstants.CurrentFormatVersion,
            MinReaderFormatVersion = PackageFormatConstants.CurrentFormatVersion,
            PackageId = string.IsNullOrWhiteSpace(options.PackageId) ? null : options.PackageId.Trim(),
            DisplayName = string.IsNullOrWhiteSpace(options.DisplayName) ? Path.GetFileNameWithoutExtension(outputPath) : options.DisplayName.Trim(),
            PackageVersion = string.IsNullOrWhiteSpace(options.PackageVersion) ? "1.0.0" : options.PackageVersion.Trim(),
            Description = string.IsNullOrWhiteSpace(options.Description) ? null : options.Description.Trim(),
            Author = string.IsNullOrWhiteSpace(options.Author) ? null : options.Author.Trim(),
            ExportDateUtc = DateTime.UtcNow.ToString("o"),
            Engine = PackageSchemaRegistry.CreateCurrentEngineInfo(options.MinEngineVersion),
        };

        manifest.PackageDependencies.AddRange(collection.PackageDependencies);
        manifest.ImportersUsed.AddRange(collection.ImportersUsed);
        manifest.ReferencedTypes.AddRange(collection.ReferencedTypes);

        string assetsRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(project.AssetsPath));
        string thumbsRoot = project.ThumbnailsPath;

        List<ExportableSettingsFile> settingsToExport = ResolveSettingsToExport(project.ProjectSettingsPath, options);
        int totalWork = Math.Max(1, activeNodes.Count + settingsToExport.Count);
        if (progress.IsValid)
            EditorProgress.SetTotal(progress, totalWork);

        using (var writer = new PackageArchiveWriterV2(outputPath, manifest))
        {
            int done = 0;
            for (int i = 0; i < activeNodes.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                PackageDependencyNode node = activeNodes[i];
                if (progress.IsValid)
                    EditorProgress.Report(progress, done, node.Path);

                string absPath = Path.Combine(assetsRoot, node.Path.Replace('/', Path.DirectorySeparatorChar));
                if (node.IsFolder ? !Directory.Exists(absPath) : !File.Exists(absPath))
                {
                    report.Warnings.Add($"Skipped missing source path '{node.Path}'.");
                    done++;
                    continue;
                }

                string metaPath = MetaFile.GetMetaPath(absPath);
                string? thumbPath = null;
                if (!node.IsFolder && options.IncludeThumbnails && node.Guid != Guid.Empty)
                {
                    string candidateThumb = ThumbnailGenerator.GetThumbnailPath(node.Guid, thumbsRoot);
                    if (File.Exists(candidateThumb))
                        thumbPath = candidateThumb;
                }

                var entryV2 = new PackageEntryV2
                {
                    Guid = node.Guid != Guid.Empty ? node.Guid.ToString() : "",
                    Path = node.Path,
                    IsFolder = node.IsFolder,
                    IsExplicit = node.IsExplicit,
                    DependencyKind = node.DependencyKind,
                    ImporterType = node.ImporterType,
                    ImporterVersion = node.ImporterVersion,
                    MainAssetType = node.MainAssetType,
                    FileSize = node.FileSize,
                    Labels = node.Labels.Count > 0 ? new List<string>(node.Labels) : null
                };
                entryV2.Dependencies.AddRange(node.Dependencies);
                entryV2.SubAssets.AddRange(node.SubAssets);

                List<(string RelativePath, string ArchiveName, string AbsolutePath)>? companions = null;
                if (!node.IsFolder && node.Companions.Count > 0)
                {
                    companions = new List<(string, string, string)>(node.Companions.Count);
                    for (int c = 0; c < node.Companions.Count; c++)
                        companions.Add((node.Companions[c].RelativePath, node.Companions[c].ArchiveName, node.Companions[c].AbsolutePath));
                }

                writer.AddEntry(entryV2, node.IsFolder ? null : absPath, File.Exists(metaPath) ? metaPath : null, thumbPath, companions);

                if (node.IsFolder) report.FolderCount++;
                else report.AssetCount++;
                done++;
            }

            for (int i = 0; i < settingsToExport.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                ExportableSettingsFile sf = settingsToExport[i];
                if (progress.IsValid)
                    EditorProgress.Report(progress, done, "ProjectSettings/" + sf.FileName);

                writer.AddProjectSettings(sf.Name, sf.FileName, sf.AbsolutePath, sf.DefaultMergeMode);
                report.SettingsCount++;
                done++;
            }

            writer.Complete();
        }

        report.PackageDependencyCount = manifest.PackageDependencies.Count;
        if (File.Exists(outputPath))
            report.ArchiveBytes = new FileInfo(outputPath).Length;

        Debug.Log($"[XEnginePackage] Exported v2 package '{outputPath}': {report.AssetCount} assets, {report.FolderCount} folders, {report.SettingsCount} settings, {report.PackageDependencyCount} UPM deps.");
    }

    private static List<ExportableSettingsFile> ResolveSettingsToExport(string projectSettingsPath, PackageExportOptions options)
    {
        var result = new List<ExportableSettingsFile>();
        if (!options.IncludeAllShareableProjectSettings && (options.IncludedSettingsFiles == null || options.IncludedSettingsFiles.Count == 0))
            return result;

        var available = ProjectSettingsMerger.EnumerateExportableSettings(projectSettingsPath);
        for (int i = 0; i < available.Count; i++)
        {
            var s = available[i];
            if (options.IncludeAllShareableProjectSettings
                || (options.IncludedSettingsFiles != null
                    && (options.IncludedSettingsFiles.Contains(s.FileName) || options.IncludedSettingsFiles.Contains(s.Name))))
            {
                result.Add(s);
            }
        }
        return result;
    }
}
