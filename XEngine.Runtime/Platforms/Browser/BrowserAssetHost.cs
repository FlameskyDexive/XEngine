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

    public static void AddPackageFile(string path, byte[] data)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(data);
        if (Package == null || FileSystem == null)
            InstallPackage();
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

    /// <summary>
    /// Downloads any remote CDN bundles required by <paramref name="assetGuid"/> (plus transitive
    /// dependencies) into the mounted <see cref="MiniGamePackageFileProvider"/> and registers them
    /// with <see cref="AssetStreamBuiltinStorage"/> so synchronous <c>LoadScene</c>/<c>LoadAsset</c>
    /// succeeds on single-threaded WASM hosts.
    /// </summary>
    public static async XTask<bool> PreloadAssetBundlesAsync(
        BundleAssetBackend backend,
        Guid assetGuid,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(backend);
        MiniGamePackageFileProvider? package = Package;
        if (package == null)
            return false;

        if (!backend.TryResolveAssetBundles(
                assetGuid,
                out _,
                out AssetStreamBuiltinStorage storage,
                out IReadOnlyList<BundleInfo> bundles))
        {
            return false;
        }

        int downloaded = 0;
        long totalBytes = 0;
        for (int i = 0; i < bundles.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            BundleInfo bundle = bundles[i];
            if (storage.IsBundleCached(bundle.BundleGuid))
                continue;

            string logicalPath = AssetStreamPath.Combine(storage.PackageRoot, bundle.FileName);
            using Stream? stream = await package.OpenReadAsync(logicalPath, cancellationToken);
            if (stream == null)
            {
                Debug.LogError($"[Web] Failed to download bundle '{logicalPath}' from CDN '{package.CdnBaseUrl}'.");
                return false;
            }

            if (!storage.RegisterCachedBundle(bundle, logicalPath))
                return false;
            downloaded++;
            totalBytes += bundle.FileSize;
        }

        Debug.Log($"[Web] Preloaded asset {assetGuid:D}: bundles={bundles.Count} downloaded={downloaded} bytes={totalBytes}");
        return true;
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
