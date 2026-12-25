using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using XHub.Infrastructure;
using XHub.Platform;

namespace XHub.Services;

/// <summary>One game showcase entry displayed in the XHub Game Library tab.</summary>
public sealed record GameCatalogEntry(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("subtitle")] string Subtitle = "",
    [property: JsonPropertyName("status")] string Status = "in_development",
    [property: JsonPropertyName("coverImage")] string CoverImage = "",
    [property: JsonPropertyName("storeUrl")] string StoreUrl = "");

public sealed class GameCatalogManifest
{
    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; set; } = 1;

    [JsonPropertyName("games")]
    public List<GameCatalogEntry> Games { get; set; } = [];
}

/// <summary>
/// Provides the game showcase list for the "游戏库" tab. Ships with built-in entries
/// ("罪契", "梦幻三国") backed by bundled <c>avares://</c> artwork, and supports loading
/// a future <c>xengine-games.json</c> manifest (and image assets) from GitHub Releases
/// or a custom <c>--games-feed</c> / <c>XHUB_GAMES_FEED_URL</c> endpoint.
/// </summary>
public sealed class GameCatalogService : IDisposable
{
    public const string ManifestAssetName = "xengine-games.json";

    public static IReadOnlyList<GameCatalogEntry> BuiltInEntries { get; } =
    [
        new GameCatalogEntry(
            Id: "zuiqi",
            Name: "罪契",
            Subtitle: "暗黑哥特动作冒险",
            Status: "in_development",
            CoverImage: "avares://XHub/Assets/Games/zuiqi.jpg",
            StoreUrl: ""),
        new GameCatalogEntry(
            Id: "menghuan-sanguo",
            Name: "梦幻三国",
            Subtitle: "三国无双动作 RPG",
            Status: "in_development",
            CoverImage: "avares://XHub/Assets/Games/menghuan-sanguo.jpg",
            StoreUrl: ""),
    ];

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly string? _feedOverride;
    private readonly string _cacheDir;

    public GameCatalogService(string? feedOverride = null, HttpClient? http = null, string? cacheDir = null)
    {
        _feedOverride = feedOverride ?? Environment.GetEnvironmentVariable("XHUB_GAMES_FEED_URL");
        _ownsHttp = http == null;
        _http = http ?? new HttpClient();
        _http.DefaultRequestHeaders.UserAgent.TryParseAdd($"XEngine-XHub/{VersionInfo.CurrentVersion.Canonical}");
        if (_http.Timeout == TimeSpan.FromSeconds(100))
            _http.Timeout = TimeSpan.FromSeconds(20);
        _cacheDir = cacheDir ?? AppPaths.GamesCacheDir;
    }

    /// <summary>
    /// Attempts to fetch a remote <c>xengine-games.json</c> catalog. Returns null when offline
    /// or when no remote catalog asset has been published yet (caller keeps <see cref="BuiltInEntries"/>).
    /// </summary>
    public async Task<IReadOnlyList<GameCatalogEntry>?> FetchRemoteAsync(CancellationToken ct = default)
    {
        try
        {
            string? manifestUrl = _feedOverride;
            if (string.IsNullOrWhiteSpace(manifestUrl))
            {
                manifestUrl = await FindLatestManifestAssetUrlAsync(ct);
                if (string.IsNullOrWhiteSpace(manifestUrl))
                    return null;
            }

            string json = await _http.GetStringAsync(manifestUrl, ct);
            List<GameCatalogEntry> parsed = ParseCatalogJson(json);
            if (parsed.Count == 0)
                return null;

            return parsed;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex)
        {
            HubLog.Warning($"Game catalog fetch skipped/failed: {ex.Message}");
            return null;
        }
    }

    /// <summary>Downloads and caches a remote cover image URL, returning the local file path.</summary>
    public async Task<string?> CacheCoverImageAsync(string id, string url, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(url) || (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        try
        {
            Directory.CreateDirectory(_cacheDir);
            string ext = Path.GetExtension(new Uri(url).AbsolutePath);
            if (string.IsNullOrWhiteSpace(ext) || ext.Length > 6) ext = ".png";
            string safeId = string.Concat(id.Split(Path.GetInvalidFileNameChars()));
            if (string.IsNullOrWhiteSpace(safeId)) safeId = "game";
            string dest = Path.Combine(_cacheDir, $"{safeId}{ext}");

            byte[] bytes = await _http.GetByteArrayAsync(url, ct);
            if (bytes.Length == 0) return null;
            await File.WriteAllBytesAsync(dest, bytes, ct);
            return dest;
        }
        catch (Exception ex)
        {
            HubLog.Warning($"Game cover cache failed for '{id}': {ex.Message}");
            return null;
        }
    }

    internal static List<GameCatalogEntry> ParseCatalogJson(string json)
    {
        var result = new List<GameCatalogEntry>();
        if (string.IsNullOrWhiteSpace(json))
            return result;

        try
        {
            GameCatalogManifest? manifest = JsonSerializer.Deserialize<GameCatalogManifest>(json);
            if (manifest?.Games == null) return result;
            foreach (GameCatalogEntry item in manifest.Games)
            {
                if (string.IsNullOrWhiteSpace(item.Id) || string.IsNullOrWhiteSpace(item.Name))
                    continue;
                result.Add(item);
            }
        }
        catch (JsonException ex)
        {
            HubLog.Warning($"Game catalog JSON parse failed: {ex.Message}");
        }

        return result;
    }

    private async Task<string?> FindLatestManifestAssetUrlAsync(CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ReleaseFeedService.GitHubReleasesUrl);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using HttpResponseMessage response = await _http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            return null;

        await using Stream stream = await response.Content.ReadAsStreamAsync(ct);
        using JsonDocument doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            return null;

        foreach (JsonElement release in doc.RootElement.EnumerateArray())
        {
            if (release.TryGetProperty("draft", out JsonElement draft) && draft.ValueKind == JsonValueKind.True)
                continue;
            if (!release.TryGetProperty("assets", out JsonElement assets) || assets.ValueKind != JsonValueKind.Array)
                continue;

            foreach (JsonElement asset in assets.EnumerateArray())
            {
                if (!asset.TryGetProperty("name", out JsonElement nameEl) || nameEl.ValueKind != JsonValueKind.String)
                    continue;
                if (!string.Equals(nameEl.GetString(), ManifestAssetName, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (asset.TryGetProperty("browser_download_url", out JsonElement urlEl) && urlEl.ValueKind == JsonValueKind.String)
                    return urlEl.GetString();
            }
        }

        return null;
    }

    public void Dispose()
    {
        if (_ownsHttp)
            _http.Dispose();
    }
}
