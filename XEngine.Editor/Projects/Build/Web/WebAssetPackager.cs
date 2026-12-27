// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using XEngine.Editor.Projects.Build;
using XEngine.Runtime.AssetStreaming;

namespace XEngine.Editor.Build.Web;

internal sealed record WebAssetDistributionSummary(
    int LocalFileCount,
    long LocalBytes,
    int RemoteFileCount,
    long RemoteBytes,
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
        ".bin", ".bytes", ".txt", ".json", ".js", ".wasm", ".br",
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
        bool aliasDisallowedLocalExtensionsToBin = false)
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
                },
                new JsonSerializerOptions { WriteIndented = true }),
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

    internal static bool ShouldPlaceInLocalSubpackage(string relativePath, WebAssetDeliveryMode mode)
    {
        if (mode == WebAssetDeliveryMode.SubpackageOnly)
            return true;

        string normalized = relativePath.Replace('\\', '/').TrimStart('/');
        if (mode == WebAssetDeliveryMode.RemoteCdn)
        {
            // Keep only tiny boot manifests local; heavy content & bundles download on demand from CDN.
            return normalized.Equals("Content/asset_manifest.bin", StringComparison.OrdinalIgnoreCase)
                || normalized.Equals("asset_manifest.bin", StringComparison.OrdinalIgnoreCase)
                || normalized.EndsWith(".version", StringComparison.OrdinalIgnoreCase);
        }

        // HybridFirstSceneAndCdn: keep manifests, settings, and offline shaders in local subpackage;
        // offload large .bundle / .xenginepak payloads to cdn-remote/.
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
}
