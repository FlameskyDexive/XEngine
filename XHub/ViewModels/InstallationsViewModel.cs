using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using XHub.Infrastructure;
using XHub.Models;
using XHub.Resources;
using XHub.Services;

namespace XHub.ViewModels;

/// <summary>
/// Engine-versions page (§3.3): the installed list with version / channel / architecture /
/// source / availability columns, default pinning, discovery rescan and manual locate.
/// The installable section and download flow arrive with node N6; module management with N7.
/// </summary>
public partial class InstallationsViewModel : ViewModelBase
{
    private readonly InstallationLibrary _library;
    private readonly IDialogService _dialogs;
    private EditorInstaller? _installer;
    private readonly List<InstallationItemViewModel> _allItems = [];
    private bool _isRefreshingInstallable;
    private string _installableStatusMessage = "";
    private bool _hasInstallableError;
    private bool _hasFeedLoaded;
    /// <summary>Latest progress per canonical version, so rebuilt rows keep showing it.</summary>
    private readonly Dictionary<string, OperationProgress> _progress = new(StringComparer.OrdinalIgnoreCase);

    public InstallationsViewModel(InstallationLibrary library, IDialogService dialogs,
        EditorInstaller? installer = null)
    {
        _library = library;
        _dialogs = dialogs;
        if (installer != null) AttachInstaller(installer);
        _library.Changed += () => RunOnUiThread(RefreshFromLibrary); // probes and installs finish in the background

        Loc.Instance.PropertyChanged += (_, _) =>
        {
            foreach (InstallationItemViewModel item in _allItems)
                item.OnLanguageChanged();
            foreach (ReleaseEntryViewModel item in Installable)
                item.OnLanguageChanged();
            UpdateInstallableStatusText();
        };

        RefreshFromLibrary();
    }

    /// <summary>The registry this page projects (shared with the projects-page matching).</summary>
    public InstallationLibrary Library => _library;

    /// <summary>
    /// Late wiring for the feed-driven installable section: the <see cref="EditorInstaller"/>
    /// is composed after this VM (it needs the Library and the Projects VM), so the shell
    /// attaches it once assembled. Refresh stays inert until then.
    /// </summary>
    internal void AttachInstaller(EditorInstaller installer)
    {
        _installer = installer;
        installer.OperationProgress += OnOperationProgress;
    }

    private static void RunOnUiThread(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess()) action();
        else Dispatcher.UIThread.Post(action);
    }

    private void OnOperationProgress(OperationProgress progress)
    {
        RunOnUiThread(() =>
        {
            if (progress.State is OperationState.Done or OperationState.Canceled)
                _progress.Remove(progress.CanonicalVersion);
            else
                _progress[progress.CanonicalVersion] = progress;
            foreach (ReleaseEntryViewModel row in Installable)
                if (string.Equals(row.Entry.CanonicalVersion, progress.CanonicalVersion, StringComparison.OrdinalIgnoreCase))
                    row.Apply(progress);
        });
    }

    /// <summary>可安装 section (§3.3), every online version including installed ones — populated from the release feed when one is configured.</summary>
    public IReadOnlyList<ReleaseEntryViewModel> Installable { get; private set; } = [];

    public bool HasInstallable => Installable.Count > 0;

    public bool IsRefreshingInstallable
    {
        get => _isRefreshingInstallable;
        private set
        {
            if (_isRefreshingInstallable == value) return;
            _isRefreshingInstallable = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanRefreshInstallable));
        }
    }

    public bool CanRefreshInstallable => !IsRefreshingInstallable;

    public string InstallableStatusMessage
    {
        get => _installableStatusMessage;
        private set
        {
            if (_installableStatusMessage == value) return;
            _installableStatusMessage = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasInstallableStatus));
        }
    }

    public bool HasInstallableStatus => !string.IsNullOrWhiteSpace(InstallableStatusMessage);

    public bool HasInstallableError
    {
        get => _hasInstallableError;
        private set
        {
            if (_hasInstallableError == value) return;
            _hasInstallableError = value;
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// Kicks the background probe of all registered installs, then whatever the last run left
    /// unfinished + cache-aware feed refresh (shell startup).
    /// </summary>
    public void StartProbe()
    {
        Task.Run(async () =>
        {
            _library.ProbeAll();
            if (_installer != null)
                await _installer.ResumeUnfinishedAsync();
        });
        _ = RefreshInstallableCoreAsync(forceRefresh: false);
    }

    [RelayCommand]
    public Task RefreshInstallableAsync() => RefreshInstallableCoreAsync(forceRefresh: true);

    private async Task RefreshInstallableCoreAsync(bool forceRefresh)
    {
        if (_installer == null || IsRefreshingInstallable) return;

        IsRefreshingInstallable = true;
        HasInstallableError = false;
        InstallableStatusMessage = Loc.Instance["installations.feed.loading"];

        try
        {
            IReadOnlyList<ReleaseEntry> entries = await _installer.GetInstallableAsync(forceRefresh);
            _hasFeedLoaded = true;
            RebuildInstallableRows(entries);
            IsRefreshingInstallable = false;
            UpdateInstallableStatusText();
        }
        catch (Exception ex)
        {
            HubLog.Warning($"Installable refresh failed: {ex.Message}");
            HasInstallableError = true;
            InstallableStatusMessage = string.Format(Loc.Instance["installations.feed.error"], ex.Message);
        }
        finally
        {
            IsRefreshingInstallable = false;
        }
    }

    private void RebuildInstallableRows(IReadOnlyList<ReleaseEntry> entries)
    {
        var rows = new List<ReleaseEntryViewModel>();
        foreach (ReleaseEntry entry in entries)
        {
            var row = new ReleaseEntryViewModel(entry, FindInstalled(entry) != null);
            if (_progress.TryGetValue(entry.CanonicalVersion, out OperationProgress? progress))
                row.Apply(progress);
            rows.Add(row);
        }
        Installable = rows;
        OnPropertyChanged(nameof(Installable));
        OnPropertyChanged(nameof(HasInstallable));
    }

    /// <summary>
    /// The usable installation of a release, preferring one XHub manages. A broken one counts as
    /// not installed; installing the version again repairs it.
    /// </summary>
    private InstallationRecord? FindInstalled(ReleaseEntry entry)
    {
        InstallationRecord? found = null;
        foreach (InstallationRecord record in _library.Installations)
            if (record.CanonicalVersion == entry.CanonicalVersion && !record.IsBroken && found is not { ManagedByHub: true })
                found = record;
        return found;
    }

    private void UpdateInstallableStatusText()
    {
        if (_installer == null || IsRefreshingInstallable || !_hasFeedLoaded)
            return;

        ReleaseFeedService feed = _installer.Feed;
        if (!feed.LastFetchSucceeded)
        {
            HasInstallableError = true;
            string error = string.IsNullOrWhiteSpace(feed.LastFetchError) ? "network error" : feed.LastFetchError;
            InstallableStatusMessage = feed.UsedStaleCache
                ? string.Format(Loc.Instance["installations.feed.stale"], error)
                : string.Format(Loc.Instance["installations.feed.error"], error);
            return;
        }

        HasInstallableError = false;
        InstallableStatusMessage = "";
    }

    [RelayCommand]
    private void OpenReleasesPage()
    {
        try
        {
            Platform.Shell.OpenUrl(GitHubReleaseFeed.ReleasesPageUrl);
        }
        catch (Exception ex)
        {
            HubLog.Error("Failed to open releases page.", ex);
        }
    }

    [RelayCommand]
    public async Task InstallAsync(ReleaseEntryViewModel? item)
    {
        if (item == null || _installer == null) return;
        if (FindInstalled(item.Entry) is { } installed)
        {
            await ReinstallAsync(installed);
            return;
        }
        _installer.StartInstall(item.Entry);
        HubLog.Info($"Install queued: {item.Entry.DisplayVersion} ({item.Entry.CanonicalVersion})");
        await _dialogs.ShowErrorAsync("install.queued.title", "install.queued.hint", item.Entry.DisplayVersion);
    }

    [RelayCommand]
    public void Uninstall(InstallationItemViewModel? item)
    {
        if (item == null || _installer == null) return;
        (bool ok, string errorKey) = _installer.Uninstall(
            _library.FindById(item.Id) ?? throw new InvalidOperationException("record vanished"));
        if (!ok)
            _ = _dialogs.ShowErrorAsync("uninstall.error.title", errorKey, item.Path);
    }

    /// <summary>Installs a version again — the way out when an installed engine misbehaves.</summary>
    private async Task ReinstallAsync(InstallationRecord record)
    {
        if (!await _dialogs.ConfirmAsync("reinstall.confirm.title", "reinstall.confirm.hint",
                $"{record.VersionDisplay}  {record.Path}", "installations.reinstall", "common.cancel"))
            return;
        (bool ok, string errorKey) = _installer!.StartReinstall(record);
        if (!ok)
            await _dialogs.ShowErrorAsync("reinstall.error.title", errorKey, record.Path);
    }

    public IReadOnlyList<InstallationItemViewModel> VisibleItems { get; private set; } = [];

    public bool HasNoInstallations => _allItems.Count == 0;

    private void RefreshFromLibrary()
    {
        var byId = new Dictionary<string, InstallationItemViewModel>(_allItems.Count);
        foreach (InstallationItemViewModel item in _allItems)
            byId[item.Id] = item;

        _allItems.Clear();
        string defaultId = _library.DefaultInstallationId ?? "";
        foreach (InstallationRecord record in SortedRecords())
        {
            if (!byId.TryGetValue(record.Id, out InstallationItemViewModel? item))
                item = new InstallationItemViewModel(record);
            item.Refresh(record, isDefault: record.Id == defaultId);
            _allItems.Add(item);
        }

        RebuildVisible();
        OnPropertyChanged(nameof(HasNoInstallations));
        if (_installer != null && _hasFeedLoaded)
        {
            RebuildInstallableRows(_installer.Feed.CachedEntries);
            UpdateInstallableStatusText();
        }
    }

    /// <summary>Semantic version ordering, newest first; unknown versions last (§4.2).</summary>
    private IEnumerable<InstallationRecord> SortedRecords()
    {
        var list = new List<InstallationRecord>(_library.Installations);
        list.Sort((a, b) =>
        {
            bool aKnown = EngineVersion.TryParse(a.CanonicalVersion, out EngineVersion? av);
            bool bKnown = EngineVersion.TryParse(b.CanonicalVersion, out EngineVersion? bv);
            if (!aKnown && !bKnown) return string.CompareOrdinal(a.Path, b.Path);
            if (!aKnown) return 1;
            if (!bKnown) return -1;
            int byVersion = bv!.CompareTo(av); // newest first
            if (byVersion != 0) return byVersion;
            return string.CompareOrdinal(a.Path, b.Path);
        });
        return list;
    }

    private void RebuildVisible()
    {
        var visible = new List<InstallationItemViewModel>(_allItems.Count);
        foreach (InstallationItemViewModel item in _allItems)
            visible.Add(item);
        VisibleItems = visible;
        OnPropertyChanged(nameof(VisibleItems));
    }

    [RelayCommand]
    public async Task LocateAsync()
    {
        string? picked = await _dialogs.PickEditorInstallAsync();
        if (picked == null) return;

        // Accept either the install root or the editor executable itself.
        string root = picked;
        if (picked.EndsWith("XEngine.Editor.exe", StringComparison.OrdinalIgnoreCase) ||
            picked.EndsWith("XEngine.Editor", StringComparison.OrdinalIgnoreCase))
            root = System.IO.Path.GetDirectoryName(picked) ?? picked;

        InstallationRecord? added = _library.Add(root, source: "manual");
        if (added == null)
        {
            HubLog.Warning($"Manual locate rejected (no runnable editor): {picked}");
            await _dialogs.ShowErrorAsync("dialog.invalidEditor.title", "dialog.invalidEditor.hint", picked);
        }
    }

    [RelayCommand]
    public void Rescan() => Task.Run(() => _library.Rescan());

    [RelayCommand]
    public void SetDefault(InstallationItemViewModel? item)
    {
        if (item == null) return;
        _library.SetDefault(item.Id);
        _ = CliShimService.RegisterAsync(item.Path);
    }

    /// <summary>§3.4: opens the per-installation manage-modules dialog (toolchain CLI reuse).</summary>
    [RelayCommand]
    public async Task ManageModulesAsync(InstallationItemViewModel? item)
    {
        if (item == null) return;
        Models.InstallationRecord? record = _library.FindById(item.Id);
        if (record != null)
            await _dialogs.ShowModulesAsync(record);
    }

    [RelayCommand]
    public void Remove(InstallationItemViewModel? item)
    {
        if (item == null) return;
        // Registry removal only — hub-managed payloads are uninstalled (N6); manual/source
        // records never delete directories (§3.3).
        _library.Remove(item.Id);
        HubLog.Info($"Installation record removed: {item.Path}");
    }

    [RelayCommand]
    public void OpenFolder(InstallationItemViewModel? item)
    {
        if (item == null) return;
        try
        {
            Platform.Shell.OpenFolder(item.Path);
        }
        catch (Exception ex)
        {
            HubLog.Error("Failed to open installation folder.", ex);
        }
    }
}

/// <summary>Row for the 可安装 section: one release entry from the feed (§3.3).</summary>
public sealed class ReleaseEntryViewModel : ViewModelBase
{
    private OperationProgress? _progress;

    public ReleaseEntryViewModel(ReleaseEntry entry, bool isInstalled = false)
    {
        Entry = entry;
        IsInstalled = isInstalled;
    }

    public ReleaseEntry Entry { get; }

    /// <summary>A usable copy is installed: the row carries a badge and offers to reinstall.</summary>
    public bool IsInstalled { get; }

    public string InstallText => Loc.Instance[IsInstalled ? "installations.reinstall" : "installations.install"];

    /// <summary>True while this version downloads or installs; the row shows progress instead of Install.</summary>
    public bool IsBusy => _progress?.IsActive == true;

    public bool CanInstall => !IsBusy;

    public string ProgressText => IsBusy ? DownloadItemViewModel.DescribeState(_progress!) : "";

    public double ProgressRatio => _progress?.Ratio ?? 0;

    public bool IsIndeterminate => _progress is { State: OperationState.Installing, BytesTotal: 0 };

    /// <summary>Release notes link, or why the last attempt failed.</summary>
    public string HintText => _progress is { State: OperationState.Failed, Error.Length: > 0 }
        ? Loc.Instance[_progress.Error]
        : Entry.NotesUrl;

    /// <summary>Takes over the state of this version's download/install operation.</summary>
    public void Apply(OperationProgress progress)
    {
        _progress = progress;
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(CanInstall));
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(ProgressRatio));
        OnPropertyChanged(nameof(IsIndeterminate));
        OnPropertyChanged(nameof(HintText));
    }

    public string VersionText => Entry.DisplayVersion.Length > 0 ? Entry.DisplayVersion : Entry.CanonicalVersion;

    public bool IsPreview => Entry.Channel == "preview";

    public bool IsStable => Entry.Channel == "stable";

    public bool IsAlpha => TryGetVersion(out EngineVersion version) && version.IsAlpha;

    public bool IsBeta => TryGetVersion(out EngineVersion version) && version.IsBeta;

    public bool IsRelease => TryGetVersion(out EngineVersion version) && version.IsRelease;

    public string StageText => Loc.Instance[StageKey];

    public void OnLanguageChanged()
    {
        OnPropertyChanged(nameof(StageText));
        OnPropertyChanged(nameof(InstallText));
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(HintText));
    }

    private string StageKey
    {
        get
        {
            if (TryGetVersion(out EngineVersion version))
            {
                return version.LifecycleStage switch
                {
                    "alpha" => "installations.channel.alpha",
                    "beta" => "installations.channel.beta",
                    "release" => "installations.channel.release",
                    _ => "installations.channel.preview",
                };
            }
            return Entry.Channel == "stable" ? "installations.channel.release" : "installations.channel.preview";
        }
    }

    private bool TryGetVersion(out EngineVersion version) =>
        EngineVersion.TryParse(Entry.CanonicalVersion, out version);

    public string SizeText
    {
        get
        {
            long bytes = Entry.Size;
            if (bytes >= 1024L * 1024 * 1024) return $"{bytes / (double)(1024 * 1024 * 1024):F2} GB";
            if (bytes >= 1024 * 1024) return $"{bytes / (double)(1024 * 1024):F1} MB";
            return $"{bytes / 1024.0:F0} KB";
        }
    }
}

/// <summary>Row state for one installation record; probe results update it in place.</summary>
public partial class InstallationItemViewModel : ViewModelBase
{
    private readonly InstallationRecord _record;

    public InstallationItemViewModel(InstallationRecord record)
    {
        _record = record;
        Refresh(record, isDefault: false);
    }

    public string Id => _record.Id;
    public string Path => _record.Path;
    public string EditorExePath => _record.EditorExePath;

    public string VersionText { get; private set; } = "";
    public string ChannelText { get; private set; } = "";
    public bool IsPreview { get; private set; }
    public bool IsStable { get; private set; }
    public bool IsAlpha { get; private set; }
    public bool IsBeta { get; private set; }
    public bool IsRelease { get; private set; }
    public string StageText { get; private set; } = "";
    public string ArchitectureText { get; private set; } = "";
    public string SourceText { get; private set; } = "";
    public string StatusText { get; private set; } = "";
    public bool IsBroken { get; private set; }
    public bool IsDefault { get; private set; }

    public void Refresh(InstallationRecord record, bool isDefault)
    {
        IsDefault = isDefault;
        UpdateLocalizedText();
        OnPropertyChanged(nameof(IsDefault));
        OnPropertyChanged(nameof(Path));
    }

    public void OnLanguageChanged() => UpdateLocalizedText();

    private void UpdateLocalizedText()
    {
        VersionText = _record.VersionDisplay.Length > 0 ? _record.VersionDisplay : Loc.Instance["installations.version.unknown"];
        IsPreview = _record.Channel == "preview";
        IsStable = _record.Channel == "stable";
        EngineVersion? version = EngineVersion.TryParse(_record.CanonicalVersion, out EngineVersion parsed) ? parsed : null;
        IsAlpha = version?.IsAlpha == true;
        IsBeta = version?.IsBeta == true;
        IsRelease = version?.IsRelease == true || (version == null && IsStable);
        string stageKey = version?.LifecycleStage switch
        {
            "alpha" => "installations.channel.alpha",
            "beta" => "installations.channel.beta",
            "release" => "installations.channel.release",
            "legacy-preview" => "installations.channel.preview",
            _ => IsStable ? "installations.channel.release" : "installations.channel.preview",
        };
        StageText = Loc.Instance[stageKey];
        ChannelText = Loc.Instance[_record.Channel switch
        {
            "preview" => "installations.channel.preview",
            "stable" => "installations.channel.stable",
            _ => "installations.channel.unknown",
        }];
        ArchitectureText = _record.Architecture.Length > 0 ? _record.Architecture : "—";
        SourceText = Loc.Instance[_record.Source switch
        {
            "hub" => "installations.source.hub",
            "installer" => "installations.source.installer",
            "source" => "installations.source.source",
            _ => "installations.source.manual",
        }];
        StatusText = Loc.Instance[_record.IsBroken ? "installations.status.broken" : "installations.status.ok"];
        IsBroken = _record.IsBroken;

        OnPropertyChanged(nameof(VersionText));
        OnPropertyChanged(nameof(ChannelText));
        OnPropertyChanged(nameof(IsPreview));
        OnPropertyChanged(nameof(IsStable));
        OnPropertyChanged(nameof(IsAlpha));
        OnPropertyChanged(nameof(IsBeta));
        OnPropertyChanged(nameof(IsRelease));
        OnPropertyChanged(nameof(StageText));
        OnPropertyChanged(nameof(ArchitectureText));
        OnPropertyChanged(nameof(SourceText));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(IsBroken));
    }
}
