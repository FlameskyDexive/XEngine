// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using XHub.Platform;
using XHub.Services;

namespace XHub.Infrastructure;

/// <summary>
/// Global crash guard for XHub itself and zero-config local reporting helpers for editor crashes
/// surfaced through <see cref="HubSessionWatcher"/>.
/// </summary>
public static class HubCrashGuard
{
    public const string DefaultRecipientEmail = "flamesky@live.com";
    public const string DefaultGitHubRepo = "FlameskyDexive/XEngine";
    public const int MaxMailtoUrlLength = 1800;
    public const int MaxGitHubUrlLength = 3800;

    private static bool _installed;

    public static void Install()
    {
        if (_installed) return;
        _installed = true;

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            try
            {
                var ex = e.ExceptionObject as Exception ?? new Exception(e.ExceptionObject?.ToString() ?? "unknown");
                string path = WriteHubCrashRecord(ex, e.IsTerminating);
                HubLog.Error($"Unhandled XHub exception (saved to {path})", ex);
            }
            catch { /* last-resort best effort */ }
        };

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            HubLog.Error("Unobserved task exception in XHub", e.Exception);
            e.SetObserved();
        };
    }

    public static string WriteHubCrashRecord(Exception ex, bool isTerminating, string? crashesDirOverride = null)
    {
        string dir = crashesDirOverride ?? AppPaths.CrashesDir;
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, $"xhub-crash-{DateTime.Now:yyyyMMdd-HHmmss-fff}.txt");

        var sb = new StringBuilder();
        sb.AppendLine($"Time:        {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine($"App:         XHub {VersionInfo.DisplayVersion}");
        sb.AppendLine($"OS:          {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})");
        sb.AppendLine($".NET:        {Environment.Version}");
        sb.AppendLine($"Terminating: {isTerminating}");
        sb.AppendLine($"Exception:   {ex.GetType().FullName}");
        sb.AppendLine($"Message:     {ex.Message}");
        sb.AppendLine("Stack:");
        sb.AppendLine(ex.ToString());

        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        return path;
    }

    public static string BuildEditorCrashMailtoUri(
        string projectName,
        string summary,
        string? logPath,
        string? recipient = null)
    {
        string to = string.IsNullOrWhiteSpace(recipient) ? DefaultRecipientEmail : recipient.Trim();
        string subject = $"[XEngine][Crash][{projectName}] Editor crashed";
        string encodedTo = Uri.EscapeDataString(to).Replace("%40", "@", StringComparison.Ordinal);
        string prefix = $"mailto:{encodedTo}?subject={Uri.EscapeDataString(subject)}&body=";
        int budget = Math.Max(120, MaxMailtoUrlLength - prefix.Length);

        var body = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(logPath))
        {
            body.AppendLine($"[Attachment reminder] Please attach '{Path.GetFileName(logPath)}' from the opened folder.");
            body.AppendLine();
        }
        body.AppendLine($"Project: {projectName}");
        body.AppendLine($"XHub:    {VersionInfo.DisplayVersion}");
        body.AppendLine($"OS:      {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})");
        body.AppendLine();
        body.AppendLine(summary);

        return prefix + EncodeToBudget(body.ToString(), budget);
    }

    public static string BuildEditorCrashGitHubUrl(
        string projectName,
        string summary,
        string? logPath,
        string? repoSlug = null)
    {
        string repo = string.IsNullOrWhiteSpace(repoSlug) ? DefaultGitHubRepo : repoSlug.Trim().Trim('/');
        string title = $"[XEngine][Crash][{projectName}] Editor crashed";
        string prefix = $"https://github.com/{repo}/issues/new?labels=bug%2Ccrash&title={Uri.EscapeDataString(title)}&body=";
        int budget = Math.Max(200, MaxGitHubUrlLength - prefix.Length);

        var body = new StringBuilder();
        body.AppendLine("### Editor Crash (captured by XHub)");
        body.AppendLine($"- **Project**: `{projectName}`");
        body.AppendLine($"- **OS**: `{RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})`");
        body.AppendLine();
        body.AppendLine("```text");
        body.AppendLine(summary);
        body.AppendLine("```");
        if (!string.IsNullOrWhiteSpace(logPath))
        {
            body.AppendLine();
            body.AppendLine($"> Please drag and drop `{Path.GetFileName(logPath)}` from the opened folder into this issue.");
        }

        return prefix + EncodeToBudget(body.ToString(), budget);
    }

    /// <summary>Finds the newest crash file inside a project's <c>Logs/Crashes</c> directory, if any.</summary>
    public static string? FindLatestProjectCrashFile(string? projectPath)
    {
        if (string.IsNullOrWhiteSpace(projectPath)) return null;
        string crashDir = Path.Combine(projectPath, "Logs", "Crashes");
        if (!Directory.Exists(crashDir)) return null;
        try
        {
            string[] files = Directory.GetFiles(crashDir, "crash-*.txt");
            if (files.Length == 0) return null;
            Array.Sort(files, static (a, b) =>
                string.CompareOrdinal(Path.GetFileName(b), Path.GetFileName(a)));
            return files[0];
        }
        catch
        {
            return null;
        }
    }

    private static string EncodeToBudget(string text, int maxEncodedLength)
    {
        string full = Uri.EscapeDataString(text);
        if (full.Length <= maxEncodedLength) return full;

        const string suffix = "\n...(truncated - see attached crash log)";
        string encodedSuffix = Uri.EscapeDataString(suffix);
        int target = Math.Max(0, maxEncodedLength - encodedSuffix.Length);
        int lo = 0, hi = text.Length;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (mid > 0 && mid < text.Length && char.IsHighSurrogate(text[mid - 1]))
                mid--;
            if (mid <= lo) break;
            if (Uri.EscapeDataString(text[..mid]).Length <= target)
                lo = mid;
            else
                hi = mid - 1;
        }
        return (lo > 0 ? Uri.EscapeDataString(text[..lo]) : "") + encodedSuffix;
    }
}
