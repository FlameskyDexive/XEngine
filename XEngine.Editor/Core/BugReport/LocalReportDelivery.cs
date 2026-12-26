// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Diagnostics;
using System.IO;
using System.Text;

using XEngine.Editor.Utils;
using XEngine.Runtime;

namespace XEngine.Editor.Core.BugReport;

/// <summary>Result of a zero-config local report delivery action.</summary>
public readonly record struct LocalDeliveryResult(
    bool Succeeded,
    string Message,
    string? ArtifactPath = null);

/// <summary>
/// Zero-configuration local delivery channels for crash &amp; bug reports so users never have to
/// configure SMTP servers or app passwords:
/// <list type="number">
/// <item><b>System Mail Client (<c>mailto:</c>)</b>: builds a length-safe <c>mailto:</c> URI
/// (&lt;= 1,800 chars to stay safely below Windows <c>ShellExecute</c>'s ~2,083-char limit),
/// copies the full Markdown summary to the clipboard, and highlights the packaged <c>.zip</c>
/// archive in Explorer/Finder so the user can drag-and-drop it into the compose window.</item>
/// <item><b>Draft Email with Attachment (<c>.eml</c>)</b>: writes a standards-compliant RFC 5322
/// MIME <c>multipart/mixed</c> draft with <c>X-Unsent: 1</c>, RFC 2047 UTF-8 subject, and the
/// <c>.zip</c> embedded in Base64, opening directly in Thunderbird / Classic Outlook / Foxmail / Apple Mail.</item>
/// <item><b>GitHub Issue</b>: opens a pre-filled <c>issues/new</c> page in the browser and
/// highlights the <c>.zip</c> for drag-and-drop upload (ideal when no local desktop mail client is installed).</item>
/// <item><b>Export Diagnostic Zip</b>: packages everything to <c>.zip</c>, copies summary to clipboard, and reveals the folder.</item>
/// </list>
/// </summary>
public static class LocalReportDelivery
{
    public const string DefaultRecipientEmail = "flamesky@live.com";
    public const string DefaultGitHubRepo = "FlameskyDexive/XEngine";
    public const int MaxMailtoUrlLength = 1800;
    public const int MaxGitHubUrlLength = 3800;

    /// <summary>Builds the standard report subject line.</summary>
    public static string BuildSubject(BugReportPayload payload)
    {
        string cat = string.IsNullOrWhiteSpace(payload.Category) ? "Report" : payload.Category.Trim();
        string proj = Projects.Project.Current != null ? $"[{Projects.Project.Current.Name}]" : "";
        string title = string.IsNullOrWhiteSpace(payload.Title) ? "XEngine Bug Report" : payload.Title.Trim();
        return $"[XEngine][{cat}]{proj} {title}";
    }

    /// <summary>
    /// Builds a length-safe <c>mailto:</c> URI (always &lt;= <see cref="MaxMailtoUrlLength"/>)
    /// so Windows <c>ShellExecute</c> never silently drops or truncates the compose request.
    /// </summary>
    public static string BuildMailtoUri(
        BugReportPayload payload,
        string? recipient = null,
        string? zipPath = null)
    {
        string to = string.IsNullOrWhiteSpace(recipient) ? DefaultRecipientEmail : recipient.Trim();
        string subject = BuildSubject(payload);
        string encodedTo = Uri.EscapeDataString(to).Replace("%40", "@", StringComparison.Ordinal);
        string encodedSubject = Uri.EscapeDataString(subject);

        string prefix = $"mailto:{encodedTo}?subject={encodedSubject}&body=";
        int bodyBudget = Math.Max(120, MaxMailtoUrlLength - prefix.Length);

        string fullBody = BuildCompactEmailBody(payload, zipPath);
        string encodedBody = EncodeToBudget(fullBody, bodyBudget);
        return prefix + encodedBody;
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

    /// <summary>
    /// Builds an RFC 5322 + MIME <c>multipart/mixed</c> <c>.eml</c> draft with <c>X-Unsent: 1</c>
    /// and an optional Base64-encoded <c>.zip</c> attachment.
    /// </summary>
    public static string BuildEmlDraftContent(
        BugReportPayload payload,
        string? recipient = null,
        string? zipPath = null)
    {
        string to = string.IsNullOrWhiteSpace(recipient) ? DefaultRecipientEmail : recipient.Trim();
        string subject = BuildSubject(payload);
        string encodedSubject = EncodeRfc2047Utf8(subject);
        string boundary = "----=_XEngine_Report_" + Guid.NewGuid().ToString("N");

        string bodyText = BugReportBuilder.BuildReportText(payload);
        if (payload.RedactUserPaths)
            bodyText = BugReportBuilder.RedactSensitivePaths(bodyText);

        var sb = new StringBuilder(bodyText.Length + 2048);
        sb.Append("X-Unsent: 1\r\n");
        sb.Append("To: ").Append(to).Append("\r\n");
        if (!string.IsNullOrWhiteSpace(payload.UserEmail))
            sb.Append("Reply-To: ").Append(payload.UserEmail.Trim()).Append("\r\n");
        sb.Append("Subject: ").Append(encodedSubject).Append("\r\n");
        sb.Append("Date: ").Append(DateTimeOffset.Now.ToString("ddd, dd MMM yyyy HH:mm:ss zzz", System.Globalization.CultureInfo.InvariantCulture)).Append("\r\n");
        sb.Append("MIME-Version: 1.0\r\n");
        sb.Append("Content-Type: multipart/mixed; boundary=\"").Append(boundary).Append("\"\r\n");
        sb.Append("\r\n");

        // Part 1: UTF-8 plain text body (Base64 keeps non-ASCII/CJK intact across every client).
        sb.Append("--").Append(boundary).Append("\r\n");
        sb.Append("Content-Type: text/plain; charset=\"UTF-8\"\r\n");
        sb.Append("Content-Transfer-Encoding: base64\r\n");
        sb.Append("\r\n");
        AppendBase64Lines(sb, Encoding.UTF8.GetBytes(bodyText));
        sb.Append("\r\n");

        // Part 2: Optional .zip diagnostic attachment.
        if (!string.IsNullOrWhiteSpace(zipPath) && File.Exists(zipPath))
        {
            string fileName = Path.GetFileName(zipPath);
            byte[] zipBytes = File.ReadAllBytes(zipPath);
            sb.Append("--").Append(boundary).Append("\r\n");
            sb.Append("Content-Type: application/zip; name=\"").Append(fileName).Append("\"\r\n");
            sb.Append("Content-Transfer-Encoding: base64\r\n");
            sb.Append("Content-Disposition: attachment; filename=\"").Append(fileName).Append("\"\r\n");
            sb.Append("\r\n");
            AppendBase64Lines(sb, zipBytes);
            sb.Append("\r\n");
        }

        sb.Append("--").Append(boundary).Append("--\r\n");
        return sb.ToString();
    }

    /// <summary>Writes the <c>.eml</c> draft next to the bundle and returns its full file path.</summary>
    public static string WriteEmlDraft(BugReportPayload payload, BugReportBundle bundle, string? recipient = null)
    {
        string parent = Path.GetDirectoryName(bundle.DirectoryPath) ?? bundle.DirectoryPath;
        string baseName = !string.IsNullOrWhiteSpace(bundle.ZipArchivePath)
            ? Path.GetFileNameWithoutExtension(bundle.ZipArchivePath)
            : Path.GetFileName(bundle.DirectoryPath);
        string emlPath = Path.Combine(parent, baseName + ".eml");
        string content = BuildEmlDraftContent(payload, recipient, bundle.ZipArchivePath);
        File.WriteAllText(emlPath, content, new UTF8Encoding(false));
        return emlPath;
    }

    /// <summary>Builds a complete Markdown summary copied to the clipboard for easy paste into webmail / chat / issues.</summary>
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
            sb.AppendLine($"> **Diagnostic archive**: please drag and drop `{Path.GetFileName(zipPath)}` into this report/email.");
        }

        return sb.ToString();
    }

    /// <summary>
    /// Opens the system default mail client via <c>mailto:</c>, copies the full summary to the clipboard,
    /// and highlights the packaged <c>.zip</c> in Explorer/Finder.
    /// </summary>
    public static LocalDeliveryResult LaunchSystemMail(
        BugReportPayload payload,
        BugReportBundle bundle,
        string? recipient = null,
        Action<string>? openUrl = null,
        Action<string>? revealPath = null,
        Action<string>? setClipboard = null)
    {
        try
        {
            string? artifact = bundle.ZipArchivePath ?? bundle.ReportTextPath;
            string summary = BuildMarkdownSummary(payload, artifact);
            (setClipboard ?? DefaultSetClipboard)(summary);

            string mailtoUri = BuildMailtoUri(payload, recipient, artifact);
            (openUrl ?? EditorUtils.OpenUrl)(mailtoUri);
            if (!string.IsNullOrWhiteSpace(artifact))
                (revealPath ?? EditorUtils.OpenFileSystemPath)(artifact);

            return new LocalDeliveryResult(
                true,
                "Opened default mail client, copied summary, and revealed diagnostic archive.",
                artifact);
        }
        catch (Exception ex)
        {
            return new LocalDeliveryResult(false, ex.Message, bundle.ZipArchivePath);
        }
    }

    /// <summary>
    /// Generates an <c>.eml</c> draft with the <c>.zip</c> embedded as an attachment and opens it
    /// with the OS default <c>.eml</c> handler (Classic Outlook / Thunderbird / Foxmail / Apple Mail).
    /// </summary>
    public static LocalDeliveryResult LaunchEmlDraft(
        BugReportPayload payload,
        BugReportBundle bundle,
        string? recipient = null,
        Action<string>? openFile = null,
        Action<string>? setClipboard = null)
    {
        try
        {
            string summary = BuildMarkdownSummary(payload, bundle.ZipArchivePath);
            (setClipboard ?? DefaultSetClipboard)(summary);

            string emlPath = WriteEmlDraft(payload, bundle, recipient);
            (openFile ?? DefaultOpenFileShell)(emlPath);

            return new LocalDeliveryResult(
                true,
                $"Created and opened .eml draft with attachment: {Path.GetFileName(emlPath)}",
                emlPath);
        }
        catch (Exception ex)
        {
            return new LocalDeliveryResult(false, ex.Message, bundle.ZipArchivePath);
        }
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
            (openUrl ?? EditorUtils.OpenUrl)(url);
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

    /// <summary>Copies the Markdown summary to the clipboard and highlights the <c>.zip</c> archive.</summary>
    public static LocalDeliveryResult ExportZipAndReveal(
        BugReportPayload payload,
        BugReportBundle bundle,
        Action<string>? revealPath = null,
        Action<string>? setClipboard = null)
    {
        try
        {
            string artifact = bundle.ZipArchivePath ?? bundle.DirectoryPath;
            string summary = BuildMarkdownSummary(payload, artifact);
            (setClipboard ?? DefaultSetClipboard)(summary);
            (revealPath ?? EditorUtils.OpenFileSystemPath)(artifact);

            return new LocalDeliveryResult(
                true,
                $"Exported diagnostic archive and copied summary: {Path.GetFileName(artifact)}",
                artifact);
        }
        catch (Exception ex)
        {
            return new LocalDeliveryResult(false, ex.Message, bundle.ZipArchivePath);
        }
    }

    private static string BuildCompactEmailBody(BugReportPayload payload, string? zipPath)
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
        if (!string.IsNullOrWhiteSpace(zipPath))
        {
            sb.AppendLine($"[Attachment reminder] Please drag and drop '{Path.GetFileName(zipPath)}' from the opened folder into this email.");
            sb.AppendLine();
        }
        sb.AppendLine(desc);
        sb.AppendLine();
        sb.AppendLine("---- System info ----");
        sb.AppendLine(sysInfo.TrimEnd());
        return sb.ToString();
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

    internal static string EncodeRfc2047Utf8(string value)
    {
        bool asciiPrintable = true;
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c < 0x20 || c > 0x7E) { asciiPrintable = false; break; }
        }
        if (asciiPrintable) return value;
        return "=?UTF-8?B?" + Convert.ToBase64String(Encoding.UTF8.GetBytes(value)) + "?=";
    }

    private static void AppendBase64Lines(StringBuilder sb, byte[] bytes)
    {
        string b64 = Convert.ToBase64String(bytes);
        const int lineLen = 76;
        for (int offset = 0; offset < b64.Length; offset += lineLen)
        {
            int count = Math.Min(lineLen, b64.Length - offset);
            sb.Append(b64, offset, count).Append("\r\n");
        }
    }

    private static void DefaultSetClipboard(string text)
    {
        try { Input.Clipboard = text; }
        catch { /* headless / no window */ }
    }

    private static void DefaultOpenFileShell(string filePath)
    {
        if (OperatingSystem.IsWindows())
            Process.Start(new ProcessStartInfo(filePath) { UseShellExecute = true });
        else if (OperatingSystem.IsMacOS())
            Process.Start("open", $"\"{filePath}\"");
        else
            Process.Start("xdg-open", $"\"{filePath}\"");
    }
}
