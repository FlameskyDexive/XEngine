// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

using XEngine.Runtime;

namespace XEngine.Editor.Core.BugReport;

/// <summary>
/// Clean-shutdown session sentinel. Managed <see cref="AppDomain.UnhandledException"/> cannot
/// intercept native crashes (SEH / SIGSEGV / AccessViolation / GPU driver crashes),
/// <see cref="StackOverflowException"/>, or abrupt OS termination. This sentinel writes a tiny
/// session marker on startup and deletes it on clean exit (or after a managed crash record is
/// already written). On the next launch, any orphaned marker belonging to a dead PID is converted
/// into a synthetic <see cref="CrashKind.NativeOrAbruptExit"/> crash record bundled with the tail
/// of <c>Editor-prev.log</c>.
/// </summary>
public static class CrashSessionSentinel
{
    internal const string SentinelPrefix = ".session-active-";
    private static readonly object _lock = new();
    private static string? _activeSentinelPath;
    private static string? _activeDirectory;
    private static bool _ended;
    private static bool _processExitHooked;

    public sealed class SentinelData
    {
        public int Pid { get; set; }
        public DateTimeOffset ProcessStartUtc { get; set; }
        public DateTimeOffset StartedUtc { get; set; }
        public string EngineVersion { get; set; } = "";
        public string GraphicsBackend { get; set; } = "";
        public string? ProjectName { get; set; }
        public string? ProjectRoot { get; set; }
        public string? EditorLogPath { get; set; }
        public string? SessionId { get; set; }
    }

    internal static string? ActiveSentinelPath
    {
        get { lock (_lock) return _activeSentinelPath; }
    }

    /// <summary>Starts tracking the current editor process session.</summary>
    public static void BeginSession(string? projectRootPath, string? crashesDirectoryOverride = null)
    {
        lock (_lock)
        {
            if (!_processExitHooked)
            {
                AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
                _processExitHooked = true;
            }
            _ended = false;
            string dir = crashesDirectoryOverride ?? ResolveCrashesDirectory(projectRootPath);
            WriteSentinelLocked(dir, projectRootPath);
        }
    }

    private static void OnProcessExit(object? sender, EventArgs e)
        => HandleProcessExit(Environment.ExitCode);

    /// <summary>
    /// Removes the active sentinel when the CLR performs a clean exit with code 0 (for example,
    /// an intentional restart via <see cref="Environment.Exit(int)"/>). Native crashes, GPU driver
    /// crashes, stack overflows, <see cref="Environment.FailFast(string?)"/>, external process
    /// kills, and non-zero exits leave the sentinel intact for next-launch recovery.
    /// </summary>
    internal static void HandleProcessExit(int exitCode)
    {
        if (exitCode == 0)
            MarkCleanExit();
    }

    /// <summary>
    /// Relocates the active sentinel when a project opens after startup (e.g. from the Launcher),
    /// removing the global fallback sentinel so it is not misclassified as an abrupt exit.
    /// </summary>
    public static void UpdateProject(string? projectRootPath, string? projectName = null, string? crashesDirectoryOverride = null)
    {
        lock (_lock)
        {
            if (_ended) return;
            string newDir = crashesDirectoryOverride ?? ResolveCrashesDirectory(projectRootPath);
            if (!string.Equals(_activeDirectory, newDir, StringComparison.OrdinalIgnoreCase))
            {
                TryDeleteFile(_activeSentinelPath);
                _activeSentinelPath = null;
            }
            WriteSentinelLocked(newDir, projectRootPath, projectName);
        }
    }

    /// <summary>Deletes the active sentinel during graceful shutdown or after managed crash capture.</summary>
    public static void MarkCleanExit()
    {
        lock (_lock)
        {
            _ended = true;
            TryDeleteFile(_activeSentinelPath);
            _activeSentinelPath = null;
            _activeDirectory = null;
        }
    }

    /// <summary>Alias used by <see cref="CrashHandler"/> once a managed crash record has been persisted.</summary>
    internal static void MarkManagedCrashRecorded() => MarkCleanExit();

    /// <summary>
    /// Scans <paramref name="directories"/> for orphaned session sentinels belonging to exited
    /// processes and synthesizes <see cref="CrashKind.NativeOrAbruptExit"/> crash records.
    /// </summary>
    public static List<CrashRecord> RecoverAbruptExits(
        IEnumerable<string> directories,
        Func<int, DateTimeOffset, bool>? isProcessAlive = null,
        int? currentPidOverride = null)
    {
        var recovered = new List<CrashRecord>();
        isProcessAlive ??= DefaultIsProcessAlive;
        int selfPid = currentPidOverride ?? Environment.ProcessId;
        var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string dir in directories)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;
            string fullDir = Path.GetFullPath(dir);
            if (!seenDirs.Add(fullDir)) continue;

            string[] files;
            try { files = Directory.GetFiles(fullDir, SentinelPrefix + "*.json"); }
            catch { continue; }

            for (int i = 0; i < files.Length; i++)
            {
                string file = files[i];
                SentinelData? data = TryReadSentinel(file);
                if (data == null)
                {
                    TryDeleteFile(file);
                    continue;
                }

                if (data.Pid == selfPid) continue;
                if (isProcessAlive(data.Pid, data.ProcessStartUtc)) continue;

                // Dead PID left an active sentinel behind -> abrupt / native exit.
                TryDeleteFile(file);

                try
                {
                    CrashRecord record = CreateAbruptExitRecord(fullDir, data);
                    recovered.Add(record);
                }
                catch
                {
                    // Recovery must never block editor startup.
                }
            }
        }

        return recovered;
    }

    private static CrashRecord CreateAbruptExitRecord(string crashesDir, SentinelData sentinel)
    {
        string? logSource = ResolvePreviousLogForSentinel(sentinel);
        string editorLogTail = !string.IsNullOrWhiteSpace(logSource)
            ? EditorLog.ReadTail(logSource, 128 * 1024)
            : "";

        string crashId = CrashHandler.AllocateCrashId(crashesDir);
        string textPath = Path.Combine(crashesDir, crashId + ".txt");
        string metaPath = Path.Combine(crashesDir, crashId + ".json");
        string? logTailPath = null;

        if (!string.IsNullOrWhiteSpace(editorLogTail))
        {
            logTailPath = Path.Combine(crashesDir, $"editorlog-{crashId}.txt");
            File.WriteAllText(logTailPath, editorLogTail, new UTF8Encoding(false));
        }

        string message =
            $"Previous editor session (PID {sentinel.Pid}) terminated unexpectedly without a managed exception " +
            "(possible native crash, GPU driver crash, stack overflow, or process kill).";

        string lastErrorHint = ExtractLastErrorLine(editorLogTail);
        if (!string.IsNullOrEmpty(lastErrorHint))
            message += $" Last logged error: {lastErrorHint}";

        DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
        var sb = new StringBuilder();
        sb.AppendLine($"CrashId:     {crashId}");
        sb.AppendLine($"Time:        {nowUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} (local) / {nowUtc:yyyy-MM-ddTHH:mm:ssZ}");
        sb.AppendLine($"Kind:        {CrashKind.NativeOrAbruptExit}");
        sb.AppendLine("Terminating: True");
        sb.AppendLine("Exception:   NativeOrAbruptExit");
        sb.AppendLine($"Message:     {message}");
        sb.AppendLine($"SessionPid:  {sentinel.Pid}");
        sb.AppendLine($"StartedUtc:  {sentinel.StartedUtc:yyyy-MM-ddTHH:mm:ssZ}");
        sb.AppendLine($"Engine:      {sentinel.EngineVersion}");
        sb.AppendLine($"Graphics:    {sentinel.GraphicsBackend}");
        if (!string.IsNullOrWhiteSpace(sentinel.ProjectName))
            sb.AppendLine($"Project:     {sentinel.ProjectName}");
        sb.AppendLine("Stack:");
        sb.AppendLine("(no managed stack trace — process exited abnormally before CLR unhandled handler could run)");
        sb.AppendLine();

        if (!string.IsNullOrWhiteSpace(editorLogTail))
        {
            sb.AppendLine("---- Previous Editor.log tail ----");
            sb.AppendLine(editorLogTail.Length > 24 * 1024
                ? editorLogTail[^ (24 * 1024)..]
                : editorLogTail);
        }

        File.WriteAllText(textPath, sb.ToString(), new UTF8Encoding(false));

        string normalizedErrorHint = NormalizeErrorForFingerprint(lastErrorHint);
        string fingerprint = CrashRecord.ComputeFingerprint(
            "NativeOrAbruptExit:" + (string.IsNullOrEmpty(normalizedErrorHint) ? sentinel.GraphicsBackend : normalizedErrorHint),
            null);

        var record = new CrashRecord
        {
            Id = crashId,
            TimestampUtc = nowUtc,
            Kind = CrashKind.NativeOrAbruptExit,
            Status = CrashReportStatus.Pending,
            IsTerminating = true,
            ExceptionType = "NativeOrAbruptExit",
            Message = message,
            StackTrace = "(no managed stack trace — abrupt or native termination)",
            Fingerprint = fingerprint,
            EngineVersion = sentinel.EngineVersion,
            OsDescription = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
            GraphicsBackend = sentinel.GraphicsBackend,
            ProjectName = sentinel.ProjectName,
            TextPath = textPath,
            MetadataPath = metaPath,
            EditorLogTailPath = logTailPath,
        };
        record.Save();
        return record;
    }

    private static string? ResolvePreviousLogForSentinel(SentinelData sentinel)
    {
        if (!string.IsNullOrWhiteSpace(sentinel.EditorLogPath))
        {
            string? dir = Path.GetDirectoryName(sentinel.EditorLogPath);
            if (!string.IsNullOrEmpty(dir))
            {
                string rotated = Path.Combine(dir, "Editor-prev.log");
                if (File.Exists(rotated)) return rotated;
            }
            if (File.Exists(sentinel.EditorLogPath) &&
                !string.Equals(sentinel.EditorLogPath, EditorLog.LogPath, StringComparison.OrdinalIgnoreCase))
            {
                return sentinel.EditorLogPath;
            }
        }
        return EditorLog.PreviousLogPath;
    }

    private static string ExtractLastErrorLine(string logTail)
    {
        if (string.IsNullOrWhiteSpace(logTail)) return "";
        string last = "";
        using var reader = new StringReader(logTail);
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            if (line.Contains("[error]", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("[exception]", StringComparison.OrdinalIgnoreCase))
            {
                last = line.Trim();
            }
        }
        if (last.Length > 180) last = last[..177] + "...";
        return last;
    }

    /// <summary>
    /// Strips leading wall-clock timestamps (e.g. <c>23:18:22.773 </c> or
    /// <c>2026-12-28 23:18:22.773 </c>) from an <see cref="EditorLog"/> error line so repeated
    /// abrupt exits with the same error share a stable fingerprint.
    /// </summary>
    internal static string NormalizeErrorForFingerprint(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return "";
        ReadOnlySpan<char> span = line.AsSpan().Trim();

        // Optional leading date: yyyy-MM-dd followed by space or 'T'
        if (span.Length >= 11
            && char.IsAsciiDigit(span[0]) && char.IsAsciiDigit(span[1])
            && char.IsAsciiDigit(span[2]) && char.IsAsciiDigit(span[3])
            && span[4] == '-'
            && char.IsAsciiDigit(span[5]) && char.IsAsciiDigit(span[6])
            && span[7] == '-'
            && char.IsAsciiDigit(span[8]) && char.IsAsciiDigit(span[9])
            && (span[10] == ' ' || span[10] == 'T'))
        {
            span = span[11..].TrimStart();
        }

        // Optional leading time: HH:mm:ss(.fff...)(Z) followed by whitespace
        if (span.Length >= 8
            && char.IsAsciiDigit(span[0]) && char.IsAsciiDigit(span[1]) && span[2] == ':'
            && char.IsAsciiDigit(span[3]) && char.IsAsciiDigit(span[4]) && span[5] == ':'
            && char.IsAsciiDigit(span[6]) && char.IsAsciiDigit(span[7]))
        {
            int pos = 8;
            if (pos < span.Length && span[pos] == '.')
            {
                pos++;
                while (pos < span.Length && char.IsAsciiDigit(span[pos])) pos++;
            }
            if (pos < span.Length && (span[pos] == 'Z' || span[pos] == 'z'))
                pos++;
            if (pos < span.Length && char.IsWhiteSpace(span[pos]))
                span = span[pos..].TrimStart();
        }

        return span.ToString();
    }

    private static void WriteSentinelLocked(string crashesDir, string? projectRootPath, string? projectName = null)
    {
        try
        {
            Directory.CreateDirectory(crashesDir);
            int pid = Environment.ProcessId;
            string path = Path.Combine(crashesDir, $"{SentinelPrefix}{pid}.json");

            DateTimeOffset startUtc = DateTimeOffset.UtcNow;
            try
            {
                using var self = Process.GetCurrentProcess();
                startUtc = self.StartTime.ToUniversalTime();
            }
            catch { /* fallback to now */ }

            string backend = Graphics.Device?.Capabilities?.BackendName
                ?? Runtime.RHI.GraphicsBackendSelection.Preferred?.ToString()
                ?? "Auto";

            var data = new SentinelData
            {
                Pid = pid,
                ProcessStartUtc = startUtc,
                StartedUtc = DateTimeOffset.UtcNow,
                EngineVersion = BugReportBuilder.EditorVersion(),
                GraphicsBackend = backend,
                ProjectName = projectName ?? Projects.Project.Current?.Name,
                ProjectRoot = NormalizeProjectRoot(projectRootPath),
                EditorLogPath = EditorLog.LogPath,
                SessionId = Program.HubSessionId,
            };

            string tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(data, CrashRecord.JsonOptions), new UTF8Encoding(false));
            File.Move(tmp, path, overwrite: true);

            _activeDirectory = crashesDir;
            _activeSentinelPath = path;
        }
        catch
        {
            // Sentinel is best-effort; never fail startup if disk is read-only.
        }
    }

    private static SentinelData? TryReadSentinel(string path)
    {
        try
        {
            string json = File.ReadAllText(path, Encoding.UTF8);
            return JsonSerializer.Deserialize<SentinelData>(json, CrashRecord.JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private static bool DefaultIsProcessAlive(int pid, DateTimeOffset expectedStartUtc)
    {
        if (pid <= 0) return false;
        try
        {
            using var proc = Process.GetProcessById(pid);
            if (proc.HasExited) return false;
            try
            {
                DateTime actualStartUtc = proc.StartTime.ToUniversalTime();
                // Allow a small clock/rounding skew (5 seconds); larger delta implies OS PID reuse.
                return Math.Abs((actualStartUtc - expectedStartUtc.UtcDateTime).TotalSeconds) < 5.0;
            }
            catch
            {
                return true;
            }
        }
        catch
        {
            return false;
        }
    }

    private static string ResolveCrashesDirectory(string? projectRootPath)
    {
        string? root = NormalizeProjectRoot(projectRootPath);
        if (!string.IsNullOrWhiteSpace(root))
            return Path.Combine(root, "Logs", "Crashes");
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "XEngine", "Crashes");
    }

    private static string? NormalizeProjectRoot(string? projectRootPath)
    {
        if (string.IsNullOrWhiteSpace(projectRootPath)) return null;
        string full = Path.GetFullPath(projectRootPath);
        if (File.Exists(full) && full.EndsWith(".xengine", StringComparison.OrdinalIgnoreCase))
            return Path.GetDirectoryName(full);
        return full;
    }

    private static void TryDeleteFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try { if (File.Exists(path)) File.Delete(path); }
        catch { }
    }
}
