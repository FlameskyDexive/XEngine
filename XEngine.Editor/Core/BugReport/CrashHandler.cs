// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using XEngine.Async;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.Projects;
using XEngine.OrigamiUI;
using XEngine.Rosetta;
using XEngine.Runtime;

namespace XEngine.Editor.Core.BugReport;

/// <summary>
/// Full-lifecycle crash capture and recovery for the editor:
/// <list type="bullet">
/// <item>Installed at the very start of <see cref="Program.Main"/> (covering early startup, graphics init, and CLI modes).</item>
/// <item>Captures <see cref="AppDomain.UnhandledException"/>, <see cref="Game.OnGpuDeviceLost"/> (persisting <c>VK_EXT_device_fault</c> blobs), and unobserved task exceptions.</item>
/// <item>Cooperates with <see cref="CrashSessionSentinel"/> to detect native / driver / stack-overflow crashes that bypass CLR unhandled handlers.</item>
/// <item>Emits <see cref="HubSession.Crashed"/> when launched from XHub so XHub can immediately surface a crash dialog even if the editor cannot reopen.</item>
/// <item>Persists both human-readable <c>crash-*.txt</c> and structured <c>crash-*.json</c> records without discarding pending crashes before the user sees or acts on them.</item>
/// </list>
/// </summary>
public static class CrashHandler
{
    public const int DefaultMaxRetainedCrashes = 30;
    private const int CrashLogMaxBytes = 96 * 1024;
    private const int EditorLogTailMaxBytes = 128 * 1024;
    private const int InlineEditorLogPreviewBytes = 16 * 1024;

    private static readonly object _stateLock = new();
    private static bool _installed;
    private static int _crashIdCounter;
    private static GUI.Popups.BugReportPrefill? _pendingCrashPrefill;
    private static List<CrashRecord> _pendingCrashes = [];
    private static List<CrashRecord> _recentHistory = [];

    /// <summary>Latest crash prefill captured on startup, consumed when the user opens Help -> Report a Bug.</summary>
    internal static GUI.Popups.BugReportPrefill? PendingCrashPrefill
    {
        get { lock (_stateLock) return _pendingCrashPrefill; }
    }

    /// <summary>Number of pending (neither Sent nor Dismissed) crash records discovered for the current session.</summary>
    public static int PendingCrashCount
    {
        get { lock (_stateLock) return _pendingCrashes.Count; }
    }

    /// <summary>Snapshot of currently pending crash records (newest first).</summary>
    public static IReadOnlyList<CrashRecord> GetPendingCrashSnapshot()
    {
        lock (_stateLock) return _pendingCrashes.ToArray();
    }

    /// <summary>Snapshot of recent crash history across project + global crash directories (newest first).</summary>
    public static IReadOnlyList<CrashRecord> GetRecentHistorySnapshot()
    {
        lock (_stateLock) return _recentHistory.ToArray();
    }

    internal static GUI.Popups.BugReportPrefill? ConsumePendingCrashPrefill()
    {
        lock (_stateLock)
        {
            var prefill = _pendingCrashPrefill;
            _pendingCrashPrefill = null;
            return prefill;
        }
    }

    internal static bool ShouldShowInteractiveCrashMessageBox(
        bool isWindows, bool serve, bool buildMode, bool refreshAssets,
        string? panelScreenshotType, string? noDialogEnv, string? optInDialogEnv = null)
    {
        if (!isWindows) return false;
        if (serve || buildMode || refreshAssets || !string.IsNullOrEmpty(panelScreenshotType))
            return false;
        if (!string.IsNullOrEmpty(noDialogEnv))
            return false;
        // Opt-in only: a blocking Win32 MessageBoxW hangs crashed editor processes and blocks
        // AI / desktop iteration windows. Crashes always persist Logs/Crashes/crash-*.txt + .json
        // and surface non-blockingly via XHub or on next editor launch.
        return string.Equals(optInDialogEnv, "1", StringComparison.Ordinal)
            || string.Equals(optInDialogEnv, "true", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Decides whether the non-blocking floating BugReporterPanel should auto-open on startup
    /// when unreported crashes are found. Suppressed in all automated / headless / MCP modes.
    /// </summary>
    internal static bool ShouldAutoOpenCrashReporter(
        bool serve, bool buildMode, bool refreshAssets,
        string? panelScreenshotType, string? noDialogEnv, bool userPreferenceAutoOpen = true)
    {
        if (!userPreferenceAutoOpen) return false;
        if (serve || buildMode || refreshAssets || !string.IsNullOrEmpty(panelScreenshotType))
            return false;
        if (!string.IsNullOrEmpty(noDialogEnv))
            return false;
        return true;
    }

    public static void Install()
    {
        lock (_stateLock)
        {
            if (_installed) return;
            _installed = true;
        }

        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            // Observed late, GC-finalizer time; process survives — log only.
            Debug.LogWarning($"Unobserved task exception: {e.Exception}");
            e.SetObserved();
        };

        var prevXTaskHandler = XTaskScheduler.UnobservedTaskException;
        XTaskScheduler.UnobservedTaskException = ex =>
        {
            try { prevXTaskHandler?.Invoke(ex); }
            catch { Debug.LogError($"Unobserved XTask exception: {ex}"); }
        };

        Game.OnGpuDeviceLost += OnGpuDeviceLostCallback;
    }

    private static void OnGpuDeviceLostCallback(Exception ex) => _ = RecordGpuDeviceLost(ex);

    /// <summary>Crash records live with the project when one is open, else under LocalAppData.</summary>
    internal static string CrashesDirectory(Project? project)
        => project?.LogsPath is { } logs
            ? Path.Combine(logs, "Crashes")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "XEngine", "Crashes");

    /// <summary>Returns the ordered crash search directories (active project first, global fallback second).</summary>
    internal static string[] ActiveCrashDirectories(Project? project = null)
    {
        string projDir = CrashesDirectory(project ?? Project.Current);
        string globalDir = CrashesDirectory(null);
        if (string.Equals(projDir, globalDir, StringComparison.OrdinalIgnoreCase))
            return [globalDir];
        return [projDir, globalDir];
    }

    internal static void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        var project = Project.Current;
        // Crash reporting (including an opt-in native dialog) can outlive the editor window.
        // Don't make reopening the project wait for it or for OS process teardown.
        try
        {
            if (e.IsTerminating && project != null && EditorApplication.CanReleaseProjectOnExit)
                project.ReleaseDirectoryLease();
        }
        catch { /* Still try to persist the original failure. */ }

        // Best effort, nothing more: file I/O only, every step guarded so a failure in the
        // handler never masks the original crash.
        try
        {
            var ex = e.ExceptionObject as Exception ?? new Exception(e.ExceptionObject?.ToString() ?? "unknown");
            CrashRecord record = WriteCrashRecordFull(ex, project, e.IsTerminating, CrashKind.ManagedUnhandled);
            if (e.IsTerminating)
                CrashSessionSentinel.MarkManagedCrashRecorded();
            EmitHubCrashEvent(record, project);
            ShowCrashDialog(ex, record.TextPath);
        }
        catch
        {
            // Nothing safe left to do while the process tears down.
        }
    }

    /// <summary>
    /// Captures a terminal GPU device loss caught by <see cref="Game.RenderFrame"/> so
    /// <c>VK_EXT_device_fault</c> vendor binaries and logs are never silently discarded.
    /// </summary>
    internal static CrashRecord? RecordGpuDeviceLost(Exception ex)
    {
        try
        {
            var project = Project.Current;
            CrashRecord record = WriteCrashRecordFull(ex, project, isTerminating: false, CrashKind.GpuDeviceLost);
            lock (_stateLock)
            {
                _pendingCrashes.Insert(0, record);
                _recentHistory.Insert(0, record);
                _pendingCrashPrefill = CreatePrefillForRecord(record);
            }
            EmitHubCrashEvent(record, project);
            return record;
        }
        catch
        {
            return null;
        }
    }

    private static void EmitHubCrashEvent(CrashRecord record, Project? project)
    {
        try
        {
            HubSession.Emit(HubSession.Crashed, new
            {
                crashId = record.Id,
                kind = record.Kind.ToString(),
                exceptionType = record.ExceptionType,
                message = record.Message,
                fingerprint = record.Fingerprint,
                textPath = record.TextPath,
                metadataPath = record.MetadataPath,
                projectRoot = project?.RootPath,
            });
        }
        catch { /* best-effort */ }
    }

    /// <summary>
    /// Opt-in Win32 crash dialog (controlled via <c>XENGINE_CRASH_DIALOG=1</c>).
    /// </summary>
    private static void ShowCrashDialog(Exception ex, string reportPath)
    {
        if (!ShouldShowInteractiveCrashMessageBox(
                OperatingSystem.IsWindows(),
                Program.Serve,
                Program.BuildMode,
                Program.RefreshAssetsMode,
                Program.PanelScreenshotType,
                Environment.GetEnvironmentVariable("XENGINE_NO_CRASH_DIALOG"),
                Environment.GetEnvironmentVariable("XENGINE_CRASH_DIALOG")))
            return;

        // Never pass MB_TOPMOST so a crash dialog never hijacks unrelated desktop windows.
        const uint mbIconError = 0x10u, mbYesNo = 0x4u, mbSetForeground = 0x00010000u;
        string text =
            "XEngine Editor 遇到致命错误，即将退出。\n\n"
            + $"{ex.GetType().Name}: {ex.Message}\n\n"
            + "完整报错日志已写入：\n" + reportPath + "\n\n"
            + "是否打开这份报错日志？";
        string caption = "XEngine Editor";

        nint owner = IntPtr.Zero;
        try { owner = Window.InternalWindow?.Native?.Win32?.Hwnd ?? IntPtr.Zero; }
        catch { owner = IntPtr.Zero; }

        int choice = MessageBoxW(owner, text, caption, mbYesNo | mbIconError | mbSetForeground);
        if (choice == 6) // IDYES
        {
            try { System.Diagnostics.Process.Start("notepad.exe", $"\"{reportPath}\""); }
            catch { }
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    /// <summary>Allocates a collision-free crash identifier matching <c>crash-yyyyMMdd-HHmmss-fff</c>.</summary>
    internal static string AllocateCrashId(string directory, DateTime? nowOverride = null)
    {
        DateTime now = nowOverride ?? DateTime.Now;
        string baseId = $"crash-{now:yyyyMMdd-HHmmss-fff}";
        string candidate = baseId;
        int suffix = 0;
        while (File.Exists(Path.Combine(directory, candidate + ".txt")) ||
               File.Exists(Path.Combine(directory, candidate + ".json")))
        {
            suffix++;
            int seq = Interlocked.Increment(ref _crashIdCounter);
            candidate = $"{baseId}-{suffix}-{seq}";
        }
        return candidate;
    }

    /// <summary>Writes <c>Logs/Crashes/crash-&lt;timestamp&gt;.txt</c> (and sidecar metadata) synchronously. Returns the text path.</summary>
    internal static string WriteCrashRecord(Exception ex, Project? project, bool isTerminating)
        => WriteCrashRecordFull(ex, project, isTerminating, CrashKind.ManagedUnhandled).TextPath;

    /// <summary>
    /// Synchronously writes both human-readable <c>crash-&lt;id&gt;.txt</c> and structured
    /// <c>crash-&lt;id&gt;.json</c>, flushing <see cref="EditorLog"/> and persisting any
    /// <c>VK_EXT_device_fault</c> vendor binary.
    /// </summary>
    internal static CrashRecord WriteCrashRecordFull(
        Exception ex,
        Project? project,
        bool isTerminating,
        CrashKind kind = CrashKind.ManagedUnhandled,
        string? directoryOverride = null)
    {
        string dir = directoryOverride ?? CrashesDirectory(project);
        Directory.CreateDirectory(dir);
        string crashId = AllocateCrashId(dir);
        string textPath = Path.Combine(dir, crashId + ".txt");
        string metaPath = Path.Combine(dir, crashId + ".json");

        try { EditorLog.Flush(); } catch { }

        DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
        string exceptionType = ex.GetType().FullName ?? ex.GetType().Name;
        string formattedException = FormatExceptionChain(ex);
        string fingerprint = CrashRecord.ComputeFingerprint(exceptionType, ex.StackTrace ?? formattedException);

        var sb = new StringBuilder();
        sb.AppendLine($"CrashId:     {crashId}");
        sb.AppendLine($"Time:        {nowUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} (local) / {nowUtc:yyyy-MM-ddTHH:mm:ssZ}");
        sb.AppendLine($"Kind:        {kind}");
        sb.AppendLine($"Terminating: {isTerminating}");
        sb.AppendLine($"Fingerprint: {fingerprint}");
        sb.AppendLine($"Thread:      #{Environment.CurrentManagedThreadId} ({Thread.CurrentThread.Name ?? "unnamed"})");
        sb.AppendLine($"Exception:   {exceptionType}");
        sb.AppendLine($"Message:     {ex.Message}");
        sb.AppendLine("Stack:");
        sb.AppendLine(formattedException);
        sb.AppendLine();

        string systemInfo = "";
        try
        {
            systemInfo = BugReportBuilder.BuildSystemInfo();
            sb.AppendLine("---- System info ----");
            sb.AppendLine(systemInfo);
        }
        catch
        {
            // Keep writing the rest of the record even if system info queries fail while tearing down.
        }

        string? deviceFaultBlobPath = null;
        try
        {
            string faultSummary = Runtime.Backends.Vulkan.VulkanGraphicsDevice.LastDeviceFaultSummary;
            byte[]? faultBlob = Runtime.Backends.Vulkan.VulkanGraphicsDevice.LastDeviceFaultVendorBlob;
            if (faultBlob is { Length: > 0 } || !string.IsNullOrWhiteSpace(faultSummary))
            {
                sb.AppendLine("---- GPU device fault (VK_EXT_device_fault) ----");
                sb.AppendLine(!string.IsNullOrWhiteSpace(faultSummary) ? faultSummary : "(no driver description)");
                if (faultBlob is { Length: > 0 })
                {
                    deviceFaultBlobPath = Path.Combine(dir, $"devicefault-{crashId}.bin");
                    File.WriteAllBytes(deviceFaultBlobPath, faultBlob);
                    sb.AppendLine($"Vendor binary ({faultBlob.Length} bytes) written to: {deviceFaultBlobPath}");
                }
                sb.AppendLine();
            }
        }
        catch { /* diagnostics only */ }

        try
        {
            string rawLogs = GUI.Panels.ConsolePanel.DumpRecentLogsForCrash();
            string cleanedLogs = BugReportBuilder.DeduplicateAndBoundLogs(rawLogs, CrashLogMaxBytes, maxBlocks: 200);
            if (!string.IsNullOrWhiteSpace(cleanedLogs))
            {
                sb.AppendLine("---- Recent logs ----");
                sb.AppendLine(cleanedLogs);
                sb.AppendLine();
            }
        }
        catch { /* console store may be locked during teardown */ }

        string? editorLogTailPath = null;
        try
        {
            string logTail = EditorLog.ReadTail(EditorLog.LogPath, EditorLogTailMaxBytes);
            if (!string.IsNullOrWhiteSpace(logTail))
            {
                editorLogTailPath = Path.Combine(dir, $"editorlog-{crashId}.txt");
                File.WriteAllText(editorLogTailPath, logTail, new UTF8Encoding(false));

                sb.AppendLine("---- Editor.log tail ----");
                sb.AppendLine(logTail.Length > InlineEditorLogPreviewBytes
                    ? logTail[^InlineEditorLogPreviewBytes..]
                    : logTail);
            }
        }
        catch { /* best-effort */ }

        File.WriteAllText(textPath, sb.ToString(), new UTF8Encoding(false));

        var record = new CrashRecord
        {
            Id = crashId,
            TimestampUtc = nowUtc,
            Kind = kind,
            Status = CrashReportStatus.Pending,
            IsTerminating = isTerminating,
            ExceptionType = exceptionType,
            Message = ex.Message,
            StackTrace = formattedException,
            Fingerprint = fingerprint,
            EngineVersion = BugReportBuilder.EditorVersion(),
            OsDescription = RuntimeInformation.OSDescription,
            GraphicsBackend = BugReportBuilder.ResolveGpuSummary(),
            ProjectName = project?.Name,
            ScenePath = EditorSceneManager.CurrentScenePath,
            TextPath = textPath,
            MetadataPath = metaPath,
            DeviceFaultBlobPath = deviceFaultBlobPath,
            EditorLogTailPath = editorLogTailPath,
        };
        try { record.Save(); } catch { }

        return record;
    }

    /// <summary>Formats an exception including nested <see cref="Exception.InnerException"/> and <see cref="AggregateException.InnerExceptions"/>.</summary>
    internal static string FormatExceptionChain(Exception ex, int maxDepth = 8)
    {
        var sb = new StringBuilder();
        AppendExceptionRecursive(sb, ex, depth: 0, maxDepth);
        return sb.ToString().TrimEnd();
    }

    private static void AppendExceptionRecursive(StringBuilder sb, Exception ex, int depth, int maxDepth)
    {
        if (depth > maxDepth)
        {
            sb.AppendLine("... (inner exception depth limit reached)");
            return;
        }

        if (depth > 0)
            sb.AppendLine($"---> InnerException[{depth}] {ex.GetType().FullName}: {ex.Message} (HResult=0x{ex.HResult:X8})");
        else
            sb.AppendLine($"{ex.GetType().FullName}: {ex.Message} (HResult=0x{ex.HResult:X8})");

        sb.AppendLine(string.IsNullOrWhiteSpace(ex.StackTrace) ? "   (no stack trace)" : ex.StackTrace);

        if (ex is AggregateException agg && agg.InnerExceptions.Count > 0)
        {
            for (int i = 0; i < agg.InnerExceptions.Count && i < 6; i++)
            {
                sb.AppendLine($"---> AggregateInner[{i}]:");
                AppendExceptionRecursive(sb, agg.InnerExceptions[i], depth + 1, maxDepth);
            }
            if (agg.InnerExceptions.Count > 6)
                sb.AppendLine($"... ({agg.InnerExceptions.Count - 6} additional AggregateException inner exceptions omitted)");
        }
        else if (ex.InnerException != null)
        {
            AppendExceptionRecursive(sb, ex.InnerException, depth + 1, maxDepth);
        }
    }

    /// <summary>
    /// Refreshes the crash history from disk (including recovering any orphaned native-crash
    /// session sentinels) and returns all records sorted newest-first.
    /// </summary>
    public static List<CrashRecord> LoadCrashHistory(params string[] directories)
    {
        var records = new List<CrashRecord>();
        var seenTextPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int d = 0; d < directories.Length; d++)
        {
            string dir = directories[d];
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;
            string fullDir = Path.GetFullPath(dir);
            if (!seenDirs.Add(fullDir)) continue;

            // 1. Structured crash-*.json records.
            string[] metaFiles;
            try { metaFiles = Directory.GetFiles(fullDir, "crash-*.json"); }
            catch { metaFiles = Array.Empty<string>(); }

            for (int i = 0; i < metaFiles.Length; i++)
            {
                CrashRecord? rec = CrashRecord.TryLoad(metaFiles[i]);
                if (rec == null) continue;
                records.Add(rec);
                if (!string.IsNullOrWhiteSpace(rec.TextPath))
                    seenTextPaths.Add(Path.GetFullPath(rec.TextPath));
            }

            // 2. Legacy plain-text crash-*.txt and crash-*.reported.txt files without JSON metadata.
            string[] textFiles;
            try { textFiles = Directory.GetFiles(fullDir, "crash-*.txt"); }
            catch { textFiles = Array.Empty<string>(); }

            for (int i = 0; i < textFiles.Length; i++)
            {
                string fullText = Path.GetFullPath(textFiles[i]);
                if (seenTextPaths.Contains(fullText)) continue;
                CrashRecord? legacy = ParseLegacyTextRecord(fullText);
                if (legacy != null)
                {
                    records.Add(legacy);
                    seenTextPaths.Add(fullText);
                }
            }
        }

        // Sort newest-first by filename / timestamp so recency is deterministic across directories.
        records.Sort(static (a, b) =>
        {
            int timeCmp = b.TimestampUtc.CompareTo(a.TimestampUtc);
            if (timeCmp != 0) return timeCmp;
            return string.CompareOrdinal(Path.GetFileName(b.TextPath), Path.GetFileName(a.TextPath));
        });
        return records;
    }

    private static CrashRecord? ParseLegacyTextRecord(string textPath)
    {
        try
        {
            bool reported = IsReportedCrashFile(textPath);
            string fileName = Path.GetFileName(textPath);
            string id = reported
                ? fileName[..^".reported.txt".Length]
                : Path.GetFileNameWithoutExtension(fileName);

            string exType = "";
            string message = "";
            bool terminating = true;
            var stack = new StringBuilder();
            bool inStack = false;

            string[] lines = File.ReadAllLines(textPath);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (line.StartsWith("----", StringComparison.Ordinal)) break;
                if (inStack)
                {
                    stack.AppendLine(line);
                    if (stack.Length > 4000) break;
                    continue;
                }
                if (line.StartsWith("Exception:", StringComparison.OrdinalIgnoreCase))
                    exType = line["Exception:".Length..].Trim();
                else if (line.StartsWith("Message:", StringComparison.OrdinalIgnoreCase))
                    message = line["Message:".Length..].Trim();
                else if (line.StartsWith("Terminating:", StringComparison.OrdinalIgnoreCase))
                    _ = bool.TryParse(line["Terminating:".Length..].Trim(), out terminating);
                else if (line.StartsWith("Stack:", StringComparison.OrdinalIgnoreCase))
                    inStack = true;
            }

            DateTimeOffset ts = TryParseTimestampFromCrashId(id) ?? File.GetLastWriteTimeUtc(textPath);
            return new CrashRecord
            {
                Id = id,
                TimestampUtc = ts,
                Kind = CrashKind.ManagedUnhandled,
                Status = reported ? CrashReportStatus.Dismissed : CrashReportStatus.Pending,
                IsTerminating = terminating,
                ExceptionType = string.IsNullOrWhiteSpace(exType) ? "Exception" : exType,
                Message = message,
                StackTrace = stack.ToString().TrimEnd(),
                Fingerprint = CrashRecord.ComputeFingerprint(exType, stack.ToString()),
                TextPath = textPath,
                MetadataPath = "",
            };
        }
        catch
        {
            return null;
        }
    }

    private static DateTimeOffset? TryParseTimestampFromCrashId(string id)
    {
        if (!id.StartsWith("crash-", StringComparison.OrdinalIgnoreCase)) return null;
        string rest = id["crash-".Length..];
        string[] formats = ["yyyyMMdd-HHmmss-fff", "yyyyMMdd-HHmmss"];
        for (int i = 0; i < formats.Length; i++)
        {
            int len = formats[i].Length;
            if (rest.Length >= len &&
                DateTime.TryParseExact(
                    rest[..len],
                    formats[i],
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeLocal,
                    out DateTime dt))
            {
                return new DateTimeOffset(dt).ToUniversalTime();
            }
        }
        return null;
    }

    /// <summary>Updates a crash record's status on disk and refreshes in-memory pending caches.</summary>
    public static void UpdateCrashStatus(CrashRecord record, CrashReportStatus newStatus, string? remoteEventId = null)
    {
        record.Status = newStatus;
        record.StatusUpdatedUtc = DateTimeOffset.UtcNow;
        if (!string.IsNullOrWhiteSpace(remoteEventId))
            record.RemoteEventId = remoteEventId;

        if (!string.IsNullOrWhiteSpace(record.MetadataPath))
        {
            try { record.Save(); } catch { }
        }
        else if (newStatus != CrashReportStatus.Pending &&
                 !string.IsNullOrWhiteSpace(record.TextPath) &&
                 File.Exists(record.TextPath) &&
                 !IsReportedCrashFile(record.TextPath))
        {
            try { record.TextPath = MarkReported(record.TextPath); } catch { }
        }

        lock (_stateLock)
        {
            if (newStatus == CrashReportStatus.Pending)
            {
                if (!_pendingCrashes.Exists(c => string.Equals(c.Id, record.Id, StringComparison.OrdinalIgnoreCase)))
                    _pendingCrashes.Insert(0, record);
            }
            else
            {
                _pendingCrashes.RemoveAll(c => string.Equals(c.Id, record.Id, StringComparison.OrdinalIgnoreCase));
                if (_pendingCrashPrefill?.CrashFilePath != null &&
                    string.Equals(_pendingCrashPrefill.CrashFilePath, record.TextPath, StringComparison.OrdinalIgnoreCase))
                {
                    _pendingCrashPrefill = _pendingCrashes.Count > 0 ? CreatePrefillForRecord(_pendingCrashes[0]) : null;
                }
            }
        }
    }

    /// <summary>Marks all currently pending crash records as Dismissed so badges/prompts clear.</summary>
    public static void DismissAllPending()
    {
        CrashRecord[] snapshot;
        lock (_stateLock) snapshot = _pendingCrashes.ToArray();
        for (int i = 0; i < snapshot.Length; i++)
            UpdateCrashStatus(snapshot[i], CrashReportStatus.Dismissed);
    }

    /// <summary>Retains at most <paramref name="maxKeep"/> newest crash records in <paramref name="directory"/>.</summary>
    internal static int PruneOldCrashFiles(string directory, int maxKeep = DefaultMaxRetainedCrashes)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory) || maxKeep < 1)
            return 0;

        List<CrashRecord> records = LoadCrashHistory(directory);
        if (records.Count <= maxKeep) return 0;

        int deleted = 0;
        for (int i = maxKeep; i < records.Count; i++)
        {
            CrashRecord old = records[i];
            TryDelete(old.TextPath);
            TryDelete(old.MetadataPath);
            TryDelete(old.EditorLogTailPath);
            TryDelete(old.DeviceFaultBlobPath);
            deleted++;
        }
        return deleted;
    }

    private static void TryDelete(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    /// <summary>Builds a <see cref="GUI.Popups.BugReportPrefill"/> from a structured <see cref="CrashRecord"/>.</summary>
    internal static GUI.Popups.BugReportPrefill CreatePrefillForRecord(CrashRecord record)
    {
        string summary = File.Exists(record.TextPath)
            ? CrashSummary(record.TextPath)
            : $"{record.ExceptionType}: {record.Message}\n{record.StackTrace}";

        return new GUI.Popups.BugReportPrefill
        {
            Title = $"{Loc.Get("bugreport.crash.title")}: {record.ShortSummary()}",
            CategoryIndex = GUI.Popups.BugReporterDialog.CategoryCrash,
            Description = Loc.Get("bugreport.crash.intro") + "\n\n" + summary,
            CrashFilePath = record.TextPath,
            CrashRecord = record,
        };
    }

    /// <summary>
    /// Refreshes pending/historical crashes after a project opens (including recovering any
    /// abrupt/native exits via <see cref="CrashSessionSentinel"/>). Pending records remain
    /// <see cref="CrashReportStatus.Pending"/> until the user sends or dismisses them.
    /// </summary>
    public static void PromptUnreportedCrashes()
    {
        try
        {
            string[] dirs = ActiveCrashDirectories(Project.Current);
            CrashSessionSentinel.RecoverAbruptExits(dirs);
            for (int i = 0; i < dirs.Length; i++)
                PruneOldCrashFiles(dirs[i], DefaultMaxRetainedCrashes);

            List<CrashRecord> all = LoadCrashHistory(dirs);
            var pending = new List<CrashRecord>();
            for (int i = 0; i < all.Count; i++)
            {
                if (all[i].Status == CrashReportStatus.Pending)
                    pending.Add(all[i]);
            }

            lock (_stateLock)
            {
                _recentHistory = all;
                _pendingCrashes = pending;
                _pendingCrashPrefill = pending.Count > 0 ? CreatePrefillForRecord(pending[0]) : null;
            }

            if (pending.Count == 0) return;

            CrashRecord latest = pending[0];
            string fileName = Path.GetFileName(latest.TextPath);
            Debug.LogWarning(
                $"[CrashRecovery] Detected {pending.Count} unreported crash(es). Latest: {latest.TextPath} ({latest.ShortSummary()})");

            bool autoOpen = ShouldAutoOpenCrashReporter(
                Program.Serve,
                Program.BuildMode,
                Program.RefreshAssetsMode,
                Program.PanelScreenshotType,
                Environment.GetEnvironmentVariable("XENGINE_NO_CRASH_DIALOG"),
                Theming.EditorSettings.Instance.CrashAutoOpenReporter);

            if (autoOpen)
            {
                // BugReporterPanel is a non-blocking floating DockPanel (never pushes a Modal
                // backdrop), so interactive users immediately see the crash and can send, dismiss,
                // or keep editing in parallel.
                GUI.Popups.BugReporterDialog.Open(CreatePrefillForRecord(latest));
            }
            else if (!Program.Serve &&
                     !Program.BuildMode &&
                     !Program.RefreshAssetsMode &&
                     string.IsNullOrEmpty(Program.PanelScreenshotType))
            {
                Toasts.Warning(
                    Loc.Get("bugreport.crash.title"),
                    Loc.Get("bugreport.crash.toast_click", new { file = fileName }),
                    onClick: () => GUI.Popups.BugReporterDialog.Open(CreatePrefillForRecord(latest)),
                    duration: 8f);
            }
        }
        catch
        {
            // Crash prompting is advisory; never block editor startup.
        }
    }

    /// <summary>
    /// Pending legacy crash records whose names match <c>crash-yyyyMMdd-HHmmss.txt</c>.
    /// <c>Directory.GetFiles(..., "crash-*.txt")</c> also returns <c>.reported.txt</c> files
    /// (the glob treats <c>*</c> as matching <c>20260822-014213.reported</c>); those are skipped.
    /// Sorted oldest-to-newest by filename (not full path) so two crash directories cannot
    /// invert recency when drive letters sort differently.
    /// </summary>
    internal static string[] FindUnreportedCrashFiles(params string[] directories)
    {
        var found = new List<string>();
        foreach (string dir in directories)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;
            foreach (string file in Directory.GetFiles(dir, "crash-*.txt"))
            {
                if (IsReportedCrashFile(file)) continue;
                found.Add(file);
            }
        }

        found.Sort(static (a, b) =>
            string.CompareOrdinal(Path.GetFileName(a), Path.GetFileName(b)));
        return found.ToArray();
    }

    internal static bool IsReportedCrashFile(string path)
        => path.EndsWith(".reported.txt", StringComparison.OrdinalIgnoreCase);

    internal static string ReportedPath(string crashPath)
        => Path.ChangeExtension(crashPath, ".reported.txt");

    /// <summary>
    /// Legacy helper preserved for backward compatibility: surfaces the newest pending text crash
    /// and marks the entire backlog reported in one go.
    /// </summary>
    internal static bool TryConsumeUnreportedCrashFiles(
        IReadOnlyList<string> directories, out string? latestReported, out string? summary)
    {
        latestReported = null;
        summary = null;

        string[] dirs = directories as string[] ?? CopyDirectories(directories);
        string[] pending = FindUnreportedCrashFiles(dirs);
        if (pending.Length == 0) return false;

        string latest = pending[^1];
        summary = CrashSummary(latest);

        for (int i = 0; i < pending.Length - 1; i++)
            MarkReported(pending[i]);
        latestReported = MarkReported(latest);
        return true;
    }

    private static string[] CopyDirectories(IReadOnlyList<string> directories)
    {
        var copy = new string[directories.Count];
        for (int i = 0; i < copy.Length; i++) copy[i] = directories[i];
        return copy;
    }

    /// <summary>The exception header of a crash record (everything above the first ---- section).</summary>
    internal static string CrashSummary(string path)
    {
        string[] lines = File.ReadAllLines(path);
        var sb = new StringBuilder();
        foreach (string line in lines)
        {
            if (line.StartsWith("----", StringComparison.Ordinal)) break;
            sb.AppendLine(line);
            if (sb.Length > 2000) break;
        }
        return sb.ToString().TrimEnd();
    }

    internal static string MarkReported(string path)
    {
        string reported = ReportedPath(path);
        if (File.Exists(reported)) File.Delete(reported);
        File.Move(path, reported);
        return reported;
    }

    /// <summary>Opens the active crash logs directory in Explorer / Finder / file manager.</summary>
    public static void OpenCrashesFolder()
    {
        string dir = CrashesDirectory(Project.Current);
        try { Directory.CreateDirectory(dir); } catch { }
        Utils.EditorUtils.OpenFileSystemPath(dir);
    }

    /// <summary>Refreshes in-memory pending &amp; recent crash lists from disk (called when opening BugReporterPanel).</summary>
    public static IReadOnlyList<CrashRecord> RefreshHistory()
    {
        try
        {
            string[] dirs = ActiveCrashDirectories(Project.Current);
            List<CrashRecord> all = LoadCrashHistory(dirs);
            var pending = new List<CrashRecord>();
            for (int i = 0; i < all.Count; i++)
            {
                if (all[i].Status == CrashReportStatus.Pending)
                    pending.Add(all[i]);
            }
            lock (_stateLock)
            {
                _recentHistory = all;
                _pendingCrashes = pending;
                if (pending.Count > 0 && _pendingCrashPrefill == null)
                    _pendingCrashPrefill = CreatePrefillForRecord(pending[0]);
                return _recentHistory.ToArray();
            }
        }
        catch
        {
            return GetRecentHistorySnapshot();
        }
    }

    /// <summary>Diagnostics: raises an unhandled exception on the main thread so the crash
    /// path (record + next-start prompt) can be verified end to end. The editor will exit.</summary>
    public static void ThrowTestException()
        => throw new InvalidOperationException("XEngine crash-handler test exception (Help/Diagnostics). This crash is intentional.");
}
