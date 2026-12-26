// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

using XEngine.Editor.Projects.Settings;

namespace XEngine.Editor.Build;

internal sealed record DesktopPackageSizeCategory(
    string Id,
    int FileCount,
    long Bytes);

internal sealed record DesktopPackageSizeFileEntry(
    string Path,
    string Category,
    long Bytes);

internal sealed record DesktopPackageSizeSnapshot(
    long TotalBytes,
    int TotalFiles,
    IReadOnlyList<DesktopPackageSizeCategory> Categories,
    IReadOnlyList<DesktopPackageSizeFileEntry> LargestFiles)
{
    internal long GetCategoryBytes(string id)
    {
        for (int i = 0; i < Categories.Count; i++)
        {
            if (string.Equals(Categories[i].Id, id, StringComparison.Ordinal))
                return Categories[i].Bytes;
        }
        return 0;
    }

    internal string FormatSummary()
    {
        return string.Format(
            CultureInfo.InvariantCulture,
            "[PackageSize] Total={0:F2} MB ({1} files) | exe={2:F2} MB, managed={3:F2} MB, native={4:F2} MB, shaders={5:F2} MB, assets={6:F2} MB, other={7:F2} MB",
            TotalBytes / (1024.0 * 1024.0),
            TotalFiles,
            GetCategoryBytes("executable") / (1024.0 * 1024.0),
            GetCategoryBytes("managed") / (1024.0 * 1024.0),
            GetCategoryBytes("native") / (1024.0 * 1024.0),
            GetCategoryBytes("shaders") / (1024.0 * 1024.0),
            GetCategoryBytes("assets") / (1024.0 * 1024.0),
            GetCategoryBytes("other") / (1024.0 * 1024.0));
    }
}

/// <summary>
/// Measures a finished Desktop Player build directory, writes a deterministic
/// <c>package-size-report.json</c> breakdown, and formats a concise summary for build logs.
/// </summary>
internal static class DesktopPackageSizeReport
{
    internal const int SchemaVersion = 1;
    internal const string FileName = "package-size-report.json";

    private static readonly string[] s_categoryOrder =
        ["executable", "managed", "native", "shaders", "assets", "other"];

    internal static DesktopPackageSizeSnapshot Measure(string outputDirectory, string? executableName = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        string root = Path.GetFullPath(outputDirectory);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"Desktop build output directory not found: {root}");

        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var sizes = new Dictionary<string, long>(StringComparer.Ordinal);
        for (int i = 0; i < s_categoryOrder.Length; i++)
        {
            counts[s_categoryOrder[i]] = 0;
            sizes[s_categoryOrder[i]] = 0;
        }

        string[] files = Directory.GetFiles(root, "*", SearchOption.AllDirectories);
        var entries = new List<DesktopPackageSizeFileEntry>(files.Length);
        long totalBytes = 0;

        for (int i = 0; i < files.Length; i++)
        {
            string relative = Path.GetRelativePath(root, files[i]).Replace('\\', '/');
            if (string.Equals(relative, FileName, StringComparison.OrdinalIgnoreCase))
                continue;

            long length = new FileInfo(files[i]).Length;
            string category = Classify(relative, executableName);
            counts[category]++;
            sizes[category] += length;
            totalBytes += length;
            entries.Add(new DesktopPackageSizeFileEntry(relative, category, length));
        }

        entries.Sort(static (left, right) =>
        {
            int cmp = right.Bytes.CompareTo(left.Bytes);
            return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(left.Path, right.Path);
        });

        int topCount = Math.Min(15, entries.Count);
        var largest = new DesktopPackageSizeFileEntry[topCount];
        for (int i = 0; i < topCount; i++)
            largest[i] = entries[i];

        var categories = new DesktopPackageSizeCategory[s_categoryOrder.Length];
        for (int i = 0; i < s_categoryOrder.Length; i++)
        {
            string id = s_categoryOrder[i];
            categories[i] = new DesktopPackageSizeCategory(id, counts[id], sizes[id]);
        }

        return new DesktopPackageSizeSnapshot(
            totalBytes,
            entries.Count,
            Array.AsReadOnly(categories),
            Array.AsReadOnly(largest));
    }

    internal static DesktopPackageSizeSnapshot MeasureAndWrite(
        string outputDirectory,
        string reportPath,
        string? executableName = null)
        => MeasureAndWrite(null, outputDirectory, reportPath, executableName);

    internal static DesktopPackageSizeSnapshot MeasureAndWrite(
        DesktopBuildProfile? profile,
        string outputDirectory,
        string reportPath,
        string? executableName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reportPath);
        DesktopPackageSizeSnapshot snapshot = Measure(outputDirectory, executableName);
        string? directory = Path.GetDirectoryName(Path.GetFullPath(reportPath));
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var payload = new
        {
            schemaVersion = SchemaVersion,
            player = executableName,
            runtimeIdentifier = profile?.RuntimeIdentifier,
            runtimeBackend = profile?.RuntimeBackend.ToString(),
            selfContained = profile != null && (profile.IsNativeAot || profile.SelfContained),
            singleFile = profile?.IsSingleFile,
            // A macOS bundle is replaced as a unit. Flat CoreCLR players share a directory
            // with other files and need an inventory when switching to NativeAOT or single file.
            coreClrFiles = profile is { IsNativeAot: false, Platform: not BuildTarget.MacOS } && executableName != null
                ? DesktopBuildOutput.InventoryCoreClrFiles(outputDirectory) : null,
            totalBytes = snapshot.TotalBytes,
            totalMegabytes = Math.Round(snapshot.TotalBytes / (1024.0 * 1024.0), 3),
            totalFiles = snapshot.TotalFiles,
            categories = snapshot.Categories,
            largestFiles = snapshot.LargestFiles,
        };
        File.WriteAllText(
            reportPath,
            JsonSerializer.Serialize(payload, new JsonSerializerOptions
            {
                WriteIndented = true,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            }) + Environment.NewLine,
            new UTF8Encoding(false));
        return snapshot;
    }

    internal static string Classify(string relativePath, string? executableName)
    {
        string normalized = relativePath.Replace('\\', '/');
        string fileName = Path.GetFileName(normalized);
        string ext = Path.GetExtension(fileName);

        if (normalized.Contains("/Content/Shaders/", StringComparison.OrdinalIgnoreCase) ||
            normalized.StartsWith("Content/Shaders/", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".xshaderpack", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".xshader", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".xshadercatalog", StringComparison.OrdinalIgnoreCase))
        {
            return "shaders";
        }

        if (normalized.Contains("/Content/", StringComparison.OrdinalIgnoreCase) ||
            normalized.StartsWith("Content/", StringComparison.OrdinalIgnoreCase))
        {
            return "assets";
        }

        if (ext.Equals(".exe", StringComparison.OrdinalIgnoreCase) ||
            (!string.IsNullOrWhiteSpace(executableName) &&
             string.Equals(fileName, executableName, StringComparison.OrdinalIgnoreCase)))
        {
            return "executable";
        }

        if (normalized.Contains("/native/", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".so", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".dylib", StringComparison.OrdinalIgnoreCase))
        {
            return "native";
        }

        if (ext.Equals(".dll", StringComparison.OrdinalIgnoreCase))
            return "managed";

        return "other";
    }
}
