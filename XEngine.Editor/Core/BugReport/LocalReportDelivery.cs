// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;
using System.Text;

using XEngine.Editor.Utils;
using XEngine.Runtime;

namespace XEngine.Editor.Core.BugReport;

/// <summary>Result of a GitHub Issue handoff.</summary>
public readonly record struct LocalDeliveryResult(
    bool Succeeded,
    string Message,
    string? ArtifactPath = null);

/// <summary>
/// Prepares a GitHub Issue and reveals its local attachments for the user to review.
/// </summary>
public static class LocalReportDelivery
{
    public const string DefaultGitHubRepo = "FlameskyDexive/XEngine";
    public const int MaxGitHubUrlLength = 3800;

    /// <summary>Builds the standard report subject line.</summary>
    public static string BuildSubject(BugReportPayload payload)
    {
        string cat = string.IsNullOrWhiteSpace(payload.Category) ? "Report" : payload.Category.Trim();
        string proj = Projects.Project.Current != null ? $"[{Projects.Project.Current.Name}]" : "";
        string title = string.IsNullOrWhiteSpace(payload.Title) ? "XEngine Bug Report" : payload.Title.Trim();
        string subject = $"[XEngine][{cat}]{proj} {title}";
        return payload.RedactUserPaths ? BugReportBuilder.RedactSensitivePaths(subject) : subject;
    }

    /// <summary>
    /// Builds a pre-filled GitHub Issue URL with Markdown template and length cap.
    /// </summary>
    public static string BuildGitHubIssueUrl(
        BugReportPayload payload,
        string? zipPath = null,
        string? repoSlug = null)
    {
        string repo = string.IsNullOrWhiteSpace(repoSlug) ? DefaultGitHubRepo : repoSlug.Trim().Trim('/');
        bool isCrash = payload.CrashRecord != null ||
            payload.Category.Contains("crash", StringComparison.OrdinalIgnoreCase) ||
            payload.Category.Contains("崩溃", StringComparison.Ordinal);
        string labels = isCrash ? "bug,crash" : "bug";
        string title = BuildSubject(payload);

        string prefix = $"https://github.com/{repo}/issues/new?labels={Uri.EscapeDataString(labels)}&title={Uri.EscapeDataString(title)}&body=";
        int bodyBudget = Math.Max(200, MaxGitHubUrlLength - prefix.Length);

        string mdBody = BuildMarkdownSummary(payload, zipPath, maxStackChars: 1400);
        return prefix + EncodeToBudget(mdBody, bodyBudget);
    }

    /// <summary>Builds a complete Markdown summary copied to the clipboard for pasting into the Issue.</summary>
    public static string BuildMarkdownSummary(
        BugReportPayload payload,
        string? zipPath = null,
        int maxStackChars = 4000)
    {
        string desc = payload.RedactUserPaths
            ? BugReportBuilder.RedactSensitivePaths(payload.Description.Trim())
            : payload.Description.Trim();
        string sysInfo = string.IsNullOrWhiteSpace(payload.SystemInfoText)
            ? BugReportBuilder.BuildSystemInfo(payload.RedactUserPaths)
            : (payload.RedactUserPaths
                ? BugReportBuilder.RedactSensitivePaths(payload.SystemInfoText)
                : payload.SystemInfoText);

        var sb = new StringBuilder();
        sb.AppendLine("### Description");
        sb.AppendLine(string.IsNullOrWhiteSpace(desc) ? "(no description provided)" : desc);
        sb.AppendLine();

        if (payload.CrashRecord != null)
        {
            string stack = payload.CrashRecord.StackTrace;
            if (payload.RedactUserPaths)
                stack = BugReportBuilder.RedactSensitivePaths(stack);
            if (stack.Length > maxStackChars)
                stack = stack[..maxStackChars] + "\n... (see attached diagnostic zip for full stack and logs)";

            sb.AppendLine("### Crash Summary");
            sb.AppendLine($"- **Kind**: `{payload.CrashRecord.Kind}`");
            sb.AppendLine($"- **Fingerprint**: `{payload.CrashRecord.Fingerprint}`");
            sb.AppendLine($"- **Exception**: `{payload.CrashRecord.ExceptionType}`");
            sb.AppendLine();
            sb.AppendLine("```text");
            sb.AppendLine(stack);
            sb.AppendLine("```");
            sb.AppendLine();
        }

        sb.AppendLine("### System Info");
        sb.AppendLine("```text");
        sb.AppendLine(sysInfo.TrimEnd());
        sb.AppendLine("```");

        if (!string.IsNullOrWhiteSpace(zipPath))
        {
            sb.AppendLine();
            sb.AppendLine($"> **Diagnostic archive**: please drag and drop `{Path.GetFileName(zipPath)}` into this issue.");
        }

        return sb.ToString();
    }

    /// <summary>
    /// Opens a pre-filled GitHub Issue compose page, copies the full Markdown summary to the clipboard,
    /// and reveals the <c>.zip</c> archive so the user can drag-and-drop it into GitHub.
    /// </summary>
    public static LocalDeliveryResult LaunchGitHubIssue(
        BugReportPayload payload,
        BugReportBundle bundle,
        string? repoSlug = null,
        Action<string>? openUrl = null,
        Action<string>? revealPath = null,
        Action<string>? setClipboard = null)
    {
        try
        {
            string? artifact = bundle.ZipArchivePath ?? bundle.ReportTextPath;
            string summary = BuildMarkdownSummary(payload, artifact);
            (setClipboard ?? DefaultSetClipboard)(summary);

            string url = BuildGitHubIssueUrl(payload, artifact, repoSlug);
            if (openUrl != null) openUrl(url);
            else EditorUtils.OpenUrl(url, throwOnFailure: true);
            if (!string.IsNullOrWhiteSpace(artifact))
                (revealPath ?? EditorUtils.OpenFileSystemPath)(artifact);

            return new LocalDeliveryResult(
                true,
                "Opened pre-filled GitHub Issue, copied summary, and revealed diagnostic archive.",
                artifact);
        }
        catch (Exception ex)
        {
            return new LocalDeliveryResult(false, ex.Message, bundle.ZipArchivePath);
        }
    }

    /// <summary>
    /// Percent-encodes <paramref name="text"/> so the encoded string fits strictly inside
    /// <paramref name="maxEncodedLength"/> without ever cutting through a <c>%XX</c> escape or surrogate pair.
    /// </summary>
    internal static string EncodeToBudget(string text, int maxEncodedLength)
    {
        if (string.IsNullOrEmpty(text) || maxEncodedLength <= 0) return string.Empty;
        string full = Uri.EscapeDataString(text);
        if (full.Length <= maxEncodedLength) return full;

        const string suffix = "\n...(truncated - full report in attached zip / clipboard)";
        string encodedSuffix = Uri.EscapeDataString(suffix);
        int targetBudget = Math.Max(0, maxEncodedLength - encodedSuffix.Length);

        // Binary-search largest prefix of text whose URI encoding fits in targetBudget.
        int lo = 0, hi = text.Length;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            // Avoid splitting a UTF-16 surrogate pair.
            if (mid > 0 && mid < text.Length && char.IsHighSurrogate(text[mid - 1]))
                mid--;
            if (mid <= lo) break;

            if (Uri.EscapeDataString(text[..mid]).Length <= targetBudget)
                lo = mid;
            else
                hi = mid - 1;
        }

        string trimmed = lo > 0 ? Uri.EscapeDataString(text[..lo]) : "";
        return trimmed + encodedSuffix;
    }

    private static void DefaultSetClipboard(string text)
    {
        try { Input.Clipboard = text; }
        catch { /* headless / no window */ }
    }
}
