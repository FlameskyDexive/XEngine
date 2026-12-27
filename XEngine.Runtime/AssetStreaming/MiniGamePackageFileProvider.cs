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

    private readonly Dictionary<string, byte[]> _files = new(StringComparer.Ordinal);
    private readonly HashSet<string> _indexedPaths = new(StringComparer.Ordinal);
    private readonly Func<string, byte[]?>? _hostReader;
    private readonly string _rootPrefix;
    private readonly string? _cdnBaseUrl;
    private readonly object _gate = new();
    private bool _indexLoaded;
    private bool _disposed;

    public MiniGamePackageFileProvider(
        Func<string, byte[]?>? hostReader = null,
        string rootPrefix = "cdn",
        string? cdnBaseUrl = null)
    {
        _hostReader = hostReader;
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

    public string? CdnBaseUrl => _cdnBaseUrl;

    public int FileCount
    {
        get
        {
            lock (_gate)
                return _files.Count;
        }
    }

    public void Add(string path, byte[] data)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        string normalized = AssetStreamPath.Normalize(path);
        ArgumentNullException.ThrowIfNull(data);
        byte[] copy = new byte[data.Length];
        Buffer.BlockCopy(data, 0, copy, 0, data.Length);
        lock (_gate)
        {
            _files[normalized] = copy;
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
                    _files[normalized] = loaded;
                    _indexedPaths.Add(normalized);
                }
                return new MemoryStream(loaded, writable: false);
            }
        }

        return null;
    }

    public async XTask<Stream?> OpenReadAsync(
        string path,
        CancellationToken cancellationToken = default,
        string? cacheKey = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Stream? local = OpenRead(path);
        if (local != null)
            return local;

        if (string.IsNullOrEmpty(_cdnBaseUrl))
            return null;

        string normalized = AssetStreamPath.Normalize(path);
        string[] segments = normalized.Split('/');
        var encoded = new StringBuilder(normalized.Length + 16);
        for (int i = 0; i < segments.Length; i++)
        {
            if (i > 0) encoded.Append('/');
            encoded.Append(Uri.EscapeDataString(segments[i]));
        }
        string url = _cdnBaseUrl + "/" + encoded;
        string effectiveCacheKey = string.IsNullOrWhiteSpace(cacheKey) ? normalized : cacheKey;
        MiniGameDownloadResult result = await MiniGameHostBridge.DownloadAsync(url, effectiveCacheKey);
        if (!result.Success || result.Data == null)
            return null;

        lock (_gate)
        {
            _files[normalized] = result.Data;
            _indexedPaths.Add(normalized);
        }
        return new MemoryStream(result.Data, writable: false);
    }

    public IReadOnlyList<string> GetFilesRecursive(string directory, string extension)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        EnsurePackageIndexLoaded();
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
        }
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
