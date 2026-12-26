// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

using XEngine.Editor.GUI.Panels;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.Projects;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.Core.BugReport;

/// <summary>Everything the reporter dialog collected, ready to be bundled, exported, or uploaded.</summary>
public sealed class BugReportPayload
{
    public string Title = "";
    public string Category = "";
    public string Description = "";
    public string UserEmail = "";
    public bool AttachLogs = true;
    public bool AttachEditorLog = true;
    public bool AttachScreenshot = true;
    public bool RedactUserPaths = true;

    /// <summary>Crash record path attached when the report was prefilled by <see cref="CrashHandler"/>.</summary>
    public string? CrashFilePath;

    /// <summary>Structured metadata for the attached crash record, when available.</summary>
    public CrashRecord? CrashRecord;

    /// <summary>Filled by <see cref="BugReportBuilder.WriteBundle"/> on the main thread before delivery.</summary>
    public string SystemInfoText = "";
}

/// <summary>Result paths produced by <see cref="BugReportBuilder.WriteBundle"/>.</summary>
public sealed class BugReportBundle
{
    public string DirectoryPath = "";
    public string ReportTextPath = "";
    public string? LogsPath;
    public string? EditorLogTailPath;
    public string? ScreenshotPath;
    public string? CrashTextPath;
    public string? CrashMetadataPath;
    public string? DeviceFaultBlobPath;
    public string? ZipArchivePath;
}

/// <summary>
/// Gathers the data a bug/crash report carries: live system info, deduplicated recent console logs,
/// <c>Editor.log</c> tail, GPU device-fault blobs, and an optional game-view screenshot.
/// Capture methods run on the main thread (GPU readback, device queries); network delivery runs off-thread.
/// </summary>
public static class BugReportBuilder
{
    private static string? _staticHostHeader;

    /// <summary>
    /// Live system info snapshot. Only truly invariant host facts (engine version, OS, .NET runtime,
    /// CPU count) are cached; GPU, project, scene, playmode, git state, and memory are queried fresh
    /// every call so crash records never carry stale startup snapshots.
    /// </summary>
    public static string BuildSystemInfo(bool redactUserPaths = false)
    {
        var sb = new StringBuilder();
        sb.Append(GetStaticHostHeader());
        sb.AppendLine($"Git:     {GitSummary()}");
        sb.AppendLine($"GPU:     {ResolveGpuSummary()}");
        string projectText = Project.Current != null
            ? $"{Project.Current.Name} ({Project.Current.RootPath})"
            : "(none)";
        sb.AppendLine($"Project: {(redactUserPaths ? RedactSensitivePaths(projectText) : projectText)}");
        sb.AppendLine($"Scene:   {EditorSceneManager.CurrentScenePath ?? "(untitled)"}");
        sb.AppendLine($"Playmode:{(Application.IsPlaying ? (Application.IsPaused ? " paused" : " playing") : " stopped")}");
        sb.AppendLine($"Memory:  {FormatMemorySummary()}");
        return sb.ToString();
    }

    private static string GetStaticHostHeader()
    {
        if (_staticHostHeader != null) return _staticHostHeader;
        var sb = new StringBuilder();
        sb.AppendLine($"Editor:  XEngine {EditorVersion()}");
        sb.AppendLine($"OS:      {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture}, {Environment.ProcessorCount} cores)");
        sb.AppendLine($".NET:    {Environment.Version}");
        _staticHostHeader = sb.ToString();
        return _staticHostHeader;
    }

    internal static string EditorVersion()
    {
        string version = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "0.0.1";
        return FormatEditorVersion(version);
    }

    /// <summary>Normalizes informational versions such as <c>V1.2.4f1+abc</c> or <c>1.2.4</c> without doubling <c>v</c>.</summary>
    internal static string FormatEditorVersion(string? rawVersion)
    {
        string version = string.IsNullOrWhiteSpace(rawVersion) ? "0.0.1" : rawVersion.Trim();
        int plus = version.IndexOf('+');
        if (plus >= 0) version = version[..plus];
        if (version.Length == 0) return "v0.0.1";
        return version[0] is 'v' or 'V' ? version : $"v{version}";
    }

    internal static string ResolveGpuSummary()
    {
        var device = Graphics.Device;
        var caps = device?.Capabilities;
        if (caps?.Baseline != null)
            return caps.Baseline.ToStableLogString();
        if (!string.IsNullOrWhiteSpace(caps?.BackendName))
            return caps.BackendName;
        if (device != null)
            return device.Backend.ToString();
        return Runtime.RHI.GraphicsBackendSelection.Preferred?.ToString() ?? "unknown";
    }

    private static string FormatMemorySummary()
    {
        long managedMb = GC.GetTotalMemory(false) / (1024 * 1024);
        try
        {
            using var proc = Process.GetCurrentProcess();
            long workingSetMb = proc.WorkingSet64 / (1024 * 1024);
            long privateMb = proc.PrivateMemorySize64 / (1024 * 1024);
            return $"{managedMb} MB managed / {workingSetMb} MB working set / {privateMb} MB private";
        }
        catch
        {
            return $"{managedMb} MB managed";
        }
    }

    private static string GitSummary()
    {
        if (!GitInfo.GitInstalled) return "git not installed";
        if (!GitInfo.IsRepository) return "not a repository";
        return GitInfo.HasChanges ? $"branch {GitInfo.Branch}, uncommitted changes" : $"branch {GitInfo.Branch}, clean";
    }

    /// <summary>
    /// Redacts the current user's home directory path (both backslash and forward-slash forms)
    /// so shared crash reports do not leak local OS account names.
    /// </summary>
    public static string RedactSensitivePaths(string? text, string? userProfileOverride = null)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        string home = userProfileOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(home) || home.Length < 3) return text;

        string trimmed = home.TrimEnd('\\', '/');
        string result = text.Replace(trimmed, "<USER_HOME>", StringComparison.OrdinalIgnoreCase);
        string slashForm = trimmed.Replace('\\', '/');
        if (!string.Equals(slashForm, trimmed, StringComparison.OrdinalIgnoreCase))
            result = result.Replace(slashForm, "<USER_HOME>", StringComparison.OrdinalIgnoreCase);
        return result;
    }

    /// <summary>
    /// Collapses consecutive repeated log entries (e.g. per-frame render error storms) and bounds
    /// the output to the most recent <paramref name="maxBytes"/> so crash records stay readable and
    /// small enough for email/HTTP attachments.
    /// </summary>
    public static string DeduplicateAndBoundLogs(string? rawLogs, int maxBytes = 96 * 1024, int maxBlocks = 250)
    {
        if (string.IsNullOrWhiteSpace(rawLogs)) return string.Empty;

        // Split into timestamped log blocks (each new entry starts with "HH:mm:ss " or "HH:mm:ss.fff ").
        var blocks = new List<string>();
        var current = new StringBuilder();
        using (var reader = new StringReader(rawLogs))
        {
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                if (LooksLikeLogEntryStart(line) && current.Length > 0)
                {
                    blocks.Add(current.ToString().TrimEnd());
                    current.Clear();
                }
                if (current.Length > 0) current.Append('\n');
                current.Append(line);
            }
        }
        if (current.Length > 0) blocks.Add(current.ToString().TrimEnd());

        // Collapse consecutive blocks with identical content (ignoring the leading timestamp).
        var collapsed = new List<string>(blocks.Count);
        int i = 0;
        while (i < blocks.Count)
        {
            string bodyKey = StripLeadingTimestamp(blocks[i]);
            int run = 1;
            while (i + run < blocks.Count &&
                   string.Equals(StripLeadingTimestamp(blocks[i + run]), bodyKey, StringComparison.Ordinal))
            {
                run++;
            }

            if (run > 1)
                collapsed.Add($"{blocks[i]}\n  ... [repeated {run} times consecutively]");
            else
                collapsed.Add(blocks[i]);
            i += run;
        }

        // Keep only the newest maxBlocks entries and bound total UTF-8 byte length.
        int startIdx = Math.Max(0, collapsed.Count - Math.Max(1, maxBlocks));
        var kept = new List<string>();
        int bytes = 0;
        for (int idx = collapsed.Count - 1; idx >= startIdx; idx--)
        {
            string entry = collapsed[idx];
            int entryBytes = Encoding.UTF8.GetByteCount(entry) + 1;
            if (kept.Count > 0 && bytes + entryBytes > maxBytes)
                break;
            if (kept.Count == 0 && entryBytes > maxBytes && maxBytes > 64)
            {
                entry = entry[..Math.Min(entry.Length, maxBytes / 2)] + "\n... [entry truncated]";
                entryBytes = Encoding.UTF8.GetByteCount(entry) + 1;
            }
            kept.Add(entry);
            bytes += entryBytes;
        }
        kept.Reverse();

        var output = new StringBuilder(bytes + 128);
        int dropped = collapsed.Count - kept.Count;
        if (dropped > 0)
            output.AppendLine($"--- {dropped} earlier log entries omitted (showing newest {kept.Count}) ---");
        for (int k = 0; k < kept.Count; k++)
            output.AppendLine(kept[k]);
        return output.ToString().TrimEnd();
    }

    private static bool LooksLikeLogEntryStart(string line)
    {
        if (line.Length < 9) return false;
        return char.IsAsciiDigit(line[0]) && char.IsAsciiDigit(line[1]) && line[2] == ':'
            && char.IsAsciiDigit(line[3]) && char.IsAsciiDigit(line[4]) && line[5] == ':'
            && char.IsAsciiDigit(line[6]) && char.IsAsciiDigit(line[7])
            && (line[8] == ' ' || line[8] == '.');
    }

    private static string StripLeadingTimestamp(string block)
    {
        if (!LooksLikeLogEntryStart(block)) return block;
        int sp = block.IndexOf(' ');
        return sp > 0 && sp + 1 < block.Length ? block[(sp + 1)..] : block;
    }

    /// <summary>
    /// Captures the live GameView to <paramref name="directory"/>/screenshot.png (same RGBA->PNG
    /// path as the runtime_screenshot MCP tool). Returns null when no GameView panel is open.
    /// Main thread only (synchronous GPU readback).
    /// </summary>
    public static string? CaptureGameViewScreenshot(string directory)
    {
        var capture = GameViewPanel.ActiveInstance?.TryCapture();
        if (capture is null) return null;

        (byte[] rgba, int width, int height) = capture.Value;
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "screenshot.png");

        var settings = new ImageMagick.PixelReadSettings((uint)width, (uint)height,
            ImageMagick.StorageType.Char, ImageMagick.PixelMapping.RGBA);
        GameViewScreenshotColorSpace.PreserveDisplayReferredRgbAndMakeOpaqueInPlace(rgba);
        using var img = new ImageMagick.MagickImage();
        img.ReadPixels(rgba, settings);
        img.Flip(); // GPU readback is bottom-up (LightmapBakeService / runtime_screenshot pattern)
        img.Write(path, ImageMagick.MagickFormat.Png32);
        return path;
    }

    /// <summary>
    /// Backward-compatible wrapper around <see cref="WriteBundleFull"/> returning directory + core paths.
    /// </summary>
    public static string WriteBundle(BugReportPayload payload, out string logsPath, out string? screenshotPath)
    {
        BugReportBundle bundle = WriteBundleFull(payload, createZip: false);
        logsPath = bundle.LogsPath ?? Path.Combine(bundle.DirectoryPath, "logs.txt");
        screenshotPath = bundle.ScreenshotPath;
        return bundle.DirectoryPath;
    }

    /// <summary>
    /// Writes a self-contained diagnostic bundle under <c>Logs/BugReports/bugreport-&lt;timestamp&gt;/</c>
    /// containing <c>report.txt</c>, deduplicated <c>logs.txt</c>, <c>editor-log-tail.txt</c>,
    /// optional <c>screenshot.png</c>, crash metadata/text, and GPU device-fault binary.
    /// Main thread only when <see cref="BugReportPayload.AttachScreenshot"/> is enabled.
    /// </summary>
    public static BugReportBundle WriteBundleFull(
        BugReportPayload payload,
        bool createZip = true,
        string? outputRootOverride = null)
    {
        string root = outputRootOverride
            ?? (Project.Current?.LogsPath is { } logs
                ? Path.Combine(logs, "BugReports")
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "XEngine", "BugReports"));
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
        string dir = Path.Combine(root, $"bugreport-{stamp}");
        Directory.CreateDirectory(dir);

        payload.SystemInfoText = BuildSystemInfo(payload.RedactUserPaths);

        var bundle = new BugReportBundle { DirectoryPath = dir };
        string reportText = BuildReportText(payload);
        if (payload.RedactUserPaths)
            reportText = RedactSensitivePaths(reportText);
        bundle.ReportTextPath = Path.Combine(dir, "report.txt");
        File.WriteAllText(bundle.ReportTextPath, reportText, new UTF8Encoding(false));

        if (payload.AttachLogs)
        {
            string rawConsoleLogs = ConsolePanel.DumpRecentLogs();
            string cleaned = DeduplicateAndBoundLogs(rawConsoleLogs, maxBytes: 128 * 1024, maxBlocks: 300);
            if (payload.RedactUserPaths) cleaned = RedactSensitivePaths(cleaned);
            bundle.LogsPath = Path.Combine(dir, "logs.txt");
            File.WriteAllText(bundle.LogsPath, cleaned, new UTF8Encoding(false));
        }

        if (payload.AttachEditorLog)
        {
            string editorLogText = "";
            if (!string.IsNullOrWhiteSpace(payload.CrashRecord?.EditorLogTailPath) &&
                File.Exists(payload.CrashRecord.EditorLogTailPath))
            {
                editorLogText = File.ReadAllText(payload.CrashRecord.EditorLogTailPath, Encoding.UTF8);
            }
            else
            {
                EditorLog.Flush();
                string? sourceLog = payload.CrashFilePath != null && File.Exists(EditorLog.PreviousLogPath ?? "")
                    ? EditorLog.PreviousLogPath
                    : EditorLog.LogPath;
                editorLogText = EditorLog.ReadTail(sourceLog, 256 * 1024);
            }

            if (!string.IsNullOrWhiteSpace(editorLogText))
            {
                if (payload.RedactUserPaths) editorLogText = RedactSensitivePaths(editorLogText);
                bundle.EditorLogTailPath = Path.Combine(dir, "editor-log-tail.txt");
                File.WriteAllText(bundle.EditorLogTailPath, editorLogText, new UTF8Encoding(false));
            }
        }

        if (payload.AttachScreenshot)
            bundle.ScreenshotPath = CaptureGameViewScreenshot(dir);

        if (!string.IsNullOrWhiteSpace(payload.CrashFilePath) && File.Exists(payload.CrashFilePath))
        {
            string crashText = File.ReadAllText(payload.CrashFilePath, Encoding.UTF8);
            if (payload.RedactUserPaths) crashText = RedactSensitivePaths(crashText);
            bundle.CrashTextPath = Path.Combine(dir, "crash.txt");
            File.WriteAllText(bundle.CrashTextPath, crashText, new UTF8Encoding(false));
        }

        if (!string.IsNullOrWhiteSpace(payload.CrashRecord?.MetadataPath) &&
            File.Exists(payload.CrashRecord.MetadataPath))
        {
            string metaText = File.ReadAllText(payload.CrashRecord.MetadataPath, Encoding.UTF8);
            if (payload.RedactUserPaths) metaText = RedactSensitivePaths(metaText);
            bundle.CrashMetadataPath = Path.Combine(dir, "crash.json");
            File.WriteAllText(bundle.CrashMetadataPath, metaText, new UTF8Encoding(false));
        }

        if (!string.IsNullOrWhiteSpace(payload.CrashRecord?.DeviceFaultBlobPath) &&
            File.Exists(payload.CrashRecord.DeviceFaultBlobPath))
        {
            bundle.DeviceFaultBlobPath = Path.Combine(dir, Path.GetFileName(payload.CrashRecord.DeviceFaultBlobPath));
            File.Copy(payload.CrashRecord.DeviceFaultBlobPath, bundle.DeviceFaultBlobPath, overwrite: true);
        }

        if (createZip)
        {
            string zipPath = Path.Combine(root, $"XEngine-Report-{stamp}.zip");
            bundle.ZipArchivePath = CreateZipArchive(dir, zipPath);
        }

        return bundle;
    }

    /// <summary>Creates a compressed <c>.zip</c> archive containing all files in <paramref name="bundleDirectory"/>.</summary>
    public static string CreateZipArchive(string bundleDirectory, string? outputZipPath = null)
    {
        if (string.IsNullOrWhiteSpace(bundleDirectory) || !Directory.Exists(bundleDirectory))
            throw new DirectoryNotFoundException($"Bundle directory not found: {bundleDirectory}");

        string fullDir = Path.GetFullPath(bundleDirectory);
        string zipPath = outputZipPath ?? (fullDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + ".zip");
        string? zipParent = Path.GetDirectoryName(zipPath);
        if (!string.IsNullOrEmpty(zipParent)) Directory.CreateDirectory(zipParent);
        if (File.Exists(zipPath)) File.Delete(zipPath);

        ZipFile.CreateFromDirectory(fullDir, zipPath, CompressionLevel.Optimal, includeBaseDirectory: false);
        return zipPath;
    }

    /// <summary>The report.txt / email body text: user description plus everything we know.</summary>
    public static string BuildReportText(BugReportPayload payload)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(payload.Title))
            sb.AppendLine($"Title:    {payload.Title.Trim()}");
        if (!string.IsNullOrWhiteSpace(payload.Category))
            sb.AppendLine($"Category: {payload.Category.Trim()}");
        sb.AppendLine($"Reporter: {(string.IsNullOrWhiteSpace(payload.UserEmail) ? "(none)" : payload.UserEmail.Trim())}");
        sb.AppendLine();
        sb.AppendLine(payload.Description.Trim());
        sb.AppendLine();
        sb.AppendLine("---- System info ----");
        sb.AppendLine(string.IsNullOrWhiteSpace(payload.SystemInfoText)
            ? BuildSystemInfo(payload.RedactUserPaths)
            : payload.SystemInfoText);

        if (payload.CrashFilePath != null && File.Exists(payload.CrashFilePath))
        {
            sb.AppendLine("---- Crash record ----");
            sb.AppendLine(File.ReadAllText(payload.CrashFilePath));
        }
        return sb.ToString();
    }
}
