// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace XEngine.Editor.Core.BugReport;

public enum CrashKind
{
    ManagedUnhandled = 0,
    GpuDeviceLost = 1,
    NativeOrAbruptExit = 2,
}

public enum CrashReportStatus
{
    Pending = 0,
    Sent = 1,
    Dismissed = 2,
}

/// <summary>
/// Structured sidecar metadata for a crash record (<c>crash-&lt;id&gt;.json</c>).
/// Stored alongside the human-readable <c>crash-&lt;id&gt;.txt</c> so tooling, UI history,
/// deduplication, and online transports can consume rich fields without parsing plain text.
/// </summary>
public sealed class CrashRecord
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public string Id { get; set; } = "";
    public DateTimeOffset TimestampUtc { get; set; } = DateTimeOffset.UtcNow;
    public CrashKind Kind { get; set; } = CrashKind.ManagedUnhandled;
    public CrashReportStatus Status { get; set; } = CrashReportStatus.Pending;
    public bool IsTerminating { get; set; }
    public string ExceptionType { get; set; } = "";
    public string Message { get; set; } = "";
    public string StackTrace { get; set; } = "";
    public string Fingerprint { get; set; } = "";
    public string EngineVersion { get; set; } = "";
    public string OsDescription { get; set; } = "";
    public string GraphicsBackend { get; set; } = "";
    public string? ProjectName { get; set; }
    public string? ScenePath { get; set; }
    public string TextPath { get; set; } = "";
    public string MetadataPath { get; set; } = "";
    public string? DeviceFaultBlobPath { get; set; }
    public string? EditorLogTailPath { get; set; }
    public string? RemoteEventId { get; set; }
    public DateTimeOffset? StatusUpdatedUtc { get; set; }

    /// <summary>
    /// Computes a stable 12-character hex fingerprint from the exception type and the top
    /// normalized managed stack frames so repeated crashes group reliably across machines.
    /// </summary>
    public static string ComputeFingerprint(string? exceptionType, string? stackTrace)
    {
        var sb = new StringBuilder();
        sb.Append(string.IsNullOrWhiteSpace(exceptionType) ? "UnknownException" : exceptionType.Trim());
        sb.Append('\n');

        if (!string.IsNullOrWhiteSpace(stackTrace))
        {
            int frames = 0;
            using var reader = new StringReader(stackTrace);
            string? line;
            while ((line = reader.ReadLine()) != null && frames < 5)
            {
                string trimmed = line.Trim();
                if (!trimmed.StartsWith("at ", StringComparison.Ordinal)) continue;

                // Strip source file path / line numbers (" in D:\...\Foo.cs:line 42") so builds
                // from different directories or minor line shifts keep the same fingerprint.
                int inIdx = trimmed.IndexOf(" in ", StringComparison.Ordinal);
                if (inIdx > 0) trimmed = trimmed[..inIdx];
                sb.Append(trimmed).Append('\n');
                frames++;
            }
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(hash, 0, 6).ToLowerInvariant();
    }

    /// <summary>Short single-line summary suitable for dropdown lists, badges, and issue titles.</summary>
    public string ShortSummary()
    {
        string shortType = ExceptionType;
        int lastDot = shortType.LastIndexOf('.');
        if (lastDot >= 0 && lastDot + 1 < shortType.Length)
            shortType = shortType[(lastDot + 1)..];
        if (string.IsNullOrWhiteSpace(shortType))
            shortType = Kind.ToString();

        string msg = Message.Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (msg.Length > 72) msg = msg[..69] + "...";
        return string.IsNullOrEmpty(msg) ? shortType : $"{shortType}: {msg}";
    }

    public void Save()
    {
        if (string.IsNullOrWhiteSpace(MetadataPath)) return;
        string? dir = Path.GetDirectoryName(MetadataPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string tmp = MetadataPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOptions), new UTF8Encoding(false));
        File.Move(tmp, MetadataPath, overwrite: true);
    }

    public static CrashRecord? TryLoad(string metadataPath)
    {
        try
        {
            if (!File.Exists(metadataPath)) return null;
            string json = File.ReadAllText(metadataPath, Encoding.UTF8);
            var record = JsonSerializer.Deserialize<CrashRecord>(json, JsonOptions);
            if (record == null) return null;
            record.MetadataPath = metadataPath;
            if (string.IsNullOrWhiteSpace(record.TextPath))
            {
                string candidate = Path.ChangeExtension(metadataPath, ".txt");
                if (File.Exists(candidate)) record.TextPath = candidate;
            }
            return record;
        }
        catch
        {
            return null;
        }
    }
}
