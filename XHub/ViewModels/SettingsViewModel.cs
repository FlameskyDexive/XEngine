using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XHub.Infrastructure;
using XHub.Models;
using XHub.Platform;
using XHub.Resources;
using XHub.Services;

namespace XHub.ViewModels;

/// <summary>
/// Settings page. Language applies live; install locations (editors root, download cache) are
/// persisted and take effect on the next launch — running services already hold their roots.
/// </summary>
public partial class SettingsViewModel : ViewModelBase
{
    private readonly SettingsService _settings;
    private readonly IDialogService _dialogs;
    private readonly XHubUpdateService _updater;
    private readonly Action? _requestShutdown;
    private readonly IReadOnlyList<LanguageOption> _languages;
    private CancellationTokenSource? _downloadCts;
    private bool _updateCheckStarted;

    public SettingsViewModel(
        SettingsService settings,
        IDialogService? dialogs = null,
        XHubUpdateService? updater = null,
        Action? requestShutdown = null)
    {
        _settings = settings;
        _dialogs = dialogs ?? new NullDialogService();
        _updater = updater ?? new XHubUpdateService();
        _requestShutdown = requestShutdown;
        _languages =
        [
            new LanguageOption(HubLanguage.System, Loc.Instance["common.system"]),
            new LanguageOption(HubLanguage.SimplifiedChinese, "简体中文"),
            new LanguageOption(HubLanguage.English, "English"),
        ];
        _selectedLanguageIndex = IndexOf(settings.Current.Language);
        _editorsRoot = settings.Current.EditorsRootOverride;
        _downloadsRoot = settings.Current.DownloadsRootOverride;

        Loc.Instance.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is "" or "Item[]" or null)
            {
                OnPropertyChanged(nameof(UpdateStatusText));
                OnPropertyChanged(nameof(CacheSizeText));
            }
        };

        RefreshCacheSize();
    }

    public IReadOnlyList<LanguageOption> Languages => _languages;

    [ObservableProperty]
    private int _selectedLanguageIndex;

    [ObservableProperty]
    private string _editorsRoot;

    [ObservableProperty]
    private string _downloadsRoot;

    /// <summary>A location change was saved and waits for the next launch.</summary>
    [ObservableProperty]
    private bool _restartPending;

    /// <summary>Locations currently in effect for this run.</summary>
    public string EffectiveEditorsRoot => AppPaths.EditorsRoot;
    public string EffectiveDownloadsRoot => AppPaths.DownloadCache;

    private long _cacheBytes;

    public string CacheSizeText =>
        string.Format(Loc.Instance["settings.cache.size"], CacheCleanupService.FormatBytes(_cacheBytes));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCacheStatusMessage))]
    private string _cacheStatusMessage = "";

    public bool HasCacheStatusMessage => !string.IsNullOrWhiteSpace(CacheStatusMessage);

    public void RefreshCacheSize()
    {
        _cacheBytes = CacheCleanupService.MeasureBytes();
        OnPropertyChanged(nameof(CacheSizeText));
    }

    [RelayCommand]
    private void ClearCache()
    {
        CacheCleanupResult result = CacheCleanupService.Clear();
        RefreshCacheSize();

        if (result.FilesDeleted == 0 && result.FilesSkipped == 0)
        {
            CacheStatusMessage = Loc.Instance["settings.cache.empty"];
        }
        else if (result.FilesSkipped > 0)
        {
            CacheStatusMessage = string.Format(
                Loc.Instance["settings.cache.clearedPartial"],
                CacheCleanupService.FormatBytes(result.BytesFreed),
                result.FilesDeleted,
                result.FilesSkipped);
        }
        else
        {
            CacheStatusMessage = string.Format(
                Loc.Instance["settings.cache.cleared"],
                CacheCleanupService.FormatBytes(result.BytesFreed),
                result.FilesDeleted);
        }
    }

    public string HubVersion => VersionInfo.DisplayVersion;

    public string LogsDirectory => AppPaths.LogsDir;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCheckingUpdate))]
    [NotifyPropertyChangedFor(nameof(IsDownloadingUpdate))]
    [NotifyPropertyChangedFor(nameof(IsInstallingUpdate))]
    [NotifyPropertyChangedFor(nameof(CanCheckForUpdates))]
    [NotifyPropertyChangedFor(nameof(CanInstallUpdate))]
    [NotifyPropertyChangedFor(nameof(CanOpenReleasePage))]
    [NotifyPropertyChangedFor(nameof(UpdateStatusText))]
    private XHubUpdateState _updateState = XHubUpdateState.Idle;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdate))]
    [NotifyPropertyChangedFor(nameof(CanInstallUpdate))]
    [NotifyPropertyChangedFor(nameof(CanOpenReleasePage))]
    [NotifyPropertyChangedFor(nameof(HasNotesUrl))]
    [NotifyPropertyChangedFor(nameof(UpdateStatusText))]
    private XHubUpdateInfo? _availableUpdate;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdateStatusText))]
    private double _downloadProgress;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdateStatusText))]
    private string _updateErrorDetail = "";

    public bool HasUpdate => AvailableUpdate != null;
    public bool IsCheckingUpdate => UpdateState == XHubUpdateState.Checking;
    public bool IsDownloadingUpdate => UpdateState == XHubUpdateState.Downloading;
    public bool IsInstallingUpdate => UpdateState == XHubUpdateState.Installing;
    public bool CanCheckForUpdates => UpdateState is not (XHubUpdateState.Checking or XHubUpdateState.Downloading or XHubUpdateState.Installing);
    public bool CanInstallUpdate => HasUpdate && XHubUpdateService.CanSelfInstall
        && UpdateState is XHubUpdateState.Available or XHubUpdateState.Failed;
    public bool CanOpenReleasePage => HasUpdate && !XHubUpdateService.CanSelfInstall
        && !string.IsNullOrWhiteSpace(AvailableUpdate?.NotesUrl);
    public bool HasNotesUrl => !string.IsNullOrWhiteSpace(AvailableUpdate?.NotesUrl);

    public string UpdateStatusText => UpdateState switch
    {
        XHubUpdateState.Checking => Loc.Instance["settings.update.checking"],
        XHubUpdateState.UpToDate => Loc.Instance["settings.update.upToDate"],
        XHubUpdateState.Available when AvailableUpdate != null =>
            string.Format(Loc.Instance["settings.update.available"], AvailableUpdate.DisplayVersion),
        XHubUpdateState.Downloading =>
            string.Format(Loc.Instance["settings.update.downloading"], (int)Math.Round(DownloadProgress)),
        XHubUpdateState.ReadyToInstall or XHubUpdateState.Installing =>
            Loc.Instance["settings.update.installing"],
        XHubUpdateState.Failed =>
            string.Format(Loc.Instance["settings.update.failed"], UpdateErrorDetail),
        _ => HubVersion,
    };

    /// <summary>Starts the silent background update check once at launch.</summary>
    public void StartUpdateCheck()
    {
        if (_updateCheckStarted) return;
        _updateCheckStarted = true;
        _ = CheckForUpdatesCoreAsync(silent: true);
    }

    [RelayCommand]
    public Task CheckForUpdatesAsync() => CheckForUpdatesCoreAsync(silent: false);

    private async Task CheckForUpdatesCoreAsync(bool silent)
    {
        if (UpdateState is XHubUpdateState.Checking or XHubUpdateState.Downloading or XHubUpdateState.Installing)
            return;

        UpdateState = XHubUpdateState.Checking;
        UpdateErrorDetail = "";

        XHubUpdateCheckResult result = await _updater.CheckForUpdateAsync();
        if (!result.Succeeded)
        {
            if (silent)
            {
                // Startup check stays quiet when offline so no error noise appears on launch.
                UpdateState = HasUpdate ? XHubUpdateState.Available : XHubUpdateState.Idle;
                return;
            }
            UpdateErrorDetail = result.ErrorMessage;
            UpdateState = XHubUpdateState.Failed;
            return;
        }

        AvailableUpdate = result.Update;
        UpdateState = result.Update != null ? XHubUpdateState.Available : XHubUpdateState.UpToDate;
        if (result.Update != null)
            HubLog.Info($"XHub update available: {result.Update.DisplayVersion} (current: {VersionInfo.DisplayVersion})");
    }

    [RelayCommand]
    private async Task DownloadAndInstallUpdateAsync()
    {
        XHubUpdateInfo? update = AvailableUpdate;
        if (update == null) return;

        if (!XHubUpdateService.CanSelfInstall)
        {
            OpenUpdateNotes();
            return;
        }

        if (UpdateState is XHubUpdateState.Downloading or XHubUpdateState.Installing)
            return;

        _downloadCts?.Dispose();
        _downloadCts = new CancellationTokenSource();
        CancellationToken ct = _downloadCts.Token;

        UpdateErrorDetail = "";
        DownloadProgress = 0;
        UpdateState = XHubUpdateState.Downloading;

        try
        {
            var progress = new Progress<(long BytesDone, long BytesTotal)>(p =>
            {
                DownloadProgress = p.BytesTotal > 0
                    ? Math.Clamp(p.BytesDone * 100.0 / p.BytesTotal, 0, 100)
                    : 0;
            });

            string installerPath = await _updater.DownloadUpdateAsync(update, progress, ct);
            UpdateState = XHubUpdateState.Installing;

            if (_updater.ApplyUpdateAndRestart(installerPath, update.CanonicalVersion))
            {
                _requestShutdown?.Invoke();
            }
            else
            {
                UpdateErrorDetail = "Installer launch failed.";
                UpdateState = XHubUpdateState.Failed;
            }
        }
        catch (OperationCanceledException)
        {
            DownloadProgress = 0;
            UpdateState = HasUpdate ? XHubUpdateState.Available : XHubUpdateState.Idle;
        }
        catch (Exception ex)
        {
            HubLog.Warning($"XHub update download/install failed: {ex.Message}");
            UpdateErrorDetail = ex.Message;
            UpdateState = XHubUpdateState.Failed;
        }
        finally
        {
            _downloadCts?.Dispose();
            _downloadCts = null;
        }
    }

    [RelayCommand]
    private void CancelUpdateDownload()
    {
        _downloadCts?.Cancel();
    }

    [RelayCommand]
    private void OpenUpdateNotes()
    {
        string? url = AvailableUpdate?.NotesUrl;
        if (string.IsNullOrWhiteSpace(url)) return;
        try
        {
            Shell.OpenUrl(url);
        }
        catch (Exception ex)
        {
            HubLog.Error($"Failed to open update notes URL: {url}", ex);
        }
    }

    partial void OnSelectedLanguageIndexChanged(int value)
    {
        if (value < 0 || value >= _languages.Count) return;
        HubLanguage language = _languages[value].Language;
        if (language == _settings.Current.Language) return;

        _settings.Current.Language = language;
        Loc.Instance.Apply(language);
        _settings.Save();
        HubLog.Info($"Language switched to {language}.");
        OnPropertyChanged(nameof(LogsDirectory));
    }

    private int IndexOf(HubLanguage language)
    {
        for (int i = 0; i < _languages.Count; i++)
            if (_languages[i].Language == language) return i;
        return 0;
    }

    [RelayCommand]
    private async Task BrowseEditorsRootAsync()
    {
        string? folder = await _dialogs.PickAnyFolderAsync();
        if (!string.IsNullOrWhiteSpace(folder))
            EditorsRoot = folder;
    }

    [RelayCommand]
    private async Task BrowseDownloadsRootAsync()
    {
        string? folder = await _dialogs.PickAnyFolderAsync();
        if (!string.IsNullOrWhiteSpace(folder))
            DownloadsRoot = folder;
    }

    [RelayCommand]
    private void ResetEditorsRoot() => EditorsRoot = "";

    [RelayCommand]
    private void ResetDownloadsRoot() => DownloadsRoot = "";

    /// <summary>Persists the location overrides. The roots in effect for this run stay as-is
    /// (running services hold them); <see cref="AppPaths.ConfigureLocationOverrides"/> applies
    /// the saved values on the next launch.</summary>
    [RelayCommand]
    private void SaveLocations()
    {
        string editors = EditorsRoot?.Trim() ?? "";
        string downloads = DownloadsRoot?.Trim() ?? "";

        string? error = ValidateLocation(editors, "settings.locations.error.editors")
                        ?? ValidateLocation(downloads, "settings.locations.error.downloads");
        if (error != null)
        {
            _ = _dialogs.ShowErrorAsync("settings.locations.error.title", error, "");
            return;
        }

        _settings.Current.EditorsRootOverride = editors;
        _settings.Current.DownloadsRootOverride = downloads;
        _settings.Save();
        RestartPending = true;
        HubLog.Info("Install locations updated — applied on next launch.");
        OnPropertyChanged(nameof(EffectiveEditorsRoot));
        OnPropertyChanged(nameof(EffectiveDownloadsRoot));
    }

    /// <summary>Empty (default) is always valid; otherwise the path must be absolute and not a
    /// drive root itself (installs live in per-version subfolders, never the drive top).</summary>
    private static string? ValidateLocation(string value, string errorKey)
    {
        if (value.Length == 0)
            return null;
        if (!Path.IsPathRooted(value)
            || value.Equals(Path.GetPathRoot(Path.GetFullPath(value)), StringComparison.OrdinalIgnoreCase))
            return errorKey;
        return null;
    }

    [RelayCommand]
    private void OpenLogsDirectory()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.LogsDir);
            Shell.OpenFolder(AppPaths.LogsDir);
        }
        catch (Exception ex)
        {
            HubLog.Error("Failed to open log directory.", ex);
        }
    }
}

public sealed record LanguageOption(HubLanguage Language, string DisplayName);
