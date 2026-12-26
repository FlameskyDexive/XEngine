using System;
using System.IO;
using System.Net;
using System.Net.Mail;
using System.Threading;

using XEngine.Async;
using XEngine.Editor.Projects;
using XEngine.Editor.Theming;

namespace XEngine.Editor.Core.BugReport;

/// <summary>
/// SMTP delivery for bug reports (System.Net.Mail — in-box on net11.0, no extra package).
/// Network I/O runs on the thread pool via XTask; the completion callback runs on the
/// main thread so the dialog can update its UI directly.
/// </summary>
public static class BugReportMailer
{
    private const int SendTimeoutMs = 30_000;

    public static bool IsConfigured(EditorSettings s)
        => !string.IsNullOrWhiteSpace(s.BugReportSmtpHost)
           && !string.IsNullOrWhiteSpace(s.BugReportSmtpUserName)
           && !string.IsNullOrWhiteSpace(s.BugReportSmtpPassword);

    /// <summary>
    /// Sends the bundle files as attachments. <paramref name="onDone"/> fires on the main
    /// thread with (success, technical message). Call from the main thread; all file paths
    /// must already exist (see <see cref="BugReportBuilder.WriteBundle"/>).
    /// </summary>
    public static async XTaskVoid SendAsync(
        BugReportPayload payload,
        string bundleDirectory,
        string logsPath,
        string? screenshotPath,
        Action<bool, string> onDone)
    {
        var bundle = new BugReportBundle
        {
            DirectoryPath = bundleDirectory,
            LogsPath = logsPath,
            ScreenshotPath = screenshotPath,
            CrashTextPath = payload.CrashFilePath,
        };
        await SendBundleCoreAsync(payload, bundle, onDone);
    }

    /// <summary>
    /// Sends a full <see cref="BugReportBundle"/> via optional user-configured SMTP.
    /// Prefers attaching the single compressed <c>.zip</c> archive when available.
    /// </summary>
    public static async XTaskVoid SendBundleAsync(
        BugReportPayload payload,
        BugReportBundle bundle,
        Action<bool, string> onDone)
    {
        await SendBundleCoreAsync(payload, bundle, onDone);
    }

    private static async XTask SendBundleCoreAsync(
        BugReportPayload payload,
        BugReportBundle bundle,
        Action<bool, string> onDone)
    {
        bool ok = false;
        string result = "";

        var cts = new CancellationTokenSource();
        cts.CancelAfterSlim(SendTimeoutMs);
        try
        {
            await XTask.SwitchToThreadPool();

            var settings = EditorSettings.Instance;
            using var message = BuildMessage(payload, bundle, settings);
            using var smtp = new SmtpClient(settings.BugReportSmtpHost, settings.BugReportSmtpPort)
            {
                EnableSsl = settings.BugReportSmtpEnableSsl,
                Credentials = new NetworkCredential(settings.BugReportSmtpUserName, settings.BugReportSmtpPassword),
                Timeout = SendTimeoutMs - 2_000,
            };

            await smtp.SendMailAsync(message, cts.Token).AsXTask();
            ok = true;
        }
        catch (OperationCanceledException)
        {
            result = $"SMTP timed out after {SendTimeoutMs / 1000}s";
        }
        catch (Exception ex)
        {
            result = ex.InnerException?.Message ?? ex.Message;
        }
        finally
        {
            cts.Dispose();
        }

        await XTask.SwitchToMainThread();
        onDone(ok, result);
    }

    private static MailMessage BuildMessage(BugReportPayload payload, BugReportBundle bundle, EditorSettings settings)
    {
        string body = BugReportBuilder.BuildReportText(payload);
        if (payload.RedactUserPaths)
            body = BugReportBuilder.RedactSensitivePaths(body);

        var message = new MailMessage
        {
            From = new MailAddress(
                string.IsNullOrWhiteSpace(settings.BugReportFromAddress)
                    ? settings.BugReportSmtpUserName
                    : settings.BugReportFromAddress,
                "XEngine Bug Reporter"),
            Subject = LocalReportDelivery.BuildSubject(payload),
            Body = body,
        };
        message.To.Add(settings.BugReportToAddress);

        if (!string.IsNullOrWhiteSpace(payload.UserEmail))
        {
            try { message.ReplyToList.Add(new MailAddress(payload.UserEmail.Trim())); }
            catch (FormatException) { /* not a mail address - skip rather than fail the report */ }
        }

        if (!string.IsNullOrWhiteSpace(bundle.ZipArchivePath) && File.Exists(bundle.ZipArchivePath))
        {
            message.Attachments.Add(new Attachment(bundle.ZipArchivePath));
        }
        else
        {
            if (payload.AttachLogs && !string.IsNullOrWhiteSpace(bundle.LogsPath) && File.Exists(bundle.LogsPath))
                message.Attachments.Add(new Attachment(bundle.LogsPath));
            if (!string.IsNullOrWhiteSpace(bundle.EditorLogTailPath) && File.Exists(bundle.EditorLogTailPath))
                message.Attachments.Add(new Attachment(bundle.EditorLogTailPath));
            if (!string.IsNullOrWhiteSpace(bundle.ScreenshotPath) && File.Exists(bundle.ScreenshotPath))
                message.Attachments.Add(new Attachment(bundle.ScreenshotPath));
            if (!string.IsNullOrWhiteSpace(bundle.CrashTextPath) && File.Exists(bundle.CrashTextPath))
                message.Attachments.Add(new Attachment(bundle.CrashTextPath));
        }

        return message;
    }
}
