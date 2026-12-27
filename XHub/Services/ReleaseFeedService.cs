using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using XHub.Infrastructure;
using XHub.Models;
using XHub.Platform;

namespace XHub.Services;

/// <summary>One installable release row for the "可安装" section (§3.3).</summary>
public sealed record ReleaseEntry(
    string CanonicalVersion,
    string DisplayVersion,
    string Channel,
    DateTime PublishedAtUtc,
    string DownloadUrl,
    long Size,
    string Sha256,
    string EditorPath,
    int MinHubProtocol,
    string NotesUrl);

/// <summary>Typed on-disk cache schema for <c>release-cache.json</c> (consistent camelCase JSON).</summary>
internal sealed class ReleaseCacheData
{
    public DateTimeOffset FetchedUtc { get; set; }
    public string ETag { get; set; } = "";
    public List<ReleaseEntry> Entries { get; set; } = [];
    public Dictionary<string, ReleaseEntry> TagManifests { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Fetches and caches the release feed (§5). Production discovers release tags from GitHub's
/// rate-limit-free <c>releases.atom</c> feed and downloads each release's
/// <c>xengine-release.json</c> directly (falling back to the REST API with <c>ETag</c>
/// conditional requests). <c>--feed</c> (or <c>XHUB_FEED_URL</c>) points the service at a
/// controlled test source serving a single manifest directly. Entries are version-sorted
/// semantically; unparsable or manifest-less releases are skipped.
/// </summary>
public sealed class ReleaseFeedService
{
    public const string GitHubReleasesUrl = "https://api.github.com/repos/FlameskyDexive/XEngine/releases";
    private const int MaxAtomTags = 20;
    private const int MaxParallelManifestFetches = 4;
    private static readonly TimeSpan CacheTtl = TimeSpan.FromHours(6);

    private static readonly JsonSerializerOptions CacheJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
    };

    private static readonly JsonSerializerOptions ManifestJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly HttpClient _http;
    private readonly string _cacheFile;
    private readonly string? _feedOverride;
    private List<ReleaseEntry>? _cached;
    private Dictionary<string, ReleaseEntry> _tagManifests = new(StringComparer.OrdinalIgnoreCase);
    private string _apiEtag = "";
    private bool _cacheLoaded;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ReleaseFeedService(string? feedOverride = null, HttpClient? http = null, string? cacheFile = null)
    {
        _feedOverride = feedOverride ?? Environment.GetEnvironmentVariable("XHUB_FEED_URL");
        _http = http ?? new HttpClient();
        _http.DefaultRequestHeaders.UserAgent.TryParseAdd($"XEngine-XHub/{VersionInfo.CurrentVersion.Canonical}");
        if (_http.Timeout == TimeSpan.FromSeconds(100))
            _http.Timeout = TimeSpan.FromSeconds(30);
        _cacheFile = cacheFile ?? Path.Combine(AppPaths.Root, "release-cache.json");
    }

    /// <summary>Entries sorted newest-first (semantic order); empty when offline and uncached.</summary>
    public IReadOnlyList<ReleaseEntry> CachedEntries => _cached ?? [];

    public DateTimeOffset? LastFetchUtc { get; private set; }

    public bool LastFetchSucceeded { get; private set; }

    public bool UsedStaleCache { get; private set; }

    public string LastFetchError { get; private set; } = "";

    public bool IsCacheFresh => LastFetchUtc != null && DateTimeOffset.UtcNow - LastFetchUtc < CacheTtl;

    /// <summary>Returns cached entries when fresh; otherwise refreshes (offline → stale cache → empty).</summary>
    public async Task<IReadOnlyList<ReleaseEntry>> GetEntriesAsync(bool forceRefresh, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (!_cacheLoaded)
            {
                LoadCache();
                _cacheLoaded = true;
            }

            if (!forceRefresh && _cached != null && _cached.Count > 0 && IsCacheFresh)
            {
                LastFetchSucceeded = true;
                UsedStaleCache = false;
                LastFetchError = "";
                return _cached;
            }

            (List<ReleaseEntry>? fresh, string error) = await FetchAsync(forceRefresh, ct);
            if (fresh != null)
            {
                _cached = fresh;
                LastFetchUtc = DateTimeOffset.UtcNow;
                LastFetchSucceeded = true;
                UsedStaleCache = false;
                LastFetchError = "";
                SaveCache();
                return _cached;
            }

            LastFetchSucceeded = false;
            LastFetchError = error;
            UsedStaleCache = _cached != null && _cached.Count > 0;
            return _cached ?? [];
        }
        finally
        {
            _gate.Release();
        }
    }

    public ReleaseEntry? Find(string canonicalVersion)
    {
        foreach (ReleaseEntry entry in CachedEntries)
            if (string.Equals(entry.CanonicalVersion, canonicalVersion, StringComparison.OrdinalIgnoreCase))
                return entry;
        return null;
    }

    private async Task<(List<ReleaseEntry>? Entries, string Error)> FetchAsync(bool forceRefresh, CancellationToken ct)
    {
        if (_feedOverride != null)
        {
            (ReleaseManifest? direct, string directError) = await FetchManifestAsync(_feedOverride, ct);
            if (direct == null)
                return (null, directError.Length > 0 ? directError : "Manifest unavailable");
            ReleaseEntry? single = ToEntry(direct);
            return single == null
                ? (null, "Manifest does not match current platform")
                : (SortEntries([single]), "");
        }

        // Primary path: Atom feed + direct release manifest URLs (does not consume REST API quota).
        (List<ReleaseEntry>? fromAtom, string atomError) = await FetchViaAtomAsync(forceRefresh, ct);
        if (fromAtom != null)
            return (fromAtom, "");

        // Fallback path: GitHub REST API with conditional ETag (304 responses do not consume quota).
        (List<ReleaseEntry>? fromApi, string apiError) = await FetchViaApiAsync(ct);
        if (fromApi != null)
            return (fromApi, "");

        string combined = !string.IsNullOrWhiteSpace(apiError) ? apiError
            : !string.IsNullOrWhiteSpace(atomError) ? atomError
            : "Unknown network error";
        return (null, combined);
    }

    private async Task<(List<ReleaseEntry>? Entries, string Error)> FetchViaAtomAsync(bool forceRefresh, CancellationToken ct)
    {
        try
        {
            using HttpRequestMessage request = GitHubReleaseFeed.CreateGet(
                GitHubReleaseFeed.ReleasesAtomUrl, accept: "application/atom+xml, application/xml, text/xml");
            using HttpResponseMessage response = await _http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                string err = $"HTTP {(int)response.StatusCode}";
                HubLog.Warning($"Release Atom feed failed: {err}");
                return (null, err);
            }

            string xml = await response.Content.ReadAsStringAsync(ct);
            IReadOnlyList<ReleaseTagInfo> tags = GitHubReleaseFeed.ParseAtomFeed(xml, MaxAtomTags);
            if (tags.Count == 0)
            {
                HubLog.Warning("Release Atom feed returned no tags.");
                return (null, "Empty release feed");
            }

            var fetchedMap = new System.Collections.Concurrent.ConcurrentDictionary<string, ReleaseEntry>(StringComparer.OrdinalIgnoreCase);
            var throttler = new SemaphoreSlim(MaxParallelManifestFetches, MaxParallelManifestFetches);
            var tasks = new List<Task>(tags.Count);

            foreach (ReleaseTagInfo tagInfo in tags)
            {
                string tag = tagInfo.Tag;
                if (!forceRefresh && _tagManifests.TryGetValue(tag, out ReleaseEntry? cachedEntry))
                {
                    fetchedMap[tag] = cachedEntry;
                    continue;
                }

                tasks.Add(Task.Run(async () =>
                {
                    await throttler.WaitAsync(ct);
                    try
                    {
                        string manifestUrl = GitHubReleaseFeed.ManifestUrlForTag(tag);
                        (ReleaseManifest? manifest, _) = await FetchManifestAsync(manifestUrl, ct);
                        ReleaseEntry? entry = ToEntry(manifest);
                        if (entry != null)
                        {
                            fetchedMap[tag] = entry;
                        }
                        else if (_tagManifests.TryGetValue(tag, out ReleaseEntry? prior))
                        {
                            // Keep prior cached entry if this tag's manifest temporarily failed.
                            fetchedMap[tag] = prior;
                        }
                    }
                    finally
                    {
                        throttler.Release();
                    }
                }, ct));
            }

            await Task.WhenAll(tasks);

            if (fetchedMap.Count == 0)
                return (null, "No installable release manifests found");

            var updatedTagMap = new Dictionary<string, ReleaseEntry>(StringComparer.OrdinalIgnoreCase);
            var entries = new List<ReleaseEntry>(fetchedMap.Count);
            foreach (KeyValuePair<string, ReleaseEntry> kv in fetchedMap)
            {
                updatedTagMap[kv.Key] = kv.Value;
                entries.Add(kv.Value);
            }
            _tagManifests = updatedTagMap;
            return (SortEntries(entries), "");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return (null, "Canceled");
        }
        catch (Exception ex)
        {
            HubLog.Warning($"Release Atom fetch failed: {ex.Message}");
            return (null, ex.Message);
        }
    }

    private async Task<(List<ReleaseEntry>? Entries, string Error)> FetchViaApiAsync(CancellationToken ct)
    {
        try
        {
            using HttpRequestMessage request = GitHubReleaseFeed.CreateGet(
                GitHubReleasesUrl, accept: "application/vnd.github+json",
                etag: _cached is { Count: > 0 } ? _apiEtag : null);
            using HttpResponseMessage response = await _http.SendAsync(request, ct);

            if (response.StatusCode == HttpStatusCode.NotModified && _cached != null)
                return (new List<ReleaseEntry>(_cached), "");

            if (!response.IsSuccessStatusCode)
            {
                string err = $"HTTP {(int)response.StatusCode}";
                HubLog.Warning($"Release feed listing failed: {(int)response.StatusCode}.");
                return (null, err);
            }

            if (response.Headers.ETag?.Tag is { Length: > 0 } etag)
                _apiEtag = etag;

            await using Stream stream = await response.Content.ReadAsStreamAsync(ct);
            using JsonDocument doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            var entries = new List<ReleaseEntry>();
            foreach (JsonElement release in doc.RootElement.EnumerateArray())
            {
                if (release.TryGetProperty("draft", out JsonElement draft) && draft.GetBoolean()) continue;
                string? manifestUrl = FindManifestAssetUrl(release);
                if (manifestUrl == null) continue;
                (ReleaseManifest? manifest, _) = await FetchManifestAsync(manifestUrl, ct);
                ReleaseEntry? entry = ToEntry(manifest);
                if (entry != null) entries.Add(entry);
            }
            return (SortEntries(entries), "");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return (null, "Canceled");
        }
        catch (Exception ex)
        {
            HubLog.Warning($"Release feed fetch failed: {ex.Message}");
            return (null, ex.Message);
        }
    }

    private async Task<(ReleaseManifest? Manifest, string Error)> FetchManifestAsync(string url, CancellationToken ct)
    {
        try
        {
            using HttpRequestMessage request = GitHubReleaseFeed.CreateGet(url, accept: "application/json");
            using HttpResponseMessage response = await _http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                string err = $"HTTP {(int)response.StatusCode}";
                HubLog.Warning($"Manifest fetch failed for {url}: {err}");
                return (null, err);
            }
            string json = await response.Content.ReadAsStringAsync(ct);
            return (JsonSerializer.Deserialize<ReleaseManifest>(json, ManifestJsonOptions), "");
        }
        catch (Exception ex)
        {
            HubLog.Warning($"Manifest fetch failed for {url}: {ex.Message}");
            return (null, ex.Message);
        }
    }

    private static string? FindManifestAssetUrl(JsonElement release)
    {
        if (!release.TryGetProperty("assets", out JsonElement assets) || assets.ValueKind != JsonValueKind.Array)
            return null;
        foreach (JsonElement asset in assets.EnumerateArray())
        {
            if (!asset.TryGetProperty("name", out JsonElement name)) continue;
            if (string.Equals(name.GetString(), "xengine-release.json", StringComparison.OrdinalIgnoreCase))
            {
                if (asset.TryGetProperty("browser_download_url", out JsonElement url) && url.ValueKind == JsonValueKind.String)
                    return url.GetString();
            }
        }
        return null;
    }

    internal static ReleaseEntry? ToEntry(ReleaseManifest? manifest)
    {
        if (manifest == null || manifest.CanonicalVersion.Length == 0) return null;
        if (!EngineVersion.TryParse(manifest.CanonicalVersion, out EngineVersion? version)) return null;
        if (!manifest.Rids.TryGetValue(CurrentRid, out ReleaseRid? rid) || rid.Url.Length == 0) return null;
        string channel = version.Channel; // §4.2: channel comes from the version itself
        string editorPath = manifest.EditorPath;
        if (manifest.EditorPaths != null
            && manifest.EditorPaths.TryGetValue(CurrentRid, out string? ridEditorPath)
            && !string.IsNullOrWhiteSpace(ridEditorPath))
        {
            editorPath = ridEditorPath;
        }
        return new ReleaseEntry(version.Canonical, manifest.DisplayVersion, channel,
            manifest.PublishedAtUtc, rid.Url, rid.Size, rid.Sha256, editorPath,
            manifest.MinHubProtocol, manifest.NotesUrl);
    }

    public static string CurrentRid =>
        System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture switch
        {
            System.Runtime.InteropServices.Architecture.X64 => OperatingSystem.IsWindows() ? "win-x64"
                : OperatingSystem.IsMacOS() ? "osx-x64" : "linux-x64",
            System.Runtime.InteropServices.Architecture.Arm64 => OperatingSystem.IsWindows() ? "win-arm64"
                : OperatingSystem.IsMacOS() ? "osx-arm64" : "linux-arm64",
            _ => "unknown",
        };

    private static List<ReleaseEntry> SortEntries(List<ReleaseEntry> entries)
    {
        // Semantic ordering (§4.2), newest first; deduplicate by canonical version just in case.
        entries.Sort((a, b) =>
        {
            bool aOk = EngineVersion.TryParse(a.CanonicalVersion, out EngineVersion? av);
            bool bOk = EngineVersion.TryParse(b.CanonicalVersion, out EngineVersion? bv);
            if (!aOk && !bOk) return 0;
            if (!aOk) return 1;
            if (!bOk) return -1;
            return bv!.CompareTo(av);
        });
        var unique = new List<ReleaseEntry>(entries.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ReleaseEntry entry in entries)
        {
            if (seen.Add(entry.CanonicalVersion))
                unique.Add(entry);
        }
        return unique;
    }

    private void LoadCache()
    {
        try
        {
            if (!File.Exists(_cacheFile)) return;
            string json = File.ReadAllText(_cacheFile);
            ReleaseCacheData? data = JsonSerializer.Deserialize<ReleaseCacheData>(json, CacheJsonOptions);
            if (data?.Entries == null || data.Entries.Count == 0)
                return;

            _cached = SortEntries(data.Entries);
            _apiEtag = data.ETag ?? "";
            _tagManifests = data.TagManifests != null
                ? new Dictionary<string, ReleaseEntry>(data.TagManifests, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, ReleaseEntry>(StringComparer.OrdinalIgnoreCase);
            LastFetchUtc = data.FetchedUtc;
        }
        catch (Exception ex)
        {
            HubLog.Warning($"Release cache unreadable: {ex.Message}");
        }
    }

    private void SaveCache()
    {
        try
        {
            var data = new ReleaseCacheData
            {
                FetchedUtc = LastFetchUtc ?? DateTimeOffset.UtcNow,
                ETag = _apiEtag,
                Entries = [.. CachedEntries],
                TagManifests = _tagManifests,
            };
            string json = JsonSerializer.Serialize(data, CacheJsonOptions);
            Directory.CreateDirectory(Path.GetDirectoryName(_cacheFile)!);
            File.WriteAllText(_cacheFile, json);
        }
        catch (Exception ex)
        {
            HubLog.Warning($"Release cache write failed: {ex.Message}");
        }
    }
}
