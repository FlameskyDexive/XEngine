using System.Diagnostics;
using System.IO;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace XEngine.Ai.Protocol;

public sealed record EditorInstance(
    string InstanceId, int Pid, long StartTimeUtc, string ProjectRoot, string ProjectId,
    string Endpoint, string ProtocolVersion, string GraphicsBackend, string LogPath,
    string Status = "starting", string? ScenePath = null, bool IsPlaying = false,
    bool IsDirty = false, bool IsCompiling = false, bool IsImporting = false,
    string? LastError = null, int Generation = 0, bool Reused = true)
{
    /// <summary>True when this editor serves project commands without a window.</summary>
    public bool IsHeadless => GraphicsBackend == "Headless";
    /// <summary>Selected offscreen backend. The device is created on the first screenshot.</summary>
    public string? CaptureBackend { get; init; }

    public static string FilePath(string root) => Path.Combine(root, "Temp", "EditorInstance.json");
    public static string Address(string id) => OperatingSystem.IsWindows()
        ? $"xengine-{id}" : $"/tmp/xengine-{id}/ipc";

    public static EditorInstance? Read(string root)
    {
        string path = FilePath(root);
        if (!File.Exists(path)) return null;
        try
        {
            var file = new FileInfo(path);
            if (file.LinkTarget != null || file.Length > 65536) return null;
            return JsonSerializer.Deserialize<EditorInstance>(File.ReadAllText(path), JsonSerializerOptions.Web);
        }
        catch (Exception ex) when (ex is IOException or JsonException) { return null; }
    }

    public bool IsRunning()
    {
        try
        {
            using var process = Process.GetProcessById(Pid);
            return !process.HasExited && process.StartTime.ToUniversalTime().Ticks == StartTimeUtc;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    public static string ProjectKey(string root, string version) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{root.ToUpperInvariant()}\n{version}")))[..16];

    // Resolve every ancestor, including a symlink to the marker file itself.
    public static string PhysicalPath(string path)
    {
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        string current = Path.GetPathRoot(full)!;
        foreach (string part in full[current.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            FileSystemInfo entry = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
            if (entry.LinkTarget != null)
                current = entry.ResolveLinkTarget(true)!.FullName;
        }
        if (OperatingSystem.IsWindows() && Path.Exists(current))
        {
            // Resolve junctions and on-disk casing without folding case-sensitive volumes.
            using var handle = CreateFileW(current, 0, FileShare.ReadWrite | FileShare.Delete,
                IntPtr.Zero, FileMode.Open, 0x02000000 /* FILE_FLAG_BACKUP_SEMANTICS */, IntPtr.Zero);
            var buffer = new StringBuilder(32768);
            uint length = handle.IsInvalid ? 0 : GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
            if (length == 0 || length >= buffer.Capacity) throw new IOException($"Cannot resolve path '{path}'.");
            string resolved = buffer.ToString();
            if (resolved.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + resolved[8..];
            return resolved.StartsWith(@"\\?\", StringComparison.Ordinal) ? resolved[4..] : resolved;
        }
        if (!OperatingSystem.IsWindows() && Path.Exists(current))
        {
            IntPtr resolved = realpath(current, IntPtr.Zero);
            if (resolved == IntPtr.Zero) throw new IOException($"Cannot resolve path '{path}'.");
            try { current = Marshal.PtrToStringUTF8(resolved)!; }
            finally { Marshal.FreeHGlobal(resolved); }
        }
        return current;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, IntPtr attributes,
        FileMode disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, StringBuilder path, uint length, uint flags);

    [DllImport("libc", SetLastError = true)]
    private static extern IntPtr realpath(string path, IntPtr buffer);
}
