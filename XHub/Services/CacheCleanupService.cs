using System;
using System.Collections.Generic;
using System.IO;
using XHub.Infrastructure;
using XHub.Platform;

namespace XHub.Services;

public sealed record CacheCleanupResult(long BytesFreed, int FilesDeleted, int FilesSkipped);

/// <summary>
/// Measures and clears XHub's disposable cache data (download cache, self-update installers,
/// remote game-cover cache, and <c>release-cache.json</c>). Guards explicitly against
/// <c>DownloadsRootOverride</c> overlapping <c>EditorsRoot</c> so installed editors can never
/// be deleted by cache cleanup.
/// </summary>
public static class CacheCleanupService
{
    public static IReadOnlyList<string> DefaultCacheDirectories =>
    [
        AppPaths.DownloadCache,
        AppPaths.UpdatesDir,
        AppPaths.GamesCacheDir,
    ];

    public static IReadOnlyList<string> DefaultCacheFiles =>
    [
        Path.Combine(AppPaths.Root, "release-cache.json"),
    ];

    public static long MeasureBytes(
        IReadOnlyList<string>? directories = null,
        IReadOnlyList<string>? files = null,
        IReadOnlyList<string>? protectedRoots = null)
    {
        IReadOnlyList<string> protectedPaths = protectedRoots ?? GetDefaultProtectedRoots();
        long total = 0;

        foreach (string dir in directories ?? DefaultCacheDirectories)
        {
            foreach (string file in EnumerateSafeCacheFiles(dir, protectedPaths))
            {
                try { total += new FileInfo(file).Length; } catch { }
            }
        }

        foreach (string file in files ?? DefaultCacheFiles)
        {
            if (string.IsNullOrWhiteSpace(file) || !File.Exists(file))
                continue;
            try { total += new FileInfo(file).Length; } catch { }
        }

        return total;
    }

    public static CacheCleanupResult Clear(
        IReadOnlyList<string>? directories = null,
        IReadOnlyList<string>? files = null,
        IReadOnlyList<string>? protectedRoots = null)
    {
        IReadOnlyList<string> protectedPaths = protectedRoots ?? GetDefaultProtectedRoots();
        long freed = 0;
        int deleted = 0;
        int skipped = 0;

        foreach (string dir in directories ?? DefaultCacheDirectories)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
                continue;

            bool overlapsProtected = OverlapsAnyProtected(dir, protectedPaths);
            foreach (string file in EnumerateSafeCacheFiles(dir, protectedPaths))
            {
                try
                {
                    long len = new FileInfo(file).Length;
                    File.Delete(file);
                    freed += len;
                    deleted++;
                }
                catch (Exception ex)
                {
                    skipped++;
                    HubLog.Warning($"Cache delete skipped '{file}': {ex.Message}");
                }
            }

            if (!overlapsProtected)
            {
                try
                {
                    foreach (string subDir in Directory.EnumerateDirectories(dir, "*", SearchOption.AllDirectories))
                    {
                        try
                        {
                            if (Directory.Exists(subDir) && !Directory.EnumerateFileSystemEntries(subDir).GetEnumerator().MoveNext())
                                Directory.Delete(subDir, recursive: false);
                        }
                        catch { }
                    }
                }
                catch { }
            }
        }

        foreach (string file in files ?? DefaultCacheFiles)
        {
            if (string.IsNullOrWhiteSpace(file) || !File.Exists(file))
                continue;
            try
            {
                long len = new FileInfo(file).Length;
                File.Delete(file);
                freed += len;
                deleted++;
            }
            catch (Exception ex)
            {
                skipped++;
                HubLog.Warning($"Cache delete skipped '{file}': {ex.Message}");
            }
        }

        HubLog.Info($"Cache cleared: {deleted} file(s), {FormatBytes(freed)}, {skipped} skipped.");
        return new CacheCleanupResult(freed, deleted, skipped);
    }

    private static IReadOnlyList<string> GetDefaultProtectedRoots() =>
    [
        AppPaths.EditorsRoot,
        AppPaths.DefaultEditorsRoot,
    ];

    private static IEnumerable<string> EnumerateSafeCacheFiles(string dir, IReadOnlyList<string> protectedRoots)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            yield break;

        bool overlapsProtected = OverlapsAnyProtected(dir, protectedRoots);
        SearchOption option = overlapsProtected ? SearchOption.TopDirectoryOnly : SearchOption.AllDirectories;

        IEnumerable<string> candidates;
        try
        {
            candidates = Directory.EnumerateFiles(dir, "*", option);
        }
        catch (Exception ex)
        {
            HubLog.Warning($"Cache scan skipped '{dir}': {ex.Message}");
            yield break;
        }

        foreach (string file in candidates)
        {
            if (overlapsProtected && !IsDisposableDownloadArtifact(file))
                continue;
            yield return file;
        }
    }

    private static bool IsDisposableDownloadArtifact(string filePath)
    {
        string ext = Path.GetExtension(filePath);
        return ext.Equals(".part", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".tmp", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".zip", StringComparison.OrdinalIgnoreCase);
    }

    private static bool OverlapsAnyProtected(string candidateDir, IReadOnlyList<string> protectedRoots)
    {
        string normCandidate = NormalizeDir(candidateDir);
        foreach (string root in protectedRoots)
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            string normRoot = NormalizeDir(root);
            if (normCandidate.Equals(normRoot, StringComparison.OrdinalIgnoreCase)
                || normCandidate.StartsWith(normRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || normRoot.StartsWith(normCandidate + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static string NormalizeDir(string path) =>
        Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    public static string FormatBytes(long bytes)
    {
        if (bytes <= 0) return "0 KB";
        if (bytes >= 1024L * 1024 * 1024) return $"{bytes / (double)(1024L * 1024 * 1024):F2} GB";
        if (bytes >= 1024L * 1024) return $"{bytes / (double)(1024L * 1024):F1} MB";
        return $"{Math.Max(1, bytes / 1024.0):F0} KB";
    }
}
