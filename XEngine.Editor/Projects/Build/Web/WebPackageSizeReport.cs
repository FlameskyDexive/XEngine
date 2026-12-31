// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace XEngine.Editor.Build.Web;

internal sealed class WebPackageSizeBudgetExceededException(string message, string reportPath)
    : IOException(message)
{
    internal string ReportPath { get; } = reportPath;
}

internal sealed record MiniGameTargetSizeBudget(
    string PlatformId,
    string DisplayName,
    long MainBytes,
    long SubpackageBytes,
    long MainLimitBytes,
    long TotalLimitBytes)
{
    internal long TotalBytes => MainBytes + SubpackageBytes;
    internal bool MainWithinBudget => MainBytes <= MainLimitBytes;
    internal bool TotalWithinBudget => TotalBytes <= TotalLimitBytes;
    internal long? SingleSubpackageLimitBytes { get; init; }
    internal IReadOnlyDictionary<string, long>? Subpackages { get; init; }

    internal bool SubpackagesWithinBudget
    {
        get
        {
            if (SingleSubpackageLimitBytes is not long limit || Subpackages == null) return true;
            foreach (long size in Subpackages.Values)
                if (size > limit) return false;
            return true;
        }
    }

    internal bool WithinBudget => MainWithinBudget && TotalWithinBudget && SubpackagesWithinBudget;
}

internal sealed class WebPackageSizeSnapshot
{
    internal WebPackageSizeSnapshot(
        long frameworkUniqueBytes,
        long frameworkBrotliBytes,
        long weChatMainBytes,
        long weChatSubpackageBytes,
        long douyinMainBytes,
        long douyinSubpackageBytes,
        long browserWwwBytes,
        bool containsMagick,
        bool containsVulkan,
        bool containsSlang,
        IReadOnlyList<MiniGameTargetSizeBudget>? targetBudgets = null)
    {
        FrameworkUniqueBytes = frameworkUniqueBytes;
        FrameworkBrotliBytes = frameworkBrotliBytes;
        WeChatMainBytes = weChatMainBytes;
        WeChatSubpackageBytes = weChatSubpackageBytes;
        DouyinMainBytes = douyinMainBytes;
        DouyinSubpackageBytes = douyinSubpackageBytes;
        BrowserWwwBytes = browserWwwBytes;
        ContainsMagick = containsMagick;
        ContainsVulkan = containsVulkan;
        ContainsSlang = containsSlang;
        TargetBudgets = targetBudgets ?? Array.Empty<MiniGameTargetSizeBudget>();
    }

    internal long FrameworkUniqueBytes { get; }
    internal long FrameworkBrotliBytes { get; }
    internal long WeChatMainBytes { get; }
    internal long WeChatSubpackageBytes { get; }
    internal long DouyinMainBytes { get; }
    internal long DouyinSubpackageBytes { get; }
    internal long BrowserWwwBytes { get; }
    internal bool ContainsMagick { get; }
    internal bool ContainsVulkan { get; }
    internal bool ContainsSlang { get; }
    internal IReadOnlyList<MiniGameTargetSizeBudget> TargetBudgets { get; }

    internal bool ContainsForbiddenDesktopPackages =>
        ContainsMagick || ContainsVulkan || ContainsSlang;

    internal bool WeChatMainWithinBudget =>
        WeChatMainBytes <= WebPackageSizeReport.WeChatMainPackageLimitBytes;

    internal bool WeChatTotalWithinDefaultBudget =>
        WeChatMainBytes + WeChatSubpackageBytes <= WebPackageSizeReport.WeChatTotalPackageLimitBytes;

    internal bool DouyinMainWithinBudget =>
        DouyinMainBytes <= WebPackageSizeReport.DouyinMainPackageLimitBytes;

    internal bool DouyinTotalWithinDefaultBudget =>
        DouyinMainBytes + DouyinSubpackageBytes <= WebPackageSizeReport.DouyinTotalPackageLimitBytes;

    internal bool AllTargetsWithinBudget
    {
        get
        {
            for (int i = 0; i < TargetBudgets.Count; i++)
            {
                if (!TargetBudgets[i].WithinBudget)
                    return false;
            }
            return true;
        }
    }

    internal bool WithinBudget =>
        !ContainsForbiddenDesktopPackages
        && WeChatMainWithinBudget
        && WeChatTotalWithinDefaultBudget
        && DouyinMainWithinBudget
        && DouyinTotalWithinDefaultBudget
        && AllTargetsWithinBudget;

    internal void Enforce(string reportPath)
    {
        var failures = new List<string>();
        if (ContainsMagick)
            failures.Add("payload contains Magick");
        if (ContainsVulkan)
            failures.Add("payload contains Vulkan");
        if (ContainsSlang)
            failures.Add("payload contains Slang");
        if (!WeChatMainWithinBudget)
        {
            failures.Add(
                "weChatMain " + WeChatMainBytes + " > " +
                WebPackageSizeReport.WeChatMainPackageLimitBytes);
        }

        if (!WeChatTotalWithinDefaultBudget)
        {
            failures.Add(
                "weChatTotal " + (WeChatMainBytes + WeChatSubpackageBytes) + " > " +
                WebPackageSizeReport.WeChatTotalPackageLimitBytes);
        }

        if (!DouyinMainWithinBudget)
        {
            failures.Add(
                "douyinMain " + DouyinMainBytes + " > " +
                WebPackageSizeReport.DouyinMainPackageLimitBytes);
        }

        if (!DouyinTotalWithinDefaultBudget)
        {
            failures.Add(
                "douyinTotal " + (DouyinMainBytes + DouyinSubpackageBytes) + " > " +
                WebPackageSizeReport.DouyinTotalPackageLimitBytes);
        }

        for (int i = 0; i < TargetBudgets.Count; i++)
        {
            MiniGameTargetSizeBudget target = TargetBudgets[i];
            if (target.SingleSubpackageLimitBytes is long limit && target.Subpackages != null)
                foreach (var pack in target.Subpackages)
                    if (pack.Value > limit)
                        failures.Add($"{target.PlatformId}/{pack.Key} {pack.Value} > {limit}");
            if (target.PlatformId is "wechat" or "douyin")
                continue;
            if (!target.MainWithinBudget)
                failures.Add($"{target.PlatformId}Main {target.MainBytes} > {target.MainLimitBytes}");
            if (!target.TotalWithinBudget)
                failures.Add($"{target.PlatformId}Total {target.TotalBytes} > {target.TotalLimitBytes}");
        }

        if (failures.Count == 0)
            return;

        throw new WebPackageSizeBudgetExceededException(
            "Web package size budget exceeded: " + string.Join("; ", failures) +
            ". Report: " + reportPath,
            reportPath);
    }
}

/// <summary>
/// Writes <c>verification/web-package-size.json</c>. Official WeChat limits are 4 MiB main /
/// 20 MiB total (30 MiB only with virtual pay). Framework brotli is not a WeChat 4M pass.
/// </summary>
internal static class WebPackageSizeReport
{
    internal const int SchemaVersion = 2;
    internal const string FileName = "web-package-size.json";
    internal const long WeChatMainPackageLimitBytes = 4L * 1024 * 1024;
    // The packer's smaller fill target leaves room for bootstraps and maps.
    // Enforce the final byte limit after writing all of those files.
    internal const long WeChatSubpackageLimitBytes = 4L * 1024 * 1024;
    internal const long WeChatTotalPackageLimitBytes = 20L * 1024 * 1024;
    internal const long WeChatTotalWithVirtualPayBytes = 30L * 1024 * 1024;
    internal const long DouyinMainPackageLimitBytes = 4L * 1024 * 1024;
    internal const long DouyinTotalPackageLimitBytes = 20L * 1024 * 1024;
    private const int LargestEntryCount = 20;

    internal static WebPackageSizeSnapshot MeasureAndWrite(
        string exportRoot,
        string frameworkDirectory,
        WebResolvedFeatureManifest? features = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(exportRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(frameworkDirectory);
        if (!Directory.Exists(frameworkDirectory))
            throw new DirectoryNotFoundException("Published _framework was not found at " + frameworkDirectory);

        var largest = new List<FileEntry>(64);
        Bucket framework = MeasureDirectory(frameworkDirectory, exportRoot, "framework", largest, skipStableDotnetJsAlias: true);
        Bucket weChatMain = MeasureMiniGameMain(Path.Combine(exportRoot, "wechat"), exportRoot, "weChatMain", largest);
        Bucket weChatCdn = MeasureMiniGameSubpackages(
            Path.Combine(exportRoot, "wechat"),
            exportRoot,
            "weChatCdn",
            largest);
        Bucket douyinMain = MeasureMiniGameMain(Path.Combine(exportRoot, "douyin"), exportRoot, "douyinMain", largest);
        Bucket douyinCdn = MeasureMiniGameSubpackages(
            Path.Combine(exportRoot, "douyin"),
            exportRoot,
            "douyinCdn",
            largest);

        bool extraMagick = false;
        bool extraVulkan = false;
        bool extraSlang = false;
        var targetBudgets = new List<MiniGameTargetSizeBudget>();
        var targetJsonMap = new Dictionary<string, object>(StringComparer.Ordinal);
        IReadOnlyList<MiniGamePlatformDescriptor> allPlatforms = MiniGamePlatformRegistry.AllMiniGamePlatforms;
        for (int i = 0; i < allPlatforms.Count; i++)
        {
            MiniGamePlatformDescriptor desc = allPlatforms[i];
            string dir = Path.Combine(exportRoot, desc.OutputDirectoryName);
            if (!Directory.Exists(dir))
                continue;
            Bucket tMain;
            Bucket tSub;
            if (desc.Id == "wechat")
            {
                tMain = weChatMain;
                tSub = weChatCdn;
            }
            else if (desc.Id == "douyin")
            {
                tMain = douyinMain;
                tSub = douyinCdn;
            }
            else
            {
                tMain = MeasureMiniGameMain(dir, exportRoot, desc.Id + "Main", largest);
                tSub = MeasureMiniGameSubpackages(dir, exportRoot, desc.Id + "Subpackages", largest);
                extraMagick |= tMain.Magick | tSub.Magick;
                extraVulkan |= tMain.Vulkan | tSub.Vulkan;
                extraSlang |= tMain.Slang | tSub.Slang;
            }

            var budget = new MiniGameTargetSizeBudget(
                desc.Id,
                desc.DisplayName,
                tMain.UniqueBytes + tMain.BrotliBytes,
                tSub.UniqueBytes + tSub.BrotliBytes,
                desc.MainPackageLimitBytes,
                desc.TotalPackageLimitBytes)
            {
                SingleSubpackageLimitBytes = desc.Id == "wechat" ? WeChatSubpackageLimitBytes : null,
                Subpackages = tSub.Subpackages
            };
            targetBudgets.Add(budget);
            targetJsonMap[desc.Id] = new
            {
                displayName = budget.DisplayName,
                mainBytes = budget.MainBytes,
                subpackageBytes = budget.SubpackageBytes,
                subpackages = budget.Subpackages,
                singleSubpackageLimitBytes = budget.SingleSubpackageLimitBytes,
                subpackagesWithinBudget = budget.SubpackagesWithinBudget,
                totalBytes = budget.TotalBytes,
                mainLimitBytes = budget.MainLimitBytes,
                totalLimitBytes = budget.TotalLimitBytes,
                mainWithinBudget = budget.MainWithinBudget,
                totalWithinBudget = budget.TotalWithinBudget,
                withinBudget = budget.WithinBudget,
            };
        }

        string wwwRoot = Path.Combine(exportRoot, "publish", "wwwroot");
        Bucket browser = MeasureDirectory(wwwRoot, exportRoot, "browserWww", largest, skipStableDotnetJsAlias: true);

        largest.Sort(static (left, right) =>
        {
            int size = right.Bytes.CompareTo(left.Bytes);
            return size != 0 ? size : StringComparer.Ordinal.Compare(left.Path, right.Path);
        });
        int take = Math.Min(LargestEntryCount, largest.Count);
        var top = new FileEntry[take];
        for (int i = 0; i < take; i++)
            top[i] = largest[i];

        var snapshot = new WebPackageSizeSnapshot(
            framework.UniqueBytes,
            framework.BrotliBytes,
            weChatMain.UniqueBytes + weChatMain.BrotliBytes,
            weChatCdn.UniqueBytes + weChatCdn.BrotliBytes,
            douyinMain.UniqueBytes + douyinMain.BrotliBytes,
            douyinCdn.UniqueBytes + douyinCdn.BrotliBytes,
            browser.UniqueBytes,
            framework.Magick | weChatMain.Magick | weChatCdn.Magick | douyinMain.Magick | douyinCdn.Magick | browser.Magick | extraMagick,
            framework.Vulkan | weChatMain.Vulkan | weChatCdn.Vulkan | douyinMain.Vulkan | douyinCdn.Vulkan | browser.Vulkan | extraVulkan,
            framework.Slang | weChatMain.Slang | weChatCdn.Slang | douyinMain.Slang | douyinCdn.Slang | browser.Slang | extraSlang,
            targetBudgets);

        string reportPath = Path.Combine(exportRoot, "verification", FileName);
        Directory.CreateDirectory(Path.GetDirectoryName(reportPath)!);
        File.WriteAllText(
            reportPath,
            JsonSerializer.Serialize(
                new
                {
                    schemaVersion = SchemaVersion,
                    frameworkRelativePath = "_framework",
                    uniqueBytes = snapshot.FrameworkUniqueBytes,
                    brotliBytes = snapshot.FrameworkBrotliBytes,
                    buckets = new
                    {
                        frameworkUnique = snapshot.FrameworkUniqueBytes,
                        frameworkBrotli = snapshot.FrameworkBrotliBytes,
                        weChatMain = snapshot.WeChatMainBytes,
                        weChatCdn = snapshot.WeChatSubpackageBytes,
                        douyinMain = snapshot.DouyinMainBytes,
                        douyinCdn = snapshot.DouyinSubpackageBytes,
                        browserWwwUnique = snapshot.BrowserWwwBytes,
                    },
                    targets = targetJsonMap,
                    featureStrip = (features ?? WebResolvedFeatureManifest.AllEnabled()).ToReportObject(),
                    largestEntries = top,
                    containsMagick = snapshot.ContainsMagick,
                    containsVulkan = snapshot.ContainsVulkan,
                    containsSlang = snapshot.ContainsSlang,
                    weChatMainPackageLimitBytes = WeChatMainPackageLimitBytes,
                    weChatTotalPackageLimitBytes = WeChatTotalPackageLimitBytes,
                    weChatTotalPackageLimitWithVirtualPayBytes = WeChatTotalWithVirtualPayBytes,
                    weChatMainWithinBudget = snapshot.WeChatMainWithinBudget,
                    weChatTotalWithinDefaultBudget = snapshot.WeChatTotalWithinDefaultBudget,
                    douyinMainPackageLimitBytes = DouyinMainPackageLimitBytes,
                    douyinTotalPackageLimitBytes = DouyinTotalPackageLimitBytes,
                    douyinMainWithinBudget = snapshot.DouyinMainWithinBudget,
                    douyinTotalWithinDefaultBudget = snapshot.DouyinTotalWithinDefaultBudget,
                    withinBudget = snapshot.WithinBudget,
                    note = "Brotli of _framework is not a WeChat 4M pass. Official main is 4 MiB; total is 20 MiB (30 MiB only with virtual pay). Runtime wasm cannot go on CDN. weChatCdn includes cdn/ plus code subpackages (dotnet*).",
                },
                new JsonSerializerOptions { WriteIndented = true }));
        return snapshot;
    }

    private static Bucket MeasureMiniGameMain(
        string miniGameDirectory,
        string exportRoot,
        string bucket,
        List<FileEntry> largest)
    {
        if (!Directory.Exists(miniGameDirectory))
            return default;
        var result = new Bucket();
        foreach (string file in Directory.EnumerateFiles(miniGameDirectory, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(miniGameDirectory, file).Replace('\\', '/');
            if (IsMiniGameSubpackageRelative(relative))
                continue;

            AddFile(file, exportRoot, bucket, ref result, largest, packaged: true);
        }

        return result;
    }

    internal static bool IsMiniGameSubpackageRelative(string relative)
    {
        ArgumentNullException.ThrowIfNull(relative);
        relative = relative.Replace('\\', '/');
        if (relative.StartsWith("cdn/", StringComparison.Ordinal) ||
            string.Equals(relative, "cdn", StringComparison.Ordinal))
        {
            return true;
        }

        // Four-tier asset subpackages: sub-start/, sub-a/, sub-b/, ...
        if (relative.StartsWith("sub-", StringComparison.Ordinal))
            return true;

        if (!relative.StartsWith("dotnet", StringComparison.Ordinal))
            return false;
        if (relative.Length == 6)
            return true;
        char next = relative[6];
        if (next == '/' || (next >= '0' && next <= '9'))
            return true;
        // Deferred code subpackages: dotnet-lazy/, dotnet-lazy2/, ...
        return relative.StartsWith("dotnet-lazy", StringComparison.Ordinal);
    }

    private static Bucket MeasureMiniGameSubpackages(
        string miniGameDirectory,
        string exportRoot,
        string bucket,
        List<FileEntry> largest)
    {
        if (!Directory.Exists(miniGameDirectory))
            return default;

        var result = new Bucket();
        foreach (string file in Directory.EnumerateFiles(miniGameDirectory, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(miniGameDirectory, file).Replace('\\', '/');
            if (!IsMiniGameSubpackageRelative(relative))
                continue;
            int slash = relative.IndexOf('/');
            string root = slash < 0 ? relative : relative[..(slash + 1)];
            long bytes = AddFile(file, exportRoot, bucket, ref result, largest, packaged: true);
            result.Subpackages ??= new SortedDictionary<string, long>(StringComparer.Ordinal);
            result.Subpackages.TryGetValue(root, out long previous);
            result.Subpackages[root] = previous + bytes;
        }

        return result;
    }

    private static Bucket MeasureDirectory(
        string directory,
        string exportRoot,
        string bucket,
        List<FileEntry> largest,
        bool skipStableDotnetJsAlias)
    {
        if (!Directory.Exists(directory))
            return default;
        var result = new Bucket();
        foreach (string file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            if (skipStableDotnetJsAlias &&
                string.Equals(Path.GetFileName(file), "dotnet.js", StringComparison.Ordinal))
            {
                continue;
            }

            AddFile(file, exportRoot, bucket, ref result, largest);
        }

        return result;
    }

    private static long AddFile(
        string file,
        string exportRoot,
        string bucket,
        ref Bucket result,
        List<FileEntry> largest,
        bool packaged = false)
    {
        string name = Path.GetFileName(file);
        if (!packaged && name is (".keep" or ".gitkeep"))
            return 0;

        long length = new FileInfo(file).Length;
        string relative = Path.GetRelativePath(exportRoot, file).Replace('\\', '/');
        if (name.EndsWith(".br", StringComparison.OrdinalIgnoreCase))
            result.BrotliBytes += length;
        else if (packaged || !name.EndsWith(".gz", StringComparison.OrdinalIgnoreCase))
            result.UniqueBytes += length;

        result.Magick |= name.Contains("Magick", StringComparison.OrdinalIgnoreCase);
        result.Vulkan |= name.Contains("Vulkan", StringComparison.OrdinalIgnoreCase);
        result.Slang |= name.Contains("Slang", StringComparison.OrdinalIgnoreCase);
        largest.Add(new FileEntry(relative, bucket, length));
        return length;
    }

    private struct Bucket
    {
        internal SortedDictionary<string, long>? Subpackages;
        internal long UniqueBytes;
        internal long BrotliBytes;
        internal bool Magick;
        internal bool Vulkan;
        internal bool Slang;
    }

    private sealed record FileEntry(string Path, string Bucket, long Bytes);
}
