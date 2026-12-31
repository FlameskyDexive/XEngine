// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;

using XEngine.Async;
using XEngine.Runtime.Platforms.Browser;

namespace XEngine.Runtime.AssetStreaming;

/// <summary>
/// Package &amp; subpackage file provider for WeChat / Douyin mini-games.
/// Supports in-memory staged files, lazy synchronous reads from <c>getFileSystemManager().readFileSync</c>
/// via a host callback, build-time <c>package-index.json</c> enumeration, and asynchronous remote CDN
/// downloads via <see cref="MiniGameHostBridge.DownloadAsync"/>.
/// Runtime wasm itself is never stored here — that stays on <c>WXWebAssembly</c> / <c>TTWebAssembly</c>.
/// </summary>
public sealed class MiniGamePackageFileProvider : IAssetStreamProvider
{
    public const string PackageIndexFileName = "package-index.json";
    public const string SubpackageMapFileName = "subpackage-map.json";
    public const string TextureVariantsFileName = WebTextureVariantResolver.ManifestFileName;

    private readonly record struct SubpackageFileRoute(string SubpackageName, string PhysicalPath);

    private readonly Dictionary<string, byte[]> _files = new(StringComparer.Ordinal);
    private readonly HashSet<string> _indexedPaths = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SubpackageFileRoute> _subpackageRoutes = new(StringComparer.Ordinal);
    private readonly HashSet<string> _loadedSubpackages = new(StringComparer.Ordinal) { "cdn", "sub-start" };
    private readonly WebTextureVariantResolver _textureVariants = new();
    private readonly Func<string, byte[]?>? _hostReader;
    private readonly Func<string, CancellationToken, XTask<bool>>? _subpackageLoader;
    private readonly string _rootPrefix;
    private readonly string? _cdnBaseUrl;
    private readonly object _gate = new();
    private WebTextureVariantTier _preferredTextureTier = WebTextureVariantTier.Fallback;
    private bool _indexLoaded;
    private bool _subpackageMapLoaded;
    private bool _textureVariantsLoaded;
    private bool _disposed;

    public MiniGamePackageFileProvider(
        Func<string, byte[]?>? hostReader = null,
        string rootPrefix = "cdn",
        string? cdnBaseUrl = null,
        Func<string, CancellationToken, XTask<bool>>? subpackageLoader = null)
    {
        _hostReader = hostReader;
        _subpackageLoader = subpackageLoader;
        _rootPrefix = string.IsNullOrWhiteSpace(rootPrefix) ? string.Empty : rootPrefix.Replace('\\', '/').Trim('/');
        _cdnBaseUrl = string.IsNullOrWhiteSpace(cdnBaseUrl) ? null : cdnBaseUrl.Trim().TrimEnd('/');
    }

    public MiniGamePackageFileProvider(IReadOnlyDictionary<string, byte[]> files)
        : this(hostReader: null, rootPrefix: "cdn", cdnBaseUrl: null)
    {
        ArgumentNullException.ThrowIfNull(files);
        foreach (KeyValuePair<string, byte[]> pair in files)
            Add(pair.Key, pair.Value);
    }

    public string Description => "minigame-package";

    public bool HasCdnBaseUrl => !string.IsNullOrEmpty(_cdnBaseUrl);

    public bool HasSubpackageRoutes
    {
        get
        {
            EnsureSubpackageMapLoaded();
            lock (_gate)
                return _subpackageRoutes.Count > 0;
        }
    }

    public bool HasAsyncBacking => HasCdnBaseUrl || HasSubpackageRoutes;

    public WebTextureVariantTier PreferredTextureTier
    {
        get
        {
            lock (_gate)
                return _preferredTextureTier;
        }
    }

    public void ConfigureTextureVariantTier(WebTextureVariantTier tier)
    {
        lock (_gate)
            _preferredTextureTier = tier;
    }

    public string? CdnBaseUrl => _cdnBaseUrl;

    public int FileCount
    {
        get
        {
            lock (_gate)
                return _files.Count;
        }
    }

    public void Add(string path, byte[] data) => Store(path, data, takeOwnership: false);

    internal void AddOwned(string path, byte[] data) => Store(path, data, takeOwnership: true);

    private void Store(string path, byte[] data, bool takeOwnership)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        string normalized = AssetStreamPath.Normalize(path);
        ArgumentNullException.ThrowIfNull(data);
        byte[] payload = takeOwnership ? data : (byte[])data.Clone();
        lock (_gate)
        {
            _files[normalized] = payload;
            _indexedPaths.Add(normalized);
        }
    }

    public Stream? OpenRead(string path)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        string normalized = AssetStreamPath.Normalize(path);
        lock (_gate)
        {
            if (_files.TryGetValue(normalized, out byte[]? value))
                return new MemoryStream(value, writable: false);
        }

        if (_hostReader != null)
        {
            byte[]? loaded = TryReadFromHost(normalized);
            if (loaded != null)
            {
                lock (_gate)
                {
                    if (!IsWorldPage(normalized)) _files[normalized] = loaded;
                    _indexedPaths.Add(normalized);
                }
                return new MemoryStream(loaded, writable: false);
            }

            EnsureSubpackageMapLoaded();
            SubpackageFileRoute route = default;
            bool hasLoadedRoute = false;
            lock (_gate)
            {
                if (_subpackageRoutes.TryGetValue(normalized, out route) &&
                    _loadedSubpackages.Contains(route.SubpackageName))
                {
                    hasLoadedRoute = true;
                }
            }

            if (hasLoadedRoute)
            {
                byte[]? routed = _hostReader(route.PhysicalPath);
                if (routed != null)
                {
                    lock (_gate)
                    {
                        if (!IsWorldPage(normalized)) _files[normalized] = routed;
                        _indexedPaths.Add(normalized);
                    }
                    return new MemoryStream(routed, writable: false);
                }
            }
        }

        return null;
    }

    // A third optional parameter does not implement the two-parameter
    // interface member. Calls through the VFS must reach subpackage/CDN IO.
    XTask<Stream?> IAssetStreamProvider.OpenReadAsync(string path, CancellationToken cancellationToken)
        => OpenReadAsync(path, cancellationToken);

    private static bool IsWorldPage(string path) =>
        path.StartsWith("WorldPages/", StringComparison.Ordinal)
        || path.StartsWith("Content/WorldPages/", StringComparison.Ordinal);

    public async XTask<Stream?> OpenReadAsync(
        string path,
        CancellationToken cancellationToken = default,
        string? cacheKey = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Stream? local = OpenRead(path);
        if (local != null)
            return local;

        string normalized = AssetStreamPath.Normalize(path);
        if (_hostReader != null)
        {
            EnsureSubpackageMapLoaded();
            SubpackageFileRoute route;
            bool hasRoute;
            bool alreadyLoaded;
            lock (_gate)
            {
                hasRoute = _subpackageRoutes.TryGetValue(normalized, out route);
                alreadyLoaded = hasRoute && _loadedSubpackages.Contains(route.SubpackageName);
            }

            if (hasRoute)
            {
                if (!alreadyLoaded)
                {
                    bool subOk = _subpackageLoader != null
                        ? await _subpackageLoader(route.SubpackageName, cancellationToken)
                        : await MiniGameHostBridge.LoadSubpackageAsync(route.SubpackageName, cancellationToken);
                    if (subOk)
                    {
                        lock (_gate)
                            _loadedSubpackages.Add(route.SubpackageName);
                    }
                }

                byte[]? subData = _hostReader(route.PhysicalPath);
                if (subData != null)
                {
                    lock (_gate)
                    {
                        if (!IsWorldPage(normalized)) _files[normalized] = subData;
                        _indexedPaths.Add(normalized);
                    }
                    return new MemoryStream(subData, writable: false);
                }
            }
        }

        if (string.IsNullOrEmpty(_cdnBaseUrl))
            return null;

        EnsureTextureVariantsLoaded();
        var downloadCandidates = new List<string>(4);
        WebTextureVariantTier tier;
        bool hasVariantCandidates;
        lock (_gate)
        {
            tier = _preferredTextureTier;
            hasVariantCandidates = _textureVariants.Count > 0 &&
                _textureVariants.TryGetCandidatePaths(normalized, tier, downloadCandidates);
        }

        if (!hasVariantCandidates)
            downloadCandidates.Add(normalized);

        for (int c = 0; c < downloadCandidates.Count; c++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string candidate = downloadCandidates[c];
            string[] segments = candidate.Split('/');
            var encoded = new StringBuilder(candidate.Length + 16);
            for (int i = 0; i < segments.Length; i++)
            {
                if (i > 0) encoded.Append('/');
                encoded.Append(Uri.EscapeDataString(segments[i]));
            }
            string url = _cdnBaseUrl + "/" + encoded;
            string effectiveCacheKey = string.IsNullOrWhiteSpace(cacheKey)
                ? candidate
                : (string.Equals(candidate, normalized, StringComparison.Ordinal) ? cacheKey : $"{cacheKey}.{tier}");
            MiniGameDownloadResult result = await MiniGameHostBridge.DownloadAsync(url, effectiveCacheKey);
            if (result.Success && result.Data != null)
            {
                lock (_gate)
                {
                    if (!IsWorldPage(normalized)) _files[normalized] = result.Data;
                    _indexedPaths.Add(normalized);
                }
                return new MemoryStream(result.Data, writable: false);
            }
        }

        return null;
    }

    public IReadOnlyList<string> GetFilesRecursive(string directory, string extension)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        EnsurePackageIndexLoaded();
        EnsureSubpackageMapLoaded();
        string normalizedDirectory = AssetStreamPath.Normalize(directory, allowEmpty: true);
        string normalizedExtension = AssetStreamPath.NormalizeExtension(extension);
        string prefix = normalizedDirectory.Length == 0 ? string.Empty : normalizedDirectory + "/";
        var result = new List<string>();
        lock (_gate)
        {
            foreach (string path in _indexedPaths)
            {
                if (!path.StartsWith(prefix, StringComparison.Ordinal) ||
                    !path.EndsWith(normalizedExtension, StringComparison.Ordinal))
                {
                    continue;
                }
                result.Add(path);
            }
        }

        result.Sort(StringComparer.Ordinal);
        return result;
    }

    public IReadOnlyList<string> GetFiles(string directory, string extension)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        EnsurePackageIndexLoaded();
        EnsureSubpackageMapLoaded();
        string normalizedDirectory = AssetStreamPath.Normalize(directory, allowEmpty: true);
        string normalizedExtension = AssetStreamPath.NormalizeExtension(extension);
        string prefix = normalizedDirectory.Length == 0 ? string.Empty : normalizedDirectory + "/";
        var result = new List<string>();
        lock (_gate)
        {
            foreach (string path in _indexedPaths)
            {
                if (!path.StartsWith(prefix, StringComparison.Ordinal) ||
                    !path.EndsWith(normalizedExtension, StringComparison.Ordinal))
                {
                    continue;
                }

                string remainder = path[prefix.Length..];
                if (!remainder.Contains('/'))
                    result.Add(path);
            }
        }

        result.Sort(StringComparer.Ordinal);
        return result;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        lock (_gate)
        {
            _files.Clear();
            _indexedPaths.Clear();
            _subpackageRoutes.Clear();
            _loadedSubpackages.Clear();
        }
    }

    private void EnsureSubpackageMapLoaded()
    {
        lock (_gate)
        {
            if (_subpackageMapLoaded)
                return;
            _subpackageMapLoaded = true;
        }

        byte[]? mapBytes = null;
        lock (_gate)
            _files.TryGetValue(SubpackageMapFileName, out mapBytes);

        if (mapBytes == null && _hostReader != null)
        {
            mapBytes = _hostReader(SubpackageMapFileName)
                ?? (string.IsNullOrEmpty(_rootPrefix) ? null : _hostReader(_rootPrefix + "/" + SubpackageMapFileName))
                ?? _hostReader("sub-start/" + SubpackageMapFileName);
        }

        if (mapBytes == null || mapBytes.Length == 0)
            return;

        try
        {
            using JsonDocument doc = JsonDocument.Parse(Encoding.UTF8.GetString(mapBytes));
            JsonElement root = doc.RootElement;
            lock (_gate)
            {
                if (root.TryGetProperty("bootSubpackages", out JsonElement bootEl) && bootEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement item in bootEl.EnumerateArray())
                    {
                        string? name = item.GetString();
                        if (!string.IsNullOrWhiteSpace(name))
                            _loadedSubpackages.Add(name.Trim().Trim('/'));
                    }
                }

                if (root.TryGetProperty("files", out JsonElement filesEl) && filesEl.ValueKind == JsonValueKind.Object)
                {
                    foreach (JsonProperty prop in filesEl.EnumerateObject())
                    {
                        if (prop.Value.ValueKind != JsonValueKind.Object)
                            continue;
                        string? sub = prop.Value.TryGetProperty("subpackage", out JsonElement sEl) ? sEl.GetString() : null;
                        string? phys = prop.Value.TryGetProperty("path", out JsonElement pEl) ? pEl.GetString() : null;
                        if (string.IsNullOrWhiteSpace(sub) || string.IsNullOrWhiteSpace(phys))
                            continue;
                        string logical = AssetStreamPath.Normalize(prop.Name);
                        _subpackageRoutes[logical] = new SubpackageFileRoute(sub.Trim().Trim('/'), phys.Replace('\\', '/').TrimStart('/'));
                        _indexedPaths.Add(logical);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[MiniGamePackageFileProvider] Failed to parse " + SubpackageMapFileName + ": " + ex.Message);
        }
    }

    private void EnsureTextureVariantsLoaded()
    {
        lock (_gate)
        {
            if (_textureVariantsLoaded)
                return;
            _textureVariantsLoaded = true;
        }

        byte[]? raw = null;
        lock (_gate)
            _files.TryGetValue(TextureVariantsFileName, out raw);

        if (raw == null && _hostReader != null)
        {
            raw = _hostReader(TextureVariantsFileName)
                ?? (string.IsNullOrEmpty(_rootPrefix) ? null : _hostReader(_rootPrefix + "/" + TextureVariantsFileName))
                ?? _hostReader("sub-start/" + TextureVariantsFileName);
        }

        if (raw == null || raw.Length == 0)
            return;

        string json = Encoding.UTF8.GetString(raw);
        lock (_gate)
            _textureVariants.TryLoadManifestJson(json);
    }

    private byte[]? TryReadFromHost(string normalized)
    {
        if (_hostReader == null)
            return null;
        string prefixed = string.IsNullOrEmpty(_rootPrefix)
            ? normalized
            : _rootPrefix + "/" + normalized;
        byte[]? data = _hostReader(prefixed);
        if (data != null)
            return data;
        // Mini-game code packages filter unknown extensions (e.g. .xenginepak, .xshader, .yaml);
        // WebAssetPackager stores those under a .bin suffix while preserving logical names.
        if (!normalized.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
        {
            data = _hostReader(prefixed + ".bin");
            if (data != null)
                return data;
        }
        if (string.IsNullOrEmpty(_rootPrefix))
            return null;
        data = _hostReader(normalized);
        if (data != null)
            return data;
        return normalized.EndsWith(".bin", StringComparison.OrdinalIgnoreCase)
            ? null
            : _hostReader(normalized + ".bin");
    }

    private void EnsurePackageIndexLoaded()
    {
        lock (_gate)
        {
            if (_indexLoaded)
                return;
            _indexLoaded = true;
        }

        byte[]? indexBytes = null;
        lock (_gate)
            _files.TryGetValue(PackageIndexFileName, out indexBytes);

        indexBytes ??= TryReadFromHost(PackageIndexFileName);
        if (indexBytes == null || indexBytes.Length == 0)
            return;

        try
        {
            using JsonDocument doc = JsonDocument.Parse(Encoding.UTF8.GetString(indexBytes));
            if (!doc.RootElement.TryGetProperty("files", out JsonElement filesEl) ||
                filesEl.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            lock (_gate)
            {
                foreach (JsonElement item in filesEl.EnumerateArray())
                {
                    string? raw = item.GetString();
                    if (string.IsNullOrWhiteSpace(raw))
                        continue;
                    _indexedPaths.Add(AssetStreamPath.Normalize(raw));
                }
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[MiniGamePackageFileProvider] Failed to parse " + PackageIndexFileName + ": " + ex.Message);
        }
    }
}
