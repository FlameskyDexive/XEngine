// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

using XEngine.Async;
using XEngine.Runtime.AssetBundles;

namespace XEngine.Runtime.Platforms.Browser;

/// <summary>
/// <see cref="IDownloadBackend"/> for WeChat and Douyin mini-games.
/// Delegates HTTP downloads to <see cref="MiniGameHostBridge.DownloadAsync"/>
/// (<c>wx.downloadFile</c> / <c>tt.downloadFile</c> with <c>USER_DATA_PATH</c> caching),
/// avoiding browser <c>fetch</c> / <see cref="HttpClient"/> gaps inside mini-game containers.
/// </summary>
public sealed class MiniGameDownloadBackend : IDownloadBackend
{
    public async Task DownloadAsync(
        string url,
        string localFilePath,
        IProgress<DownloadProgress>? progress,
        CancellationToken cancellation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        cancellation.ThrowIfCancellationRequested();

        string cacheKey = DeriveCacheKey(url, localFilePath);
        MiniGameDownloadResult result = await MiniGameHostBridge.DownloadAsync(url, cacheKey);
        cancellation.ThrowIfCancellationRequested();

        if (!result.Success || result.Data == null)
        {
            HttpStatusCode? status = result.StatusCode > 0 ? (HttpStatusCode)result.StatusCode : null;
            throw new HttpRequestException(
                $"MiniGame download failed for '{url}' (HTTP {result.StatusCode}).",
                inner: null,
                statusCode: status);
        }

        if (!string.IsNullOrWhiteSpace(localFilePath))
        {
            string? directory = Path.GetDirectoryName(localFilePath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            string tempPath = localFilePath + ".part";
            await File.WriteAllBytesAsync(tempPath, result.Data, cancellation).ConfigureAwait(false);
            File.Move(tempPath, localFilePath, overwrite: true);
        }

        if (BrowserAssetHost.Package != null && !string.IsNullOrWhiteSpace(cacheKey))
            BrowserAssetHost.Package.Add(cacheKey, result.Data);

        progress?.Report(new DownloadProgress(result.Data.Length, result.Data.Length));
    }

    private static string DeriveCacheKey(string url, string localFilePath)
    {
        if (!string.IsNullOrWhiteSpace(localFilePath))
        {
            string fileName = Path.GetFileName(localFilePath);
            if (!string.IsNullOrWhiteSpace(fileName))
                return "downloads/" + fileName;
        }

        if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
        {
            string path = uri.AbsolutePath.Trim('/');
            if (!string.IsNullOrEmpty(path))
                return path;
        }

        return "downloads/item.bin";
    }
}
