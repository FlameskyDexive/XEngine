// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;

using XEngine.Async;
using XEngine.Runtime.AssetBundles;
using XEngine.Runtime.AssetStreaming;
using XEngine.Runtime.RHI;
using XEngine.Runtime.RHI.Shaders;

namespace XEngine.Runtime.Platforms.Browser;

/// <summary>
/// Mounts web content at <c>Assets/</c>. Browser uses a fetch-backed
/// <see cref="HttpAssetStreamProvider"/> (same-origin wwwroot, not a CDN for runtime wasm).
/// WeChat / Douyin use <see cref="MiniGamePackageFileProvider"/> backed by the native host bridge
/// (<c>getFileSystemManager().readFileSync</c> + <c>downloadFile</c> cache).
/// </summary>
public static class BrowserAssetHost
{
    public static AssetVirtualFileSystem? FileSystem { get; private set; }

    public static HttpAssetStreamProvider? Content { get; private set; }

    public static MiniGamePackageFileProvider? Package { get; private set; }

    public static void Install(string baseHref, string contentPrefix = "Content/")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseHref);
        var http = new HttpClient { BaseAddress = new Uri(EnsureTrailingSlash(baseHref), UriKind.Absolute) };
        Install(http, contentPrefix, ownsClient: true);
    }

    public static void Install(HttpClient httpClient, string contentPrefix = "Content/", bool ownsClient = false)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        Shutdown();
        Content = new HttpAssetStreamProvider(httpClient, contentPrefix, catalog: null, ownsClient);
        var vfs = new AssetVirtualFileSystem();
        vfs.MountProvider("Assets", Content, ownsProvider: true);
        FileSystem = vfs;
    }

    /// <summary>
    /// Mini-game in-package mount. Optional <paramref name="cdnClient"/> is the AssetPlayMode.Web
    /// HTTP path for tests / browser CDN; WeChat/Douyin JS must not fetch runtime wasm through it.
    /// </summary>
    public static void InstallPackage(
        HttpClient? cdnClient = null,
        string cdnPrefix = "cdn/",
        bool ownsCdnClient = false,
        Func<string, byte[]?>? hostReader = null,
        string? cdnBaseUrl = null)
    {
        Func<string, byte[]?> effectiveReader = hostReader
            ?? (static rel => MiniGameHostBridge.TryReadPackageFile(rel, out byte[]? b) ? b : null);
        string? effectiveCdn = string.IsNullOrWhiteSpace(cdnBaseUrl)
            ? Environment.GetEnvironmentVariable("XENGINE_CDN_BASE_URL")
            : cdnBaseUrl;

        MiniGamePackageFileProvider package = new(effectiveReader, rootPrefix: "cdn", cdnBaseUrl: effectiveCdn);
        HttpAssetStreamProvider? cdn = cdnClient == null
            ? null
            : new HttpAssetStreamProvider(cdnClient, cdnPrefix, catalog: null, ownsCdnClient);
        Shutdown();
        Package = package;
        Content = cdn;
        var vfs = new AssetVirtualFileSystem();
        vfs.MountProvider("Assets", package, ownsProvider: true);
        if (cdn != null)
            vfs.MountProvider("Cdn", cdn, ownsProvider: true);
        FileSystem = vfs;
    }

    /// <summary>
    /// Configures the mounted <see cref="MiniGamePackageFileProvider"/> with the active GPU's
    /// compressed texture tier (<c>ASTC &gt; ETC2 &gt; Fallback</c>) for multi-variant CDN negotiation.
    /// </summary>
    public static WebTextureVariantTier ConfigureTextureCapabilities(GraphicsDeviceCapabilities? capabilities = null)
    {
        GraphicsDeviceCapabilities? effective = capabilities ?? Graphics.Device?.Capabilities;
        WebTextureVariantTier tier = WebTextureVariantResolver.ResolvePreferredTier(effective);
        Package?.ConfigureTextureVariantTier(tier);
        return tier;
    }

    /// <summary>
    /// Binds <see cref="AssetDatabase.Current"/> to the mounted Web / MiniGame asset provider and
    /// configures <see cref="ShaderArtifactRuntimeLibrary"/> when an offline GLSL ES 3.00 catalog is present.
    /// </summary>
    public static bool BindPlayerIfConfigured(
        AssetPackagingMode packagingMode = AssetPackagingMode.LooseFiles,
        Guid defaultSceneGuid = default,
        string[]? bundlePackageRoots = null)
    {
        IAssetStreamProvider? provider = (IAssetStreamProvider?)Package ?? Content;
        if (provider == null)
            return false;

        bool hasContent = TryResolveContentBasePath(provider, packagingMode, bundlePackageRoots, out string contentBasePath);
        if (hasContent)
        {
            AssetDatabase.Current = packagingMode switch
            {
                AssetPackagingMode.LooseFiles or AssetPackagingMode.XEnginePak => new PlayerAssetBackend(
                    packagingMode,
                    provider,
                    basePath: contentBasePath),
                AssetPackagingMode.AssetBundle => CreateBundleBackend(provider, defaultSceneGuid, bundlePackageRoots),
                _ => throw new NotSupportedException(
                    $"Web/MiniGame player does not support {packagingMode} asset packaging."),
            };
        }

        using Stream? shaderStream = provider.OpenRead("Shaders/" + ShaderPackArchive.DefaultFileName)
            ?? provider.OpenRead("Shaders/catalog.xshadercatalog");
        if (shaderStream != null)
            ShaderArtifactRuntimeLibrary.Configure(provider, "Shaders");

        return hasContent;
    }

    public static void AddPackageFile(string path, byte[] data) =>
        AddPackageFile(path, data, takeOwnership: false);

    /// <summary>
    /// Mounts an in-memory package. Transfer ownership only for fresh, exclusive
    /// arrays. The caller must then never write to or pool the array again.
    /// </summary>
    public static void AddPackageFile(string path, byte[] data, bool takeOwnership)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(data);
        if (Package == null || FileSystem == null)
            InstallPackage();
        if (takeOwnership)
            Package!.AddOwned(path, data);
        else
            Package!.Add(path, data);
    }

    public static void Shutdown()
    {
        FileSystem?.Dispose();
        FileSystem = null;
        Content = null;
        Package = null;
    }

    private static AssetBackendBase CreateBundleBackend(
        IAssetStreamProvider provider,
        Guid defaultSceneGuid,
        string[]? bundlePackageRoots)
    {
        string[] roots = bundlePackageRoots != null && bundlePackageRoots.Length > 0
            ? bundlePackageRoots
            : DiscoverBundleRoots(provider);
        return BundleAssetBackend.CreateFromProvider(
            provider,
            roots,
            defaultSceneGuid,
            AssetBundlePlatform.Web)
            ?? throw new InvalidDataException("Web/MiniGame AssetBundle payload has no packages.");
    }

    private static bool TryResolveContentBasePath(
        IAssetStreamProvider provider,
        AssetPackagingMode mode,
        string[]? bundlePackageRoots,
        out string basePath)
    {
        basePath = "Content";
        if (mode == AssetPackagingMode.AssetBundle)
        {
            if (bundlePackageRoots != null && bundlePackageRoots.Length > 0)
                return true;
            return DiscoverBundleRoots(provider).Length > 0;
        }

        using Stream? manifest = provider.OpenRead("Content/asset_manifest.bin");
        if (manifest != null)
            return true;
        using Stream? rootManifest = provider.OpenRead("asset_manifest.bin");
        if (rootManifest != null)
        {
            basePath = string.Empty;
            return true;
        }
        return false;
    }

    private const int MaxConcurrentBundleDownloadsWeChat = 6;
    // Douyin enforces a hard maximum of 5 concurrent tt.downloadFile / tt.request tasks (errNo 21103 on overflow).
    private const int MaxConcurrentBundleDownloadsDouyin = 4;

    internal static int ResolveMaxConcurrentBundleDownloads() =>
        MiniGamePlatformService.Shared.PlatformKind == MiniGamePlatformKind.Douyin
            ? MaxConcurrentBundleDownloadsDouyin
            : MaxConcurrentBundleDownloadsWeChat;

    /// <summary>
    /// Downloads any remote CDN bundles required by <paramref name="assetGuid"/> (plus transitive
    /// dependencies) into the mounted <see cref="MiniGamePackageFileProvider"/> and registers them
    /// with <see cref="AssetStreamBuiltinStorage"/> so synchronous <c>LoadScene</c>/<c>LoadAsset</c>
    /// succeeds on single-threaded WASM hosts.
    /// </summary>
    public static async XTask<bool> PreloadAssetBundlesAsync(
        BundleAssetBackend backend,
        Guid assetGuid,
        CancellationToken cancellationToken = default,
        Action<int, int>? onProgress = null)
    {
        ArgumentNullException.ThrowIfNull(backend);
        if (!backend.TryResolveAssetBundles(
                assetGuid,
                out _,
                out AssetStreamBuiltinStorage storage,
                out IReadOnlyList<BundleInfo> bundles))
        {
            return false;
        }

        return await DownloadBundlesAsync(storage, bundles, assetGuid.ToString("D"), cancellationToken, onProgress);
    }

    /// <summary>
    /// Downloads any remote CDN bundles required by the packaged asset at <paramref name="assetPath"/>
    /// (plus transitive dependencies) so synchronous loads succeed on WASM / mini-game hosts.
    /// </summary>
    public static async XTask<bool> PreloadAssetByPathAsync(
        BundleAssetBackend backend,
        string assetPath,
        CancellationToken cancellationToken = default,
        Action<int, int>? onProgress = null)
    {
        ArgumentNullException.ThrowIfNull(backend);
        if (string.IsNullOrWhiteSpace(assetPath))
            return false;
        if (!backend.TryResolveAssetBundlesByPath(
                assetPath,
                out _,
                out AssetStreamBuiltinStorage storage,
                out IReadOnlyList<BundleInfo> bundles))
        {
            return false;
        }

        return await DownloadBundlesAsync(storage, bundles, assetPath, cancellationToken, onProgress);
    }

    /// <summary>
    /// Downloads all remote CDN bundles matching <paramref name="predicate"/> (plus transitive
    /// dependencies) across mounted packages.
    /// </summary>
    public static async XTask<bool> PreloadBundlesAsync(
        BundleAssetBackend backend,
        Func<BundleInfo, bool> predicate,
        string label = "filter",
        CancellationToken cancellationToken = default,
        Action<int, int>? onProgress = null)
    {
        ArgumentNullException.ThrowIfNull(backend);
        ArgumentNullException.ThrowIfNull(predicate);
        MiniGamePackageFileProvider? package = Package;
        if (package == null)
            return false;

        if (!backend.TryResolveBundlesByFilter(predicate, out var entries))
            return true;

        var pending = new List<(AssetStreamBuiltinStorage Storage, BundleInfo Bundle)>();
        for (int i = 0; i < entries.Count; i++)
        {
            if (!entries[i].Storage.IsBundleCached(entries[i].Bundle.BundleGuid))
                pending.Add(entries[i]);
        }

        if (pending.Count == 0)
            return true;

        (bool ok, long totalBytes) = await DownloadEntriesInBatchesAsync(package, pending, cancellationToken, onProgress);
        if (!ok)
            return false;

        Debug.Log($"[Web] Preloaded bundles ({label}): total={entries.Count} downloaded={pending.Count} bytes={totalBytes}");
        return true;
    }

    private static async XTask<bool> DownloadBundlesAsync(
        AssetStreamBuiltinStorage storage,
        IReadOnlyList<BundleInfo> bundles,
        string label,
        CancellationToken cancellationToken,
        Action<int, int>? onProgress)
    {
        MiniGamePackageFileProvider? package = Package;
        if (package == null)
            return false;

        var pending = new List<(AssetStreamBuiltinStorage Storage, BundleInfo Bundle)>();
        for (int i = 0; i < bundles.Count; i++)
        {
            BundleInfo bundle = bundles[i];
            if (!storage.IsBundleCached(bundle.BundleGuid))
                pending.Add((storage, bundle));
        }

        if (pending.Count == 0)
            return true;

        (bool ok, long totalBytes) = await DownloadEntriesInBatchesAsync(package, pending, cancellationToken, onProgress);
        if (!ok)
            return false;

        Debug.Log($"[Web] Preloaded asset {label}: bundles={bundles.Count} downloaded={pending.Count} bytes={totalBytes}");
        return true;
    }

    private static async XTask<(bool Ok, long TotalBytes)> DownloadEntriesInBatchesAsync(
        MiniGamePackageFileProvider package,
        List<(AssetStreamBuiltinStorage Storage, BundleInfo Bundle)> pending,
        CancellationToken cancellationToken,
        Action<int, int>? onProgress)
    {
        int total = pending.Count;
        int completed = 0;
        long totalBytes = 0;
        onProgress?.Invoke(0, total);

        int maxConcurrent = ResolveMaxConcurrentBundleDownloads();
        for (int offset = 0; offset < total; offset += maxConcurrent)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int count = Math.Min(maxConcurrent, total - offset);
            var batch = new XTask<bool>[count];
            for (int i = 0; i < count; i++)
            {
                (AssetStreamBuiltinStorage storage, BundleInfo bundle) = pending[offset + i];
                batch[i] = DownloadSingleBundleAsync(package, storage, bundle, cancellationToken);
            }

            bool[] results = await XTask.WhenAll(batch);
            for (int i = 0; i < results.Length; i++)
            {
                if (!results[i])
                    return (false, totalBytes);
                completed++;
                totalBytes += pending[offset + i].Bundle.FileSize;
            }
            onProgress?.Invoke(completed, total);
        }

        return (true, totalBytes);
    }

    private static async XTask<bool> DownloadSingleBundleAsync(
        MiniGamePackageFileProvider package,
        AssetStreamBuiltinStorage storage,
        BundleInfo bundle,
        CancellationToken cancellationToken)
    {
        string logicalPath = AssetStreamPath.Combine(storage.PackageRoot, bundle.FileName);
        string hashHex = bundle.FileHash.ToString();
        string hashTag = hashHex.Length >= 8 ? hashHex[..8] : hashHex;
        string cacheKey = string.IsNullOrEmpty(hashTag) ? logicalPath : $"{logicalPath}.{hashTag}";

        using Stream? stream = await package.OpenReadAsync(logicalPath, cancellationToken, cacheKey);
        if (stream == null)
        {
            Debug.LogError($"[Web] Failed to download bundle '{logicalPath}' from CDN '{package.CdnBaseUrl}'.");
            return false;
        }

        return storage.RegisterCachedBundle(bundle, logicalPath);
    }

    private static string[] DiscoverBundleRoots(IAssetStreamProvider provider)
    {
        var roots = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        IReadOnlyList<string> versionFiles = provider is MiniGamePackageFileProvider miniGame
            ? miniGame.GetFilesRecursive("Content", ".version")
            : provider.GetFiles("Content", ".version");
        for (int i = 0; i < versionFiles.Count; i++)
        {
            string normalized = AssetStreamPath.Normalize(versionFiles[i]);
            string? dir = Path.GetDirectoryName(normalized)?.Replace('\\', '/');
            string root = !string.IsNullOrEmpty(dir) && !string.Equals(dir, "Content", StringComparison.OrdinalIgnoreCase)
                ? dir
                : "Content/" + Path.GetFileNameWithoutExtension(normalized);
            if (!string.IsNullOrEmpty(root) && seen.Add(root))
                roots.Add(root);
        }
        return roots.ToArray();
    }

    private static string EnsureTrailingSlash(string href) =>
        href.EndsWith('/') ? href : href + "/";
}
