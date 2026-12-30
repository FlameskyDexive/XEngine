// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using XEngine.Editor.Projects.Build;
using XEngine.Runtime.AssetBundles;
using XEngine.Runtime.AssetStreaming;

namespace XEngine.Editor.Build.Web;

internal sealed record WebAssetDistributionSummary(
    int LocalFileCount,
    long LocalBytes,
    int RemoteFileCount,
    long RemoteBytes,
    string PackageIndexPath,
    string? CdnManifestPath);

internal sealed record WebFourTierDistributionOptions(
    string MiniGameRootDirectory,
    string RemoteCdnDirectory,
    MiniGamePlatformDescriptor Descriptor,
    IReadOnlySet<string>? StartSceneRelativePaths = null,
    IReadOnlyList<string>? LocalSubpackageBundlePatterns = null,
    string? CdnBaseUrl = null,
    bool AliasDisallowedLocalExtensionsToBin = true,
    long MaxLocalAssetSubpackagesBytes = 0);

internal sealed record WebFourTierDistributionSummary(
    IReadOnlyList<string> SubpackageRoots,
    int StartSceneFileCount,
    long StartSceneBytes,
    int NamedSubpackageFileCount,
    long NamedSubpackageBytes,
    int RemoteFileCount,
    long RemoteBytes,
    int DeduplicatedRedirectCount,
    string SubpackageMapPath,
    string PackageIndexPath,
    string? CdnManifestPath);

/// <summary>
/// Stages built game assets (<c>Content/</c>, <c>Shaders/</c>, <c>Settings/</c>) into the mini-game
/// <c>cdn/</c> subpackage and/or <c>cdn-remote/</c> upload tree according to
/// <see cref="WebAssetDeliveryMode"/>, and writes <c>package-index.json</c> so
/// <see cref="MiniGamePackageFileProvider"/> can enumerate files without host directory APIs.
/// </summary>
internal static class WebAssetPackager
{
    internal const string CdnManifestFileName = "cdn-manifest.json";

    // Extensions allowed in WeChat/Douyin local code packages without stripping.
    private static readonly HashSet<string> s_safeLocalExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".bin", ".txt", ".json", ".js", ".wasm", ".br",
        ".png", ".jpg", ".jpeg", ".gif", ".svg",
        ".mp3", ".wav", ".m4a", ".mp4", ".ogg",
        ".ttf", ".otf",
    };

    internal static string ResolveLocalPackageRelativePath(string relativePath, bool aliasDisallowedToBin)
    {
        if (!aliasDisallowedToBin)
            return relativePath;
        string ext = Path.GetExtension(relativePath);
        if (ext.Length > 0 && s_safeLocalExtensions.Contains(ext))
            return relativePath;
        return relativePath + ".bin";
    }

    internal static WebAssetDistributionSummary DistributePayload(
        string stagedPayloadDirectory,
        string localSubpackageDirectory,
        string remoteCdnDirectory,
        WebAssetDeliveryMode deliveryMode,
        string? cdnBaseUrl = null,
        bool aliasDisallowedLocalExtensionsToBin = false,
        string? browserMobileContent = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stagedPayloadDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(localSubpackageDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(remoteCdnDirectory);
        if (!Directory.Exists(stagedPayloadDirectory))
            throw new DirectoryNotFoundException("Staged Web asset payload directory not found: " + stagedPayloadDirectory);

        Directory.CreateDirectory(localSubpackageDirectory);

        string[] allFiles = Directory.GetFiles(stagedPayloadDirectory, "*", SearchOption.AllDirectories);
        Array.Sort(allFiles, StringComparer.Ordinal);

        var indexedPaths = new List<string>(allFiles.Length);
        var remoteEntries = new List<object>();
        int localCount = 0;
        long localBytes = 0;
        int remoteCount = 0;
        long remoteBytes = 0;

        for (int i = 0; i < allFiles.Length; i++)
        {
            string source = allFiles[i];
            string relative = Path.GetRelativePath(stagedPayloadDirectory, source).Replace('\\', '/');
            indexedPaths.Add(relative);

            long length = new FileInfo(source).Length;
            bool placeLocal = ShouldPlaceInLocalSubpackage(relative, deliveryMode);
            if (placeLocal)
            {
                string localRelative = ResolveLocalPackageRelativePath(relative, aliasDisallowedLocalExtensionsToBin);
                string dest = Path.Combine(localSubpackageDirectory, localRelative.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(source, dest, overwrite: true);
                localCount++;
                localBytes += length;
            }
            else
            {
                string dest = Path.Combine(remoteCdnDirectory, relative.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(source, dest, overwrite: true);
                remoteCount++;
                remoteBytes += length;

                string sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(source))).ToLowerInvariant();
                remoteEntries.Add(new
                {
                    path = relative,
                    bytes = length,
                    sha256,
                });
            }
        }

        // This separate list also handles a different number of paks or bundles.
        // The logical file paths mounted by the player still begin with Content/.
        List<string>? mobileContent = null;
        if (browserMobileContent != null)
        {
            if (deliveryMode != WebAssetDeliveryMode.SubpackageOnly || aliasDisallowedLocalExtensionsToBin)
                throw new InvalidOperationException("Mobile browser content requires a local browser package.");
            mobileContent = [];
            foreach (string source in Directory.EnumerateFiles(browserMobileContent, "*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(browserMobileContent, source);
                string dest = Path.Combine(localSubpackageDirectory, "mobile", "Content", relative);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(source, dest, overwrite: true);
                mobileContent.Add("Content/" + relative.Replace('\\', '/'));
                ++localCount;
                localBytes += new FileInfo(source).Length;
            }
            mobileContent.Sort(StringComparer.Ordinal);
        }
        string packageIndexPath = Path.Combine(localSubpackageDirectory, MiniGamePackageFileProvider.PackageIndexFileName);
        File.WriteAllText(
            packageIndexPath,
            JsonSerializer.Serialize(
                new
                {
                    schemaVersion = 1,
                    deliveryMode = deliveryMode.ToString(),
                    cdnBaseUrl = cdnBaseUrl ?? string.Empty,
                    files = indexedPaths,
                    mobileContent,
                },
                new JsonSerializerOptions
                {
                    WriteIndented = true,
                    DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
                }),
            new UTF8Encoding(false));

        string? cdnManifestPath = null;
        if (remoteCount > 0)
        {
            Directory.CreateDirectory(remoteCdnDirectory);
            cdnManifestPath = Path.Combine(remoteCdnDirectory, CdnManifestFileName);
            File.WriteAllText(
                cdnManifestPath,
                JsonSerializer.Serialize(
                    new
                    {
                        schemaVersion = 1,
                        deliveryMode = deliveryMode.ToString(),
                        cdnBaseUrl = cdnBaseUrl ?? string.Empty,
                        totalFiles = remoteCount,
                        totalBytes = remoteBytes,
                        files = remoteEntries,
                    },
                    new JsonSerializerOptions { WriteIndented = true }),
                new UTF8Encoding(false));
        }

        return new WebAssetDistributionSummary(
            localCount,
            localBytes,
            remoteCount,
            remoteBytes,
            packageIndexPath,
            cdnManifestPath);
    }

    // The coarse mesh and texture roots are already in the startup assets. Each leaf
    // is small, but hundreds of them can exhaust the entire mini-game package budget.
    private static bool IsWorldPage(string normalized) =>
        normalized.StartsWith("Content/WorldPages/", StringComparison.Ordinal)
        || normalized.StartsWith("WorldPages/", StringComparison.Ordinal);

    internal static bool ShouldPlaceInLocalSubpackage(string relativePath, WebAssetDeliveryMode mode)
    {
        if (mode == WebAssetDeliveryMode.SubpackageOnly)
            return true;

        string normalized = relativePath.Replace('\\', '/').TrimStart('/');
        if (IsWorldPage(normalized)) return false;
        if (mode == WebAssetDeliveryMode.RemoteCdn)
        {
            // Keep only tiny boot manifests local; heavy content & bundles download on demand from CDN.
            return normalized.Equals("Content/asset_manifest.bin", StringComparison.OrdinalIgnoreCase)
                || normalized.Equals("asset_manifest.bin", StringComparison.OrdinalIgnoreCase)
                || normalized.EndsWith(".version", StringComparison.OrdinalIgnoreCase);
        }

        // HybridFirstSceneAndCdn & FourTierSubpackageAndCdn boot essentials:
        // keep manifests, settings, and offline shaders in local subpackage;
        // offload large .bundle / .xenginepak payloads to sub-*/cdn-remote/.
        if (normalized.StartsWith("Shaders/", StringComparison.OrdinalIgnoreCase) ||
            normalized.StartsWith("Settings/", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("Content/asset_manifest.bin", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("asset_manifest.bin", StringComparison.OrdinalIgnoreCase) ||
            normalized.EndsWith(".version", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return !normalized.EndsWith(".bundle", StringComparison.OrdinalIgnoreCase)
            && !normalized.EndsWith(".xenginepak", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Four-tier distribution for mini-games:
    /// Layer 1 (<c>sub-start/</c>): settings, offline shaders, manifests, and start-scene bundles;
    /// Layer 2 (<c>sub-a/</c>, <c>sub-b/</c>, …): named local subpackages bin-packed under the platform
    /// single-subpackage budget with cross-subpackage SHA256 deduplication redirects;
    /// Layer 3 (<c>cdn-remote/</c>): overflow or remote-only bundles with SHA256 <c>cdn-manifest.json</c>.
    /// </summary>
    internal static WebFourTierDistributionSummary DistributeFourTier(
        string stagedPayloadDirectory,
        WebFourTierDistributionOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stagedPayloadDirectory);
        ArgumentNullException.ThrowIfNull(options);
        if (!Directory.Exists(stagedPayloadDirectory))
            throw new DirectoryNotFoundException("Staged Web asset payload directory not found: " + stagedPayloadDirectory);

        string miniGameRoot = options.MiniGameRootDirectory;
        string cdnDir = Path.Combine(miniGameRoot, "cdn");
        string startDir = Path.Combine(miniGameRoot, "sub-start");
        Directory.CreateDirectory(miniGameRoot);
        Directory.CreateDirectory(cdnDir);
        Directory.CreateDirectory(startDir);
        ClearNamedAssetSubpackages(miniGameRoot);

        string[] allFiles = Directory.GetFiles(stagedPayloadDirectory, "*", SearchOption.AllDirectories);
        Array.Sort(allFiles, StringComparer.Ordinal);

        long singlePackBudget = options.Descriptor.SingleSubpackageBudgetBytes > 0
            ? options.Descriptor.SingleSubpackageBudgetBytes
            : MiniGamePlatformRegistry.DefaultSingleSubpackageBudgetBytes;
        long totalLocalAssetBudget = options.MaxLocalAssetSubpackagesBytes > 0
            ? options.MaxLocalAssetSubpackagesBytes
            : Math.Max(singlePackBudget, options.Descriptor.TotalPackageLimitBytes - options.Descriptor.MainPackageLimitBytes - (4L * 1024 * 1024));

        var startFiles = new List<(string Source, string Relative, long Length)>();
        var namedCandidateFiles = new List<(string Source, string Relative, long Length)>();
        var remoteOnlyFiles = new List<(string Source, string Relative, long Length)>();
        var indexedPaths = new List<string>(allFiles.Length);

        bool hasExplicitLocalPatterns = options.LocalSubpackageBundlePatterns is { Count: > 0 };

        for (int i = 0; i < allFiles.Length; i++)
        {
            string source = allFiles[i];
            string relative = Path.GetRelativePath(stagedPayloadDirectory, source).Replace('\\', '/');
            long length = new FileInfo(source).Length;
            indexedPaths.Add(relative);

            if (IsStartSceneOrBootEssential(relative, options.StartSceneRelativePaths))
            {
                startFiles.Add((source, relative, length));
            }
            else if (hasExplicitLocalPatterns
                ? MatchesAnyPattern(relative, options.LocalSubpackageBundlePatterns!)
                : !IsWorldPage(relative))
            {
                namedCandidateFiles.Add((source, relative, length));
            }
            else
            {
                remoteOnlyFiles.Add((source, relative, length));
            }
        }

        // Cross-subpackage SHA256 dedup: highest-priority layer owns the physical file, lower layers redirect.
        var hashOwners = new Dictionary<string, (string Subpackage, string PhysicalPath)>(StringComparer.Ordinal);
        var fileRoutes = new Dictionary<string, object>(StringComparer.Ordinal);
        var redirects = new Dictionary<string, object>(StringComparer.Ordinal);
        int dedupRedirects = 0;

        int startCount = 0;
        long startBytes = 0;
        long localTotalUsed = 0;

        for (int i = 0; i < startFiles.Count; i++)
        {
            (string source, string relative, long length) = startFiles[i];
            byte[] raw = File.ReadAllBytes(source);
            string hash = Convert.ToHexString(SHA256.HashData(raw)).ToLowerInvariant();
            if (length > 256 && hashOwners.TryGetValue(hash, out var existing))
            {
                fileRoutes[relative] = new { subpackage = existing.Subpackage, path = existing.PhysicalPath };
                redirects[relative] = new { targetSubpackage = existing.Subpackage, targetPath = existing.PhysicalPath };
                dedupRedirects++;
                continue;
            }

            string localRel = ResolveLocalPackageRelativePath(relative, options.AliasDisallowedLocalExtensionsToBin);
            string physRel = "sub-start/" + localRel;
            string dest = Path.Combine(miniGameRoot, physRel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.WriteAllBytes(dest, raw);
            if (length > 256)
                hashOwners[hash] = ("sub-start", physRel);
            fileRoutes[relative] = new { subpackage = "sub-start", path = physRel };
            startCount++;
            startBytes += length;
            localTotalUsed += length;
        }

        var subpackageEntries = new List<object>
        {
            new { name = "sub-start", root = "sub-start/", boot = true, bytes = startBytes },
        };
        var subpackageRoots = new List<string> { "sub-start/" };

        // Layer 2: bin-pack named local subpackages (sub-a, sub-b, ...) up to single & total budgets.
        int namedCount = 0;
        long namedBytes = 0;
        int packIdx = 0;
        long currentPackBytes = 0;
        string? currentPackName = null;
        var namedPackSizes = new List<(string Name, long Bytes)>();

        for (int i = 0; i < namedCandidateFiles.Count; i++)
        {
            (string source, string relative, long length) = namedCandidateFiles[i];
            byte[] raw = File.ReadAllBytes(source);
            string hash = Convert.ToHexString(SHA256.HashData(raw)).ToLowerInvariant();

            if (length > 256 && hashOwners.TryGetValue(hash, out var existing))
            {
                fileRoutes[relative] = new { subpackage = existing.Subpackage, path = existing.PhysicalPath };
                redirects[relative] = new { targetSubpackage = existing.Subpackage, targetPath = existing.PhysicalPath };
                dedupRedirects++;
                continue;
            }

            // Overflow to Layer 3 (cdn-remote/) if file alone exceeds single subpackage budget or total local cap.
            if (length > singlePackBudget || localTotalUsed + length > totalLocalAssetBudget)
            {
                remoteOnlyFiles.Add((source, relative, length));
                continue;
            }

            if (currentPackName == null || (currentPackBytes > 0 && currentPackBytes + length > singlePackBudget))
            {
                if (currentPackName != null)
                    namedPackSizes.Add((currentPackName, currentPackBytes));
                currentPackName = CreateNamedSubpackageName(packIdx++);
                currentPackBytes = 0;
                Directory.CreateDirectory(Path.Combine(miniGameRoot, currentPackName));
            }

            string localRel = ResolveLocalPackageRelativePath(relative, options.AliasDisallowedLocalExtensionsToBin);
            string physRel = currentPackName + "/" + localRel;
            string dest = Path.Combine(miniGameRoot, physRel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.WriteAllBytes(dest, raw);
            if (length > 256)
                hashOwners[hash] = (currentPackName, physRel);
            fileRoutes[relative] = new { subpackage = currentPackName, path = physRel };
            currentPackBytes += length;
            localTotalUsed += length;
            namedBytes += length;
            namedCount++;
        }

        if (currentPackName != null)
            namedPackSizes.Add((currentPackName, currentPackBytes));

        for (int i = 0; i < namedPackSizes.Count; i++)
        {
            string name = namedPackSizes[i].Name;
            subpackageRoots.Add(name + "/");
            subpackageEntries.Add(new { name, root = name + "/", boot = false, bytes = namedPackSizes[i].Bytes });
        }

        if (options.Descriptor.RequiresSubpackageEntryJs)
        {
            string stub = WebHostTemplates.CreateWeChatSubpackageGameJs();
            for (int i = 0; i < subpackageRoots.Count; i++)
            {
                string dirName = subpackageRoots[i].TrimEnd('/');
                string subDir = Path.Combine(miniGameRoot, dirName);
                Directory.CreateDirectory(subDir);
                File.WriteAllText(Path.Combine(subDir, "game.js"), stub, new UTF8Encoding(false));
            }
        }

        // Layer 3: remote CDN overflow / non-local bundles.
        int remoteCount = 0;
        long remoteBytes = 0;
        var remoteEntries = new List<object>();
        for (int i = 0; i < remoteOnlyFiles.Count; i++)
        {
            (string source, string relative, long length) = remoteOnlyFiles[i];
            string dest = Path.Combine(options.RemoteCdnDirectory, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            byte[] raw = File.ReadAllBytes(source);
            File.WriteAllBytes(dest, raw);
            remoteCount++;
            remoteBytes += length;
            string sha256 = Convert.ToHexString(SHA256.HashData(raw)).ToLowerInvariant();
            remoteEntries.Add(new
            {
                path = relative,
                bytes = length,
                sha256,
            });
        }

        var utf8NoBom = new UTF8Encoding(false);
        var indented = new JsonSerializerOptions { WriteIndented = true };

        string subpackageMapJson = JsonSerializer.Serialize(
            new
            {
                schemaVersion = 1,
                deliveryMode = WebAssetDeliveryMode.FourTierSubpackageAndCdn.ToString(),
                bootSubpackages = new[] { "sub-start" },
                subpackages = subpackageEntries,
                files = fileRoutes,
                redirects,
            },
            indented);
        string subpackageMapPath = Path.Combine(miniGameRoot, MiniGamePackageFileProvider.SubpackageMapFileName);
        File.WriteAllText(subpackageMapPath, subpackageMapJson, utf8NoBom);
        File.WriteAllText(Path.Combine(cdnDir, MiniGamePackageFileProvider.SubpackageMapFileName), subpackageMapJson, utf8NoBom);

        string packageIndexJson = JsonSerializer.Serialize(
            new
            {
                schemaVersion = 1,
                deliveryMode = WebAssetDeliveryMode.FourTierSubpackageAndCdn.ToString(),
                cdnBaseUrl = options.CdnBaseUrl ?? string.Empty,
                files = indexedPaths,
            },
            indented);
        string packageIndexPath = Path.Combine(cdnDir, MiniGamePackageFileProvider.PackageIndexFileName);
        File.WriteAllText(packageIndexPath, packageIndexJson, utf8NoBom);
        File.WriteAllText(Path.Combine(startDir, MiniGamePackageFileProvider.PackageIndexFileName), packageIndexJson, utf8NoBom);

        string? cdnManifestPath = null;
        if (remoteCount > 0)
        {
            Directory.CreateDirectory(options.RemoteCdnDirectory);
            cdnManifestPath = Path.Combine(options.RemoteCdnDirectory, CdnManifestFileName);
            File.WriteAllText(
                cdnManifestPath,
                JsonSerializer.Serialize(
                    new
                    {
                        schemaVersion = 1,
                        deliveryMode = WebAssetDeliveryMode.FourTierSubpackageAndCdn.ToString(),
                        cdnBaseUrl = options.CdnBaseUrl ?? string.Empty,
                        totalFiles = remoteCount,
                        totalBytes = remoteBytes,
                        files = remoteEntries,
                    },
                    indented),
                utf8NoBom);
        }

        return new WebFourTierDistributionSummary(
            subpackageRoots,
            startCount,
            startBytes,
            namedCount,
            namedBytes,
            remoteCount,
            remoteBytes,
            dedupRedirects,
            subpackageMapPath,
            packageIndexPath,
            cdnManifestPath);
    }

    /// <summary>
    /// Collects the staged payload-relative paths (bundles + transitive dependencies) required to load
    /// <paramref name="defaultSceneGuid"/> so they can be pinned into Layer 1 (<c>sub-start/</c>).
    /// </summary>
    internal static HashSet<string> CollectStartSceneRelativePaths(string stagedPayloadDirectory, Guid defaultSceneGuid)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (defaultSceneGuid == Guid.Empty || !Directory.Exists(stagedPayloadDirectory))
            return result;

        string contentDir = Path.Combine(stagedPayloadDirectory, "Content");
        if (!Directory.Exists(contentDir))
            return result;

        try
        {
            string[] versionFiles = Directory.GetFiles(contentDir, "*.version", SearchOption.AllDirectories);
            for (int i = 0; i < versionFiles.Length; i++)
            {
                string? pkgDir = Path.GetDirectoryName(versionFiles[i]);
                if (string.IsNullOrEmpty(pkgDir))
                    continue;
                string versionText = File.ReadAllText(versionFiles[i]).Trim();
                if (string.IsNullOrEmpty(versionText))
                    continue;
                string manifestPath = Path.Combine(pkgDir, versionText + ".manifest");
                if (!File.Exists(manifestPath))
                    continue;

                byte[] manifestBytes = File.ReadAllBytes(manifestPath);
                XEngine.Runtime.AssetBundles.PackageManifest? manifest = PackageManifestSerializer.Deserialize(manifestBytes);
                if (manifest == null)
                    continue;

                if (!manifest.TryGetAssetByGuid(defaultSceneGuid, out ManifestAsset assetEntry))
                    continue;

                var visited = new HashSet<int>();
                var queue = new Queue<int>();
                queue.Enqueue(assetEntry.BundleId);
                if (assetEntry.DependentBundleIds != null)
                {
                    for (int d = 0; d < assetEntry.DependentBundleIds.Length; d++)
                        queue.Enqueue(assetEntry.DependentBundleIds[d]);
                }
                while (queue.Count > 0)
                {
                    int idx = queue.Dequeue();
                    if (!visited.Add(idx) || idx < 0 || idx >= manifest.BundleList.Count)
                        continue;
                    BundleInfo bundle = manifest.BundleList[idx];
                    string fullBundlePath = Path.Combine(pkgDir, bundle.FileName);
                    string rel = Path.GetRelativePath(stagedPayloadDirectory, fullBundlePath).Replace('\\', '/');
                    result.Add(rel);
                    if (bundle.DependentBundleIds != null)
                    {
                        for (int d = 0; d < bundle.DependentBundleIds.Length; d++)
                            queue.Enqueue(bundle.DependentBundleIds[d]);
                    }
                }
            }
        }
        catch
        {
            // Fall back to boot essentials only if manifest parsing fails.
        }

        // Also match loose-file scene payload if present.
        string guidD = defaultSceneGuid.ToString("D");
        string guidN = defaultSceneGuid.ToString("N");
        foreach (string file in Directory.EnumerateFiles(contentDir, "*", SearchOption.AllDirectories))
        {
            string name = Path.GetFileName(file);
            if (name.Contains(guidD, StringComparison.OrdinalIgnoreCase) ||
                name.Contains(guidN, StringComparison.OrdinalIgnoreCase))
            {
                result.Add(Path.GetRelativePath(stagedPayloadDirectory, file).Replace('\\', '/'));
            }
        }

        return result;
    }

    private static bool IsStartSceneOrBootEssential(string relativePath, IReadOnlySet<string>? startScenePaths)
    {
        string normalized = relativePath.Replace('\\', '/').TrimStart('/');
        if (normalized.StartsWith("Shaders/", StringComparison.OrdinalIgnoreCase) ||
            normalized.StartsWith("Settings/", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("Content/asset_manifest.bin", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("asset_manifest.bin", StringComparison.OrdinalIgnoreCase) ||
            normalized.EndsWith(".version", StringComparison.OrdinalIgnoreCase) ||
            normalized.EndsWith(".manifest", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return startScenePaths != null && startScenePaths.Contains(normalized);
    }

    private static bool MatchesAnyPattern(string relativePath, IReadOnlyList<string> patterns)
    {
        string normalized = relativePath.Replace('\\', '/').TrimStart('/');
        for (int i = 0; i < patterns.Count; i++)
        {
            string p = patterns[i]?.Trim() ?? string.Empty;
            if (p.Length == 0)
                continue;
            p = p.Replace('\\', '/').TrimStart('/');
            if (normalized.StartsWith(p, StringComparison.OrdinalIgnoreCase) ||
                normalized.Contains(p, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static string CreateNamedSubpackageName(int index)
    {
        if (index < 26)
            return "sub-" + (char)('a' + index);
        return "sub-p" + (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private static void ClearNamedAssetSubpackages(string miniGameRoot)
    {
        if (!Directory.Exists(miniGameRoot))
            return;
        foreach (string dir in Directory.GetDirectories(miniGameRoot))
        {
            string name = Path.GetFileName(dir);
            if (!name.StartsWith("sub-", StringComparison.Ordinal))
                continue;
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}
