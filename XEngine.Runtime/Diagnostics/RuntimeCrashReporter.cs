// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace XEngine.Runtime.Diagnostics;

/// <summary>
/// Lightweight, zero-hot-path-overhead crash recorder for standalone built games (Players).
/// Captures <see cref="AppDomain.UnhandledException"/> and <see cref="Game.OnGpuDeviceLost"/>,
/// writes structured text diagnostics (plus any <c>VK_EXT_device_fault</c> vendor binary) under
/// <c>{Application.PersistentDataPath}/Crashes/</c>, and invokes <see cref="OnCrashRecorded"/> so
/// games can plug in custom telemetry or Sentry uploaders.
/// </summary>
public static class RuntimeCrashReporter
{
    public const int DefaultMaxRetainedCrashes = 20;

    private static readonly object _lock = new();
    private static bool _installed;
    private static int _idCounter;
    private static string? _crashesDirectoryOverride;

    /// <summary>
    /// Optional game-provided callback invoked right after a crash record is persisted on disk.
    /// Receives <c>(crashFilePath, exception)</c>. Exceptions thrown by listeners are swallowed.
    /// </summary>
    public static Action<string, Exception>? OnCrashRecorded { get; set; }

    /// <summary>Installs player crash handlers. Safe to call multiple times; no-op in the Editor.</summary>
    public static void Install(string? crashesDirectoryOverride = null)
    {
        if (Application.IsEditor || OperatingSystem.IsBrowser())
            return;

        lock (_lock)
        {
            if (!string.IsNullOrWhiteSpace(crashesDirectoryOverride))
                _crashesDirectoryOverride = crashesDirectoryOverride;
            if (_installed) return;
            _installed = true;
        }

        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        TaskScheduler.UnobservedTaskException += static (_, e) =>
        {
            Debug.LogWarning($"[RuntimeCrashReporter] Unobserved task exception: {e.Exception}");
            e.SetObserved();
        };
        Game.OnGpuDeviceLost += OnGpuDeviceLost;
    }

    public static string CrashesDirectory
        => !string.IsNullOrWhiteSpace(_crashesDirectoryOverride)
            ? _crashesDirectoryOverride!
            : Path.Combine(Application.PersistentDataPath, "Crashes");

    private static void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        try
        {
            var ex = e.ExceptionObject as Exception ?? new Exception(e.ExceptionObject?.ToString() ?? "unknown");
            WriteCrashRecord(ex, e.IsTerminating, "ManagedUnhandled");
        }
        catch
        {
            // Never mask the original fatal exception during teardown.
        }
    }

    private static void OnGpuDeviceLost(Exception ex)
    {
        try
        {
            WriteCrashRecord(ex, isTerminating: false, "GpuDeviceLost");
        }
        catch { }
    }

    /// <summary>Writes a standalone player crash report synchronously and returns its full file path.</summary>
    public static string WriteCrashRecord(
        Exception ex,
        bool isTerminating,
        string kind = "ManagedUnhandled",
        string? directoryOverride = null,
        int maxRetainedCrashes = DefaultMaxRetainedCrashes)
    {
        string dir = !string.IsNullOrWhiteSpace(directoryOverride) ? directoryOverride! : CrashesDirectory;
        Directory.CreateDirectory(dir);

        string id = AllocateCrashId(dir);
        string textPath = Path.Combine(dir, id + ".txt");
        DateTimeOffset nowUtc = DateTimeOffset.UtcNow;

        var sb = new StringBuilder();
        sb.AppendLine($"CrashId:     {id}");
        sb.AppendLine($"Time:        {nowUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} (local) / {nowUtc:yyyy-MM-ddTHH:mm:ssZ}");
        sb.AppendLine($"Kind:        {kind}");
        sb.AppendLine($"Terminating: {isTerminating}");
        sb.AppendLine($"Product:     {Application.ProductName} ({Application.CompanyName})");
        sb.AppendLine($"OS:          {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})");
        sb.AppendLine($".NET:        {Environment.Version}");
        sb.AppendLine($"GPU:         {ResolveGpuSummary()}");
        sb.AppendLine($"Memory:      {GC.GetTotalMemory(false) / (1024 * 1024)} MB managed");
        sb.AppendLine($"Thread:      #{Environment.CurrentManagedThreadId} ({Thread.CurrentThread.Name ?? "unnamed"})");
        sb.AppendLine($"Exception:   {ex.GetType().FullName}");
        sb.AppendLine($"Message:     {ex.Message}");
        sb.AppendLine("Stack:");
        AppendExceptionChain(sb, ex, depth: 0, maxDepth: 8);

#if XENGINE_BACKEND_VULKAN
        try
        {
            string faultSummary = Backends.Vulkan.VulkanGraphicsDevice.LastDeviceFaultSummary;
            byte[]? faultBlob = Backends.Vulkan.VulkanGraphicsDevice.LastDeviceFaultVendorBlob;
            if (faultBlob is { Length: > 0 } || !string.IsNullOrWhiteSpace(faultSummary))
            {
                sb.AppendLine();
                sb.AppendLine("---- GPU device fault (VK_EXT_device_fault) ----");
                sb.AppendLine(!string.IsNullOrWhiteSpace(faultSummary) ? faultSummary : "(no driver description)");
                if (faultBlob is { Length: > 0 })
                {
                    string blobPath = Path.Combine(dir, $"devicefault-{id}.bin");
                    File.WriteAllBytes(blobPath, faultBlob);
                    sb.AppendLine($"Vendor binary ({faultBlob.Length} bytes) written to: {blobPath}");
                }
            }
        }
        catch { /* diagnostics only */ }
#endif

        File.WriteAllText(textPath, sb.ToString(), new UTF8Encoding(false));

        try { PruneOldCrashFiles(dir, maxRetainedCrashes); } catch { }
        try { OnCrashRecorded?.Invoke(textPath, ex); } catch { }

        return textPath;
    }

    internal static int PruneOldCrashFiles(string directory, int maxKeep)
    {
        if (maxKeep < 1 || !Directory.Exists(directory)) return 0;
        string[] files = Directory.GetFiles(directory, "crash-*.txt");
        if (files.Length <= maxKeep) return 0;

        Array.Sort(files, static (a, b) =>
            string.CompareOrdinal(Path.GetFileName(b), Path.GetFileName(a)));

        int deleted = 0;
        for (int i = maxKeep; i < files.Length; i++)
        {
            string txt = files[i];
            try
            {
                File.Delete(txt);
                string id = Path.GetFileNameWithoutExtension(txt);
                string blob = Path.Combine(directory, $"devicefault-{id}.bin");
                if (File.Exists(blob)) File.Delete(blob);
                deleted++;
            }
            catch { }
        }
        return deleted;
    }

    private static string AllocateCrashId(string dir)
    {
        string baseId = $"crash-{DateTime.Now:yyyyMMdd-HHmmss-fff}";
        string candidate = baseId;
        int n = 0;
        while (File.Exists(Path.Combine(dir, candidate + ".txt")))
        {
            n++;
            candidate = $"{baseId}-{n}-{Interlocked.Increment(ref _idCounter)}";
        }
        return candidate;
    }

    private static string ResolveGpuSummary()
    {
        try
        {
            var caps = Graphics.Device?.Capabilities;
            if (caps?.Baseline != null) return caps.Baseline.ToStableLogString();
            if (!string.IsNullOrWhiteSpace(caps?.BackendName)) return caps.BackendName;
            if (Graphics.Device != null) return Graphics.Device.Backend.ToString();
        }
        catch { }
        return "unknown";
    }

    private static void AppendExceptionChain(StringBuilder sb, Exception ex, int depth, int maxDepth)
    {
        if (depth > maxDepth)
        {
            sb.AppendLine("... (inner exception depth limit reached)");
            return;
        }
        sb.AppendLine(depth == 0
            ? $"{ex.GetType().FullName}: {ex.Message} (HResult=0x{ex.HResult:X8})"
            : $"---> InnerException[{depth}] {ex.GetType().FullName}: {ex.Message} (HResult=0x{ex.HResult:X8})");
        sb.AppendLine(string.IsNullOrWhiteSpace(ex.StackTrace) ? "   (no stack trace)" : ex.StackTrace);

        if (ex is AggregateException agg && agg.InnerExceptions.Count > 0)
        {
            for (int i = 0; i < agg.InnerExceptions.Count && i < 6; i++)
            {
                sb.AppendLine($"---> AggregateInner[{i}]:");
                AppendExceptionChain(sb, agg.InnerExceptions[i], depth + 1, maxDepth);
            }
        }
        else if (ex.InnerException != null)
        {
            AppendExceptionChain(sb, ex.InnerException, depth + 1, maxDepth);
        }
    }
}
