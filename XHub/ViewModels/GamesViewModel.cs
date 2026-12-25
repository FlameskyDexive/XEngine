using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XHub.Infrastructure;
using XHub.Platform;
using XHub.Resources;
using XHub.Services;

namespace XHub.ViewModels;

/// <summary>One display card inside the "游戏库" (Game Library) page.</summary>
public sealed partial class GameItemViewModel : ViewModelBase
{
    private Bitmap? _coverBitmap;
    private bool _coverLoadAttempted;
    private string _coverSource;

    public GameItemViewModel(GameCatalogEntry entry)
    {
        Id = entry.Id;
        Name = entry.Name;
        Subtitle = entry.Subtitle;
        Status = entry.Status;
        StoreUrl = entry.StoreUrl;
        _coverSource = entry.CoverImage;

        Loc.Instance.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is "" or "Item[]" or null)
                OnPropertyChanged(nameof(StatusLabel));
        };
    }

    public string Id { get; }
    public string Name { get; }
    public string Subtitle { get; }
    public string Status { get; }
    public string StoreUrl { get; }
    public string CoverSource => _coverSource;
    public bool HasStoreUrl => !string.IsNullOrWhiteSpace(StoreUrl);

    public string StatusLabel => Status switch
    {
        "released" => Loc.Instance["games.status.released"],
        _ => Loc.Instance["games.status.inDev"],
    };

    /// <summary>
    /// Lazily decoded on first UI bind so headless unit tests without a render thread never touch
    /// Avalonia's bitmap loader.
    /// </summary>
    public Bitmap? CoverBitmap
    {
        get
        {
            if (!_coverLoadAttempted)
            {
                _coverLoadAttempted = true;
                _coverBitmap = TryLoadBitmap(_coverSource);
            }
            return _coverBitmap;
        }
    }

    public void SetCachedCoverPath(string localPath)
    {
        _coverSource = localPath;
        _coverBitmap = TryLoadBitmap(localPath);
        _coverLoadAttempted = true;
        OnPropertyChanged(nameof(CoverSource));
        OnPropertyChanged(nameof(CoverBitmap));
    }

    private static Bitmap? TryLoadBitmap(string source)
    {
        if (string.IsNullOrWhiteSpace(source))
            return null;

        try
        {
            if (source.StartsWith("avares://", StringComparison.OrdinalIgnoreCase))
            {
                using Stream stream = AssetLoader.Open(new Uri(source));
                return new Bitmap(stream);
            }
            if (File.Exists(source))
            {
                return new Bitmap(source);
            }
        }
        catch (Exception ex)
        {
            HubLog.Warning($"Failed to load game cover '{source}': {ex.Message}");
        }
        return null;
    }
}

/// <summary>
/// ViewModel for the "游戏库" (Game Library) page. Displays XEngine-powered games in a
/// scrollable card list; clicking a game opens its store URL if released, or shows a brief
/// floating toast ("游戏开发中，敬请期待") otherwise.
/// </summary>
public sealed partial class GamesViewModel : ViewModelBase
{
    private readonly GameCatalogService _catalog;
    private readonly Action<string> _openUrl;
    private CancellationTokenSource? _toastCts;
    private bool _refreshStarted;

    public GamesViewModel(GameCatalogService? catalog = null, Action<string>? openUrl = null)
    {
        _catalog = catalog ?? new GameCatalogService();
        _openUrl = openUrl ?? Shell.OpenUrl;

        foreach (GameCatalogEntry entry in GameCatalogService.BuiltInEntries)
            Items.Add(new GameItemViewModel(entry));
    }

    public ObservableCollection<GameItemViewModel> Items { get; } = [];

    [ObservableProperty]
    private string _toastMessage = "";

    [ObservableProperty]
    private bool _isToastVisible;

    /// <summary>Background refresh from remote <c>xengine-games.json</c> (silent fallback to built-in items).</summary>
    public void StartRefresh()
    {
        if (_refreshStarted) return;
        _refreshStarted = true;
        _ = RefreshAsync();
    }

    public async Task RefreshAsync()
    {
        IReadOnlyList<GameCatalogEntry>? remote = await _catalog.FetchRemoteAsync();
        if (remote == null || remote.Count == 0)
            return;

        Items.Clear();
        foreach (GameCatalogEntry entry in remote)
        {
            var vm = new GameItemViewModel(entry);
            Items.Add(vm);
            if (entry.CoverImage.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || entry.CoverImage.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                _ = LoadRemoteCoverAsync(vm, entry);
            }
        }
    }

    private async Task LoadRemoteCoverAsync(GameItemViewModel vm, GameCatalogEntry entry)
    {
        string? cached = await _catalog.CacheCoverImageAsync(entry.Id, entry.CoverImage);
        if (!string.IsNullOrWhiteSpace(cached))
            vm.SetCachedCoverPath(cached);
    }

    [RelayCommand]
    public void OpenGame(GameItemViewModel? item)
    {
        if (item == null) return;

        if (!string.IsNullOrWhiteSpace(item.StoreUrl))
        {
            try
            {
                _openUrl(item.StoreUrl);
            }
            catch (Exception ex)
            {
                HubLog.Error($"Failed to open store URL for '{item.Name}': {item.StoreUrl}", ex);
            }
            return;
        }

        ShowToast(Loc.Instance["games.comingSoon"]);
    }

    public void ShowToast(string message, int durationMs = 2200)
    {
        _toastCts?.Cancel();
        _toastCts?.Dispose();
        _toastCts = new CancellationTokenSource();
        CancellationToken ct = _toastCts.Token;

        ToastMessage = message;
        IsToastVisible = true;
        _ = HideToastAfterDelayAsync(durationMs, ct);
    }

    private async Task HideToastAfterDelayAsync(int durationMs, CancellationToken ct)
    {
        try
        {
            await Task.Delay(durationMs, ct);
            if (!ct.IsCancellationRequested)
                IsToastVisible = false;
        }
        catch (OperationCanceledException)
        {
            // superseded by a newer toast
        }
    }
}
