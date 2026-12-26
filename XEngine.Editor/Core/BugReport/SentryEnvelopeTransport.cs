// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using XEngine.Async;
using XEngine.Editor.Theming;

namespace XEngine.Editor.Core.BugReport;

/// <summary>Parsed Sentry-compatible DSN (works with Sentry Cloud, GlitchTip, Bugsink, and Worker relays).</summary>
public sealed record SentryDsn(
    string Raw,
    string Scheme,
    string PublicKey,
    string Host,
    int Port,
    string PathPrefix,
    string ProjectId,
    Uri EnvelopeEndpointUri);

/// <summary>
/// Zero-dependency Sentry Envelope v7 transport over <see cref="HttpClient"/>.
/// Compatible with Sentry.io (free Developer / Open Source plans), GlitchTip (cloud or self-hosted),
/// Bugsink, and lightweight HTTP relays without pulling any third-party SDK package.
/// </summary>
public static class SentryEnvelopeTransport
{
    public const string SdkName = "xengine.crashreporter";
    public const string DsnEnvVar = "XENGINE_CRASH_DSN";

    /// <summary>
    /// Optional build-time default public write-only DSN. Empty until configured by the maintainer;
    /// users or deployments can override via <see cref="DsnEnvVar"/> or <see cref="EditorSettings.BugReportCrashDsn"/>.
    /// </summary>
    public const string DefaultPublicDsn = "";

    private const int SendTimeoutMs = 15_000;
    private const int MaxSingleAttachmentBytes = 2 * 1024 * 1024;
    private const int MaxTotalAttachmentBytes = 4 * 1024 * 1024;

    private static readonly HttpClient s_sharedHttpClient = new()
    {
        Timeout = TimeSpan.FromMilliseconds(SendTimeoutMs),
    };

    private static readonly JsonSerializerOptions s_compactJson = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Resolves the effective DSN from env var -> EditorSettings -> build default.</summary>
    public static string ResolveEffectiveDsn(EditorSettings? settings = null, string? envDsnOverride = null)
    {
        string? env = envDsnOverride ?? Environment.GetEnvironmentVariable(DsnEnvVar);
        if (!string.IsNullOrWhiteSpace(env)) return env.Trim();

        string? configured = (settings ?? EditorSettings.Instance).BugReportCrashDsn;
        if (!string.IsNullOrWhiteSpace(configured)) return configured.Trim();

        return DefaultPublicDsn;
    }

    public static bool IsConfigured(EditorSettings? settings = null, string? envDsnOverride = null)
        => TryParseDsn(ResolveEffectiveDsn(settings, envDsnOverride), out _);

    /// <summary>
    /// Parses standard and custom-prefix Sentry DSNs:
    /// <c>https://&lt;publicKey&gt;@&lt;host&gt;[:&lt;port&gt;][/&lt;prefix&gt;]/&lt;projectId&gt;</c>.
    /// </summary>
    public static bool TryParseDsn(string? dsn, out SentryDsn? parsed)
    {
        parsed = null;
        if (string.IsNullOrWhiteSpace(dsn)) return false;
        if (!Uri.TryCreate(dsn.Trim(), UriKind.Absolute, out Uri? uri)) return false;
        if (!string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uri.Scheme, "http", StringComparison.OrdinalIgnoreCase))
            return false;

        string userInfo = uri.UserInfo;
        if (string.IsNullOrWhiteSpace(userInfo)) return false;
        int colon = userInfo.IndexOf(':');
        string publicKey = colon >= 0 ? userInfo[..colon] : userInfo;
        if (string.IsNullOrWhiteSpace(publicKey)) return false;

        string path = uri.AbsolutePath.Trim('/');
        if (string.IsNullOrWhiteSpace(path)) return false;

        int lastSlash = path.LastIndexOf('/');
        string projectId = lastSlash >= 0 ? path[(lastSlash + 1)..] : path;
        string prefix = lastSlash >= 0 ? "/" + path[..lastSlash] : "";
        if (string.IsNullOrWhiteSpace(projectId)) return false;

        string authority = uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port}";
        string endpoint = $"{uri.Scheme}://{authority}{prefix}/api/{projectId}/envelope/";
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out Uri? endpointUri))
            return false;

        parsed = new SentryDsn(
            Raw: dsn.Trim(),
            Scheme: uri.Scheme,
            PublicKey: publicKey,
            Host: uri.Host,
            Port: uri.Port,
            PathPrefix: prefix,
            ProjectId: projectId,
            EnvelopeEndpointUri: endpointUri);
        return true;
    }

    /// <summary>
    /// Uploads a report bundle as a Sentry Envelope on the thread pool via XTask and invokes
    /// <paramref name="onDone"/> on the main thread with <c>(ok, message, eventId)</c>.
    /// </summary>
    public static async XTaskVoid SendAsync(
        BugReportPayload payload,
        BugReportBundle bundle,
        string dsnString,
        Action<bool, string, string?> onDone)
    {
        bool ok = false;
        string message = "";
        string? eventId = null;

        var cts = new CancellationTokenSource();
        cts.CancelAfterSlim(SendTimeoutMs);
        try
        {
            await XTask.SwitchToThreadPool();
            Task<(bool Ok, string Message, string? EventId)> sendTask =
                SendCoreAsync(payload, bundle, dsnString, null, cts.Token);
            await ((Task)sendTask).AsXTask();
            (ok, message, eventId) = sendTask.GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            message = $"Online report timed out after {SendTimeoutMs / 1000}s";
        }
        catch (Exception ex)
        {
            message = ex.InnerException?.Message ?? ex.Message;
        }
        finally
        {
            cts.Dispose();
        }

        await XTask.SwitchToMainThread();
        onDone(ok, message, eventId);
    }

    /// <summary>Testable async core supporting injectable <see cref="HttpClient"/>.</summary>
    internal static async Task<(bool Ok, string Message, string? EventId)> SendCoreAsync(
        BugReportPayload payload,
        BugReportBundle bundle,
        string dsnString,
        HttpClient? httpClientOverride = null,
        CancellationToken ct = default)
    {
        if (!TryParseDsn(dsnString, out SentryDsn? dsn) || dsn == null)
            return (false, "Invalid Sentry/GlitchTip DSN format.", null);

        string eventId = Guid.NewGuid().ToString("N");
        DateTimeOffset sentAt = DateTimeOffset.UtcNow;
        byte[] body = BuildEnvelopeBytes(payload, bundle, dsn, eventId, sentAt);

        string authHeader = BuildAuthHeader(dsn.PublicKey, sentAt, BugReportBuilder.EditorVersion());
        using var request = new HttpRequestMessage(HttpMethod.Post, dsn.EnvelopeEndpointUri);
        request.Headers.TryAddWithoutValidation("X-Sentry-Auth", authHeader);
        request.Headers.UserAgent.ParseAdd($"{SdkName}/{BugReportBuilder.EditorVersion()}");
        request.Content = new ByteArrayContent(body);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/x-sentry-envelope");

        HttpClient client = httpClientOverride ?? s_sharedHttpClient;
        using HttpResponseMessage response = await client.SendAsync(request, ct).ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
            return (true, $"Uploaded event {eventId}", eventId);

        string responseBody = "";
        try { responseBody = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false); }
        catch { }
        if (responseBody.Length > 240) responseBody = responseBody[..240] + "...";
        string detail = string.IsNullOrWhiteSpace(responseBody)
            ? $"HTTP {(int)response.StatusCode} ({response.ReasonPhrase})"
            : $"HTTP {(int)response.StatusCode}: {responseBody}";
        return (false, detail, null);
    }

    internal static string BuildAuthHeader(string publicKey, DateTimeOffset timestampUtc, string sdkVersion)
    {
        long ts = timestampUtc.ToUnixTimeSeconds();
        return $"Sentry sentry_version=7, sentry_timestamp={ts}, sentry_client={SdkName}/{sdkVersion}, sentry_key={publicKey}";
    }

    /// <summary>
    /// Serializes a Sentry Envelope v7 byte buffer containing the primary <c>event</c> item plus
    /// bounded <c>attachment</c> items (report text, crash record, logs, editor log tail, screenshot,
    /// GPU device-fault binary). Uses strict LF (<c>0x0A</c>) separators and exact UTF-8 byte lengths.
    /// </summary>
    internal static byte[] BuildEnvelopeBytes(
        BugReportPayload payload,
        BugReportBundle bundle,
        SentryDsn dsn,
        string? eventIdOverride = null,
        DateTimeOffset? sentAtUtcOverride = null)
    {
        string eventId = string.IsNullOrWhiteSpace(eventIdOverride) ? Guid.NewGuid().ToString("N") : eventIdOverride;
        DateTimeOffset sentAt = sentAtUtcOverride ?? DateTimeOffset.UtcNow;
        string sentAtIso = sentAt.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        string release = $"xengine-editor@{BugReportBuilder.EditorVersion()}";

        using var ms = new MemoryStream(16 * 1024);

        // 1. Envelope Header
        var envHeader = new Dictionary<string, object?>
        {
            ["event_id"] = eventId,
            ["sent_at"] = sentAtIso,
            ["dsn"] = dsn.Raw,
            ["sdk"] = new Dictionary<string, string>
            {
                ["name"] = SdkName,
                ["version"] = BugReportBuilder.EditorVersion(),
            },
        };
        WriteJsonLine(ms, envHeader);

        // 2. Event Item
        Dictionary<string, object?> eventObj = BuildEventObject(payload, eventId, sentAtIso, release);
        byte[] eventBytes = JsonSerializer.SerializeToUtf8Bytes(eventObj, s_compactJson);
        WriteJsonLine(ms, new Dictionary<string, object?>
        {
            ["type"] = "event",
            ["length"] = eventBytes.Length,
            ["content_type"] = "application/json",
        });
        ms.Write(eventBytes, 0, eventBytes.Length);
        ms.WriteByte((byte)'\n');

        // 3. Attachment Items (bounded so free-tier attachment quotas stay safe)
        int totalAttachmentBytes = 0;
        TryAppendFileAttachment(ms, bundle.ReportTextPath, "report.txt", "text/plain", ref totalAttachmentBytes);
        TryAppendFileAttachment(ms, bundle.CrashTextPath, "crash.txt", "text/plain", ref totalAttachmentBytes);
        TryAppendFileAttachment(ms, bundle.LogsPath, "logs.txt", "text/plain", ref totalAttachmentBytes);
        TryAppendFileAttachment(ms, bundle.EditorLogTailPath, "editor-log-tail.txt", "text/plain", ref totalAttachmentBytes);
        TryAppendFileAttachment(ms, bundle.ScreenshotPath, "screenshot.png", "image/png", ref totalAttachmentBytes);
        if (!string.IsNullOrWhiteSpace(bundle.DeviceFaultBlobPath))
        {
            TryAppendFileAttachment(ms, bundle.DeviceFaultBlobPath,
                Path.GetFileName(bundle.DeviceFaultBlobPath), "application/octet-stream", ref totalAttachmentBytes);
        }

        return ms.ToArray();
    }

    private static Dictionary<string, object?> BuildEventObject(
        BugReportPayload payload,
        string eventId,
        string timestampIso,
        string release)
    {
        CrashRecord? crash = payload.CrashRecord;
        bool isCrash = crash != null ||
            payload.Category.Contains("crash", StringComparison.OrdinalIgnoreCase) ||
            payload.Category.Contains("崩溃", StringComparison.Ordinal);

        string level = crash is { IsTerminating: true } ? "fatal" : (isCrash ? "error" : "info");
        string title = string.IsNullOrWhiteSpace(payload.Title)
            ? (crash != null ? crash.ShortSummary() : "XEngine Bug Report")
            : payload.Title.Trim();
        string description = payload.RedactUserPaths
            ? BugReportBuilder.RedactSensitivePaths(payload.Description)
            : payload.Description;
        string sysInfo = payload.RedactUserPaths
            ? BugReportBuilder.RedactSensitivePaths(payload.SystemInfoText)
            : payload.SystemInfoText;

        var tags = new Dictionary<string, string>
        {
            ["category"] = string.IsNullOrWhiteSpace(payload.Category) ? "unknown" : payload.Category,
            ["engine_version"] = BugReportBuilder.EditorVersion(),
            ["os_arch"] = RuntimeInformation.OSArchitecture.ToString(),
            ["graphics_backend"] = crash != null && !string.IsNullOrWhiteSpace(crash.GraphicsBackend)
                ? TruncateTag(crash.GraphicsBackend)
                : TruncateTag(BugReportBuilder.ResolveGpuSummary()),
        };
        if (crash != null)
        {
            tags["crash_kind"] = crash.Kind.ToString();
            tags["crash_id"] = crash.Id;
        }

        var contexts = new Dictionary<string, object?>
        {
            ["os"] = new Dictionary<string, object?>
            {
                ["name"] = RuntimeInformation.OSDescription,
                ["raw_description"] = RuntimeInformation.OSDescription,
            },
            ["runtime"] = new Dictionary<string, object?>
            {
                ["name"] = ".NET",
                ["version"] = Environment.Version.ToString(),
            },
            ["app"] = new Dictionary<string, object?>
            {
                ["app_name"] = "XEngine Editor",
                ["app_version"] = BugReportBuilder.EditorVersion(),
            },
        };

        var extra = new Dictionary<string, object?>
        {
            ["report_title"] = title,
            ["user_description"] = description,
            ["system_info"] = sysInfo,
        };
        if (crash != null)
        {
            extra["crash_fingerprint"] = crash.Fingerprint;
            extra["project_name"] = crash.ProjectName;
            extra["scene_path"] = crash.ScenePath;
        }

        var evt = new Dictionary<string, object?>
        {
            ["event_id"] = eventId,
            ["timestamp"] = timestampIso,
            ["platform"] = "csharp",
            ["level"] = level,
            ["release"] = release,
            ["environment"] = "desktop-editor",
            ["message"] = new Dictionary<string, string> { ["formatted"] = title },
            ["tags"] = tags,
            ["contexts"] = contexts,
            ["extra"] = extra,
        };

        if (!string.IsNullOrWhiteSpace(payload.UserEmail))
        {
            evt["user"] = new Dictionary<string, string> { ["email"] = payload.UserEmail.Trim() };
        }

        if (crash != null)
        {
            string stack = payload.RedactUserPaths
                ? BugReportBuilder.RedactSensitivePaths(crash.StackTrace)
                : crash.StackTrace;
            List<Dictionary<string, object?>> frames = ParseManagedStackFrames(stack);
            var exEntry = new Dictionary<string, object?>
            {
                ["type"] = string.IsNullOrWhiteSpace(crash.ExceptionType) ? "XEngineCrash" : crash.ExceptionType,
                ["value"] = payload.RedactUserPaths
                    ? BugReportBuilder.RedactSensitivePaths(crash.Message)
                    : crash.Message,
                ["mechanism"] = new Dictionary<string, object?>
                {
                    ["type"] = crash.Kind.ToString(),
                    ["handled"] = !crash.IsTerminating,
                },
            };
            if (frames.Count > 0)
            {
                exEntry["stacktrace"] = new Dictionary<string, object?> { ["frames"] = frames };
            }

            evt["exception"] = new Dictionary<string, object?>
            {
                ["values"] = new[] { exEntry },
            };
            if (!string.IsNullOrWhiteSpace(crash.Fingerprint))
                evt["fingerprint"] = new[] { crash.ExceptionType, crash.Fingerprint };
        }

        return evt;
    }

    /// <summary>
    /// Parses .NET stack trace lines (<c>at Namespace.Type.Method(...) in path:line N</c>) into
    /// Sentry stack frames ordered outermost-to-innermost (Sentry's required frame order).
    /// </summary>
    internal static List<Dictionary<string, object?>> ParseManagedStackFrames(string? stackTrace)
    {
        var frames = new List<Dictionary<string, object?>>();
        if (string.IsNullOrWhiteSpace(stackTrace)) return frames;

        using var reader = new StringReader(stackTrace);
        string? line;
        while ((line = reader.ReadLine()) != null && frames.Count < 64)
        {
            string trimmed = line.Trim();
            if (!trimmed.StartsWith("at ", StringComparison.Ordinal)) continue;
            string body = trimmed[3..].Trim();
            if (body.Length == 0) continue;

            string function = body;
            string? fileName = null;
            int? lineNo = null;

            int inIdx = body.IndexOf(" in ", StringComparison.Ordinal);
            if (inIdx > 0)
            {
                function = body[..inIdx].Trim();
                string loc = body[(inIdx + 4)..].Trim();
                int lineIdx = loc.LastIndexOf(":line ", StringComparison.Ordinal);
                if (lineIdx > 0)
                {
                    fileName = loc[..lineIdx];
                    if (int.TryParse(loc[(lineIdx + 6)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedLine))
                        lineNo = parsedLine;
                }
                else
                {
                    fileName = loc;
                }
            }

            var frame = new Dictionary<string, object?>
            {
                ["function"] = function,
                ["in_app"] = function.StartsWith("XEngine.", StringComparison.Ordinal),
            };
            if (!string.IsNullOrEmpty(fileName)) frame["filename"] = fileName;
            if (lineNo.HasValue) frame["lineno"] = lineNo.Value;
            frames.Add(frame);
        }

        // Sentry expects caller-first (outermost -> innermost), reverse of .NET stack trace order.
        frames.Reverse();
        return frames;
    }

    private static void TryAppendFileAttachment(
        MemoryStream ms,
        string? filePath,
        string fileName,
        string contentType,
        ref int totalAttachmentBytes)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return;
        try
        {
            var info = new FileInfo(filePath);
            if (info.Length <= 0 || info.Length > MaxSingleAttachmentBytes) return;
            if (totalAttachmentBytes + info.Length > MaxTotalAttachmentBytes) return;

            byte[] data = File.ReadAllBytes(filePath);
            WriteJsonLine(ms, new Dictionary<string, object?>
            {
                ["type"] = "attachment",
                ["length"] = data.Length,
                ["filename"] = fileName,
                ["content_type"] = contentType,
                ["attachment_type"] = "event.attachment",
            });
            ms.Write(data, 0, data.Length);
            ms.WriteByte((byte)'\n');
            totalAttachmentBytes += data.Length;
        }
        catch
        {
            // Skip unreadable attachment rather than aborting the crash event.
        }
    }

    private static void WriteJsonLine(MemoryStream ms, object obj)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(obj, s_compactJson);
        ms.Write(bytes, 0, bytes.Length);
        ms.WriteByte((byte)'\n');
    }

    private static string TruncateTag(string value)
    {
        string clean = value.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return clean.Length <= 180 ? clean : clean[..177] + "...";
    }
}
