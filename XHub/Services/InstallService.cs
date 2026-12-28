using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;
using XHub.Infrastructure;
using XHub.Models;
using XHub.Platform;

namespace XHub.Services;

/// <summary>
/// Install commit and uninstall for hub-managed editor payloads (§5):
/// 下载 → SHA-256 校验（DownloadService）→ 临时解压（越界防护）→ 检查布局与能力
/// （--hub-info ≥ minHubProtocol）→ 提交版本目录 → 登记安装。磁盘空间在解压前检查；
/// 安装串行执行（§3.5）。
/// </summary>
public sealed class InstallService
{
    private const string StagingPrefix = ".staging-";

    private static readonly SemaphoreSlim InstallGate = new(1, 1); // serial installs

    private readonly InstallationLibrary _installations;
    private readonly Func<InstallationRecord, bool>? _isInUse;

    /// <summary><paramref name="isInUse"/> lets the caller veto uninstalling a live install.</summary>
    public InstallService(InstallationLibrary installations, Func<InstallationRecord, bool>? isInUse = null)
    {
        _installations = installations;
        _isInUse = isInUse;
    }

    public async Task<(bool Ok, string ErrorKey, string Detail)> InstallAsync(
        ReleaseEntry entry, string packagePath, IProgress<string>? progress, CancellationToken ct,
        Action<long, long>? onExtracted = null, string replacesInstallationId = "")
    {
        await InstallGate.WaitAsync(ct);
        try
        {
            Directory.CreateDirectory(AppPaths.EditorsRoot);

            // Disk space (§5): package + extracted payload + working margin.
            long packageSize = new FileInfo(packagePath).Length;
            DriveInfo drive = new(Path.GetPathRoot(Path.GetFullPath(AppPaths.EditorsRoot))!);
            if (drive.AvailableFreeSpace < packageSize * 3)
                return (false, "install.error.diskSpace", $"{drive.AvailableFreeSpace / (1024L * 1024)} MB free");

            string staging = Path.Combine(AppPaths.EditorsRoot, $"{StagingPrefix}{Guid.NewGuid():N}");
            string commitDir = Path.Combine(AppPaths.EditorsRoot, $"{entry.CanonicalVersion}-{Guid.NewGuid().ToString("N")[..8]}");
            int hubProtocolVersion = 0;
            try
            {
                progress?.Report("extract");
                ExtractSafe(packagePath, staging, ct, onExtracted);

                progress?.Report("layout");
                string editorExe = Path.Combine(staging, entry.EditorPath.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(editorExe))
                    return (false, "install.error.layout", entry.EditorPath);

                progress?.Report("capability");
                HubProtocol.HubInfo? info = HubProtocol.ProbeEditor(editorExe);
                if (info == null)
                    return (false, "install.error.capability", "no --hub-info response");
                if (info.ProtocolVersion < entry.MinHubProtocol)
                    return (false, "install.error.protocolTooOld", $"{info.ProtocolVersion} < {entry.MinHubProtocol}");
                // The capability probe doubles as the hub-protocol stamp for the new record.
                hubProtocolVersion = info.ProtocolVersion;

                progress?.Report("commit");
                await MoveDirectoryAsync(staging, commitDir, TimeSpan.FromSeconds(30), ct);

                InstallationRecord? replaced = FindReplaced(entry, replacesInstallationId);
                string? trash = null;
                if (replaced is { ManagedByHub: true } && Directory.Exists(replaced.Path)
                    && AppPaths.IsUnderEditorsRoot(Path.GetFullPath(replaced.Path)))
                {
                    // Renaming fails as a whole while any of the files is in use, so a running
                    // editor never loses half of its files. The new name marks it for cleanup.
                    trash = GetTrashPath(replaced.Path);
                    try
                    {
                        if (!IsInUse(replaced))
                            StopBuildServers(replaced.Path);
                        await MoveDirectoryAsync(replaced.Path, trash, TimeSpan.FromSeconds(2), ct);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        TryDelete(commitDir);
                        return (false, "uninstall.error.inUse", ex.Message);
                    }
                }

                var record = new InstallationRecord
                {
                    Path = commitDir,
                    EditorExePath = Path.Combine(commitDir, entry.EditorPath.Replace('/', Path.DirectorySeparatorChar)),
                    VersionDisplay = entry.DisplayVersion,
                    CanonicalVersion = entry.CanonicalVersion,
                    Channel = entry.Channel,
                    Architecture = ReleaseFeedService.CurrentRid,
                    Source = "hub",
                    ManagedByHub = true,
                    HubProtocolVersion = hubProtocolVersion,
                };
                if (replaced != null)
                    _installations.Replace(replaced, record);
                else
                    _installations.AddRecord(record);
                if (string.Equals(_installations.DefaultInstallationId, record.Id, StringComparison.Ordinal))
                    _ = CliShimService.RegisterAsync(commitDir);
                HubLog.Info($"Installed {entry.DisplayVersion} → {commitDir}");
                if (trash != null)
                    TryDelete(trash);
                return (true, "", commitDir);
            }
            catch (OperationCanceledException)
            {
                TryDelete(commitDir);
                throw;
            }
            catch (Exception ex)
            {
                TryDelete(commitDir);
                return (false, "install.error.failed", ex.Message);
            }
            finally
            {
                TryDelete(staging);
            }
        }
        finally
        {
            InstallGate.Release();
        }
    }

    /// <summary>
    /// The record a finished install takes over: the one being reinstalled, or a broken one of the
    /// same version — it is useless otherwise, and projects may be pinned to it.
    /// </summary>
    private InstallationRecord? FindReplaced(ReleaseEntry entry, string replacesInstallationId)
    {
        if (_installations.FindById(replacesInstallationId) is { } chosen)
            return chosen;
        foreach (InstallationRecord record in _installations.Installations)
            if (record.IsBroken && record.CanonicalVersion == entry.CanonicalVersion)
                return record;
        return null;
    }

    /// <summary>
    /// True while an editor of this installation runs. Sessions alone do not tell: the editor
    /// restarts itself as a new process after some script changes, and can be opened without XHub.
    /// </summary>
    public bool IsInUse(InstallationRecord record)
    {
        if (_isInUse?.Invoke(record) == true) return true;
        if (record.EditorExePath.Length == 0) return false;
        List<Process> editors = FindProcesses(record.Path, Path.GetFileNameWithoutExtension(record.EditorExePath));
        foreach (Process editor in editors) editor.Dispose();
        return editors.Count > 0;
    }

    /// <summary>
    /// The editor compiles scripts with the SDK it ships. That SDK keeps its compile servers for
    /// several minutes after the editor closed, and they lock the installation folder.
    /// </summary>
    private static void StopBuildServers(string installationPath)
    {
        foreach (Process server in FindProcesses(installationPath, "MSBuild", "VBCSCompiler", "dotnet"))
        {
            using (server)
            {
                try
                {
                    server.Kill();
                    server.WaitForExit(2000);
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { /* already gone */ }
            }
        }
    }

    /// <summary>Running processes with one of these names whose executable lies inside <paramref name="directory"/>.</summary>
    private static List<Process> FindProcesses(string directory, params string[] names)
    {
        string root = Path.GetFullPath(directory) + Path.DirectorySeparatorChar;
        var found = new List<Process>();
        foreach (string name in names)
        {
            foreach (Process process in Process.GetProcessesByName(name))
            {
                string path = "";
                try { path = process.MainModule?.FileName ?? ""; }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { /* exited, or another user's */ }

                if (path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) found.Add(process);
                else process.Dispose();
            }
        }
        return found;
    }

    /// <summary>
    /// Zip extraction with directory-traversal protection (§5 解压目录越界防护): every entry
    /// must resolve inside the target root. <paramref name="onExtracted"/> receives extracted and
    /// total bytes a few times per second.
    /// </summary>
    internal static void ExtractSafe(string packagePath, string targetRoot, CancellationToken ct = default,
        Action<long, long>? onExtracted = null)
    {
        using ZipArchive archive = ZipFile.OpenRead(packagePath);
        string root = Path.GetFullPath(targetRoot) + Path.DirectorySeparatorChar;
        long total = 0, done = 0, nextReport = 0;
        DateTimeOffset now = DateTimeOffset.Now;
        foreach (ZipArchiveEntry entry in archive.Entries)
            total += entry.Length;
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (Environment.TickCount64 >= nextReport)
            {
                onExtracted?.Invoke(done, total);
                nextReport = Environment.TickCount64 + 200;
            }
            string destination = Path.GetFullPath(Path.Combine(targetRoot, entry.FullName));
            if (!destination.StartsWith(root, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(destination, root.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"zip entry escapes target: {entry.FullName}");
            }
            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith(Path.DirectorySeparatorChar))
            {
                Directory.CreateDirectory(destination);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            entry.ExtractToFile(destination, overwrite: true);
            // Zip times carry no time zone. West of the machine that packed the release they lie in
            // the future, and the editor then takes every package script for a new edit.
            if (entry.LastWriteTime > now)
                File.SetLastWriteTimeUtc(destination, now.UtcDateTime);
            done += entry.Length;
        }
        onExtracted?.Invoke(done, total);
    }

    /// <summary>
    /// Deletes half-extracted packages left by an install that was cut off (XHub closed or killed).
    /// Call after the startup probe: a staging folder registered by hand that still runs an editor
    /// is left alone; one that does not stays listed as broken until its version is installed again.
    /// </summary>
    public async Task RemoveStaleStagingAsync()
    {
        await InstallGate.WaitAsync();
        try
        {
            foreach (string editorsRoot in new HashSet<string> { AppPaths.EditorsRoot, AppPaths.DefaultEditorsRoot })
            {
                if (!Directory.Exists(editorsRoot)) continue;
                foreach (string staging in Directory.GetDirectories(editorsRoot, StagingPrefix + "*"))
                {
                    bool usable = false;
                    foreach (InstallationRecord record in _installations.Installations)
                        usable |= !record.IsBroken && GetStagingRoot(record.Path) is { } root && ProjectPath.SamePath(root, staging);
                    if (usable) continue;

                    TryDelete(staging);
                    HubLog.Info($"Removed interrupted install: {staging}");
                }
            }
        }
        catch (Exception ex)
        {
            HubLog.Warning($"Staging cleanup failed: {ex.Message}");
        }
        finally
        {
            InstallGate.Release();
        }
    }

    /// <summary>
    /// The temporary extraction folder that contains <paramref name="path"/>, or null when it is a
    /// normal location. Editors in there are incomplete and get moved away.
    /// </summary>
    internal static string? GetStagingRoot(string path)
    {
        for (string? dir = Path.GetFullPath(path); dir != null; dir = Path.GetDirectoryName(dir))
        {
            if (Path.GetFileName(dir).StartsWith(StagingPrefix, StringComparison.Ordinal) && AppPaths.IsUnderEditorsRoot(dir))
                return dir;
        }
        return null;
    }

    /// <summary>
    /// Uninstalls a hub-managed installation: refuses non-hub records, live sessions, and any
    /// path outside the editors root (§5 安装归属目录校验 / 正在使用版本禁止卸载).
    /// </summary>
    public (bool Ok, string ErrorKey) Uninstall(InstallationRecord record)
    {
        if (!record.ManagedByHub)
            return (false, "uninstall.error.notHubManaged");
        if (IsInUse(record))
            return (false, "uninstall.error.inUse");

        string fullPath = Path.GetFullPath(record.Path);
        if (!AppPaths.IsUnderEditorsRoot(fullPath))
            return (false, "uninstall.error.outsideRoot");

        // Renamed first: a locked file then fails the uninstall as a whole instead of leaving half
        // an engine behind.
        string trash = GetTrashPath(fullPath);
        try
        {
            StopBuildServers(fullPath);
            if (Directory.Exists(fullPath))
                Directory.Move(fullPath, trash);
        }
        catch (Exception ex)
        {
            HubLog.Error("Uninstall failed.", ex);
            return (false, "uninstall.error.deleteFailed");
        }
        TryDelete(trash);
        _installations.Remove(record.Id);
        HubLog.Info($"Uninstalled {record.VersionDisplay} ({record.Path})");
        return (true, "");
    }

    /// <summary>A name next to the installation that <see cref="RemoveStaleStagingAsync"/> cleans up if deleting it fails.</summary>
    private static string GetTrashPath(string installationPath) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(installationPath))!, $"{StagingPrefix}{Guid.NewGuid():N}");

    /// <summary>
    /// Renames a folder. Windows refuses while anything holds a file inside it, and a virus scanner
    /// or the indexer does so for a while after extraction, so keep trying until the timeout.
    /// </summary>
    private static async Task MoveDirectoryAsync(string source, string target, TimeSpan timeout, CancellationToken ct)
    {
        long deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        while (true)
        {
            try
            {
                Directory.Move(source, target);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && Environment.TickCount64 < deadline)
            {
                await Task.Delay(250, ct);
            }
        }
    }

    private static void TryDelete(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
        catch { /* best effort */ }
    }
}
