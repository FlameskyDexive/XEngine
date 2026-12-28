using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using XHub.Infrastructure;
using XHub.Models;

namespace XHub.Services;

/// <summary>
/// Facade tying the release feed, the download queue and install/uninstall together (§5).
/// Completed downloads automatically flow into a serial install; failures keep the operation
/// on the downloads page with its error and a retry affordance. Work the last run left
/// unfinished continues through <see cref="ResumeUnfinishedAsync"/>.
/// </summary>
public sealed class EditorInstaller
{
    public ReleaseFeedService Feed { get; }
    public DownloadService Downloads { get; }
    public InstallationLibrary Installations { get; }
    public InstallService Installer { get; }

    private readonly SynchronizationContext? _ui = SynchronizationContext.Current;

    public event Action<OperationProgress>? OperationProgress;

    public EditorInstaller(InstallationLibrary installations, Func<InstallationRecord, bool>? isInUse = null,
        ReleaseFeedService? feed = null, DownloadService? downloads = null)
    {
        Installations = installations;
        Feed = feed ?? new ReleaseFeedService();
        Downloads = downloads ?? new DownloadService();
        Installer = new InstallService(installations, isInUse);
        Downloads.Progress += OnDownloadProgress;
    }

    private void OnDownloadProgress(OperationProgress progress)
    {
        OperationProgress?.Invoke(progress);
        if (progress.State != OperationState.Completed) return;

        DownloadOperation? op = FindOperation(progress.Id);
        if (op == null) return;

        // Extracting takes much longer than it looks: show it as "installing", never as finished.
        CancellationToken ct = Downloads.MarkInstalling(op.Id);
        // Install runs on the background queue; UI updates flow through Installations.Changed.
        _ = Task.Run(() => InstallDownloadedAsync(op, ct));
    }

    private async Task InstallDownloadedAsync(DownloadOperation op, CancellationToken ct)
    {
        try
        {
            ReleaseEntry? entry = Feed.Find(op.CanonicalVersion);
            if (entry == null)
            {
                // A resumed install can get here before the release list has been loaded.
                await Feed.GetEntriesAsync(forceRefresh: false, ct);
                entry = Feed.Find(op.CanonicalVersion);
            }
            if (entry == null)
            {
                FailInstall(op, "install.error.noManifest", op.CanonicalVersion);
                return;
            }

            var report = new Progress<string>(stage => HubLog.Info($"[install {op.DisplayVersion}] {stage}"));
            var (ok, errorKey, detail) = await Installer.InstallAsync(entry, op.TempPath, report, ct,
                (done, total) => Downloads.ReportInstallProgress(op.Id, done, total), op.ReplacesInstallationId);
            if (ok)
                Downloads.MarkInstalled(op.Id);
            else
                FailInstall(op, errorKey, detail);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            HubLog.Info($"Install canceled: {op.DisplayVersion}");
            Downloads.DiscardPackage(op);
        }
        catch (Exception ex)
        {
            FailInstall(op, "install.error.failed", ex.Message);
        }
    }

    private void FailInstall(DownloadOperation op, string errorKey, string detail)
    {
        HubLog.Warning($"Install failed for {op.DisplayVersion}: {errorKey} {detail}");
        Downloads.MarkInstallFailed(op.Id, errorKey);
    }

    /// <summary>
    /// Startup recovery: removes what an interrupted install left behind, then continues the
    /// unfinished downloads and installs.
    /// </summary>
    public async Task ResumeUnfinishedAsync()
    {
        await Installer.RemoveStaleStagingAsync();
        Downloads.ResumeUnfinished();
    }

    private DownloadOperation? FindOperation(string id)
    {
        foreach (DownloadOperation op in Downloads.Operations)
            if (op.Id == id) return op;
        return null;
    }

    public async Task<IReadOnlyList<ReleaseEntry>> GetInstallableAsync(bool forceRefresh, CancellationToken ct = default) =>
        await Feed.GetEntriesAsync(forceRefresh, ct);

    /// <summary>Enqueues download + auto-install for a release entry.</summary>
    public DownloadOperation StartInstall(ReleaseEntry entry) =>
        Downloads.Enqueue(entry.DownloadUrl, entry.Size, entry.Sha256, entry.CanonicalVersion, entry.DisplayVersion);

    /// <summary>
    /// Downloads the record's version again and swaps it in once it is installed; until then the
    /// record stays usable.
    /// </summary>
    public (bool Ok, string ErrorKey) StartReinstall(InstallationRecord record)
    {
        ReleaseEntry? entry = Feed.Find(record.CanonicalVersion);
        if (entry == null)
            return (false, "install.error.noManifest");
        if (Installer.IsInUse(record))
            return (false, "uninstall.error.inUse");
        Downloads.Enqueue(entry.DownloadUrl, entry.Size, entry.Sha256, entry.CanonicalVersion, entry.DisplayVersion, record.Id);
        HubLog.Info($"Reinstall queued: {entry.DisplayVersion} ({record.Path})");
        return (true, "");
    }

    /// <summary>Uninstall a hub-managed install; on success the registry updates itself.</summary>
    public (bool Ok, string ErrorKey) Uninstall(InstallationRecord record) => Installer.Uninstall(record);
}
